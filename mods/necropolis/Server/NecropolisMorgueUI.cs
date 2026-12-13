using System.Collections.Concurrent;
using System.Text;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Storage;
using LocalExile.Client.ServerBridge.Lite;

namespace Necropolis;

/// <summary>
/// Necropolis Morgue UI, Undertaker Arimor hideout/dialogue integration,
/// native Reward Tray (<c>0xc0</c> + <c>0x87</c>), LECE 1.6.0 2D Morgue/Stash bridge, auto-loot, and <c>/necro_morgue</c>.
/// </summary>
public sealed partial class NecropolisMorgueUI
{
    public const string ArimorHideoutId = "Metadata/NPC/League/Necropolis/GraveyardKeeperHideout";
    public const string NecropolisLockerHideoutType = "Metadata/MiscellaneousObjects/Necropolis/NecropolisLocker_Hideout";
    public const string NecropolisLockerWorldType = "Metadata/MiscellaneousObjects/Necropolis/NecropolisLocker";
    public const uint RewardTrayInventoryId = 0x700;

    readonly NecropolisMorgueService _service;
    readonly ConcurrentDictionary<Player, Dictionary<uint, RewardTrayEntry>> _activeTrayItems = new();
    readonly ConcurrentDictionary<Player, string> _selectedArchetype = new();
    readonly ConcurrentDictionary<Player, byte> _autoLootInFlight = new();
    readonly ConcurrentDictionary<Player, double> _nextAutoLootAt = new();
    readonly ConcurrentDictionary<Player, int> _lastInventoryCoffinCount = new();
    ServerBridgeLite<Player>? _bridge;
    IModContext? _mod;

    public NecropolisMorgueUI(NecropolisMorgueService service)
    {
        _service = service;
    }

    public void Register(IModContext mod)
    {
        _mod = mod;
        string id = mod.Manifest.Id;

        _bridge = ServerBridgeLite.Create<Player>(
            channel: NecropolisProtocol.Channel,
            sendFullPacketAsync: (player, packet, log) => Program.Send(player, packet, log),
            clientModId: id,
            isClientClosed: p => p.Closed || p.LeavingArea,
            getConnectionKey: NecropolisMorgueService.GetConnectionKey,
            sendChatReplyAsync: (p, text) => Program.PlayerOf(p).Tell(text),
            onError: (ctx, ex) => mod.Log($"[bridge] {ctx}: {ex.Message}"));

        RegisterBridgeHandlers(_bridge, mod);

        mod.Lifetime.Own(_bridge);
        mod.Lifetime.Own(GameEvents.Packet(InstanceRulesets.ActionId).Add(id, (player, bytes) =>
        {
            if (!_service.TryResolveOwner(player, out _))
                return Task.FromResult(false);
            return _bridge.TryHandleRulesetActionAsync(player, bytes);
        }));
        mod.Lifetime.Own(GameEvents.ObjectUse.Add(id, OnObjectUseAsync));

        mod.Lifetime.Own(GameEvents.HideoutReady.Add(id, OnHideoutReadyAsync));
        mod.Lifetime.Own(GameEvents.ClientReady.Add(id, async player =>
        {
            await OnHideoutReadyAsync(player);
            await PushMorgueStateAsync(player);
        }));
        mod.Lifetime.Own(GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTickAsync)));
        mod.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, (player, reason) =>
        {
            _activeTrayItems.TryRemove(player, out _);
            _selectedArchetype.TryRemove(player, out _);
            _autoLootInFlight.TryRemove(player, out _);
            _nextAutoLootAt.TryRemove(player, out _);
            _lastInventoryCoffinCount.TryRemove(player, out _);
            _bridge?.Remove(player);
            return Task.CompletedTask;
        }));
        mod.Lifetime.Own(GameEvents.InventoryChanged.Add(id, OnInventoryChangedAsync));
        mod.Lifetime.Own(GameEvents.NpcTalk.Add(id, OnNpcTalkAsync));
        mod.Lifetime.Own(GameEvents.NpcOptionPicked.Add(id, OnNpcOptionPickedAsync));
        mod.Lifetime.Own(GameEvents.NpcOption.Add(id, OnNpcOptionAsync));
        mod.Lifetime.Own(GameEvents.Packet(InstanceNpcs.BuyId).Add(id, OnBuyPacketAsync));
        mod.Lifetime.Own(GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(id, OnCtrlBuyPacketAsync));
        mod.Lifetime.Own(GameEvents.Packet(InstanceNpcs.TakeAllRewardsId).Add(id, OnTakeAllPacketAsync));

        mod.Lifetime.Own(GameEvents.Command(id, "necro_morgue",
            "/necro_morgue — open Craft & Morgue 2D UI",
            (p, _) => SendMorgueOverviewAsync(p)));
    }

    // -------------------------------------------------------------------------
    // Undertaker Arimor (NPCs 658..663) & Hideout Ownership
    // -------------------------------------------------------------------------

    static bool IsArimor(SpawnedNpc npc) => npc.Npc.Row is >= 658 and <= 663;

    static bool IsOwnHideout(Player player)
    {
        if (player.InstanceOwner is not { Length: > 0 } owner)
            return true;

        if (string.Equals(owner, player.Character.Name, StringComparison.OrdinalIgnoreCase))
            return true;

        if (player.Character.Account is { Length: > 0 } account)
        {
            if (string.Equals(owner, account, StringComparison.OrdinalIgnoreCase))
                return true;

            if (Saves.IsOpen)
            {
                var store = new SqliteAccountStore(Saves.Db);
                if (store.FindCharacter(owner) is { } ownerChar &&
                    string.Equals(store.GetAccount(ownerChar.AccountId)?.Name, account, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    async Task OnHideoutReadyAsync(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null)
            return;
        if (!_service.TryResolveOwner(player, out _) || !IsOwnHideout(player))
            return;

        var world = Program.WorldOf(player);

        // 1. Spawn interactive Necropolis Locker hideout station (isolated try/catch).
        try
        {
            bool hasStation = false;
            foreach (var (_, entry) in player.HideoutEditor.All())
            {
                if (entry.Key == "necropolis-locker")
                {
                    hasStation = true;
                    break;
                }
            }
            if (!hasStation)
                await world.SpawnHideoutStation(HideoutSlot.Small4, NecropolisLockerHideoutType, "necropolis-locker", "Necropolis Locker");
        }
        catch (Exception ex)
        {
            _mod?.Log($"[warn] Failed to spawn Necropolis Locker station: {ex.Message}");
        }

        // 2. Spawn Undertaker Arimor NPC (verify entity actually exists in current world instance, not just stale player.Npcs).
        try
        {
            bool arimorPresent = false;
            lock (player.Npcs)
            {
                foreach (var (npcId, spawned) in player.Npcs)
                {
                    if (IsArimor(spawned) && player.Connection.WorldOutput.Has(npcId))
                    {
                        arimorPresent = true;
                        break;
                    }
                }
                if (!arimorPresent)
                {
                    var staleIds = player.Npcs.Where(kv => IsArimor(kv.Value)).Select(kv => kv.Key).ToList();
                    foreach (uint sid in staleIds)
                        player.Npcs.Remove(sid);
                }
            }

            if (arimorPresent)
                return;

            if (global::Game.Npcs.Find(ArimorHideoutId) is not { Supported: true } arimor)
            {
                _mod?.Log($"[warn] Undertaker Arimor NPC '{ArimorHideoutId}' not found or unsupported.");
                return;
            }

            const string arimorEditorKey = "npc:" + ArimorHideoutId;
            int x, y;
            float rotation;
            var scene = global::Game.HideoutFurniture(player);
            if (scene?.Saved?.TryGetValue(arimorEditorKey, out var savedPos) == true)
            {
                x = savedPos.X;
                y = savedPos.Y;
                rotation = savedPos.Rotation;
            }
            else
            {
                var anchor = scene is not null ? (scene.Stash.X, scene.Stash.Y) : world.Spawn;
                (x, y) = world.FindOpenSpot(anchor, minRadius: 8, maxRadius: 24)
                    ?? world.FindOpenSpot(world.Spawn, minRadius: 10, maxRadius: 28)
                    ?? player.Layout.Near(anchor);
                rotation = 4.0f;
            }

            await global::Game.SpawnNpc(player, arimor, x, y, rotation);
        }
        catch (Exception ex)
        {
            _mod?.Log($"[warn] Failed to spawn Undertaker Arimor: {ex.Message}");
        }
    }

    async Task<bool> OnNpcTalkAsync(Player player, uint npcId, SpawnedNpc npc)
    {
        if (!IsArimor(npc))
        {
            _activeTrayItems.TryRemove(player, out _);
            return false;
        }

        if (!_service.TryResolveOwner(player, out _))
            return false;

        await _service.SyncNativeLockerInventoryAsync(player);
        await SendArimorStatusAsync(player);
        return false; // Let standard NPCDialogueWindow open normally.
    }

    async Task<bool> OnNpcOptionPickedAsync(Player player, NpcCatalog.Talk talk)
    {
        if (talk.Category is not ("ViewNecropolisCorpses" or "VisitNecropolis"))
            return true;

        SpawnedNpc? npc;
        lock (player.Npcs)
            npc = player.Npcs.GetValueOrDefault(player.TalkingTo);

        if (npc is null || !IsArimor(npc))
            return true;

        if (!_service.TryResolveOwner(player, out _))
            return true;

        bool isStash = talk.Category == "ViewNecropolisCorpses";
        await Program.WorldOf(player).NpcClose(isStash
            ? "0x0084 close Arimor dialogue for Open Coffin Stash"
            : "0x0084 close Arimor dialogue for Open Craft Menu");

        if (_bridge?.IsPluginReady(player) == true)
        {
            await OpenClientMorgueAsync(player, isStash ? "stash" : "craft");
            return false; // Veto default NPCTalk / NpcDialogueModule (never open 0x7b 0x51).
        }

        if (isStash)
        {
            var coffins = _service.GetLockerCoffins(player);
            await Program.PlayerOf(player).Tell($"[Open Coffin Stash] Locker has {coffins.Count} coffin(s). Connect LECE client UI to manage your Coffin Locker.");
        }
        else
        {
            var tray = _service.GetRewardTray(player);
            if (tray.Count > 0)
                await OpenRewardTrayAsync(player);
            else
                await SendMorgueOverviewAsync(player);
        }
        return false;
    }

    async Task<bool> OnNpcOptionAsync(NpcOption option)
    {
        var player = option.Player;
        SpawnedNpc? npc;
        lock (player.Npcs)
            npc = player.Npcs.GetValueOrDefault(player.TalkingTo);

        if (npc is null || !IsArimor(npc))
            return false;

        if (!_service.TryResolveOwner(player, out _))
            return false;

        if (option.Category == "VisitNecropolis")
        {
            await Program.WorldOf(player).NpcClose("0x0084 close Arimor dialogue for Open Craft Menu");
            if (_bridge?.IsPluginReady(player) == true)
            {
                await OpenClientMorgueAsync(player, "craft");
                return true;
            }

            var tray = _service.GetRewardTray(player);
            if (tray.Count > 0)
                await OpenRewardTrayAsync(player);
            else
                await SendMorgueOverviewAsync(player);
            return true;
        }

        return false;
    }

    async Task SendArimorStatusAsync(Player player)
    {
        if (!_service.TryResolveOwner(player, out _))
            return;

        var mp = Program.PlayerOf(player);
        var locker = _service.GetLockerCoffins(player);
        var graves = _service.GetGraves(player);
        var tray = _service.GetRewardTray(player);

        await mp.Tell($"[Necropolis Morgue] Locker: {locker.Count} coffin(s) | Buried: {graves.Count}/64 | Reward Tray: {tray.Count} item(s)");
        if (graves.Count > 0)
        {
            var (summary, topBases) = _service.ComputePreview(player);
            if (summary is not null)
            {
                string topBase = topBases.Count > 0 ? $"{topBases[0].BaseType.Name} ({topBases[0].ProbabilityPct:0.#}%)" : "none";
                await mp.Tell($"  Preview: iLvl {summary.FinalItemLevel}, {summary.TargetCraftItemTypeName}, Top Base: {topBase}");
            }
        }
        await mp.Tell("  Open Morgue & Coffin Locker: /necro_morgue or click the Necropolis Locker in your Hideout.");
    }

    // -------------------------------------------------------------------------
    // Native Reward Tray (0xc0 manager 1 + 0x87 OpenQuestReward)
    // -------------------------------------------------------------------------

    public async Task OpenRewardTrayAsync(Player player)
    {
        if (!_service.TryResolveOwner(player, out _))
            return;

        var mp = Program.PlayerOf(player);
        var tray = _service.GetRewardTray(player);
        if (tray.Count == 0)
        {
            await mp.Tell("Your Necropolis Reward Tray is empty.");
            return;
        }

        var itemsCatalog = global::Game.ItemsFor(player);
        var pairs = new List<(uint Id, Item Item)>(tray.Count);
        var map = new Dictionary<uint, RewardTrayEntry>(tray.Count);
        uint nextId = 1;
        foreach (var entry in tray)
        {
            uint id = nextId++;
            pairs.Add((id, entry.Item));
            map[id] = entry;
        }

        _activeTrayItems[player] = map;

        var arranged = QuestRewardCatalog.Arrange(pairs, itemsCatalog);
        await mp.Send(
            InstanceInventories.AddInventory(RewardTrayInventoryId, NpcShops.Tab, NpcShops.Manager, arranged),
            $"0x00c0 Necropolis Reward Tray ({tray.Count} items)");
        await mp.Send(
            InstanceNpcs.OpenQuestReward(RewardTrayInventoryId, 0),
            $"0x0087 open Necropolis Reward Tray ({tray.Count} items)");

        await mp.Tell($"Opened Necropolis Reward Tray ({tray.Count} item(s)). Click items to claim.");
    }

    async Task<bool> OnBuyPacketAsync(Player player, byte[] bytes)
    {
        if (bytes.Length < 14 || !_service.TryResolveOwner(player, out _))
            return false;
        if (!_activeTrayItems.TryGetValue(player, out var map) || map.Count == 0)
            return false;

        var buy = InstanceNpcs.ReadBuy(bytes);
        if (buy.InventoryId != RewardTrayInventoryId || !map.TryGetValue(buy.ItemId, out var entry))
            return false;

        await HandleTrayItemClaimAsync(player, buy.ItemId, entry, map);
        return true;
    }

    async Task<bool> OnCtrlBuyPacketAsync(Player player, byte[] bytes)
    {
        if (bytes.Length < 10 || player.NpcRewardOffer is not null || !_service.TryResolveOwner(player, out _))
            return false;
        if (!_activeTrayItems.TryGetValue(player, out var map) || map.Count == 0)
            return false;

        var buy = InstanceNpcs.ReadCtrlBuy(bytes);
        if (!map.TryGetValue(buy.ItemId, out var entry))
            return false;

        await HandleTrayItemClaimAsync(player, buy.ItemId, entry, map);
        return true;
    }

    async Task<bool> OnTakeAllPacketAsync(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceNpcs.TakeAllRewardsLength || player.NpcRewardOffer is not null || !_service.TryResolveOwner(player, out _))
            return false;
        if (!_activeTrayItems.TryGetValue(player, out var map) || map.Count == 0)
            return false;

        var (claimed, remaining) = await _service.ClaimAllRewardsAsync(player);
        var mp = Program.PlayerOf(player);
        if (remaining == 0)
        {
            _activeTrayItems.TryRemove(player, out _);
            await mp.Send(
                InstanceInventories.RemoveInventory(RewardTrayInventoryId, NpcShops.Manager),
                "0x00c1 close empty Necropolis Reward Tray");
        }
        else
        {
            await OpenRewardTrayAsync(player);
        }

        await mp.Tell($"Claimed {claimed} item(s) from Reward Tray ({remaining} remaining).");
        return true;
    }

    async Task HandleTrayItemClaimAsync(Player player, uint wireItemId, RewardTrayEntry entry, Dictionary<uint, RewardTrayEntry> map)
    {
        var mp = Program.PlayerOf(player);
        var (claimed, error) = await _service.ClaimRewardItemAsync(player, entry.Id);
        if (!claimed)
        {
            await mp.Tell(error ?? "Unable to claim item.");
            return;
        }

        map.Remove(wireItemId);
        await mp.Send(
            InstanceItems.InventoryChange(RewardTrayInventoryId, 0, [wireItemId], [], NpcShops.Manager),
            $"0x00bf remove claimed RewardTray item {wireItemId}");

        if (map.Count == 0)
        {
            _activeTrayItems.TryRemove(player, out _);
            await mp.Send(
                InstanceInventories.RemoveInventory(RewardTrayInventoryId, NpcShops.Manager),
                "0x00c1 remove empty Necropolis Reward Tray");
            await mp.Tell("All Necropolis Reward Tray items claimed!");
        }
    }

    // -------------------------------------------------------------------------
    // /necro_morgue Overview (opens LECE 2D UI or prints chat summary)
    // -------------------------------------------------------------------------

    public async Task SendMorgueOverviewAsync(Player player)
    {
        if (!_service.TryResolveOwner(player, out _))
            return;

        if (_bridge?.IsPluginReady(player) == true)
        {
            await OpenClientMorgueAsync(player);
            return;
        }

        var mp = Program.PlayerOf(player);
        var graves = _service.GetGraves(player);
        var locker = _service.GetLockerCoffins(player);
        var tray = _service.GetRewardTray(player);

        await mp.Tell($"=== Necropolis Morgue (14x7, {graves.Count}/64 buried | Locker: {locker.Count} | Tray: {tray.Count}) ===");
        for (int y = 0; y < NecropolisGraveyardGraph.GridHeight; y++)
        {
            var sb = new StringBuilder();
            sb.Append($"R{y}: ");
            for (int x = 0; x < NecropolisGraveyardGraph.GridWidth; x++)
            {
                if (NecropolisGraveyardGraph.TryGetSlotAt(x, y, out int slotId))
                {
                    sb.Append(graves.ContainsKey(slotId) ? $"[*{slotId:00}]" : $"[{slotId:00} ]");
                }
                else
                {
                    sb.Append(" ... ");
                }
            }
            await mp.Tell(sb.ToString());
        }

        var (summary, topBases) = _service.ComputePreview(player);
        if (summary is not null)
            await SendDetailedPreviewAsync(player, summary, topBases);
        else
            await mp.Tell("LECE client UI is required for interactive 2D Morgue crafting. Enable LECE and use /necro_morgue or the Hideout widget.");
    }

    static async Task SendDetailedPreviewAsync(Player player, CraftSummary s, IReadOnlyList<BasePreviewEntry> topBases)
    {
        var mp = Program.PlayerOf(player);
        string topText = topBases.Count > 0
            ? string.Join(", ", topBases.Select(b => $"{b.BaseType.Name} ({b.ProbabilityPct:0.#}%)"))
            : "none";

        await mp.Tell($"--- Craft Preview ({s.CorpseCount} coffins, Avg Lv.{s.AverageCorpseLevel} -> iLvl {s.FinalItemLevel}, Type: {s.TargetCraftItemTypeName}) ---");
        await mp.Tell($"  Top-5 Bases: {topText}");

        var tagEffects = s.TagWeightBonusPct
            .Where(kv => Math.Abs(kv.Value) > 0.01)
            .OrderByDescending(kv => Math.Abs(kv.Value))
            .Take(8)
            .Select(kv => $"{kv.Key}: {(kv.Value > 0 ? "+" : "")}{kv.Value:0.#}%");
        string tagsStr = string.Join(", ", tagEffects);
        if (!string.IsNullOrEmpty(tagsStr))
            await mp.Tell($"  Tag Weights: {tagsStr}");

        await mp.Tell(
            $"  TierRating: +{s.GlobalTierRating:0.#} | ExplicitDelta: {s.ExplicitModDelta:+#;-#;0} | Q: +{s.QualityBonus}% | " +
            $"Frac: {s.FractureChancePct:0.#}% | Split: {s.SplitChancePct:0.#}% | Mirror: {s.MirrorChancePct:0.#}% | Copy: {s.AdditionalCopyChancePct:0.#}%");
    }
}
