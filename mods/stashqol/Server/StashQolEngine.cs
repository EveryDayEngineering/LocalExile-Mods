using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LocalExile.Mods.StashQol;

/// <summary>
/// Server-side QoL engine implementing all Stash QoL operations:
/// Deposit All (with stock + custom stash affinities), Vendor All, deterministic 12×5 Inventory Sort,
/// Map Tier 3→1 Upgrade, Blight Oil Cascade Upgrade, Roll Until Regex Match, Ctrl+Shift+RMB Bulk Stack Use,
/// and PoB Passive Tree frontier auto-allocation.
/// </summary>
internal sealed class StashQolEngine(LocalExileStashQolBackend backend, StashQolSettings settings)
{
    private readonly ConcurrentDictionary<string, QolPobPlan> _pobPlans = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, List<CustomAffinityRouteRule>> _playerAffinityOverrides = new(StringComparer.Ordinal);

    public StashQolSettings Settings => settings;

    public QolPobPlan? GetPobPlan(Player player) =>
        _pobPlans.TryGetValue(LocalExileStashQolBackend.ConnectionKeyOf(player), out var plan) ? plan : null;

    public void SetPobAutoApply(Player player, bool enabled)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        if (_pobPlans.TryGetValue(key, out var existing))
        {
            _pobPlans[key] = existing with { AutoApplyOnLevelUp = enabled };
        }
    }

    public void ClearPobPlan(Player player) =>
        _pobPlans.TryRemove(LocalExileStashQolBackend.ConnectionKeyOf(player), out _);

    public IReadOnlyList<CustomAffinityRouteRule> GetEffectiveAffinityRoutes(Player player)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        if (_playerAffinityOverrides.TryGetValue(key, out var custom))
        {
            return [.. custom];
        }

        return settings.CustomAffinityRoutes ?? [];
    }

    public IReadOnlyList<CustomAffinityRouteRule> AddOrUpdateAffinityRoute(Player player, string pattern, ushort tabIndex)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        string normalized = CustomAffinityMatcher.NormalizePattern(pattern);
        List<CustomAffinityRouteRule> list = [.. GetEffectiveAffinityRoutes(player).Where(r => !r.Pattern.Equals(normalized, StringComparison.OrdinalIgnoreCase))];
        list.Add(new CustomAffinityRouteRule(normalized, tabIndex));
        _playerAffinityOverrides[key] = list;
        return [.. list];
    }

    public (bool Removed, IReadOnlyList<CustomAffinityRouteRule> Routes) RemoveAffinityRoute(Player player, string pattern)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        string normalized = CustomAffinityMatcher.NormalizePattern(pattern);
        List<CustomAffinityRouteRule> current = [.. GetEffectiveAffinityRoutes(player)];
        int removed = current.RemoveAll(r => r.Pattern.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            _playerAffinityOverrides[key] = current;
        }

        return (removed > 0, [.. current]);
    }

    public IReadOnlyList<CustomAffinityRouteRule> ClearAffinityRoutes(Player player)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        _playerAffinityOverrides[key] = [];
        return [];
    }

    public void OnPlayerLeft(string connectionKey)
    {
        _pobPlans.TryRemove(connectionKey, out _);
        _playerAffinityOverrides.TryRemove(connectionKey, out _);
        backend.ClearPlayerCache(connectionKey);
    }

    public void Clear()
    {
        _pobPlans.Clear();
        _playerAffinityOverrides.Clear();
        backend.Clear();
    }

    /// <summary>1. Deposit All: routes eligible main-inventory items to custom or stock affinity tabs, or fallback tab.</summary>
    public DepositAllOutcome ExecuteDepositAll(Player player, DepositAllRequest request)
    {
        if (!backend.CanAccessPersonalStash(player))
        {
            return new DepositAllOutcome(false, 0, 0, "Open or stand at your personal stash before depositing items.");
        }

        IReadOnlyList<QolItemRecord> inventory = backend.GetMainInventory(player);
        if (inventory.Count == 0)
        {
            return new DepositAllOutcome(true, 0, 0, "Main inventory is already empty.");
        }

        IReadOnlyList<QolStashTab> tabs = backend.GetStashTabs(player);
        IReadOnlyList<CustomAffinityRouteRule> customRoutes = request.RespectAffinities ? GetEffectiveAffinityRoutes(player) : [];

        int? fallback = request.FallbackTabIndex;
        if (fallback is not int fb || !IsValidDepositTarget(tabs, fb))
        {
            fallback = tabs
                .Where(t => !t.IsHidden && !t.IsPublic && !t.IsSubTab && t.Kind != QolStashTabKind.Folder)
                .OrderBy(t => t.DisplayOrder)
                .ThenBy(t => t.TabIndex)
                .Select(t => (int?)t.TabIndex)
                .FirstOrDefault();
        }

        int deposited = 0;
        int skipped = 0;
        foreach (QolItemRecord item in inventory)
        {
            if (item.IsQuestItem || item.IsOffered)
            {
                skipped++;
                continue;
            }

            int? targetTab = null;
            if (request.RespectAffinities)
            {
                if (customRoutes.Count > 0
                    && CustomAffinityMatcher.FindMatch(customRoutes, item.MetadataPath, item.BaseName, item.ItemClass) is ushort customTab
                    && IsValidDepositTarget(tabs, customTab))
                {
                    targetTab = customTab;
                }

                targetTab ??= backend.FindAffinityTab(player, item);
            }

            targetTab ??= fallback;

            if (targetTab is int tabIndex && backend.TryDepositItem(player, item.Id, tabIndex))
            {
                deposited++;
            }
            else
            {
                skipped++;
            }
        }

        string msg = deposited > 0
            ? $"Deposited {deposited} item(s) to stash" + (skipped > 0 ? $" ({skipped} skipped)." : ".")
            : $"No items deposited ({skipped} skipped).";
        return new DepositAllOutcome(deposited > 0, deposited, skipped, msg);
    }

    /// <summary>2. Vendor All: refuses unsafe tabs/items, quotes via <c>GameEvents.QuoteVendor</c>, and commits atomically.</summary>
    public VendorAllOutcome ExecuteVendorAll(Player player, VendorAllRequest request)
    {
        if (!backend.CanAccessPersonalStash(player))
        {
            return new VendorAllOutcome(false, 0, 0, "Open or stand at your personal stash before vendoring a tab.");
        }

        IReadOnlyList<QolStashTab> tabs = backend.GetStashTabs(player);
        QolStashTab? tab = tabs.FirstOrDefault(t => t.TabIndex == request.TabIndex);
        if (tab is null)
        {
            return new VendorAllOutcome(false, 0, 0, $"Stash tab {request.TabIndex} was not found.");
        }

        if (tab.IsPublic)
        {
            return new VendorAllOutcome(false, 0, 0, $"Refused: tab '{tab.Name}' is public/trade-listed.");
        }

        if (tab.IsHidden || tab.Kind == QolStashTabKind.Folder)
        {
            return new VendorAllOutcome(false, 0, 0, $"Refused: tab '{tab.Name}' is a folder or hidden tab.");
        }

        if (!tab.IsSubTab && tab.Kind is QolStashTabKind.Map or QolStashTabKind.Unique)
        {
            return new VendorAllOutcome(false, 0, 0, $"Refused: parent {tab.Kind} tabs cannot be bulk-vendored.");
        }

        IReadOnlyList<QolItemRecord> tabItems = backend.GetStashTabItems(player, tab.TabIndex);
        List<QolItemRecord> eligible = [.. tabItems.Where(i => !i.IsQuestItem && !i.HasSocketedGems && !i.HasSkinTransfer && !i.IsOffered)];
        if (eligible.Count == 0)
        {
            return new VendorAllOutcome(false, 0, 0, $"No eligible items to vendor in tab '{tab.Name}'.");
        }

        if (settings.VendorAllRequiresConfirmation && !request.Confirmed)
        {
            return new VendorAllOutcome(
                false,
                0,
                0,
                $"Confirm Vendor All for {eligible.Count} eligible item(s) in '{tab.Name}'.",
                RequiresConfirmation: true);
        }

        QolVendorQuote quote = backend.QuoteVendor(player, tab.TabIndex, eligible);
        if (!string.IsNullOrWhiteSpace(quote.Error))
        {
            return new VendorAllOutcome(false, 0, 0, $"Vendor quote refused: {quote.Error}");
        }

        if (!backend.CommitVendorSale(player, tab.TabIndex, [.. eligible.Select(i => i.Id)], out string commitError))
        {
            return new VendorAllOutcome(false, 0, 0, $"Vendor All failed: {commitError}");
        }

        return new VendorAllOutcome(
            true,
            eligible.Count,
            quote.Rewards.Count,
            $"Vendored {eligible.Count} item(s) from '{tab.Name}' for {quote.Rewards.Count} reward stack(s).");
    }

    /// <summary>3. Inventory Sort: deterministic 12×5 2D bin-pack sort committed in one atomic batch.</summary>
    public InventorySortOutcome ExecuteInventorySort(Player player, InventorySortRequest _)
    {
        if (backend.HasActiveTradeOrSale(player))
        {
            return new InventorySortOutcome(false, 0, "Cannot sort inventory while a trade or vendor sale is open.");
        }

        IReadOnlyList<QolItemRecord> items = backend.GetMainInventory(player);
        if (items.Count == 0)
        {
            return new InventorySortOutcome(true, 0, "Inventory is empty.");
        }

        if (items.Any(i => i.IsOffered))
        {
            return new InventorySortOutcome(false, 0, "Cannot sort inventory while offered trade imprints are present.");
        }

        IReadOnlyList<(uint ItemId, byte X, byte Y)>? packed = PackGrid(items, StashQolProtocol.MainInventoryWidth, StashQolProtocol.MainInventoryHeight);
        if (packed is null)
        {
            return new InventorySortOutcome(false, 0, "Could not pack all items into the 12x5 inventory grid.");
        }

        int moved = 0;
        Dictionary<uint, QolItemRecord> byId = items.ToDictionary(i => i.Id);
        foreach ((uint id, byte x, byte y) in packed)
        {
            if (byId[id].X != x || byId[id].Y != y)
            {
                moved++;
            }
        }

        if (moved == 0)
        {
            return new InventorySortOutcome(true, 0, "Inventory is already sorted.");
        }

        if (!backend.CommitInventoryRepack(player, packed, out string error))
        {
            return new InventorySortOutcome(false, 0, $"Inventory sort failed: {error}");
        }

        return new InventorySortOutcome(true, moved, $"Sorted inventory ({moved} item(s) repositioned).");
    }

    /// <summary>Deterministic 2D grid bin-packer (area desc -> height desc -> width desc -> class -> base name -> rarity desc).</summary>
    public static IReadOnlyList<(uint ItemId, byte X, byte Y)>? PackGrid(
        IReadOnlyList<QolItemRecord> items,
        int gridWidth = StashQolProtocol.MainInventoryWidth,
        int gridHeight = StashQolProtocol.MainInventoryHeight)
    {
        List<QolItemRecord> ordered =
        [
            .. items
                .OrderByDescending(i => i.Width * i.Height)
                .ThenByDescending(i => i.Height)
                .ThenByDescending(i => i.Width)
                .ThenBy(i => i.ItemClass, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.BaseName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(i => (int)i.Rarity)
                .ThenByDescending(i => i.StackSize)
                .ThenBy(i => i.Id),
        ];

        bool[,] occupied = new bool[gridWidth, gridHeight];
        List<(uint ItemId, byte X, byte Y)> result = new(ordered.Count);

        foreach (QolItemRecord item in ordered)
        {
            int w = Math.Max(1, (int)item.Width);
            int h = Math.Max(1, (int)item.Height);
            bool placed = false;

            for (int x = 0; x <= gridWidth - w && !placed; x++)
            {
                for (int y = 0; y <= gridHeight - h && !placed; y++)
                {
                    if (!FitsAt(occupied, x, y, w, h))
                    {
                        continue;
                    }

                    Mark(occupied, x, y, w, h);
                    result.Add((item.Id, (byte)x, (byte)y));
                    placed = true;
                }
            }

            if (!placed)
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>4. Map Tier 3-to-1 Upgrade: group-0 normal maps only, skipping corrupted/mirrored/unique/blighted.</summary>
    public MapUpgradeOutcome ExecuteMapTierUpgrades(Player player, UpgradeMapTiersRequest request)
    {
        if (!backend.CanAccessPersonalStash(player))
        {
            return new MapUpgradeOutcome(false, 0, 0, "Open or stand at your personal stash first.");
        }

        IReadOnlyList<QolStashTab> tabs = backend.GetStashTabs(player);
        QolStashTab? mapParent = request.MapTabIndex >= 0
            ? tabs.FirstOrDefault(t => t.TabIndex == request.MapTabIndex && t.Kind == QolStashTabKind.Map && !t.IsSubTab)
            : tabs.FirstOrDefault(t => t.Kind == QolStashTabKind.Map && !t.IsSubTab && !t.IsHidden);
        if (mapParent is null)
        {
            return new MapUpgradeOutcome(false, 0, 0, "No Map Stash tab found.");
        }

        bool allowCorrupted = request.IncludeCorrupted || settings.UpgradeCorruptedMaps;
        List<QolStashTab> group0Children =
        [
            .. tabs.Where(t => t.ParentTabIndex == mapParent.TabIndex && t.IsSubTab && t.MapGroup == 0
                && (request.SpecificTier is null || t.MapTier == request.SpecificTier)),
        ];

        List<(int ChildTab, QolItemRecord Item)> candidates = [];
        foreach (QolStashTab child in group0Children)
        {
            foreach (QolItemRecord map in backend.GetStashTabItems(player, child.TabIndex))
            {
                if (map.Rarity == QolItemRarity.Unique || map.IsMirrored || map.IsBlightedMap)
                {
                    continue;
                }

                if (map.IsCorrupted && !allowCorrupted)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(map.MapUpgradeTargetMetadata) || map.MapTier is not int tier)
                {
                    continue;
                }

                if (request.SpecificTier is int onlyTier && tier != onlyTier)
                {
                    continue;
                }

                candidates.Add((child.TabIndex, map));
            }
        }

        List<(int SourceChildTab, uint ItemId)> consumed = [];
        List<(string TargetMetadata, string TargetName, int TargetTier, byte ItemLevel)> created = [];

        foreach (IGrouping<string, (int ChildTab, QolItemRecord Item)> group in candidates.GroupBy(c => c.Item.MetadataPath, StringComparer.OrdinalIgnoreCase))
        {
            List<(int ChildTab, QolItemRecord Item)> list = [.. group.OrderBy(c => c.Item.ItemLevel).ThenBy(c => c.Item.Id)];
            int triplets = list.Count / 3;
            for (int t = 0; t < triplets; t++)
            {
                (int ChildTab, QolItemRecord Item) a = list[t * 3];
                (int ChildTab, QolItemRecord Item) b = list[t * 3 + 1];
                (int ChildTab, QolItemRecord Item) c = list[t * 3 + 2];

                consumed.Add((a.ChildTab, a.Item.Id));
                consumed.Add((b.ChildTab, b.Item.Id));
                consumed.Add((c.ChildTab, c.Item.Id));

                byte minIlvl = Math.Min(a.Item.ItemLevel, Math.Min(b.Item.ItemLevel, c.Item.ItemLevel));
                int nextTier = (a.Item.MapTier ?? 1) + 1;
                created.Add((
                    a.Item.MapUpgradeTargetMetadata!,
                    a.Item.MapUpgradeTargetName ?? $"Tier {nextTier} Map",
                    nextTier,
                    minIlvl));
            }
        }

        if (created.Count == 0)
        {
            return new MapUpgradeOutcome(true, 0, 0, "No eligible 3-of-a-kind maps available to upgrade.");
        }

        if (!backend.CommitMapUpgrades(player, mapParent.TabIndex, consumed, created, out string error))
        {
            return new MapUpgradeOutcome(false, 0, 0, $"Map upgrade failed: {error}");
        }

        return new MapUpgradeOutcome(true, created.Count, consumed.Count, $"Upgraded {consumed.Count} maps into {created.Count} higher-tier map(s).");
    }

    /// <summary>5. Blight Oil Upgrade Max: 13-tier linear chain respecting input slots, special oils, and 5000 ceiling.</summary>
    public BlightOilUpgradeOutcome ExecuteBlightOilUpgrades(Player player, UpgradeBlightOilsRequest request)
    {
        if (!backend.CanAccessPersonalStash(player))
        {
            return new BlightOilUpgradeOutcome(false, 0, string.Empty, "Open or stand at your personal stash first.");
        }

        IReadOnlyList<QolStashTab> tabs = backend.GetStashTabs(player);
        QolStashTab? blightTab = request.BlightTabIndex >= 0
            ? tabs.FirstOrDefault(t => t.TabIndex == request.BlightTabIndex && t.Kind == QolStashTabKind.Blight)
            : tabs.FirstOrDefault(t => t.Kind == QolStashTabKind.Blight && !t.IsHidden);
        if (blightTab is null)
        {
            return new BlightOilUpgradeOutcome(false, 0, string.Empty, "No Blight Stash tab found.");
        }

        int stopIndex = StashQolProtocol.BlightOilTiers.Count - 1;
        if (!string.IsNullOrWhiteSpace(request.StopAtTier))
        {
            string wanted = request.StopAtTier.Trim();
            for (int i = 0; i < StashQolProtocol.BlightOilTiers.Count; i++)
            {
                if (StashQolProtocol.BlightOilTiers[i].Equals(wanted, StringComparison.OrdinalIgnoreCase)
                    || StashQolProtocol.BlightOilTiers[i].StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
                {
                    stopIndex = i;
                    break;
                }
            }
        }

        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (string tier in StashQolProtocol.BlightOilTiers)
        {
            counts[tier] = 0;
        }

        foreach (QolItemRecord item in backend.GetStashTabItems(player, blightTab.TabIndex))
        {
            if (item.IsInputSlot || !counts.ContainsKey(item.BaseName))
            {
                continue;
            }

            counts[item.BaseName] += item.StackSize;
        }

        int totalUpgrades = 0;
        string highestTier = string.Empty;

        for (int i = 0; i < stopIndex; i++)
        {
            string fromTier = StashQolProtocol.BlightOilTiers[i];
            string toTier = StashQolProtocol.BlightOilTiers[i + 1];

            int available = counts[fromTier];
            int destRoom = StashQolProtocol.BlightMaxStackSize - counts[toTier];
            int upgrades = Math.Min(available / 3, Math.Max(0, destRoom));
            if (upgrades <= 0)
            {
                continue;
            }

            counts[fromTier] -= upgrades * 3;
            counts[toTier] += upgrades;
            totalUpgrades += upgrades;
            highestTier = toTier;
        }

        if (totalUpgrades == 0)
        {
            return new BlightOilUpgradeOutcome(true, 0, string.Empty, "No Blight oils eligible to upgrade.");
        }

        Dictionary<string, ushort> finalCounts = counts.ToDictionary(
            kv => kv.Key,
            kv => (ushort)Math.Clamp(kv.Value, 0, StashQolProtocol.BlightMaxStackSize),
            StringComparer.OrdinalIgnoreCase);

        if (!backend.CommitBlightOilUpgrades(player, blightTab.TabIndex, finalCounts, out string error))
        {
            return new BlightOilUpgradeOutcome(false, 0, string.Empty, $"Blight oil upgrade failed: {error}");
        }

        return new BlightOilUpgradeOutcome(true, totalUpgrades, highestTier, $"Completed {totalUpgrades} Blight oil upgrade(s) (up to {highestTier}).");
    }

    /// <summary>6. Roll Until Regex Match: bounded loop with 50ms regex timeout and state guards.</summary>
    public RegexRollOutcome ExecuteRollUntilRegex(Player player, RollUntilRegexRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Pattern))
        {
            return new RegexRollOutcome(false, false, 0, "Regex pattern cannot be empty.");
        }

        Regex regex;
        try
        {
            RegexOptions opts = RegexOptions.CultureInvariant | (request.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            regex = new Regex(request.Pattern, opts, TimeSpan.FromMilliseconds(StashQolProtocol.RegexTimeoutMilliseconds));
        }
        catch (ArgumentException ex)
        {
            return new RegexRollOutcome(false, false, 0, $"Invalid regex pattern: {ex.Message}");
        }

        if (!backend.TryGetItem(player, request.TargetInventoryId, request.TargetItemId, out QolItemRecord target, out bool isWorn, out bool isPublic))
        {
            return new RegexRollOutcome(false, false, 0, "Target item could not be found.");
        }

        if (isWorn) return new RegexRollOutcome(false, false, 0, "Refused: cannot roll an equipped item.");
        if (isPublic) return new RegexRollOutcome(false, false, 0, "Refused: cannot roll an item in a public stash tab.");
        if (target.IsMirrored) return new RegexRollOutcome(false, false, 0, "Refused: mirrored items cannot be modified.");
        if (target.IsCorrupted) return new RegexRollOutcome(false, false, 0, "Refused: corrupted items cannot be rolled.");
        if (target.IsForeseeing) return new RegexRollOutcome(false, false, 0, "Refused: item has an active Hinekora's Lock foresight.");

        int hardCap = Math.Clamp(settings.MaxRegexRolls, 1, StashQolProtocol.MaxRegexRollsHardCap);
        int maxRolls = Math.Clamp(request.MaxRolls, 1, hardCap);
        int availableOrbs = backend.CountCurrency(player, request.CurrencyMetadataPath);
        if (availableOrbs <= 0)
        {
            return new RegexRollOutcome(false, false, 0, $"No currency '{request.CurrencyMetadataPath}' available.");
        }

        int budget = Math.Min(maxRolls, availableOrbs);
        QolItemRecord current = target;
        int rollsUsed = 0;
        bool matched = false;

        try
        {
            for (int i = 1; i <= budget; i++)
            {
                QolItemRecord? next = backend.SimulateCurrencyRoll(player, request.TargetInventoryId, current, request.CurrencyMetadataPath, i);
                if (next is null)
                {
                    break;
                }

                current = next;
                rollsUsed = i;

                if (MatchesItem(regex, current, request.MatchFullCard))
                {
                    matched = true;
                    break;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            if (rollsUsed > 0)
            {
                backend.CommitRegexRoll(player, request.TargetInventoryId, request.TargetItemId, request.CurrencyMetadataPath, rollsUsed, out _);
            }

            return new RegexRollOutcome(false, false, rollsUsed, $"Regex evaluation timed out after {rollsUsed} roll(s).");
        }

        if (rollsUsed == 0)
        {
            return new RegexRollOutcome(false, false, 0, "Currency could not be applied to the target item.");
        }

        if (!backend.CommitRegexRoll(player, request.TargetInventoryId, request.TargetItemId, request.CurrencyMetadataPath, rollsUsed, out string error))
        {
            return new RegexRollOutcome(false, false, 0, $"Failed to commit rolls: {error}");
        }

        string message = matched
            ? $"Matched regex on {current.BaseName} in {rollsUsed} roll(s)."
            : $"Stopped after {rollsUsed} roll(s) without a regex match.";
        return new RegexRollOutcome(true, matched, rollsUsed, message);
    }

    /// <summary>7. Ctrl+Shift+RMB Bulk Stack Use: self-use (Stacked Decks, Regret, Unmaking) and targeted currency.</summary>
    public async Task<BulkUseOutcome> ExecuteBulkUseAsync(Player player, BulkUseRequest request, CancellationToken cancellationToken = default)
    {
        int maxActions = Math.Clamp(
            request.MaxActions > 0 ? request.MaxActions : settings.BulkUseMaxActions,
            1,
            Math.Min(settings.BulkUseMaxActions, StashQolProtocol.MaxBulkUseHardCap));

        if (request.CursorSourceInventoryId is uint cursorInv &&
            request.CursorItemId is uint cursorItem &&
            !string.IsNullOrWhiteSpace(request.CursorMetadataPath))
        {
            BulkTargetedCurrencyResult targetResult = await backend.BulkApplyTargetedCurrencyAsync(
                player,
                cursorInv,
                cursorItem,
                request.CursorMetadataPath,
                request.HoveredInventoryId,
                request.HoveredItemId,
                maxActions,
                cancellationToken).ConfigureAwait(false);
            return targetResult.Success
                ? new BulkUseOutcome(true, targetResult.AppliedCount, $"Applied currency {targetResult.AppliedCount}x ({targetResult.StopReason}).")
                : new BulkUseOutcome(false, 0, targetResult.Error);
        }

        if (request.HoveredMetadataPath.Equals(StashQolProtocol.StackedDeckMetadata, StringComparison.OrdinalIgnoreCase))
        {
            BulkStackedDeckResult deckResult = await backend.BulkOpenStackedDecksAsync(
                player,
                request.HoveredInventoryId,
                request.HoveredItemId,
                maxActions,
                cancellationToken).ConfigureAwait(false);
            if (!deckResult.Success)
            {
                return new BulkUseOutcome(false, 0, deckResult.Error);
            }

            string suffix = deckResult.StoppedInventoryFull ? " (stopped: inventory full)." : ".";
            return new BulkUseOutcome(true, deckResult.OpenedCount, $"Opened {deckResult.OpenedCount} Stacked Deck(s){suffix}");
        }

        bool isRegret = request.HoveredMetadataPath.Equals(StashQolProtocol.OrbOfRegretMetadata, StringComparison.OrdinalIgnoreCase);
        bool isUnmaking = request.HoveredMetadataPath.Equals(StashQolProtocol.OrbOfUnmakingMetadata, StringComparison.OrdinalIgnoreCase);
        if (isRegret || isUnmaking)
        {
            BulkRefundOrbResult refundResult = await backend.BulkUseRefundOrbAsync(
                player,
                request.HoveredInventoryId,
                request.HoveredItemId,
                isAtlasUnmaking: isUnmaking,
                maxActions,
                cancellationToken).ConfigureAwait(false);
            if (!refundResult.Success)
            {
                return new BulkUseOutcome(false, 0, refundResult.Error);
            }

            string label = isUnmaking ? "Atlas respec" : "passive refund";
            return new BulkUseOutcome(true, refundResult.UsedCount, $"Used {refundResult.UsedCount} orb(s); {refundResult.NewBalance} {label} point(s) available.");
        }

        return new BulkUseOutcome(false, 0, $"Item '{request.HoveredMetadataPath}' does not support bulk right-click use.");
    }

    /// <summary>8a. Parses and stores a PoB passive plan (Base64/zlib, raw XML, or node ID list) and optionally allocates immediately.</summary>
    public async Task<PobApplyOutcome> ImportAndApplyPobPlanAsync(Player player, PobImportRequest request)
    {
        bool autoApply = request.AutoApplyOnLevelUp && settings.PobAutoApplyOnLevelUp;
        if (!TryParsePobPlan(request.Payload, autoApply, out QolPobPlan? plan, out string parseError))
        {
            return new PobApplyOutcome(false, [], 0, $"Invalid PoB plan: {parseError}");
        }

        _pobPlans[LocalExileStashQolBackend.ConnectionKeyOf(player)] = plan!;
        if (!request.ApplyImmediately)
        {
            return new PobApplyOutcome(true, [], plan!.Nodes.Count, $"Imported PoB plan ({plan.Nodes.Count} nodes; auto-apply={(plan.AutoApplyOnLevelUp ? "ON" : "OFF")}).");
        }

        return await ApplyPlannedPassivesAsync(player, "PoB import").ConfigureAwait(false);
    }

    /// <summary>8b. Hook invoked on <c>GameEvents.LevelUp</c> to auto-allocate connected frontier nodes.</summary>
    public async Task<PobApplyOutcome> OnLevelUpAsync(Player player, int previousLevel, int newLevel)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        if (newLevel <= previousLevel
            || !_pobPlans.TryGetValue(key, out QolPobPlan? plan)
            || !plan.AutoApplyOnLevelUp)
        {
            return new PobApplyOutcome(true, [], 0, string.Empty);
        }

        return await ApplyPlannedPassivesAsync(player, $"PoB level {newLevel}").ConfigureAwait(false);
    }

    /// <summary>Allocates connected planned nodes along the passive frontier, isolating mastery-effect nodes into separate calls.</summary>
    public async Task<PobApplyOutcome> ApplyPlannedPassivesAsync(Player player, string reason)
    {
        string key = LocalExileStashQolBackend.ConnectionKeyOf(player);
        if (!_pobPlans.TryGetValue(key, out QolPobPlan? plan))
        {
            return new PobApplyOutcome(false, [], 0, "No PoB passive plan imported.");
        }

        QolPassiveTreeState? tree = backend.GetPassiveTreeState(player);
        if (tree is null)
        {
            return new PobApplyOutcome(false, [], plan.Nodes.Count, "Passive tree state unavailable.");
        }

        HashSet<ushort> allocated = [.. tree.AllocatedNodes];
        List<ushort> remaining = [.. plan.Nodes.Where(n => !allocated.Contains(n))];
        int unspent = tree.UnspentPoints;
        List<ushort> newlyAllocated = [];
        List<ushort> batch = [];

        while (unspent > 0 && remaining.Count > 0)
        {
            int nextIndex = FindNextFrontierIndex(remaining, tree.ClassStartNode, allocated, tree.Adjacency);
            if (nextIndex < 0)
            {
                break;
            }

            ushort node = remaining[nextIndex];
            remaining.RemoveAt(nextIndex);

            if (plan.MasteryEffects.TryGetValue(node, out ushort masteryEffect))
            {
                if (batch.Count > 0)
                {
                    string? batchErr = await backend.AllocatePassivesAsync(player, [.. batch], null, reason).ConfigureAwait(false);
                    if (batchErr is not null)
                    {
                        return new PobApplyOutcome(newlyAllocated.Count > 0, newlyAllocated, remaining.Count + 1, $"Stopped allocating passives: {batchErr}");
                    }

                    newlyAllocated.AddRange(batch);
                    batch.Clear();
                }

                string? masteryErr = await backend.AllocatePassivesAsync(player, [node], masteryEffect, reason).ConfigureAwait(false);
                if (masteryErr is not null)
                {
                    return new PobApplyOutcome(newlyAllocated.Count > 0, newlyAllocated, remaining.Count + 1, $"Stopped allocating mastery {node}: {masteryErr}");
                }

                allocated.Add(node);
                newlyAllocated.Add(node);
                unspent--;
            }
            else
            {
                allocated.Add(node);
                batch.Add(node);
                unspent--;
            }
        }

        if (batch.Count > 0)
        {
            string? batchErr = await backend.AllocatePassivesAsync(player, [.. batch], null, reason).ConfigureAwait(false);
            if (batchErr is not null)
            {
                return new PobApplyOutcome(newlyAllocated.Count > 0, newlyAllocated, remaining.Count + batch.Count, $"Stopped allocating passives: {batchErr}");
            }

            newlyAllocated.AddRange(batch);
        }

        string msg = newlyAllocated.Count > 0
            ? $"Allocated {newlyAllocated.Count} passive node(s) ({remaining.Count} remaining in PoB plan)."
            : $"PoB plan ready ({remaining.Count} node(s) remaining; no allocatable frontier points right now).";
        return new PobApplyOutcome(true, newlyAllocated, remaining.Count, msg);
    }

    public static bool TryParsePobPlan(string? payload, bool autoApplyOnLevelUp, out QolPobPlan? plan, out string error)
    {
        plan = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "Payload is empty.";
            return false;
        }

        string trimmed = payload.Trim();

        string? xmlText = trimmed.StartsWith('<') ? trimmed : TryDecodeZlibBase64Xml(trimmed);
        if (xmlText is not null)
        {
            return TryParsePobXml(xmlText, autoApplyOnLevelUp, out plan, out error);
        }

        List<ushort> nodes = [];
        Dictionary<ushort, ushort> masteries = [];
        HashSet<ushort> seen = [];

        foreach (string token in trimmed.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = token.IndexOf(':');
            string nodePart = colon >= 0 ? token[..colon] : token;
            if (!ushort.TryParse(nodePart, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort nodeId) || nodeId == 0)
            {
                error = $"Unrecognized passive node token '{token}'.";
                return false;
            }

            if (seen.Add(nodeId))
            {
                nodes.Add(nodeId);
            }

            if (colon >= 0)
            {
                string effPart = token[(colon + 1)..];
                if (!ushort.TryParse(effPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort effectId))
                {
                    error = $"Invalid mastery effect '{effPart}' for node {nodeId}.";
                    return false;
                }

                masteries[nodeId] = effectId;
            }
        }

        if (nodes.Count == 0)
        {
            error = "No passive nodes found.";
            return false;
        }

        plan = new QolPobPlan(nodes, masteries, autoApplyOnLevelUp);
        return true;
    }

    private static bool TryParsePobXml(string xmlText, bool autoApplyOnLevelUp, out QolPobPlan? plan, out string error)
    {
        plan = null;
        error = string.Empty;
        try
        {
            XDocument doc = XDocument.Parse(xmlText);
            XElement? spec = doc.Descendants("Spec").FirstOrDefault();
            if (spec is null)
            {
                error = "XML does not contain a <Spec> element.";
                return false;
            }

            string nodesAttr = spec.Attribute("nodes")?.Value ?? string.Empty;
            List<ushort> nodes = [];
            HashSet<ushort> seen = [];
            foreach (string token in nodesAttr.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ushort.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort id) && id > 0 && seen.Add(id))
                {
                    nodes.Add(id);
                }
            }

            if (nodes.Count == 0)
            {
                error = "<Spec nodes=\"...\"> contains no valid passive node IDs.";
                return false;
            }

            Dictionary<ushort, ushort> masteries = [];
            string masteryAttr = spec.Attribute("masteryEffects")?.Value ?? string.Empty;
            foreach (Match m in Regex.Matches(masteryAttr, @"\{(\d+),(\d+)\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
            {
                if (ushort.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort nodeId)
                    && ushort.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort effectId))
                {
                    masteries[nodeId] = effectId;
                }
            }

            plan = new QolPobPlan(nodes, masteries, autoApplyOnLevelUp);
            return true;
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException or RegexMatchTimeoutException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? TryDecodeZlibBase64Xml(string encoded)
    {
        try
        {
            string b64 = encoded.Replace('-', '+').Replace('_', '/');
            int pad = b64.Length % 4;
            if (pad != 0)
            {
                b64 += new string('=', 4 - pad);
            }

            byte[] compressed = Convert.FromBase64String(b64);
            if (compressed.Length < 4 || compressed.Length > 2 * 1024 * 1024)
            {
                return null;
            }

            using MemoryStream input = new(compressed);
            using ZLibStream zlib = new(input, CompressionMode.Decompress);
            using MemoryStream output = new();
            byte[] buffer = new byte[4096];
            int total = 0;
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > 4 * 1024 * 1024)
                {
                    return null;
                }

                output.Write(buffer, 0, read);
            }

            string text = Encoding.UTF8.GetString(output.ToArray()).Trim();
            return text.StartsWith('<') ? text : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static int FindNextFrontierIndex(
        List<ushort> remaining,
        ushort classStart,
        HashSet<ushort> allocated,
        IReadOnlyDictionary<ushort, IReadOnlyList<ushort>> adjacency)
    {
        for (int i = 0; i < remaining.Count; i++)
        {
            ushort candidate = remaining[i];
            if (candidate == classStart)
            {
                return i;
            }

            if (adjacency.TryGetValue(classStart, out IReadOnlyList<ushort>? startAdj) && startAdj.Contains(candidate))
            {
                return i;
            }

            foreach (ushort alloc in allocated)
            {
                if (adjacency.TryGetValue(alloc, out IReadOnlyList<ushort>? adj) && adj.Contains(candidate))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool IsValidDepositTarget(IReadOnlyList<QolStashTab> tabs, int tabIndex)
    {
        QolStashTab? tab = tabs.FirstOrDefault(t => t.TabIndex == tabIndex);
        return tab is not null && !tab.IsHidden && !tab.IsPublic && !tab.IsSubTab && tab.Kind != QolStashTabKind.Folder;
    }

    private static bool FitsAt(bool[,] occupied, int x, int y, int width, int height)
    {
        for (int cx = x; cx < x + width; cx++)
        {
            for (int cy = y; cy < y + height; cy++)
            {
                if (occupied[cx, cy])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void Mark(bool[,] occupied, int x, int y, int width, int height)
    {
        for (int cx = x; cx < x + width; cx++)
        {
            for (int cy = y; cy < y + height; cy++)
            {
                occupied[cx, cy] = true;
            }
        }
    }

    private static bool MatchesItem(Regex regex, QolItemRecord item, bool matchFullCard)
    {
        if (matchFullCard)
        {
            string card = string.Join('\n', new[] { item.BaseName }.Concat(item.ModLines));
            return regex.IsMatch(card);
        }

        foreach (string line in item.ModLines)
        {
            if (regex.IsMatch(line))
            {
                return true;
            }
        }

        return false;
    }
}
