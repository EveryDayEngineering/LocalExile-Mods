using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.LootTools;

/// <summary>Configurable server settings for <see cref="LootToolsMod"/>.</summary>
public sealed record LootToolsSettings(
    int MagnetRadius = LootToolsProtocol.DefaultMagnetRadiusCells,
    int PickupRadius = LootToolsProtocol.DefaultPickupRadiusCells,
    int MergeRadius = LootToolsProtocol.DefaultMergeRadiusCells,
    int MaxBatchSize = LootToolsProtocol.MaxBatchEntityCount,
    bool AutoMergeEnabled = false,
    double AutoMergeIntervalSeconds = LootToolsProtocol.DefaultAutoMergeIntervalSeconds,
    bool ScopeMergeToFilter = false);

/// <summary>Result of a Loot Magnet relocation trigger.</summary>
public sealed record LootMagnetOutcome(
    bool Success,
    int RelocatedCount,
    int SkippedCount,
    string Message);

/// <summary>Result of an AoE Pickup trigger.</summary>
public sealed record AoePickupOutcome(
    bool Success,
    int PickedItemCount,
    int GoldPickedTotal,
    int InventoryFullSkipped,
    int IgnoredOrRejectedCount,
    string Message);

/// <summary>Result of a Ground Loot Merger trigger.</summary>
public sealed record LootMergeOutcome(
    bool Success,
    int GroupsMerged,
    int PilesRemoved,
    int PilesCreated,
    string Message);

/// <summary>
/// Server-authoritative implementation of Loot Magnet, AoE Pickup, and atomic Ground Loot Merger
/// over LocalExile Gateway's public <c>InstanceGround</c> and <c>Game</c> APIs.
/// </summary>
internal sealed class LootToolsService
{
    sealed class AutoMergeState
    {
        public bool Enabled;
        public int RadiusCells;
        public double LastRunAreaTime = double.NegativeInfinity;
    }

    readonly record struct GroundCandidate(
        uint EntityId,
        WorldItemObject Ground,
        object? OriginBy,
        bool Shared,
        bool IsGold,
        ushort MaxStack,
        string StackIdentityKey)
    {
        public int EffectiveMaxStack => IsGold ? LootToolsProtocol.GoldMaxGroundStack : Math.Max(1, (int)MaxStack);
        public bool IsStackableOnGround => IsGold || MaxStack > 1;
        public bool IsMergeablePartialStack => IsStackableOnGround && Ground.Item.StackSize > 0 && Ground.Item.StackSize < EffectiveMaxStack;
    }

    readonly LootToolsSettings _settings;
    readonly ConditionalWeakTable<Player, AutoMergeState> _autoMergePrefs = new();

    public LootToolsService(LootToolsSettings settings)
    {
        _settings = settings;
    }

    public LootToolsSettings Settings => _settings;

    public bool IsAutoMergeEnabledFor(Player player) =>
        _autoMergePrefs.TryGetValue(player, out AutoMergeState? state) ? state.Enabled : _settings.AutoMergeEnabled;

    public int GetMergeRadiusFor(Player player) =>
        _autoMergePrefs.TryGetValue(player, out AutoMergeState? state) ? state.RadiusCells : ClampRadius(_settings.MergeRadius, _settings.MergeRadius);

    public void SetAutoMerge(Player player, bool enabled, int? requestedRadius = null)
    {
        AutoMergeState state = _autoMergePrefs.GetOrCreateValue(player);
        state.Enabled = enabled;
        state.RadiusCells = ClampRadius(requestedRadius ?? state.RadiusCells, _settings.MergeRadius);
        state.LastRunAreaTime = double.NegativeInfinity;
    }

    public void RemovePlayer(Player player) => _autoMergePrefs.Remove(player);

    public void Clear() => _autoMergePrefs.Clear();

    /// <summary>
    /// Optional throttled server-side auto-merge hook driven from <c>GameEvents.AreaTick</c>.
    /// </summary>
    public async Task<LootMergeOutcome?> OnAreaTickAsync(Player player)
    {
        bool enabled = _autoMergePrefs.TryGetValue(player, out AutoMergeState? pref)
            ? pref.Enabled
            : _settings.AutoMergeEnabled;
        if (!enabled) return null;

        if (!IsSessionEligible(player)) return null;

        double areaTime = Game.AreaTime(player);
        double interval = Math.Clamp(
            _settings.AutoMergeIntervalSeconds,
            LootToolsProtocol.MinAutoMergeIntervalSeconds,
            LootToolsProtocol.MaxAutoMergeIntervalSeconds);

        double lastRun = pref?.LastRunAreaTime ?? double.NegativeInfinity;
        if (areaTime >= lastRun && areaTime - lastRun < interval)
            return null;

        AutoMergeState state = pref ?? _autoMergePrefs.GetOrCreateValue(player);
        state.Enabled = true;
        if (state.RadiusCells <= 0)
            state.RadiusCells = ClampRadius(_settings.MergeRadius, _settings.MergeRadius);
        state.LastRunAreaTime = areaTime;

        return await ExecuteLootMergeAsync(player, entityIds: null, state.RadiusCells, isAutoMerge: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Relocates eligible ground items to walkable cells near the player via atomic
    /// <c>Ground.Take</c> → <c>Ground.Add(..., justDropped: false)</c> + <c>Game.SendWorldRemoval</c> + <c>Game.SendGroundItem(..., justDropped: false)</c>.
    /// Never uses <c>0x01B7</c> Teleport on WorldItems (zero ghost labels).
    /// When <paramref name="entityIds"/> is <c>null</c> (vanilla chat command fallback), scans nearby items within radius.
    /// </summary>
    public async Task<LootMagnetOutcome> ExecuteLootMagnetAsync(Player player, uint[]? entityIds, int requestedRadius)
    {
        if (!IsSessionEligible(player))
            return new LootMagnetOutcome(false, 0, 0, "Loot Magnet unavailable in current session state.");

        int radius = ClampRadius(requestedRadius, _settings.MagnetRadius);
        int batchCap = ClampBatchCap();
        (int playerX, int playerY) = PlayerPosition(player);

        List<uint> candidateIds;
        int skipped = 0;

        if (entityIds is not null)
        {
            if (entityIds.Length == 0)
                return new LootMagnetOutcome(true, 0, 0, "No ground items supplied for Loot Magnet.");
            candidateIds = DeduplicateAndCap(entityIds, batchCap);
            skipped = Math.Max(0, entityIds.Length - candidateIds.Count);
        }
        else
        {
            candidateIds = CollectNearbyCandidateIds(player, playerX, playerY, radius, batchCap);
            if (candidateIds.Count == 0)
                return new LootMagnetOutcome(true, 0, 0, "No eligible ground items within magnet radius.");
        }

        int relocatedCount = 0;
        foreach (uint entityId in candidateIds)
        {
            if (!TryGetEligibleGroundItem(player, entityId, playerX, playerY, radius, out GroundCandidate candidate))
            {
                skipped++;
                continue;
            }

            (int targetX, int targetY) = FindWalkableDropCell(player, playerX, playerY, scatterNearPlayer: true);

            // Atomic single-winner claim prevents duplicating against concurrent pickups or merges.
            if (player.Instance.Ground.Take(entityId, candidate.Ground) is null)
            {
                skipped++;
                continue;
            }

            WorldItemObject relocated = candidate.Ground with { GridX = targetX, GridY = targetY };
            uint newId = player.Instance.Ground.Add(relocated, candidate.OriginBy, shared: candidate.Shared, justDropped: false);

            await Game.SendWorldRemoval(
                player,
                entityId,
                $"0x02bd remove world item 0x{entityId:x} (loot magnet -> 0x{newId:x})").ConfigureAwait(false);
            await Game.SendGroundItem(
                player,
                newId,
                relocated,
                $"0x02bb relocate world item 0x{newId:x} to ({targetX}, {targetY})",
                justDropped: false).ConfigureAwait(false);

            relocatedCount++;
        }

        string message = relocatedCount > 0
            ? $"Pulled {relocatedCount} ground item(s) nearby."
            : "No eligible ground items were pulled.";
        return new LootMagnetOutcome(true, relocatedCount, skipped, message);
    }

    /// <summary>
    /// Picks up eligible gold (<c>Game.PickUpGold</c>), stackables (<c>Game.TakeGroundStack</c> with <c>Rest</c> synced via <c>Game.SendGroundItem</c>),
    /// and non-stackables (<c>MainInventory</c> + <c>ExpandedInventory</c> when <c>ExpandedInventoryMode == 1</c>, <c>KeepOnGroundIfNotSaved</c>,
    /// coalesced <c>0x00BF</c>), emitting <c>0x0117 InventoryFull</c> at most once per trigger.
    /// When <paramref name="entityIds"/> is <c>null</c> (vanilla chat command fallback), scans nearby items within radius.
    /// </summary>
    public async Task<AoePickupOutcome> ExecuteAoePickupAsync(Player player, uint[]? entityIds, int requestedRadius)
    {
        if (!IsSessionEligible(player))
            return new AoePickupOutcome(false, 0, 0, 0, 0, "AoE Pickup unavailable in current session state.");

        int radius = ClampRadius(requestedRadius, _settings.PickupRadius);
        int batchCap = ClampBatchCap();
        (int playerX, int playerY) = PlayerPosition(player);

        List<uint> candidateIds;
        int rejected = 0;

        if (entityIds is not null)
        {
            if (entityIds.Length == 0)
                return new AoePickupOutcome(true, 0, 0, 0, 0, "No ground items supplied for AoE Pickup.");
            candidateIds = DeduplicateAndCap(entityIds, batchCap);
            rejected = Math.Max(0, entityIds.Length - candidateIds.Count);
        }
        else
        {
            candidateIds = CollectNearbyCandidateIds(player, playerX, playerY, radius, batchCap);
            if (candidateIds.Count == 0)
                return new AoePickupOutcome(true, 0, 0, 0, 0, "No eligible ground items within pickup radius.");
        }

        List<GroundCandidate> goldCandidates = [];
        List<GroundCandidate> stackCandidates = [];
        List<GroundCandidate> nonStackCandidates = [];

        foreach (uint entityId in candidateIds)
        {
            if (!TryGetEligibleGroundItem(player, entityId, playerX, playerY, radius, out GroundCandidate candidate))
            {
                rejected++;
                continue;
            }

            if (candidate.IsGold)
                goldCandidates.Add(candidate);
            else if (candidate.MaxStack > 1)
                stackCandidates.Add(candidate);
            else
                nonStackCandidates.Add(candidate);
        }

        int goldPickedTotal = 0;
        int pickedItems = 0;
        int fullSkipped = 0;

        // 1. Gold piles -> league gold stash via Game.PickUpGold.
        foreach (GroundCandidate gold in goldCandidates
            .OrderBy(g => DistanceSquared(playerX, playerY, g.Ground.GridX, g.Ground.GridY))
            .ThenBy(g => g.EntityId))
        {
            WorldItemObject? live = player.Instance.Ground.Get(gold.EntityId);
            if (live is null || !Game.IsGold(live)) continue;

            ushort amount = live.Item.StackSize;
            await Game.PickUpGold(player, gold.EntityId, live, "aoe-looted").ConfigureAwait(false);
            if (player.Instance.Ground.WasTaken(gold.EntityId))
                goldPickedTotal += amount;
        }

        // 2. Stackables -> MainInventory + ExpandedInventory via Game.TakeGroundStack.
        foreach (GroundCandidate stack in stackCandidates
            .OrderBy(g => DistanceSquared(playerX, playerY, g.Ground.GridX, g.Ground.GridY))
            .ThenBy(g => g.EntityId))
        {
            WorldItemObject? live = player.Instance.Ground.Get(stack.EntityId);
            if (live is null || Game.IsGold(live)) continue;

            Game.GroundPickup? pickup = Game.TakeGroundStack(player, stack.EntityId, live, out bool full);
            if (pickup is null)
            {
                if (full) fullSkipped++;
                continue;
            }

            // Sync removal + inventory update; sync any Rest via Game.SendGroundItem so wake: true is preserved.
            await Game.SendWorldRemoval(
                player,
                stack.EntityId,
                $"0x02bd remove world item 0x{stack.EntityId:x} (aoe stack pickup)").ConfigureAwait(false);
            await Program.Send(player, pickup.Update, pickup.Log).ConfigureAwait(false);
            if (pickup.Rest is { } rest)
            {
                await Game.SendGroundItem(
                    player,
                    pickup.RestId,
                    rest,
                    $"0x02bb create remainder 0x{pickup.RestId:x} from 0x{stack.EntityId:x}",
                    justDropped: false).ConfigureAwait(false);
            }

            pickedItems++;
        }

        // 3. Non-stackables -> MainInventory (+ ExpandedInventory when granted), continuing past items too large to fit.
        if (nonStackCandidates.Count > 0)
        {
            PlayerInventories items = Game.ItemsOf(player);
            bool allowExpanded = player.ExpandedInventoryMode == 1;
            List<uint> removedGroundIds = [];
            Dictionary<byte, List<InventoryItem>> addedByRow = [];

            foreach (GroundCandidate candidate in nonStackCandidates
                .OrderBy(g => DistanceSquared(playerX, playerY, g.Ground.GridX, g.Ground.GridY))
                .ThenBy(g => g.EntityId))
            {
                WorldItemObject? ground = player.Instance.Ground.Get(candidate.EntityId);
                if (ground is null) continue;
                if (Game.ShapeOf(ground.Item) is not { } shape) continue;

                byte row = PlayerInventories.MainInventory;
                (byte X, byte Y)? cell = items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, Game.ShapeOf);
                if (cell is null && allowExpanded)
                {
                    row = PlayerInventories.ExpandedInventory;
                    cell = items.FreeCell(PlayerInventories.ExpandedInventory, shape.Width, shape.Height, Game.ShapeOf);
                }

                if (cell is null)
                {
                    fullSkipped++;
                    continue;
                }

                if (player.Instance.Ground.Take(candidate.EntityId, ground) is null)
                    continue;

                InventoryItem placed = Game.KeepOnGroundIfNotSaved(
                    player,
                    ground,
                    () => items.Put(row, new InventoryItem(items.NewItemId(), cell.Value.X, cell.Value.Y, ground.Item)),
                    candidate.EntityId);

                removedGroundIds.Add(candidate.EntityId);
                if (!addedByRow.TryGetValue(row, out List<InventoryItem>? rowAdded))
                {
                    rowAdded = [];
                    addedByRow[row] = rowAdded;
                }

                rowAdded.Add(placed);
                pickedItems++;
            }

            foreach (uint removedId in removedGroundIds)
            {
                await Game.SendWorldRemoval(
                    player,
                    removedId,
                    $"0x02bd remove world item 0x{removedId:x} (aoe pickup)").ConfigureAwait(false);
            }

            foreach ((byte row, List<InventoryItem> added) in addedByRow)
            {
                byte[] packet = InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(row),
                    items.NextRevision(row),
                    [],
                    added);
                await Program.Send(
                    player,
                    packet,
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: aoe pickup ({added.Count} item(s))").ConfigureAwait(false);
            }
        }

        // Emit S->C 0x0117 InventoryFull at most once per AoE trigger.
        if (fullSkipped > 0)
        {
            await Program.Send(player, InstanceItems.InventoryFull(), "0x0117 inventory full (loottools aoe)").ConfigureAwait(false);
        }

        List<string> parts = [];
        if (pickedItems > 0) parts.Add($"Picked up {pickedItems} item(s)");
        if (goldPickedTotal > 0) parts.Add($"+{goldPickedTotal} gold");
        if (fullSkipped > 0) parts.Add($"{fullSkipped} skipped (inventory full)");

        string message = parts.Count > 0
            ? string.Join(", ", parts) + "."
            : "No eligible ground items picked up.";
        return new AoePickupOutcome(true, pickedItems, goldPickedTotal, fullSkipped, rejected, message);
    }

    /// <summary>
    /// Atomic Ground Loot Merger: groups compatible partial stacks by strict item identity and ownership,
    /// atomically claims every pile before summing so concurrent pickups never duplicate items,
    /// and re-emits minimal piles with <c>justDropped: false</c>.
    /// </summary>
    public async Task<LootMergeOutcome> ExecuteLootMergeAsync(Player player, uint[]? entityIds, int requestedRadius, bool isAutoMerge)
    {
        _ = isAutoMerge;
        if (!IsSessionEligible(player))
            return new LootMergeOutcome(false, 0, 0, 0, "Loot Merger unavailable in current session state.");

        int radius = ClampRadius(requestedRadius, _settings.MergeRadius);
        int batchCap = ClampBatchCap();
        (int playerX, int playerY) = PlayerPosition(player);

        List<GroundCandidate> candidates = [];
        if (entityIds is { Length: > 0 })
        {
            foreach (uint id in DeduplicateAndCap(entityIds, batchCap))
            {
                if (TryGetEligibleGroundItem(player, id, playerX, playerY, radius, out GroundCandidate c) && c.IsMergeablePartialStack)
                    candidates.Add(c);
            }
        }
        else
        {
            IReadOnlyList<(uint Id, WorldItemObject Item)> within = player.Instance.Ground.Within(playerX, playerY, radius, static _ => true);
            foreach ((uint id, WorldItemObject ground) in within)
            {
                if (TryBuildEligibleCandidate(player, id, ground, playerX, playerY, radius, out GroundCandidate c) && c.IsMergeablePartialStack)
                    candidates.Add(c);
            }
        }

        if (candidates.Count < 2)
            return new LootMergeOutcome(true, 0, 0, 0, "No partial ground stacks available to merge.");

        // Strict identity grouping: identical item identity AND compatible visibility/ownership (never leak private items to shared).
        var groups = candidates
            .GroupBy(c => (c.StackIdentityKey, c.Shared, Owner: c.Shared ? null : c.OriginBy))
            .Where(g => g.Count() >= 2)
            .ToList();

        int groupsMerged = 0;
        int totalRemoved = 0;
        int totalCreated = 0;

        foreach (var group in groups)
        {
            List<GroundCandidate> ordered = [.. group
                .OrderBy(i => DistanceSquared(playerX, playerY, i.Ground.GridX, i.Ground.GridY))
                .ThenBy(i => i.EntityId)];

            int maxStack = ordered[0].EffectiveMaxStack;
            long previewTotal = 0;
            foreach (GroundCandidate item in ordered)
                previewTotal += item.Ground.Item.StackSize;

            int previewPiles = (int)((previewTotal + maxStack - 1) / maxStack);
            if (previewPiles >= ordered.Count)
                continue;

            // Atomically claim every pile in this group FIRST before summing so concurrent pickups never duplicate.
            List<GroundCandidate> claimed = new(ordered.Count);
            long claimedTotal = 0;
            foreach (GroundCandidate expected in ordered)
            {
                if (player.Instance.Ground.Take(expected.EntityId, expected.Ground) is not null)
                {
                    claimed.Add(expected);
                    claimedTotal += expected.Ground.Item.StackSize;
                }
            }

            if (claimed.Count == 0)
                continue;

            int requiredPiles = (int)((claimedTotal + maxStack - 1) / maxStack);
            if (claimed.Count < 2 || requiredPiles >= claimed.Count)
            {
                // Concurrent pickups reduced the group so merging no longer shrinks pile count: restore untouched.
                foreach (GroundCandidate back in claimed)
                {
                    player.Instance.Ground.Restore(back.EntityId, back.Ground, back.OriginBy, back.Shared);
                }

                continue;
            }

            GroundCandidate anchor = claimed[0];
            (int dropX, int dropY) = FindWalkableDropCell(player, anchor.Ground.GridX, anchor.Ground.GridY, scatterNearPlayer: false);

            List<(uint NewId, WorldItemObject Ground)> createdForGroup = new(requiredPiles);
            long remaining = claimedTotal;
            while (remaining > 0)
            {
                ushort stack = (ushort)Math.Min(remaining, maxStack);
                remaining -= stack;
                WorldItemObject merged = anchor.Ground with
                {
                    GridX = dropX,
                    GridY = dropY,
                    Item = anchor.Ground.Item with { StackSize = stack },
                };
                uint newId = player.Instance.Ground.Add(merged, anchor.OriginBy, shared: anchor.Shared, justDropped: false);
                createdForGroup.Add((newId, merged));
            }

            foreach (GroundCandidate old in claimed)
            {
                await Game.SendWorldRemoval(
                    player,
                    old.EntityId,
                    $"0x02bd remove merged ground pile 0x{old.EntityId:x}").ConfigureAwait(false);
            }

            foreach ((uint newId, WorldItemObject mergedGround) in createdForGroup)
            {
                await Game.SendGroundItem(
                    player,
                    newId,
                    mergedGround,
                    $"0x02bb create merged ground pile 0x{newId:x} (x{mergedGround.Item.StackSize})",
                    justDropped: false).ConfigureAwait(false);
            }

            groupsMerged++;
            totalRemoved += claimed.Count;
            totalCreated += createdForGroup.Count;
        }

        string msg = groupsMerged > 0
            ? $"Merged {totalRemoved} stack(s) into {totalCreated} pile(s) across {groupsMerged} group(s)."
            : "No ground stacks could be consolidated further.";
        return new LootMergeOutcome(true, groupsMerged, totalRemoved, totalCreated, msg);
    }

    static bool IsSessionEligible(Player p) =>
        Game.CurrentGameWork
        && !p.Closed
        && !p.LeavingArea
        && !p.Paused
        && p.Connection.PlayerSent
        && p.PlayerLife > 0
        && !p.RageRetired
        && !Game.HardcoreProgressBlocked(p)
        && GameEvents.AllowsLoot(p)
        && p.Trade is null
        && p.Sale is null;

    static (int X, int Y) PlayerPosition(Player p) => p.Walk.Position(Game.AreaTime(p));

    int ClampRadius(int requestedRadius, int fallback) =>
        Math.Clamp(requestedRadius > 0 ? requestedRadius : fallback, LootToolsProtocol.MinRadiusCells, LootToolsProtocol.MaxRadiusCells);

    int ClampBatchCap() =>
        Math.Clamp(_settings.MaxBatchSize, 1, LootToolsProtocol.MaxBatchEntityCount);

    static List<uint> DeduplicateAndCap(uint[] ids, int cap)
    {
        HashSet<uint> seen = [];
        List<uint> result = new(Math.Min(ids.Length, cap));
        for (int i = 0; i < ids.Length && result.Count < cap; i++)
        {
            uint id = ids[i];
            if (id != 0 && seen.Add(id))
                result.Add(id);
        }
        return result;
    }

    static List<uint> CollectNearbyCandidateIds(Player player, int playerX, int playerY, int radius, int batchCap)
    {
        IReadOnlyList<(uint Id, WorldItemObject Item)> within = player.Instance.Ground.Within(playerX, playerY, radius, static _ => true);
        if (within.Count == 0) return [];

        return [.. within
            .OrderBy(e => DistanceSquared(playerX, playerY, e.Item.GridX, e.Item.GridY))
            .ThenBy(e => e.Id)
            .Select(e => e.Id)
            .Take(batchCap)];
    }

    static bool TryGetEligibleGroundItem(
        Player player,
        uint entityId,
        int playerX,
        int playerY,
        int radiusCells,
        out GroundCandidate candidate)
    {
        candidate = default;
        WorldItemObject? ground = player.Instance.Ground.Get(entityId);
        if (ground is null) return false;
        return TryBuildEligibleCandidate(player, entityId, ground, playerX, playerY, radiusCells, out candidate);
    }

    static bool TryBuildEligibleCandidate(
        Player player,
        uint entityId,
        WorldItemObject ground,
        int playerX,
        int playerY,
        int radiusCells,
        out GroundCandidate candidate)
    {
        candidate = default;

        // Radius check.
        double maxDistSq = (double)radiusCells * radiusCells;
        if (DistanceSquared(playerX, playerY, ground.GridX, ground.GridY) > maxDistSq)
            return false;

        // Allocation / visibility check: shared or privately owned by this player.
        var origin = player.Instance.Ground.Origin(entityId);
        if (!origin.Shared && !ReferenceEquals(origin.By, player))
            return false;

        // Lockstep admission guard: never act on an item whose create hasn't been admitted yet.
        if (player.Connection.LockstepClient && !player.Connection.WorldOutput.Has(entityId))
            return false;

        // Skip quest items and tracked tutorial / start-weapon drops.
        ItemCatalog.BaseType? baseType = Game.ItemsFor(player).ByHash(ground.Item.TypeHash);
        if (baseType?.Quest is not null || IsTrackedGroundDrop(player, entityId))
            return false;

        bool isGold = Game.IsGold(ground);
        ushort maxStack = (ushort)(baseType?.MaxStack ?? 1);
        string stackKey = BuildStackIdentityKey(ground.Item);

        candidate = new GroundCandidate(
            EntityId: entityId,
            Ground: ground,
            OriginBy: origin.By,
            Shared: origin.Shared,
            IsGold: isGold,
            MaxStack: maxStack,
            StackIdentityKey: stackKey);
        return true;
    }

    static (int X, int Y) FindWalkableDropCell(Player p, int originX, int originY, bool scatterNearPlayer)
    {
        if (scatterNearPlayer)
        {
            (int sx, int sy) = Game.ScatterDropPosition(p, (originX, originY), Game.AreaRng(p));
            if (p.Layout.WalkableFor(sx, sy, 1))
                return (sx, sy);
        }

        if (p.Layout.WalkableFor(originX, originY, 1))
            return (originX, originY);

        return p.Walk.Position(Game.AreaTime(p));
    }

    static bool IsTrackedGroundDrop(Player player, uint id)
    {
        string name = Program.CharacterName(player);
        if (player.Instance.IsStartWeapon(name, id))
            return true;

        if (CharacterSaves.Load(name)?.Tutorial is { } tutorial)
        {
            foreach (bool support in new[] { false, true })
            {
                if (player.Instance.IsStartWeapon(TutorialObjects.DropKey(name, tutorial, support), id))
                    return true;
            }
        }

        return false;
    }

    static string BuildStackIdentityKey(Item item)
    {
        string extraPayload = ComputeNonPlainPayloadHash(item);
        string altQuality = item.AlternateQualityType?.ToString(CultureInfo.InvariantCulture) ?? "-";
        return $"{item.TypeHash:X8}:{(item.HeaderFlags & 0x01ff):X4}:{item.VisualIdentity:X4}:{(item.Corrupted ? 1 : 0)}:{(byte)item.Influences:X2}:{item.Quality:X2}:{altQuality}:{extraPayload}";
    }

    static string ComputeNonPlainPayloadHash(Item item)
    {
        bool isPlain = item.Price.Count == 0 && item.SkinTransferSource is null;
        if (isPlain)
        {
            bool hasBase = false;
            for (int i = 0; i < item.Components.Count; i++)
            {
                string c = item.Components[i];
                if (c == "Base") { hasBase = true; continue; }
                if (c == "Stack" || c == "Quality" || Item.NoData.Contains(c)) continue;
                isPlain = false;
                break;
            }

            if (isPlain && hasBase)
                return string.Empty;
        }

        byte[] payload = (item with { StackSize = 1 }).Payload();
        return Convert.ToHexString(payload);
    }

    static double DistanceSquared(int x1, int y1, int x2, int y2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        return (dx * dx) + (dy * dy);
    }
}
