using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.Client.ServerBridge.Lite;

namespace Necropolis;

public sealed partial class NecropolisMorgueUI
{
    bool ValidateBridgeCaller(Player player) =>
        _bridge?.IsPluginReady(player) == true && _service.TryResolveOwner(player, out _);

    static bool TryNormalizeArchetype(string? raw, NecropolisCatalogSnapshot catalog, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Auto";
            return true;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length > 64)
        {
            normalized = "Auto";
            return false;
        }

        foreach (var t in catalog.CraftItemTypes)
        {
            if (t.Row <= 22 && !string.IsNullOrWhiteSpace(t.Name) && t.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                normalized = t.Name;
                return true;
            }
        }

        normalized = "Auto";
        return false;
    }

    static readonly HashSet<string> AllowedRules = NecropolisCoffinFilter.Groups
        .SelectMany(group => group.Options.Select(option => option.RuleKey).Append(group.WholeTagKey))
        .OfType<string>().ToHashSet(StringComparer.Ordinal);

    static bool AreFilterRulesValid(IReadOnlyList<string>? rules)
    {
        if (rules is null)
            return true;
        if (rules.Count > NecropolisMorgueService.MaxFilterRules)
            return false;

        foreach (string? rule in rules)
        {
            if (rule is null || !AllowedRules.Contains(rule))
                return false;
        }
        return true;
    }

    static bool AreLockerIdsValid(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0 || ids.Count > NecropolisMorgueService.MaxBatchLockerIds)
            return false;
        foreach (long id in ids)
        {
            if (id <= 0)
                return false;
        }
        return true;
    }

    void RegisterBridgeHandlers(ServerBridgeLite<Player> bridge, IModContext mod)
    {
        mod.Lifetime.Own(bridge.OnPluginReady(async (player, handshake) =>
        {
            if (!_service.TryResolveOwner(player, out _))
                return;
            mod.Log($"LECE ready for {Program.PlayerOf(player).Character} (necropolis client UI)");
            await PushMorgueStateAsync(player);
        }));

        mod.Lifetime.Own(bridge.On<MorgueRequestStateMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            if (req.ArchetypeOverride is not null)
            {
                if (!TryNormalizeArchetype(req.ArchetypeOverride, NecropolisCatalog.Current, out string validArch))
                {
                    await PushMorgueStateAsync(player, "Invalid crafting item type.");
                    return;
                }
                _selectedArchetype[player] = validArch;
            }
            await PushMorgueStateAsync(player);
        }, NecropolisProtocol.MsgRequestState));

        mod.Lifetime.Own(bridge.On<MorgueEstimateCraftResultMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            if (req.ArchetypeOverride is not null)
            {
                if (!TryNormalizeArchetype(req.ArchetypeOverride, NecropolisCatalog.Current, out string validArch))
                {
                    await PushMorgueStateAsync(player, "Invalid crafting item type.");
                    return;
                }
                _selectedArchetype[player] = validArch;
            }
            await PushMorgueStateAsync(player, includeSimulation: true);
        }, NecropolisProtocol.MsgEstimateCraftResult));

        mod.Lifetime.Own(bridge.On<MorgueCollectMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            var collected = await _service.CollectCoffinsWithDetailsAsync(player);
            int total = _service.GetLockerCoffins(player).Count;
            string toast = collected.Count > 0
                ? $"Deposited {collected.Count} Filled Coffin(s) into Locker (total: {total})."
                : "No Filled Coffins found in inventory.";
            await PushMorgueStateAsync(player, toast);
            await SendCoffinToastsAsync(player, collected);
        }, NecropolisProtocol.MsgCollectFromInventory));

        mod.Lifetime.Own(bridge.On<MorgueWithdrawMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            int moved;
            bool full;
            if (req.LockerIds is { } ids)
            {
                if (req.LockerId != 0 || !AreLockerIdsValid(ids))
                {
                    await PushMorgueStateAsync(player, "Invalid coffin selection for withdraw.");
                    return;
                }
                (moved, full) = await _service.WithdrawMultipleCoffinsToInventoryAsync(player, ids);
            }
            else if (req.LockerId > 0)
            {
                (moved, full) = await _service.WithdrawMultipleCoffinsToInventoryAsync(player, [req.LockerId]);
            }
            else
            {
                await PushMorgueStateAsync(player, "Invalid coffin id.");
                return;
            }

            string toast = moved > 0
                ? $"Withdrew {moved} coffin(s) to inventory{(full ? " (inventory full)" : "")}."
                : (full ? "Inventory is full!" : "No coffin to withdraw.");
            await PushMorgueStateAsync(player, toast);
        }, NecropolisProtocol.MsgWithdrawToInventory));

        mod.Lifetime.Own(bridge.On<MorgueSetAutoLootMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            _service.SetPreferences(player, autoCollect: req.Enabled);
            await PushMorgueStateAsync(player, $"Auto-Collect Coffins (Radius): {(req.Enabled ? "ON" : "OFF")}");
        }, NecropolisProtocol.MsgSetAutoLoot));

        mod.Lifetime.Own(bridge.On<MorgueSetToastDurationMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (!float.IsFinite(req.DurationSec) || req.DurationSec < 0f || req.DurationSec > 10f)
            {
                await PushMorgueStateAsync(player, "Invalid toast duration (expected 0..10s).");
                return;
            }

            _service.SetPreferences(player, duration: req.DurationSec);
            await PushMorgueStateAsync(player);
        }, NecropolisProtocol.MsgSetToastDuration));

        mod.Lifetime.Own(bridge.On<MorgueSetAutoDeleteFilterMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (req.MinItemLevel is < 0 or > 100 || !AreFilterRulesValid(req.Rules))
            {
                await PushMorgueStateAsync(player, "Invalid auto-delete filter payload.");
                return;
            }

            _service.SetAutoDeleteFilter(player, req.Enabled, req.Rules, req.MinItemLevel);
            await PushMorgueStateAsync(player);
        }, NecropolisProtocol.MsgSetAutoDeleteFilter));

        mod.Lifetime.Own(bridge.On<MorgueDeleteCoffinsMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            bool hasIds = req.LockerIds is { Count: > 0 };
            bool hasRules = req.FilterRules is { Count: > 0 };
            if (hasIds == hasRules)
                return;
            if (hasIds && !AreLockerIdsValid(req.LockerIds!))
            {
                await PushMorgueStateAsync(player, "Invalid coffin id list.");
                return;
            }
            if (hasRules && !AreFilterRulesValid(req.FilterRules))
            {
                await PushMorgueStateAsync(player, "Invalid delete filter rules.");
                return;
            }

            var catalog = NecropolisCatalog.Current;
            int deleted = 0;
            if (hasIds)
                deleted += _service.DeleteCoffinsBatch(player, req.LockerIds!);
            if (hasRules)
                deleted += _service.DeleteCoffinsByFilter(player, req.FilterRules!, d => FormatModText(d, catalog));

            if (deleted > 0)
                await PushMorgueStateAsync(player, $"Deleted {deleted} coffin(s) from Coffin Locker.");
        }, NecropolisProtocol.MsgDeleteCoffins));

        mod.Lifetime.Own(bridge.On<MorgueBuryMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (req.SlotId is < 0 or >= NecropolisGraveyardGraph.GraveCount)
            {
                await PushMorgueStateAsync(player, $"Invalid grave slot {req.SlotId}.");
                return;
            }
            if (req.LockerId < 0)
            {
                await PushMorgueStateAsync(player, $"Invalid coffin id {req.LockerId}.");
                return;
            }

            var (_, msg) = await _service.BuryCoffinAsync(player, req.SlotId, req.LockerId > 0 ? req.LockerId : null);
            await PushMorgueStateAsync(player, msg);
        }, NecropolisProtocol.MsgBuryCoffin));

        mod.Lifetime.Own(bridge.On<MorgueUnburyMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (req.SlotId < -1 || req.SlotId >= NecropolisGraveyardGraph.GraveCount)
            {
                await PushMorgueStateAsync(player, $"Invalid grave slot {req.SlotId}.");
                return;
            }

            string toast;
            if (req.SlotId == -1)
            {
                int cleared = _service.ReturnGraves(player);
                toast = $"Returned {cleared} coffin(s) from Morgue back to Locker.";
            }
            else
            {
                toast = _service.ReturnGraves(player, req.SlotId) == 1
                    ? $"Returned coffin from slot #{req.SlotId} to Locker."
                    : $"Grave slot #{req.SlotId} is empty.";
            }
            await PushMorgueStateAsync(player, toast);
        }, NecropolisProtocol.MsgUnburyCoffin));

        mod.Lifetime.Own(bridge.On<MorgueAutoBuryMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (req.MaxCount is <= 0 or > NecropolisGraveyardGraph.GraveCount)
            {
                await PushMorgueStateAsync(player, $"Invalid auto-bury count {req.MaxCount}.");
                return;
            }

            int buried = await SmartAutoBuryAsync(player, req.MaxCount);
            await PushMorgueStateAsync(player, buried > 0
                ? $"Smart Auto-Layout placed {buried} coffin(s) into cluster centers."
                : "No coffins or empty graves available for Smart Auto-Layout.");
        }, NecropolisProtocol.MsgAutoBury));

        mod.Lifetime.Own(bridge.On<MorgueCraftMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;

            var catalog = NecropolisCatalog.Current;
            string? rawArch = req.ArchetypeOverride ?? _selectedArchetype.GetValueOrDefault(player);
            if (!TryNormalizeArchetype(rawArch, catalog, out string validArch))
            {
                await PushMorgueStateAsync(player, "Invalid crafting item type.");
                return;
            }

            string? arch = NormalizeArchetypeOverride(validArch);
            var outcome = _service.ExecuteMorgueCraft(player, arch);
            string toast = outcome.Success && outcome.Result is not null
                ? $"Crafted {outcome.Result.Items.Count} item(s) into Reward Tray!" +
                  (outcome.Result.PreservedSlotIds.Count > 0 ? $" ({outcome.Result.PreservedSlotIds.Count} corpse(s) preserved)" : "")
                : (outcome.Error ?? "Craft failed.");
            await PushMorgueStateAsync(player, toast);
        }, NecropolisProtocol.MsgExecuteCraft));

        mod.Lifetime.Own(bridge.On<MorgueClaimMsg>(async (player, req) =>
        {
            if (req is null || !ValidateBridgeCaller(player))
                return;
            if (req.TrayId < 0)
            {
                await PushMorgueStateAsync(player, "Invalid reward item id.");
                return;
            }

            string toast;
            if (req.TrayId == 0)
            {
                var (claimed, remaining) = await _service.ClaimAllRewardsAsync(player);
                toast = $"Claimed {claimed} item(s) to inventory ({remaining} remaining).";
            }
            else
            {
                var (claimed, err) = await _service.ClaimRewardItemAsync(player, req.TrayId);
                toast = claimed ? "Item claimed into inventory." : (err ?? "Unable to claim item.");
            }
            await PushMorgueStateAsync(player, toast);
        }, NecropolisProtocol.MsgClaimReward));
    }

    async Task<bool> OnObjectUseAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!_spawned.ContainsKey((player, use.TargetId)) ||
            !player.HideoutEditor.TryGet(use.TargetId, out var station) || station.Key != "necropolis-locker" ||
            !_service.TryResolveOwner(player, out _))
            return false;

        var world = Program.WorldOf(player);
        if (!await world.WalkUpToStation(use.TargetId, requestedAt))
            return true;

        if (_bridge?.IsPluginReady(player) == true)
        {
            await OpenClientMorgueAsync(player, "stash");
        }
        else
        {
            await Program.PlayerOf(player).Tell("LECE client UI is not ready. Connect LECE to manage your Coffin Locker.");
        }
        return true;
    }

    public async Task OpenClientMorgueAsync(Player player, string mode = "craft", string? toast = null)
    {
        if (!ValidateBridgeCaller(player))
            return;

        string normalizedMode = mode.Equals("stash", StringComparison.OrdinalIgnoreCase) ? "stash" : "craft";
        await PushMorgueStateAsync(player, toast);
        await _bridge!.TrySendAsync(player, new MorgueOpenMsg(true, normalizedMode), NecropolisProtocol.MsgOpenMorgue);
    }

    static bool IsFilledCoffinGroundItem(WorldItemObject ground) =>
        ground.Item.TypeHash == NecropolisCoffin.FilledCoffinTypeHash;

    async Task OnAreaTickAsync(Player player, double seconds)
    {
        if (player.Closed || player.LeavingArea || !player.HasClient || player.PlayerLife == 0 || player.Paused)
            return;

        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null
            || WaypointCatalog.Areas.Find(player.Layout.Hash) is { IsTown: true })
            return;

        if (player.Instance is not { } instance || !GameEvents.AllowsLoot(player))
            return;

        double now = global::Game.AreaTime(player);
        if (_nextAutoLootAt.TryGetValue(player, out double nextAt) && now < nextAt)
            return;
        _nextAutoLootAt[player] = now + 0.15;

        if (!_autoLootInFlight.TryAdd(player, 0))
            return;

        try
        {
            var here = player.Walk.Position(now);
            double radius = _service.GetAutoCollectRadius();
            var nearby = instance.Ground.Within(here.X, here.Y, radius, IsFilledCoffinGroundItem);
            if (nearby.Count == 0 || !_service.TryResolveOwner(player, out var owner) || !_service.GetPreferences(owner).AutoCollect)
                return;

            var catalog = NecropolisCatalog.Current;
            var (autoDeleteEnabled, autoDeleteRules, autoDeleteMinLevel) = _service.GetAutoDeleteFilter(player);
            bool checkDelete = autoDeleteEnabled && (autoDeleteRules.Count > 0 || autoDeleteMinLevel > 1);

            var collected = new List<NecropolisCoffinData>(nearby.Count);
            var deleted = new List<NecropolisCoffinData>();
            var batchItems = new List<(Item Coffin, NecropolisCoffinData Data)>(nearby.Count);
            var taken = new List<(uint Id, WorldItemObject Item, (object? By, bool Shared) Origin, GroundAllocation? Held)>(nearby.Count);
            foreach (var (groundId, ground) in nearby)
            {
                var origin = instance.Ground.Origin(groundId);
                if (!origin.Shared && !ReferenceEquals(origin.By, player)) continue;
                if (instance.Ground.AllocatedToOther(groundId, player))
                    continue;
                if (!player.Connection.WorldOutput.Has(groundId))
                    continue;
                if (!NecropolisCoffin.TryRead(ground.Item, out var data) || data is null)
                    continue;
                var held = instance.Ground.AllocationOf(groundId);
                if (instance.Ground.Take(groundId, ground) is null)
                    continue;

                taken.Add((groundId, ground, origin, held));
                if (checkDelete && ShouldAutoDeleteCoffin(data, catalog, autoDeleteRules, autoDeleteMinLevel))
                {
                    deleted.Add(data);
                }
                else
                {
                    batchItems.Add((ground.Item, data));
                    collected.Add(data);
                }
            }

            if (taken.Count > 0)
            {
                try { _service.AddCoffinsToLockerBatch(owner, batchItems); }
                catch
                {
                    foreach (var entry in taken)
                        instance.Ground.Restore(entry.Id, entry.Item, entry.Origin.By, entry.Origin.Shared, entry.Held);
                    throw;
                }
                foreach (var entry in taken)
                    await global::Game.SendWorldRemoval(player, entry.Id, $"0x02bd magnetic auto-loot Filled Coffin 0x{entry.Id:x}");
                await PushMorgueStateAsync(player);
                if (collected.Count > 0)
                    await SendCoffinToastsAsync(player, collected, isDeleted: false);
                if (deleted.Count > 0)
                    await SendCoffinToastsAsync(player, deleted, isDeleted: true);
            }
        }
        finally
        {
            _autoLootInFlight.TryRemove(player, out _);
        }
    }

    async Task OnInventoryChangedAsync(Player player, byte row)
    {
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory))
            return;
        if (player.Closed || player.LeavingArea || !player.HasClient) return;
        int inventoryCount = CountInventoryCoffins(player);
        if (inventoryCount == 0 && _lastInventoryCoffinCount.GetValueOrDefault(player) == 0)
            return;
        if (!_service.TryResolveOwner(player, out var owner))
            return;

        // In Hideout or when auto-collect is disabled, only push if InventoryCoffinCount actually changed
        // so moving flasks/currency/gear does not spam full MorgueStateSyncMsg snapshots.
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null || !_service.GetPreferences(owner).AutoCollect)
        {
            if (!_lastInventoryCoffinCount.TryGetValue(player, out int prev) || prev != inventoryCount)
                await PushMorgueStateAsync(player);
            return;
        }

        if (!_autoLootInFlight.TryAdd(player, 0))
            return;

        try
        {
            var catalog = NecropolisCatalog.Current;
            var (autoDeleteEnabled, autoDeleteRules, autoDeleteMinLevel) = _service.GetAutoDeleteFilter(player);
            bool checkDelete = autoDeleteEnabled && (autoDeleteRules.Count > 0 || autoDeleteMinLevel > 1);
            var deleted = checkDelete ? new List<NecropolisCoffinData>() : null;

            var collected = await _service.CollectCoffinsWithDetailsAsync(
                player,
                shouldAutoDelete: checkDelete
                    ? d => ShouldAutoDeleteCoffin(d, catalog, autoDeleteRules, autoDeleteMinLevel)
                    : null,
                deletedOut: deleted);

            if (collected.Count > 0 || (deleted is { Count: > 0 }))
            {
                await PushMorgueStateAsync(player);
                if (collected.Count > 0)
                    await SendCoffinToastsAsync(player, collected, isDeleted: false);
                if (deleted is { Count: > 0 })
                    await SendCoffinToastsAsync(player, deleted, isDeleted: true);
            }
            else
            {
                int count = CountInventoryCoffins(player);
                if (!_lastInventoryCoffinCount.TryGetValue(player, out int prev) || prev != count)
                    await PushMorgueStateAsync(player);
            }
        }
        finally
        {
            _autoLootInFlight.TryRemove(player, out _);
        }
    }

    async Task SendCoffinToastsAsync(Player player, IReadOnlyList<NecropolisCoffinData> collected, bool isDeleted = false)
    {
        if (collected.Count == 0 || !ValidateBridgeCaller(player))
            return;

        var catalog = NecropolisCatalog.Current;
        var locker = _service.GetLockerCoffins(player);
        var lockerCounts = new Dictionary<(int Level, string Type, string ModText), int>(locker.Count);
        foreach (var entry in locker)
        {
            var key = (entry.Data.CorpseLevel, entry.Data.CorpseType, FormatModText(entry.Data, catalog));
            lockerCounts[key] = lockerCounts.GetValueOrDefault(key) + 1;
        }

        Dictionary<(int Level, string Type, string ModText), int>? batchTotals = null;
        Dictionary<(int Level, string Type, string ModText), int>? seenInBatch = null;
        if (!isDeleted)
        {
            batchTotals = new Dictionary<(int Level, string Type, string ModText), int>(collected.Count);
            foreach (var c in collected)
            {
                var key = (c.CorpseLevel, c.CorpseType, FormatModText(c, catalog));
                batchTotals[key] = batchTotals.GetValueOrDefault(key) + 1;
            }
            seenInBatch = new Dictionary<(int Level, string Type, string ModText), int>(batchTotals.Count);
        }

        foreach (var c in collected.Take(4))
        {
            string rawMod = FormatModText(c, catalog);
            var key = (c.CorpseLevel, c.CorpseType, rawMod);
            int ownedCount;
            if (!isDeleted && batchTotals is not null && seenInBatch is not null)
            {
                int postCount = lockerCounts.GetValueOrDefault(key);
                int preCount = Math.Max(0, postCount - batchTotals.GetValueOrDefault(key));
                int nextSeen = seenInBatch.GetValueOrDefault(key) + 1;
                seenInBatch[key] = nextSeen;
                ownedCount = preCount + nextSeen;
            }
            else
            {
                ownedCount = lockerCounts.GetValueOrDefault(key);
            }

            string tag = ResolveShortTag(c.CraftingModId, rawMod);
            string summary = FormatCompactToastSummary(c, rawMod);
            await _bridge!.TrySendAsync(
                player,
                new CoffinToastMsg(c.CorpseLevel, c.CorpseType, tag, summary, isDeleted, ownedCount),
                NecropolisProtocol.MsgCoffinToast);
        }
    }

    static string ResolveShortTag(string modId, string modText)
    {
        string combined = $"{modId} {modText}";
        if (combined.Contains("Cold", StringComparison.OrdinalIgnoreCase)) return "Cold";
        if (combined.Contains("Fire", StringComparison.OrdinalIgnoreCase)) return "Fire";
        if (combined.Contains("Lightning", StringComparison.OrdinalIgnoreCase)) return "Lightning";
        if (combined.Contains("Chaos", StringComparison.OrdinalIgnoreCase)) return "Chaos";
        if (combined.Contains("Life", StringComparison.OrdinalIgnoreCase)) return "Life";
        if (combined.Contains("Mana", StringComparison.OrdinalIgnoreCase)) return "Mana";
        if (combined.Contains("Speed", StringComparison.OrdinalIgnoreCase)) return "Speed";
        if (combined.Contains("Crit", StringComparison.OrdinalIgnoreCase)) return "Crit";
        if (combined.Contains("Defenc", StringComparison.OrdinalIgnoreCase) || combined.Contains("Defens", StringComparison.OrdinalIgnoreCase)) return "Def";
        if (combined.Contains("Physical", StringComparison.OrdinalIgnoreCase)) return "Physical";
        if (combined.Contains("Resist", StringComparison.OrdinalIgnoreCase)) return "Res";
        if (combined.Contains("Attr", StringComparison.OrdinalIgnoreCase)) return "Attr";
        if (combined.Contains("Gem", StringComparison.OrdinalIgnoreCase)) return "Gem";
        if (combined.Contains("Caster", StringComparison.OrdinalIgnoreCase)) return "Caster";
        if (combined.Contains("Attack", StringComparison.OrdinalIgnoreCase)) return "Attack";
        if (combined.Contains("Minion", StringComparison.OrdinalIgnoreCase)) return "Minion";
        return "Special";
    }

    static string FormatCompactToastSummary(NecropolisCoffinData data, string rawMod)
    {
        string id = data.CraftingModId;
        if (id.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase))
            return "Modifier Tier Rating";
        if (id.StartsWith("More", StringComparison.OrdinalIgnoreCase) && id.Contains("ModWeighting", StringComparison.OrdinalIgnoreCase))
            return $"{ResolveShortTag(id, rawMod)} More";
        if (id.StartsWith("Rarer", StringComparison.OrdinalIgnoreCase) && id.Contains("ModWeighting", StringComparison.OrdinalIgnoreCase))
            return $"{ResolveShortTag(id, rawMod)} Tier Rating";
        if (id.Contains("Condensing", StringComparison.OrdinalIgnoreCase))
            return $"{ResolveShortTag(id, rawMod)} Scarcer";
        if (id.Contains("Mirror", StringComparison.OrdinalIgnoreCase))
            return "Mirror";
        if (id.Contains("Fracture", StringComparison.OrdinalIgnoreCase))
            return "Fracture";
        if (id.Contains("Split", StringComparison.OrdinalIgnoreCase))
            return "Split";
        if (id.Contains("Quality", StringComparison.OrdinalIgnoreCase))
            return "Quality";
        if (id.Contains("AdditionalExplicit", StringComparison.OrdinalIgnoreCase))
            return "Additional Explicit";
        if (id.Contains("AdditionalItem", StringComparison.OrdinalIgnoreCase))
            return "Additional Copy";
        if (id.Contains("RowEffect", StringComparison.OrdinalIgnoreCase))
            return "Row Effect";
        if (id.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase))
            return "Column Effect";
        if (id.Contains("Corrupt", StringComparison.OrdinalIgnoreCase))
            return "Corrupt";

        string clean = rawMod.Replace('—', '-').Replace('–', '-').Replace("?", "");
        return clean.Length > 40 ? clean[..37] + "..." : clean;
    }

    public async Task PushMorgueStateAsync(Player player, string? toast = null, bool includeSimulation = false)
    {
        if (_bridge?.IsPluginReady(player) != true || !_service.TryResolveOwner(player, out var owner))
            return;

        var catalog = NecropolisCatalog.Current;
        var itemsCatalog = global::Game.ItemsFor(player);
        string selectedArch = _selectedArchetype.GetValueOrDefault(player, "Auto");
        string? archOverride = NormalizeArchetypeOverride(selectedArch);

        var locker = _service.GetLockerCoffins(player);
        var lockerDtos = new List<MorgueLockerItemDto>(locker.Count);
        foreach (var entry in locker)
        {
            lockerDtos.Add(new MorgueLockerItemDto(
                Id: entry.Id,
                CorpseLevel: entry.Data.CorpseLevel,
                CorpseType: entry.Data.CorpseType,
                ModId: entry.Data.CraftingModId,
                ModText: FormatModText(entry.Data, catalog),
                MonsterName: FormatMonsterName(entry.Data.MonsterVarietyId),
                IsAdjacencyBuffer: IsAdjacencyBuffer(entry.Data, catalog)));
        }

        var graves = _service.GetGraves(player);
        var (summary, topBases) = _service.ComputePreview(player, archOverride);

        var multiplierBySlot = new Dictionary<int, double>();
        if (summary is not null)
        {
            foreach (var ge in summary.GraveEffects)
                multiplierBySlot[ge.SlotId] = ge.EffectMultiplier;
        }

        var graveDtos = new List<MorgueGraveDto>(graves.Count);
        foreach (var (slotId, (data, _)) in graves.OrderBy(kv => kv.Key))
        {
            graveDtos.Add(new MorgueGraveDto(
                SlotId: slotId,
                CorpseLevel: data.CorpseLevel,
                CorpseType: data.CorpseType,
                ModId: data.CraftingModId,
                ModText: FormatModText(data, catalog),
                MonsterName: FormatMonsterName(data.MonsterVarietyId),
                EffectMultiplier: multiplierBySlot.GetValueOrDefault(slotId, 1.0)));
        }

        MorguePreviewDto? previewDto = null;
        if (summary is not null)
        {
            var topBaseDtos = topBases
                .Select(b => new MorgueBasePreviewDto(b.BaseType.Name, b.ProbabilityPct))
                .ToList();

            var allTags = new HashSet<string>(summary.TagWeightBonusPct.Keys, StringComparer.OrdinalIgnoreCase);
            allTags.UnionWith(summary.TagTierRating.Keys);
            allTags.UnionWith(summary.TagCondensingPct.Keys);

            var (globalTierCutHint, tagTierCutHints) = NecropolisCraftingEngine.ComputeTierCutHints(
                summary,
                topBases,
                itemsCatalog,
                global::Game.RollsFor(player));

            int maxBaseSockets = topBases.Count > 0
                ? NecropolisCraftingEngine.GetMaxPossibleSockets(topBases.Select(b => b.BaseType), summary.FinalItemLevel)
                : 6;
            int effectiveMinLinks = maxBaseSockets > 0
                ? Math.Min(summary.MinLinkedSockets, maxBaseSockets)
                : 0;

            var tagDtos = allTags
                .Select(t => new MorgueTagEffectDto(
                    Tag: t,
                    WeightBonusPct: summary.TagWeightBonusPct.GetValueOrDefault(t, 0.0),
                    TierRating: summary.TagTierRating.GetValueOrDefault(t, 0.0),
                    CondensingPct: summary.TagCondensingPct.GetValueOrDefault(t, 0.0),
                    TierCutHint: tagTierCutHints.GetValueOrDefault(t)))
                .Where(t => Math.Abs(t.WeightBonusPct) > 0.01 || Math.Abs(t.TierRating) > 0.01 || Math.Abs(t.CondensingPct) > 0.01)
                .OrderByDescending(t => t.WeightBonusPct)
                .ThenByDescending(t => t.TierRating)
                .ToList();

            var specialEffects = new List<string>();
            if (summary.ExclusiveModRating > 0)
                specialEffects.Add($"Haunted / Exclusive Mods (+{summary.ExclusiveModRating:0.#}%)");
            if (summary.ReplaceWithRandomModChancePct > 0)
                specialEffects.Add($"{summary.ReplaceWithRandomModChancePct:0.#}% Replace Explicit with Random Mod");
            if (summary.AddSellPriceImplicit)
                specialEffects.Add("Adds High Vendor Sell Price Implicit");
            foreach (var (cType, pct) in summary.CorpseNotConsumedChancePct.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (pct > 0)
                    specialEffects.Add($"{Math.Min(100.0, pct):0.#}% Chance {cType} Corpses Not Consumed");
            }
            if (summary.SpecialBaseFlags.Count > 0)
                specialEffects.Add($"Special Base Pool Active ({summary.SpecialBaseFlags.Count})");

            previewDto = new MorguePreviewDto(
                CorpseCount: summary.CorpseCount,
                AverageCorpseLevel: summary.AverageCorpseLevel,
                FinalItemLevel: summary.FinalItemLevel,
                TargetCraftItemTypeName: summary.TargetCraftItemTypeName,
                TopBases: topBaseDtos,
                TagEffects: tagDtos,
                GlobalTierRating: summary.GlobalTierRating,
                ExplicitModDelta: summary.ExplicitModDelta,
                QualityBonus: summary.QualityBonus,
                FractureChancePct: summary.FractureChancePct,
                AdditionalCopyChancePct: summary.AdditionalCopyChancePct,
                SplitChancePct: summary.SplitChancePct,
                MirrorChancePct: summary.MirrorChancePct,
                CorruptItem: summary.CorruptItem,
                CorruptedImplicitChancePct: summary.CorruptedImplicitChancePct,
                AddShaperOrElderInfluence: summary.AddShaperOrElderInfluence,
                AddConquerorInfluence: summary.AddConquerorInfluence,
                UniqueCraftChancePct: summary.UniqueCraftChancePct,
                UniqueFamily: summary.UniqueFamily,
                PrefixWeightBonusPct: summary.PrefixWeightBonusPct,
                SuffixWeightBonusPct: summary.SuffixWeightBonusPct,
                ExplicitValueRerolls: summary.ExplicitValueRerolls,
                BaseDefenceRerolls: summary.BaseDefenceRerolls,
                ImplicitRerolls: summary.ImplicitRerolls,
                SocketRerolls: summary.SocketRerolls,
                LinkRerolls: summary.LinkRerolls,
                MinLinkedSockets: effectiveMinLinks,
                RollBaseHigherLevelCount: summary.RollBaseHigherLevelCount,
                SpecialEffects: specialEffects,
                GlobalTierCutHint: globalTierCutHint,
                MaxPossibleBaseSockets: maxBaseSockets);
        }

        var tray = _service.GetRewardTray(player);
        MorgueSimulationDto? simulationDto = null;
        if (includeSimulation && summary is not null && tray.Count == 0)
        {
            simulationDto = NecropolisCraftingEngine.SimulateCraft(
                summary,
                catalog,
                itemsCatalog,
                global::Game.RollsFor(player),
                iterations: 200);
        }
        var trayDtos = new List<MorgueTrayItemDto>(tray.Count);
        foreach (var entry in tray)
        {
            var bt = itemsCatalog.ByHash(entry.Item.TypeHash);
            string baseName = bt?.Name ?? "Item";
            string itemClass = FormatItemClass(bt?.Class ?? "");
            string itemName = !string.IsNullOrWhiteSpace(entry.Item.CustomName) ? entry.Item.CustomName : baseName;
            var mods = new List<string>(entry.Item.Mods.Count);
            int explicitIdx = 0;
            foreach (var m in entry.Item.Mods)
            {
                bool isFractured = m.Section == ModSection.Explicit && explicitIdx++ < entry.Item.FracturedCount;
                mods.Add(NecropolisModFormatter.FormatItemMod(m, itemsCatalog.Mods, isFractured));
            }

            trayDtos.Add(new MorgueTrayItemDto(
                Id: entry.Id,
                Name: itemName,
                BaseName: baseName,
                Rarity: entry.Item.Rarity.ToString(),
                ItemLevel: entry.Item.ItemLevel,
                Quality: entry.Item.Quality,
                FracturedCount: entry.Item.FracturedCount,
                Split: entry.Item.Split,
                Mirrored: entry.Item.Mirrored,
                Corrupted: entry.Item.Corrupted,
                Mods: mods,
                ItemClass: itemClass));
        }

        var archetypes = new List<string> { "Auto" };
        foreach (var t in catalog.CraftItemTypes)
        {
            if (t.Row <= 22 && !string.IsNullOrWhiteSpace(t.Name) && !archetypes.Contains(t.Name, StringComparer.OrdinalIgnoreCase))
                archetypes.Add(t.Name);
        }

        bool isInHideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        int invCount = CountInventoryCoffins(player);
        _lastInventoryCoffinCount[player] = invCount;
        var (autoDeleteEnabled, autoDeleteRules, autoDeleteMinLevel) = _service.GetAutoDeleteFilter(player);

        var preferences = _service.GetPreferences(owner);
        var msg = new MorgueStateSyncMsg(
            LockerCoffins: lockerDtos,
            BuriedGraves: graveDtos,
            Preview: previewDto,
            RewardTray: trayDtos,
            SelectedArchetype: selectedArch,
            AvailableArchetypes: archetypes,
            StatusToast: toast,
            InventoryCoffinCount: invCount,
            IsInHideout: isInHideout,
            AutoCollectEnabled: preferences.AutoCollect,
            ToastDurationSec: preferences.Duration,
            ShowHideoutWidget: _service.GetShowHideoutWidget(),
            AutoDeleteEnabled: autoDeleteEnabled,
            AutoDeleteRules: autoDeleteRules,
            AdjacencyEffectMultiplier: _service.GetAdjacencyEffectMultiplier(),
            AutoDeleteMinItemLevel: autoDeleteMinLevel,
            Simulation: simulationDto);

        await _bridge!.TrySendAsync(player, msg, NecropolisProtocol.MsgMorgueState);
    }

    static int CountInventoryCoffins(Player player)
    {
        var inv = global::Game.ItemsOf(player);
        byte[] rows = NecropolisMorgueService.GetAccessibleInventoryRows(player);
        int count = 0;
        foreach (byte row in rows)
        {
            foreach (var entry in inv.Items(row))
            {
                if (NecropolisCoffin.TryRead(entry.Item, out var data) && data is not null)
                    count++;
            }
        }
        return count;
    }

    async Task<int> SmartAutoBuryAsync(Player player, int maxCount)
    {
        if (!_service.TryResolveOwner(player, out _))
            return 0;

        int boundedCount = Math.Clamp(maxCount, 1, NecropolisGraveyardGraph.GraveCount);
        await _service.CollectCoffinsFromInventoryAsync(player);
        var catalog = NecropolisCatalog.Current;
        var locker = _service.GetLockerCoffins(player);
        if (locker.Count == 0)
            return 0;

        var occupied = _service.GetGraves(player).Keys.ToHashSet();
        var emptySlots = NecropolisGraveyardGraph.Nodes
            .Where(n => !occupied.Contains(n.SlotId))
            .ToList();
        if (emptySlots.Count == 0)
            return 0;

        var buffers = locker.Where(c => IsAdjacencyBuffer(c.Data, catalog)).ToList();
        var regular = locker.Where(c => !IsAdjacencyBuffer(c.Data, catalog)).ToList();

        int buried = 0;

        // 1. Place adjacency/row/column buffers into cluster centers (highest neighbor count, closest to center).
        foreach (var buf in buffers)
        {
            if (buried >= boundedCount || emptySlots.Count == 0)
                break;

            var targetNode = emptySlots
                .OrderByDescending(n => n.AdjacentSlotIds.Count)
                .ThenBy(n => Math.Abs(n.X - 6) + Math.Abs(n.Y - 3))
                .First();

            var (ok, _) = await _service.BuryCoffinAsync(player, targetNode.SlotId, buf.Id);
            if (ok)
            {
                occupied.Add(targetNode.SlotId);
                emptySlots.Remove(targetNode);
                buried++;
            }
        }

        // 2. Place remaining coffins into empty slots adjacent to already-occupied nodes first (cluster synergy).
        foreach (var entry in regular)
        {
            if (buried >= boundedCount || emptySlots.Count == 0)
                break;

            var targetNode = emptySlots
                .OrderByDescending(n => n.AdjacentSlotIds.Count(adj => occupied.Contains(adj)))
                .ThenByDescending(n => n.AdjacentSlotIds.Count)
                .ThenBy(n => Math.Abs(n.X - 6) + Math.Abs(n.Y - 3))
                .First();

            var (ok, _) = await _service.BuryCoffinAsync(player, targetNode.SlotId, entry.Id);
            if (ok)
            {
                occupied.Add(targetNode.SlotId);
                emptySlots.Remove(targetNode);
                buried++;
            }
        }

        return buried;
    }

    static string? NormalizeArchetypeOverride(string? arch) =>
        string.IsNullOrWhiteSpace(arch) || arch.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : arch;

    static bool IsAdjacencyBuffer(NecropolisCoffinData data, NecropolisCatalogSnapshot catalog)
    {
        foreach (var s in data.Stats)
        {
            if (catalog.StatIdByRow.TryGetValue(s.Stat, out string? statId) &&
                (statId.Contains("adjacent", StringComparison.OrdinalIgnoreCase) ||
                 statId.Contains("row_effect", StringComparison.OrdinalIgnoreCase) ||
                 statId.Contains("column_effect", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return data.CraftingModId.Contains("Adjacent", StringComparison.OrdinalIgnoreCase)
            || data.CraftingModId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase)
            || data.CraftingModId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase);
    }

    static string FormatItemClass(string rawClass)
    {
        if (string.IsNullOrWhiteSpace(rawClass))
            return "";
        return rawClass switch
        {
            "Body Armour" or "BodyArmour" => "Body Armour",
            "One Hand Sword" or "OneHandSword" => "One Hand Sword",
            "Two Hand Sword" or "TwoHandSword" => "Two Hand Sword",
            "One Hand Axe" or "OneHandAxe" => "One Hand Axe",
            "Two Hand Axe" or "TwoHandAxe" => "Two Hand Axe",
            "One Hand Mace" or "OneHandMace" => "One Hand Mace",
            "Two Hand Mace" or "TwoHandMace" => "Two Hand Mace",
            "Thrusting One Hand Sword" or "ThrustingOneHandSword" => "Thrusting Sword",
            _ => rawClass.Replace('_', ' '),
        };
    }

    static bool ShouldAutoDeleteCoffin(
        NecropolisCoffinData data,
        NecropolisCatalogSnapshot catalog,
        IReadOnlyList<string> rules,
        int minItemLevel) =>
        (minItemLevel > 1 && data.CorpseLevel < minItemLevel) ||
        (rules.Count > 0 && NecropolisCoffinFilter.MatchesAnyRule(data.CraftingModId, FormatModText(data, catalog), rules));

    static string FormatMonsterName(string varietyId)
    {
        if (string.IsNullOrWhiteSpace(varietyId))
            return "Corpse";
        int idx = varietyId.LastIndexOf('/');
        string tail = idx >= 0 ? varietyId[(idx + 1)..] : varietyId;
        return tail.Replace('_', ' ');
    }

    static string FormatModText(NecropolisCoffinData data, NecropolisCatalogSnapshot catalog) =>
        FormatStatsText(data.Stats, data.CraftingModId, catalog);

    internal static string FormatStatsText(IReadOnlyList<NecropolisStatValue> stats, string modId, NecropolisCatalogSnapshot catalog)
    {
        if (stats.Count == 0)
            return modId;

        var parts = new List<string>(stats.Count);
        foreach (var st in stats)
        {
            if (!catalog.StatIdByRow.TryGetValue(st.Stat, out string? statId))
            {
                parts.Add($"{modId}: {st.Value}");
                continue;
            }
            parts.Add(HumanizeStat(statId, st.Value));
        }
        return string.Join("; ", parts);
    }

    static string HumanizeStat(string statId, int value)
    {
        if (statId.Equals("necropolis_mod_condensing_%", StringComparison.OrdinalIgnoreCase))
            return $"+{value} to Modifier Tier Rating";

        if (statId.StartsWith("necropolis_rarer_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_mod_+%", StringComparison.OrdinalIgnoreCase))
        {
            string tag = statId["necropolis_rarer_".Length..^"_mod_+%".Length];
            return $"+{value} to {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tag.Replace('_', ' '))} Modifier Tier Rating";
        }

        if (statId.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_mod_condensing_%", StringComparison.OrdinalIgnoreCase))
        {
            string tag = statId["necropolis_".Length..^"_mod_condensing_%".Length];
            return $"{value}% Scarcer {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tag.Replace('_', ' '))} Modifiers";
        }

        switch (statId)
        {
            case "necropolis_this_and_adjacent_graves_random_when_buried":
                return "Randomizes the crafting effect of this and adjacent corpses when buried";
            case "necropolis_random_craft_rare_crafts_more_common":
                return "Replaces a crafted explicit modifier with a random modifier";
            case "necropolis_minimum_linked_sockets_+_up_to_4":
                return $"{(value >= 0 ? "+" : "")}{value} Minimum Linked Sockets (up to 4)";
            case "necropolis_minimum_linked_sockets_+_up_to_5":
                return $"{(value >= 0 ? "+" : "")}{value} Minimum Linked Sockets (up to 5)";
            case "necropolis_minimum_linked_sockets_+_up_to_6":
                return $"{(value >= 0 ? "+" : "")}{value} Minimum Linked Sockets (up to 6)";
            case "necropolis_reroll_links_x_times":
                return $"Reroll Links {value} Times";
            case "necropolis_reroll_sockets_x_times":
                return $"Reroll Sockets {value} Times";
            case "necropolis_reroll_base_defences_x_times":
                return $"Reroll Base Defences {value} Times";
            case "necropolis_reroll_implicits_x_times":
                return $"Reroll Implicits {value} Times";
            case "necropolis_roll_base_x_times_for_highest_level":
                return $"Roll Base {value} Times for Highest Level";
            case "necropolis_num_lucky_explicit_values_rerolls":
                return $"Reroll Explicit Values {value} Times (Keep Best)";
        }

        string clean = statId;
        if (clean.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase))
            clean = clean["necropolis_".Length..];

        bool isPct = clean.EndsWith("+%", StringComparison.Ordinal) || clean.EndsWith("_%");
        clean = clean.Replace("+%", "").Replace("_%", "").Replace('_', ' ').Trim();
        clean = clean.Replace(" x ", " ", StringComparison.OrdinalIgnoreCase).Trim();

        if (clean.Length > 0)
            clean = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(clean);

        string sign = value >= 0 ? "+" : "";
        return isPct ? $"{sign}{value}% {clean}" : $"{sign}{value} {clean}";
    }
}
