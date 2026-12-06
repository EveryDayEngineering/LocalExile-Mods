using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

/// <summary>Stash tab kind mirrored from LocalExile's <c>StashRules</c>.</summary>
internal enum QolStashTabKind
{
    Normal = 0,
    Premium = 1,
    Trade = 2,
    Currency = 3,
    Unique = 4,
    Map = 5,
    Divination = 6,
    Quad = 7,
    Essence = 8,
    Fragment = 9,
    Delve = 12,
    Blight = 13,
    Ultimatum = 14,
    Delirium = 15,
    Folder = 16,
    Flask = 17,
    Gem = 18,
    Breach = 22,
}

/// <summary>Item rarity mirrored from LocalExile.</summary>
internal enum QolItemRarity
{
    Normal = 0,
    Magic = 1,
    Rare = 2,
    Unique = 3,
}

/// <summary>Server-side item snapshot used by <see cref="StashQolEngine"/>.</summary>
internal sealed record QolItemRecord
{
    public uint Id { get; init; }
    public uint TypeHash { get; init; }
    public string MetadataPath { get; init; } = string.Empty;
    public string BaseName { get; init; } = string.Empty;
    public string ItemClass { get; init; } = string.Empty;
    public byte Width { get; init; } = 1;
    public byte Height { get; init; } = 1;
    public byte X { get; init; }
    public byte Y { get; init; }
    public ushort StackSize { get; init; } = 1;
    public ushort MaxStackSize { get; init; } = 1;
    public QolItemRarity Rarity { get; init; } = QolItemRarity.Normal;
    public byte ItemLevel { get; init; } = 1;
    public byte Quality { get; init; }
    public byte Sockets { get; init; }
    public byte MaxSockets { get; init; }
    public byte MaxLinkGroup { get; init; }
    public bool IsQuestItem { get; init; }
    public bool IsOffered { get; init; }
    public bool HasSocketedGems { get; init; }
    public bool HasSkinTransfer { get; init; }
    public bool IsCorrupted { get; init; }
    public bool IsMirrored { get; init; }
    public bool IsForeseeing { get; init; }
    public bool IsBlightedMap { get; init; }
    public bool IsInputSlot { get; init; }
    public int? MapTier { get; init; }
    public string? MapUpgradeTargetMetadata { get; init; }
    public string? MapUpgradeTargetName { get; init; }
    public IReadOnlyList<int> Affinities { get; init; } = [];
    public IReadOnlyList<string> ModLines { get; init; } = [];
}

/// <summary>Stash tab metadata snapshot for QoL inspection and transactions.</summary>
internal sealed record QolStashTab(
    int TabIndex,
    string Name,
    QolStashTabKind Kind,
    bool IsPublic = false,
    bool IsHidden = false,
    bool IsSubTab = false,
    int? ParentTabIndex = null,
    int MapGroup = 0,
    int? MapTier = null,
    uint AffinityMask = 0,
    int DisplayOrder = 0,
    byte GridWidth = 12,
    byte GridHeight = 12);

/// <summary>Vendor sale quote result returned by <c>GameEvents.QuoteVendor</c>.</summary>
internal sealed record QolVendorQuote(
    IReadOnlyList<QolItemRecord> Rewards,
    IReadOnlyList<string> Recipes,
    string? Error = null);

/// <summary>Parsed PoB passive skill plan with ordered nodes and per-mastery effect choices.</summary>
internal sealed record QolPobPlan(
    IReadOnlyList<ushort> Nodes,
    IReadOnlyDictionary<ushort, ushort> MasteryEffects,
    bool AutoApplyOnLevelUp = true);

/// <summary>Current passive tree state for a character used to compute valid frontier allocations.</summary>
internal sealed record QolPassiveTreeState(
    ushort ClassStartNode,
    IReadOnlySet<ushort> AllocatedNodes,
    IReadOnlyDictionary<ushort, IReadOnlyList<ushort>> Adjacency,
    int UnspentPoints);

/// <summary>Validated runtime settings loaded from <c>settings.json</c>.</summary>
internal sealed record StashQolSettings(
    int MaxRegexRolls = 500,
    bool VendorAllRequiresConfirmation = true,
    int BulkUseMaxActions = 200,
    bool PobAutoApplyOnLevelUp = true,
    bool UpgradeCorruptedMaps = false,
    IReadOnlyList<CustomAffinityRouteRule>? CustomAffinityRoutes = null);

internal sealed record DepositAllOutcome(bool Success, int DepositedCount, int SkippedCount, string Message);
internal sealed record VendorAllOutcome(bool Success, int SoldCount, int RewardStacks, string Message, bool RequiresConfirmation = false);
internal sealed record InventorySortOutcome(bool Success, int MovedCount, string Message);
internal sealed record MapUpgradeOutcome(bool Success, int UpgradedCount, int ConsumedMaps, string Message);
internal sealed record BlightOilUpgradeOutcome(bool Success, int TotalUpgrades, string HighestTierReached, string Message);
internal sealed record RegexRollOutcome(bool Success, bool Matched, int RollsUsed, string Message);
internal sealed record BulkUseOutcome(bool Success, int ActionsExecuted, string Message);
internal sealed record BulkStackedDeckResult(bool Success, int OpenedCount, bool StoppedInventoryFull, string Error = "");
internal sealed record BulkRefundOrbResult(bool Success, int UsedCount, int NewBalance, string Error = "");
internal sealed record BulkTargetedCurrencyResult(bool Success, int AppliedCount, string StopReason, string Error = "");
internal sealed record PobApplyOutcome(bool Success, IReadOnlyList<ushort> AllocatedNodes, int RemainingPlanned, string Message);

/// <summary>
/// Direct LocalExile Gateway world backend for <c>stashqol</c>. Operates directly on <see cref="Player"/>
/// without retaining strong player references in dictionaries so hot-reload and unload leave zero leaks.
/// </summary>
internal sealed class LocalExileStashQolBackend(StatDescriptions? statDescriptions, Action<string> log)
{
    private const int StashReachCells = 30;
    private readonly ConcurrentDictionary<(string ConnectionKey, uint InventoryId, uint ItemId), Item> _workingRolledItems = new();
    private Dictionary<uint, (string TargetMetadata, string TargetName)>? _mapUpgradeCache;
    private ItemCatalog? _mapUpgradeCatalog;

    public static string ConnectionKeyOf(Player player) => $"{player.Connection.Remote}#{player.Id}";

    public void ClearPlayerCache(string connectionKey)
    {
        foreach (var key in _workingRolledItems.Keys)
        {
            if (string.Equals(key.ConnectionKey, connectionKey, StringComparison.Ordinal))
            {
                _workingRolledItems.TryRemove(key, out _);
            }
        }
    }

    public void Clear()
    {
        _workingRolledItems.Clear();
        _mapUpgradeCache = null;
        _mapUpgradeCatalog = null;
    }

    public bool CanAccessPersonalStash(Player player)
    {
        if (player.Closed || player.LeavingArea || player.GuildStashOpen) return false;
        if (player.StashOpen) return true;
        if (player.StashObject == 0) return false;
        var (x, y) = player.Walk.Position(Game.AreaTime(player));
        return Math.Abs(x - player.StashAt.X) <= StashReachCells
            && Math.Abs(y - player.StashAt.Y) <= StashReachCells;
    }

    public bool HasActiveTradeOrSale(Player player) =>
        player.Trade is not null || player.Sale is not null;

    public IReadOnlyList<QolItemRecord> GetMainInventory(Player player)
    {
        if (player.Closed) return [];
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        HashSet<uint> offered = [.. items.Offered().Select(i => i.Id)];
        return [.. items.Items(PlayerInventories.MainInventory).Select(i => MapItem(i, catalog, offered.Contains(i.Id), isInputSlot: false))];
    }

    public IReadOnlyList<QolStashTab> GetStashTabs(Player player)
    {
        if (player.Closed) return [];
        var stash = Game.PersonalStashOf(player);
        var records = stash.Records(selectBit: null);
        var catalog = Game.ItemsFor(player);
        List<QolStashTab> result = new(records.Count);
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            ulong pageKey = stash.PageKeyOf(i);
            int mapGroup = pageKey != 0 && r.Type == StashRules.Map ? AccountStash.MapGroupOf(pageKey) : 0;
            int? mapTier = pageKey != 0 && r.Type == StashRules.Map && mapGroup == 0
                ? catalog.Stash.MapTier(AccountStash.MapTypeHashOf(pageKey))
                : null;
            result.Add(new QolStashTab(
                TabIndex: i,
                Name: r.Name,
                Kind: Enum.IsDefined((QolStashTabKind)r.Type) ? (QolStashTabKind)r.Type : QolStashTabKind.Normal,
                IsPublic: stash.IsPublic(i),
                IsHidden: r.Hidden,
                IsSubTab: pageKey != 0,
                ParentTabIndex: r.Parent == ushort.MaxValue ? null : r.Parent,
                MapGroup: mapGroup,
                MapTier: mapTier,
                AffinityMask: stash.AffinitiesOfTab(i),
                DisplayOrder: r.Position));
        }

        return result;
    }

    public IReadOnlyList<QolItemRecord> GetStashTabItems(Player player, int tabIndex)
    {
        if (player.Closed) return [];
        var stash = Game.PersonalStashOf(player);
        if (tabIndex < 0 || tabIndex >= stash.Count) return [];
        var catalog = Game.ItemsFor(player);
        byte tabType = (byte)stash.Records(selectBit: null)[tabIndex].Type;
        return [.. stash.Inventory(tabIndex).Items.Select(i =>
            MapItem(i, catalog, offered: false, isInputSlot: catalog.Stash.IsInputSlot(tabType, i.X, i.Y)))];
    }

    public int? FindAffinityTab(Player player, QolItemRecord item)
    {
        if (player.Closed) return null;
        var items = Game.ItemsOf(player);
        var live = items.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == item.Id);
        return live is null ? null : Game.PersonalStashOf(player).FindAffinityTab(live.Item, Game.ShapeOf);
    }

    public bool TryDepositItem(Player player, uint itemId, int targetTabIndex)
    {
        if (player.Closed) return false;
        var stash = Game.PersonalStashOf(player);
        var items = Game.ItemsOf(player);
        var moved = ItemMoves.InventoryToStash(stash, items, targetTabIndex, itemId, Game.ShapeOf, out _);
        if (moved is null) return false;
        _ = Game.SendTransfer(player, items, stash, moved, tabFirst: false);
        return true;
    }

    public QolVendorQuote QuoteVendor(Player player, int sourceTabIndex, IReadOnlyList<QolItemRecord> offered)
    {
        if (player.Closed) return new QolVendorQuote([], [], "Player disconnected.");
        var stash = Game.PersonalStashOf(player);
        if (sourceTabIndex < 0 || sourceTabIndex >= stash.Count) return new QolVendorQuote([], [], "Source stash tab not found.");
        var catalog = Game.ItemsFor(player);
        HashSet<uint> wanted = [.. offered.Select(o => o.Id)];
        List<InventoryItem> liveItems = [.. stash.Inventory(sourceTabIndex).Items.Where(it => wanted.Contains(it.Id))];

        VendorQuoteResult? quote = GameEvents.QuoteVendor(player, liveItems);
        if (quote is null) return new QolVendorQuote([], [], "Vendors module is not active.");
        if (!string.IsNullOrWhiteSpace(quote.Error)) return new QolVendorQuote([], [], quote.Error);
        return new QolVendorQuote(
            [.. quote.Rewards.Select((r, idx) => MapItem(new InventoryItem((uint)(idx + 1), 0, 0, r), catalog, false, false))],
            quote.Recipes);
    }

    public bool CommitVendorSale(Player player, int sourceTabIndex, IReadOnlyList<uint> soldItemIds, out string error)
    {
        error = string.Empty;
        if (player.Closed) { error = "Player disconnected."; return false; }
        var stash = Game.PersonalStashOf(player);
        var items = Game.ItemsOf(player);

        HashSet<uint> soldSet = [.. soldItemIds];
        List<InventoryItem> liveOffered = [.. stash.Inventory(sourceTabIndex).Items.Where(i => soldSet.Contains(i.Id))];
        VendorQuoteResult? quote = GameEvents.QuoteVendor(player, liveOffered);
        if (quote is null || !string.IsNullOrWhiteSpace(quote.Error))
        {
            error = quote?.Error ?? "Vendor quote unavailable.";
            return false;
        }

        List<uint> removedFromTab = [];
        List<InventoryItem> invChanged = [];
        List<InventoryItem> invAdded = [];
        bool ok = Saves.Atomically(() =>
        {
            foreach (var reward in quote.Rewards)
            {
                if (!items.Fits(PlayerInventories.MainInventory, reward, Game.ShapeOf)) return false;
            }

            foreach (uint id in soldItemIds)
            {
                if (stash.Take(sourceTabIndex, id) is not null) removedFromTab.Add(id);
            }

            foreach (var reward in quote.Rewards)
            {
                var stacked = items.AddStacked(PlayerInventories.MainInventory, reward, Game.ShapeOf);
                invChanged.AddRange(stacked.Changed);
                invAdded.AddRange(stacked.Added);
            }

            return true;
        });

        if (!ok) { error = "Not enough room in main inventory for vendor rewards."; return false; }
        _ = Game.SendTabChange(player, stash, sourceTabIndex, removedFromTab, [], "0x00bf stash vendor all");
        _ = Program.Send(player, InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.MainInventory),
            items.NextRevision(PlayerInventories.MainInventory),
            [.. invChanged.Select(c => c.Id)],
            [.. invChanged, .. invAdded]), "0x00bf vendor all rewards");
        return true;
    }

    public bool CommitInventoryRepack(Player player, IReadOnlyList<(uint ItemId, byte X, byte Y)> placements, out string error)
    {
        error = string.Empty;
        if (player.Closed) { error = "Player disconnected."; return false; }
        var items = Game.ItemsOf(player);
        List<uint> movedIds = [];
        List<InventoryItem> updatedItems = [];

        Saves.Atomically(() =>
        {
            List<(InventoryItem Taken, byte X, byte Y)> staged = new(placements.Count);
            foreach (var (itemId, x, y) in placements)
            {
                if (items.Remove(PlayerInventories.MainInventory, itemId) is { } taken)
                {
                    staged.Add((taken, x, y));
                }
            }

            foreach (var (taken, x, y) in staged)
            {
                var moved = items.Put(PlayerInventories.MainInventory, taken with { X = x, Y = y });
                movedIds.Add(taken.Id);
                updatedItems.Add(moved);
            }
        });

        _ = Program.Send(player, InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.MainInventory),
            items.NextRevision(PlayerInventories.MainInventory),
            movedIds,
            updatedItems), "0x00bf inventory sort");
        return true;
    }

    public bool CommitMapUpgrades(
        Player player,
        int mapTabIndex,
        IReadOnlyList<(int SourceChildTab, uint ItemId)> consumed,
        IReadOnlyList<(string TargetMetadata, string TargetName, int TargetTier, byte ItemLevel)> created,
        out string error)
    {
        error = string.Empty;
        if (player.Closed) { error = "Player disconnected."; return false; }
        var stash = Game.PersonalStashOf(player);
        var catalog = Game.ItemsFor(player);
        Dictionary<int, (List<uint> Removed, List<InventoryItem> Added)> diffs = [];

        bool committed = Saves.Atomically(() =>
        {
            foreach (var (childTab, itemId) in consumed)
            {
                if (stash.Take(childTab, itemId) is null) return false;
                (diffs.TryGetValue(childTab, out var d) ? d : diffs[childTab] = ([], [])).Removed.Add(itemId);
            }

            foreach (var (targetMeta, _, _, ilvl) in created)
            {
                if (catalog.Find(targetMeta) is not { Supported: true } type) return false;
                Item map = ItemCatalog.Create(type) with { ItemLevel = ilvl };
                int destTab = stash.MapDestination(mapTabIndex, map, Game.ShapeOf);
                if (stash.CellFor(destTab, map, Game.ShapeOf) is not { } cell) return false;
                if (stash.Place(destTab, cell.X, cell.Y, new InventoryItem(0, 0, 0, map), Game.ShapeOf, out _) is not var (placed, _)) return false;
                (diffs.TryGetValue(destTab, out var d) ? d : diffs[destTab] = ([], [])).Added.Add(placed);
            }

            return true;
        });

        if (!committed) { error = "Map stash full or target map type unavailable."; return false; }
        foreach (var (tab, (removed, added)) in diffs)
        {
            _ = Game.SendTabChange(player, stash, tab, removed, added, $"0x00bf map 3->1 tab {tab}");
        }

        return true;
    }

    public bool CommitBlightOilUpgrades(Player player, int blightTabIndex, IReadOnlyDictionary<string, ushort> finalOilCounts, out string error)
    {
        error = string.Empty;
        if (player.Closed) { error = "Player disconnected."; return false; }
        var stash = Game.PersonalStashOf(player);
        var catalog = Game.ItemsFor(player);
        List<uint> removed = [];
        List<InventoryItem> added = [];

        Saves.Atomically(() =>
        {
            foreach (var (oilName, desired) in finalOilCounts)
            {
                if (catalog.Find(oilName) is not { Supported: true } oilType) continue;
                List<InventoryItem> existing =
                [
                    .. stash.Inventory(blightTabIndex).Items
                        .Where(i => i.Item.TypeHash == oilType.Hash && !catalog.Stash.IsInputSlot(StashRules.Blight, i.X, i.Y)),
                ];
                foreach (var stack in existing)
                {
                    if (stash.Take(blightTabIndex, stack.Id) is not null)
                    {
                        removed.Add(stack.Id);
                    }
                }

                if (desired > 0 && stash.AddStacked(blightTabIndex, ItemCatalog.Create(oilType) with { StackSize = desired }, Game.ShapeOf, out _) is { } stacked)
                {
                    added.AddRange(stacked.Changed);
                    added.AddRange(stacked.Added);
                }
            }
        });

        _ = Game.SendTabChange(player, stash, blightTabIndex, removed, added, "0x00bf blight oil upgrade");
        return true;
    }

    public bool TryGetItem(Player player, uint inventoryId, uint itemId, out QolItemRecord item, out bool isWorn, out bool isPublicStash)
    {
        item = null!;
        isWorn = false;
        isPublicStash = false;
        if (player.Closed) return false;
        var (spot, found) = Game.Locate(Game.ItemsOf(player), Game.PersonalStashOf(player), inventoryId, itemId);
        if (found is null) return false;
        isWorn = Game.Worn(spot);
        isPublicStash = spot.Tab is int t && Game.PersonalStashOf(player).IsPublic(t);
        item = MapItem(found, Game.ItemsFor(player), offered: false, isInputSlot: false);
        return true;
    }

    public int CountCurrency(Player player, string currencyMetadataPath)
    {
        if (player.Closed) return 0;
        if (Game.ItemsFor(player).Find(currencyMetadataPath) is not { } type) return 0;
        return Game.ItemsOf(player).Count(PlayerInventories.MainInventory, type.Hash) + Game.PersonalStashOf(player).CountOf(type.Hash);
    }

    public QolItemRecord? SimulateCurrencyRoll(Player player, uint targetInventoryId, QolItemRecord target, string currencyMetadataPath, int rollIndex)
    {
        if (player.Closed) return null;
        var catalog = Game.ItemsFor(player);
        var (_, live) = Game.Locate(Game.ItemsOf(player), Game.PersonalStashOf(player), targetInventoryId, target.Id);
        if (live is null) return null;

        var rollKey = (ConnectionKeyOf(player), targetInventoryId, target.Id);
        Item working = rollIndex <= 1
            ? live.Item
            : _workingRolledItems.TryGetValue(rollKey, out Item? prior) ? prior : live.Item;

        Random rng = Game.AreaRng(player);
        Item? rolled = currencyMetadataPath switch
        {
            CurrencyEffects.ChaosOrb => CurrencyEffects.Chaos(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfAlteration => CurrencyEffects.Alteration(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfAlchemy => CurrencyEffects.Alchemy(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfTransmutation => CurrencyEffects.Transmutation(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfAugmentation => CurrencyEffects.Augmentation(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfScouring => CurrencyEffects.Scouring(working, Game.RollsFor(player)),
            CurrencyEffects.RegalOrb => CurrencyEffects.Regal(working, Game.RollsFor(player), rng),
            CurrencyEffects.ExaltedOrb => CurrencyEffects.Exalted(working, Game.RollsFor(player), rng),
            CurrencyEffects.OrbOfAnnulment => CurrencyEffects.Annulment(working, Game.RollsFor(player), rng),
            CurrencyEffects.ChromaticOrb => catalog.ByHash(working.TypeHash) is { } reqType
                ? CurrencyEffects.Chromatic(working, catalog.Requirements(reqType), rng) : null,
            CurrencyEffects.JewellersOrb => catalog.ByHash(working.TypeHash) is { } sockType
                ? CurrencyEffects.Jewellers(working, sockType, rng) : null,
            CurrencyEffects.OrbOfFusing => catalog.ByHash(working.TypeHash) is { } linkType
                ? CurrencyEffects.Fusing(working, linkType, rng) : null,
            _ => null,
        };

        if (rolled is null)
        {
            return null;
        }

        _workingRolledItems[rollKey] = rolled;
        return MapItem(live with { Item = rolled }, catalog, false, false);
    }

    public bool CommitRegexRoll(Player player, uint targetInventoryId, uint targetItemId, string currencyMetadataPath, int orbsConsumed, out string error)
    {
        error = string.Empty;
        var rollKey = (ConnectionKeyOf(player), targetInventoryId, targetItemId);
        if (!_workingRolledItems.TryRemove(rollKey, out Item? finalLiveItem))
        {
            error = "No rolled item state available to commit.";
            return false;
        }

        if (player.Closed)
        {
            error = "Player disconnected.";
            return false;
        }

        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);
        var catalog = Game.ItemsFor(player);
        if (catalog.Find(currencyMetadataPath) is not { } orbType)
        {
            error = $"Unknown currency '{currencyMetadataPath}'.";
            return false;
        }

        var (spot, liveTarget) = Game.Locate(items, stash, targetInventoryId, targetItemId);
        if (liveTarget is null)
        {
            error = "Target item no longer exists.";
            return false;
        }

        if (Game.Worn(spot))
        {
            error = "Cannot commit regex roll on an equipped item.";
            return false;
        }

        if (spot.Tab is int publicCheckTab && stash.IsPublic(publicCheckTab))
        {
            error = "Cannot commit regex roll on an item in a public stash tab.";
            return false;
        }

        PlayerInventories.Payment? invPayment = null;
        AccountStash.Payment? stashPayment = null;
        InventoryItem? updatedTarget = null;
        string failureReason = string.Empty;

        bool committed = Saves.Atomically(() =>
        {
            int inInv = items.Count(PlayerInventories.MainInventory, orbType.Hash);
            int inStash = stash.CountOf(orbType.Hash);
            if (inInv + inStash < orbsConsumed)
            {
                failureReason = "Insufficient currency.";
                return false;
            }

            int fromInv = Math.Min(inInv, orbsConsumed);
            int fromStash = orbsConsumed - fromInv;
            if (fromInv > 0)
            {
                invPayment = items.Pay(PlayerInventories.MainInventory, orbType.Hash, fromInv);
                if (invPayment is null)
                {
                    failureReason = "Failed to deduct currency from inventory.";
                    return false;
                }
            }

            if (fromStash > 0)
            {
                stashPayment = stash.Pay(orbType.Hash, fromStash);
                if (stashPayment is null)
                {
                    failureReason = "Failed to deduct currency from stash.";
                    return false;
                }
            }

            if (spot.Row is byte targetRow)
            {
                updatedTarget = items.Change(targetRow, targetItemId, _ => finalLiveItem);
            }
            else if (spot.Tab is int targetTab)
            {
                updatedTarget = stash.Change(targetTab, targetItemId, _ => finalLiveItem);
            }

            if (updatedTarget is null)
            {
                failureReason = "Failed to replace target item.";
                return false;
            }

            return true;
        });

        if (!committed)
        {
            error = string.IsNullOrEmpty(failureReason) ? "Regex roll commit failed." : failureReason;
            return false;
        }

        if (invPayment is not null || (spot.Row is byte r && r == PlayerInventories.MainInventory && updatedTarget is not null))
        {
            List<uint> removed = [];
            List<InventoryItem> changed = [];
            if (invPayment is not null)
            {
                removed.AddRange(invPayment.Removed);
                removed.AddRange(invPayment.Changed.Select(c => c.Id));
                changed.AddRange(invPayment.Changed);
            }

            if (spot.Row is byte targetRow && targetRow == PlayerInventories.MainInventory && updatedTarget is not null)
            {
                removed.Add(updatedTarget.Id);
                changed.Add(updatedTarget);
            }

            _ = Program.Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory),
                removed,
                changed), "0x00bf regex roll inventory");
        }
        else if (spot.Row is byte otherRow && updatedTarget is not null)
        {
            _ = Program.Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(otherRow),
                items.NextRevision(otherRow),
                [updatedTarget.Id],
                [updatedTarget]), "0x00bf regex roll target");
        }

        Dictionary<int, (List<uint> Removed, List<InventoryItem> Changed)> tabDiffs = [];
        if (stashPayment is not null)
        {
            foreach (var (tabIdx, (rem, chg)) in stashPayment.Tabs)
            {
                List<uint> tabRem = [.. rem, .. chg.Select(c => c.Id)];
                tabDiffs[tabIdx] = (tabRem, [.. chg]);
            }
        }

        if (spot.Tab is int updatedTab && updatedTarget is not null)
        {
            if (!tabDiffs.TryGetValue(updatedTab, out var diff))
            {
                diff = ([], []);
                tabDiffs[updatedTab] = diff;
            }

            diff.Removed.Add(updatedTarget.Id);
            diff.Changed.Add(updatedTarget);
        }

        foreach (var (tabIdx, (rem, chg)) in tabDiffs)
        {
            _ = Game.SendTabChange(player, stash, tabIdx, rem, chg, $"0x00bf regex roll tab {tabIdx}");
        }

        log($"Committed regex roll ({orbsConsumed}x {currencyMetadataPath}) on item {targetItemId} (inv {targetInventoryId}).");
        return true;
    }

    public async Task<BulkStackedDeckResult> BulkOpenStackedDecksAsync(Player player, uint inventoryId, uint itemId, int maxCount, CancellationToken cancellationToken = default)
    {
        if (player.Closed) return new BulkStackedDeckResult(false, 0, false, "Player disconnected.");
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);

        var (initialSpot, initialItem) = Game.Locate(items, stash, inventoryId, itemId);
        if (initialItem is null) return new BulkStackedDeckResult(false, 0, false, "Stacked Deck not found.");
        if (initialSpot.Tab is int pubTab && stash.IsPublic(pubTab)) return new BulkStackedDeckResult(false, 0, false, "Cannot use items from a public stash tab.");

        int opened = 0;
        bool stoppedFull = false;
        var useReq = new InstanceItems.UseItemRequest(inventoryId, itemId);

        for (int i = 0; i < maxCount && !cancellationToken.IsCancellationRequested; i++)
        {
            var (_, before) = Game.Locate(items, stash, inventoryId, itemId);
            if (before is null || before.Item.StackSize == 0)
            {
                break;
            }

            if (items.FreeCell(PlayerInventories.MainInventory, 1, 1, Game.ShapeOf) is null)
            {
                stoppedFull = true;
                break;
            }

            ushort beforeStack = before.Item.StackSize;
            await Game.UseItem(player, useReq, "stashqol-bulk").ConfigureAwait(false);

            var (_, after) = Game.Locate(items, stash, inventoryId, itemId);
            ushort afterStack = after?.Item.StackSize ?? 0;
            if (afterStack >= beforeStack)
            {
                if (items.FreeCell(PlayerInventories.MainInventory, 1, 1, Game.ShapeOf) is null)
                {
                    stoppedFull = true;
                }

                break;
            }

            opened++;
        }

        if (opened == 0)
        {
            return new BulkStackedDeckResult(false, 0, stoppedFull, stoppedFull ? "Main inventory is full." : "Could not open Stacked Deck.");
        }

        return new BulkStackedDeckResult(true, opened, stoppedFull);
    }

    public async Task<BulkRefundOrbResult> BulkUseRefundOrbAsync(Player player, uint inventoryId, uint itemId, bool isAtlasUnmaking, int maxCount, CancellationToken cancellationToken = default)
    {
        if (player.Closed) return new BulkRefundOrbResult(false, 0, 0, "Player disconnected.");
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);

        var (initialSpot, initialItem) = Game.Locate(items, stash, inventoryId, itemId);
        if (initialItem is null) return new BulkRefundOrbResult(false, 0, 0, "Orb stack not found.");
        if (initialSpot.Tab is int pubTab && stash.IsPublic(pubTab)) return new BulkRefundOrbResult(false, 0, 0, "Cannot use orbs from a public stash tab.");

        int used = 0;
        var useReq = new InstanceItems.UseItemRequest(inventoryId, itemId);

        for (int i = 0; i < maxCount && !cancellationToken.IsCancellationRequested; i++)
        {
            var (_, before) = Game.Locate(items, stash, inventoryId, itemId);
            if (before is null || before.Item.StackSize == 0)
            {
                break;
            }

            ushort beforeStack = before.Item.StackSize;
            int beforeBalance = isAtlasUnmaking ? Game.AtlasRespecPoints(player) : Program.WorldOf(player).RefundPoints;
            await Game.UseItem(player, useReq, "stashqol-bulk").ConfigureAwait(false);

            var (_, after) = Game.Locate(items, stash, inventoryId, itemId);
            ushort afterStack = after?.Item.StackSize ?? 0;
            int afterBalance = isAtlasUnmaking ? Game.AtlasRespecPoints(player) : Program.WorldOf(player).RefundPoints;
            if (afterStack >= beforeStack && afterBalance <= beforeBalance)
            {
                break;
            }

            used++;
        }

        int finalBalance = isAtlasUnmaking ? Game.AtlasRespecPoints(player) : Program.WorldOf(player).RefundPoints;
        return used > 0
            ? new BulkRefundOrbResult(true, used, finalBalance)
            : new BulkRefundOrbResult(false, 0, finalBalance, "Could not consume refund orb stack.");
    }

    public async Task<BulkTargetedCurrencyResult> BulkApplyTargetedCurrencyAsync(
        Player player,
        uint currencyInventoryId,
        uint currencyItemId,
        string currencyMetadataPath,
        uint targetInventoryId,
        uint targetItemId,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        if (player.Closed) return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Player disconnected.");
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);

        var (curSpot, curInit) = Game.Locate(items, stash, currencyInventoryId, currencyItemId);
        if (curInit is null) return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Currency stack not found.");
        if (curSpot.Tab is int curPub && stash.IsPublic(curPub)) return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Cannot consume currency from a public stash tab.");

        var (tgtSpot, tgtInit) = Game.Locate(items, stash, targetInventoryId, targetItemId);
        if (tgtInit is null) return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Target item not found.");
        if (tgtSpot.Tab is int tgtPub && stash.IsPublic(tgtPub)) return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Cannot modify an item in a public stash tab.");

        bool isQualityOrb = currencyMetadataPath.Contains("Quality", StringComparison.OrdinalIgnoreCase);
        if (Game.Worn(tgtSpot) && !isQualityOrb)
        {
            return new BulkTargetedCurrencyResult(false, 0, string.Empty, "Cannot use this currency on an equipped item.");
        }

        var request = new InstanceItems.UseItemOn(currencyInventoryId, currencyItemId, targetInventoryId, targetItemId);
        int applied = 0;
        string stopReason = string.Empty;

        for (int i = 0; i < maxCount && !cancellationToken.IsCancellationRequested; i++)
        {
            var (_, curBefore) = Game.Locate(items, stash, currencyInventoryId, currencyItemId);
            var (_, tgtBefore) = Game.Locate(items, stash, targetInventoryId, targetItemId);
            if (curBefore is null || curBefore.Item.StackSize == 0)
            {
                stopReason = "stack exhausted";
                break;
            }

            if (tgtBefore is null)
            {
                stopReason = "target unavailable";
                break;
            }

            ushort beforeStack = curBefore.Item.StackSize;
            Item beforeTargetItem = tgtBefore.Item;

            await Game.UseItemOn(player, request, "stashqol-bulk").ConfigureAwait(false);

            var (_, curAfter) = Game.Locate(items, stash, currencyInventoryId, currencyItemId);
            var (_, tgtAfter) = Game.Locate(items, stash, targetInventoryId, targetItemId);
            ushort afterStack = curAfter?.Item.StackSize ?? 0;

            if (afterStack >= beforeStack)
            {
                stopReason = "target completed or max reached";
                break;
            }

            applied++;
            if (afterStack == 0)
            {
                stopReason = "stack exhausted";
                break;
            }

            if (tgtAfter is not null && ReferenceEquals(tgtAfter.Item, beforeTargetItem))
            {
                stopReason = "target unchanged";
                break;
            }
        }

        if (applied == 0)
        {
            return new BulkTargetedCurrencyResult(false, 0, stopReason, string.IsNullOrEmpty(stopReason) ? "Currency could not be applied." : stopReason);
        }

        if (string.IsNullOrEmpty(stopReason))
        {
            stopReason = "reached action cap";
        }

        return new BulkTargetedCurrencyResult(true, applied, stopReason);
    }

    public QolPassiveTreeState? GetPassiveTreeState(Player player)
    {
        if (player.Closed) return null;
        var tree = Game.PassivesFor(player);
        byte baseClass = (byte)Game.SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
        int budget = GameServer.Core.World.Progression.PassivePoints(player.Pools.Level)
            + player.Character.ExtraPassivePoints
            + Game.QuestPassivePoints(player)
            + tree.PointsGranted(player.Character.Passives);
        int unspent = Math.Max(0, budget - player.Character.Passives.Count - player.Character.ClusterPassives.Count);

        Dictionary<ushort, IReadOnlyList<ushort>> adj = PassiveGraphs.Available
            ? PassiveGraphs.Links("normal").ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ushort>)[.. kv.Value])
            : [];
        const ushort syntheticStart = 0;
        IReadOnlyList<ushort> frontier = Game.OrdinaryPassives.Frontier(baseClass, AscendancyFamily.Normal, player.Character.Passives);
        if (frontier.Count > 0)
        {
            adj[syntheticStart] = frontier;
        }

        return new QolPassiveTreeState(syntheticStart, new HashSet<ushort>(player.Character.Passives), adj, unspent);
    }

    public Task<string?> AllocatePassivesAsync(Player player, IReadOnlyList<ushort> nodes, ushort? masteryEffect, string reason) =>
        player.Closed
            ? Task.FromResult<string?>("Player disconnected.")
            : Program.WorldOf(player).AllocatePassivesAsync(nodes, masteryEffect, reason);

    private Dictionary<uint, (string TargetMetadata, string TargetName)> GetMapUpgradeTargets(ItemCatalog catalog)
    {
        if (_mapUpgradeCache is not null && ReferenceEquals(_mapUpgradeCatalog, catalog))
        {
            return _mapUpgradeCache;
        }

        Dictionary<uint, (string TargetMetadata, string TargetName)> upgrades = [];
        if (ClientTables.TableOrNull("Maps") is { } mapsTable)
        {
            foreach (var map in mapsTable)
            {
                if (map.IntOrNull("MapUpgrade_BaseItemTypesKey") is int next
                    && catalog.Row(map.Int("BaseItemTypesKey")) is { Supported: true } from
                    && catalog.Row(next) is { Supported: true } to)
                {
                    upgrades.TryAdd(from.Hash, (to.Id, to.Name));
                }
            }
        }

        _mapUpgradeCatalog = catalog;
        _mapUpgradeCache = upgrades;
        return upgrades;
    }

    private QolItemRecord MapItem(InventoryItem invItem, ItemCatalog catalog, bool offered, bool isInputSlot)
    {
        var item = invItem.Item;
        var type = catalog.ByHash(item.TypeHash);
        var shape = Game.ShapeOf(item) ?? new PlayerInventories.Shape(1, 1, type?.Class ?? string.Empty);
        List<string> modLines = [.. item.Mods.Select(m => catalog.Mods.Describe(m))];
        if (statDescriptions is not null && modLines.Count == 0 && item.Mods.Count > 0)
        {
            modLines.Add($"{item.Mods.Count} modifier(s)");
        }

        (string TargetMetadata, string TargetName)? mapUpgrade = GetMapUpgradeTargets(catalog).TryGetValue(item.TypeHash, out var upgrade)
            ? upgrade
            : null;

        return new QolItemRecord
        {
            Id = invItem.Id,
            TypeHash = item.TypeHash,
            MetadataPath = type?.Id ?? string.Empty,
            BaseName = type?.Name ?? string.Empty,
            ItemClass = type?.Class ?? string.Empty,
            Width = shape.Width,
            Height = shape.Height,
            X = invItem.X,
            Y = invItem.Y,
            StackSize = item.StackSize,
            MaxStackSize = shape.MaxStack,
            Rarity = (QolItemRarity)item.Rarity,
            ItemLevel = item.ItemLevel,
            Quality = item.Quality,
            Sockets = (byte)item.Sockets.Count,
            MaxLinkGroup = item.Links is { Count: > 0 } ? item.Links.Max() : (byte)0,
            IsQuestItem = catalog.Stash.IsQuestItem(item.TypeHash),
            IsOffered = offered,
            HasSocketedGems = item.Sockets.Any(s => s.Gem is not null),
            HasSkinTransfer = item.SkinTransferSource is not null,
            IsCorrupted = item.Corrupted,
            IsMirrored = item.Mirrored,
            IsForeseeing = item.Foreseeing,
            IsBlightedMap = catalog.Stash.IsBlightedMap(item),
            IsInputSlot = isInputSlot,
            MapTier = catalog.Stash.MapTier(item.TypeHash),
            MapUpgradeTargetMetadata = mapUpgrade?.TargetMetadata,
            MapUpgradeTargetName = mapUpgrade?.TargetName,
            Affinities = [.. catalog.Stash.AffinitiesOf(item.TypeHash)],
            ModLines = modLines,
        };
    }
}
