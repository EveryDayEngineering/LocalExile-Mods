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
/// LECE 1.6.0 2D Morgue/Stash bridge, auto-loot, and <c>/necro_morgue</c>.
/// </summary>
public sealed partial class NecropolisMorgueUI : IDisposable
{
    public const string ArimorHideoutId = "Metadata/NPC/League/Necropolis/GraveyardKeeperHideout";
    public const string NecropolisLockerHideoutType = "Metadata/MiscellaneousObjects/Necropolis/NecropolisLocker_Hideout";

    readonly NecropolisMorgueService _service;
    readonly ConcurrentDictionary<(Player Player, uint Id), byte> _spawned = new();
    volatile bool _disposed;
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
            getConnectionKey: p => Client.For(p).ConnectionId,
            sendChatReplyAsync: (p, text) => Program.PlayerOf(p).Tell(text),
            onError: (ctx, ex) => mod.Log($"[bridge] {ctx}: {ex.Message}"));

        RegisterBridgeHandlers(_bridge, mod);

        mod.Lifetime.Own(_bridge);
        mod.Lifetime.Own(GameEvents.RulesetAction(Client.DefaultRulesetId).Add(id, (player, bytes) =>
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
            foreach (var key in _spawned.Keys.Where(key => key.Player == player)) _spawned.TryRemove(key, out _);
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
        mod.Lifetime.Own(GameEvents.Command(id, "necro_morgue",
            "/necro_morgue [claim] — open the Morgue or claim crafted rewards",
            async (player, args) =>
            {
                if (args is [var action] && action.Equals("claim", StringComparison.OrdinalIgnoreCase))
                {
                    var (claimed, remaining) = await _service.ClaimAllRewardsAsync(player);
                    await Program.PlayerOf(player).Tell($"Claimed {claimed} reward(s), {remaining} remaining.");
                    await PushMorgueStateAsync(player);
                }
                else await SendMorgueOverviewAsync(player);
            }));
    }

    void TrackSpawn(Player player, uint id)
    {
        if (player.Closed || player.LeavingArea) return;
        _spawned[(player, id)] = 0;
        if (_disposed) ReleaseSpawn(player, id);
    }

    void ReleaseSpawn(Player player, uint id)
    {
        if (!_spawned.TryRemove((player, id), out _) || player.Closed || player.LeavingArea)
            return;
        if (player.Area.Owned || !player.Area.Driven) _ = RemoveAsync();
        else player.Area.Defer(area => _ = RemoveAsync());

        async Task RemoveAsync()
        {
            if (player.Closed || player.LeavingArea) return;
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                lock (player.Npcs) player.Npcs.Remove(id);
                player.HideoutEditor.Unregister(id);
                player.RemoveBlocker(id);
                await global::Game.SendWorldRemoval(player, id, "Necropolis hideout cleanup");
            }
            catch (Exception e) { _mod?.Log($"Hideout cleanup failed: {e.Message}"); }
            finally { Program.ViewOf.Value = previous; }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var (player, id) in _spawned.Keys) ReleaseSpawn(player, id);
        _selectedArchetype.Clear();
        _autoLootInFlight.Clear();
        _nextAutoLootAt.Clear();
        _lastInventoryCoffinCount.Clear();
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
        if (_disposed || HideoutCatalog.ByArea(player.Layout.Hash) is null)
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
            {
                // A private fixture must not register persistent collision callbacks for other visitors.
                var previous = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    if (await world.SpawnHideoutStation(HideoutSlot.Small4, NecropolisLockerHideoutType,
                        "necropolis-locker", "Necropolis Locker") is uint station)
                        TrackSpawn(player, station);
                }
                finally { Program.ViewOf.Value = previous; }
            }
        }
        catch (Exception ex)
        {
            _mod?.Log($"[warn] Failed to spawn Necropolis Locker station: {ex.Message}");
        }

        // 2. Spawn Undertaker Arimor NPC (verify entity actually exists in current world instance, not just stale player.Npcs).
        try
        {
            lock (player.Npcs)
                if (player.Npcs.Values.Any(IsArimor)) return;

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

            TrackSpawn(player, await global::Game.SpawnNpc(player, arimor, x, y, rotation));
        }
        catch (Exception ex)
        {
            _mod?.Log($"[warn] Failed to spawn Undertaker Arimor: {ex.Message}");
        }
    }

    async Task<bool> OnNpcTalkAsync(Player player, uint npcId, SpawnedNpc npc)
    {
        if (!IsArimor(npc) || !_service.TryResolveOwner(player, out _))
            return false;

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
        if (tray.Count > 0) await mp.Tell("Use /necro_morgue claim to collect your crafted rewards.");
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
