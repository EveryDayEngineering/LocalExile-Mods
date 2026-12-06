using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SiphonOrb;

internal sealed record ItemLocation(
    int? Tab,
    byte Row,
    uint InventoryId,
    uint ItemId,
    InventoryItem InventoryItem,
    Item Item,
    bool IsWorn);

internal sealed record AffixSnapshot(
    int Index,
    string ModId,
    string DisplayName,
    string StatText,
    bool IsPrefix,
    bool IsSuffix,
    string Group,
    int Tier,
    IReadOnlyList<int> RolledValues,
    ushort ModHash16,
    bool IsFractured,
    bool IsCrafted)
{
    public string SlotTag => IsPrefix ? "Prefix" : IsSuffix ? "Suffix" : "Mod";
}

internal sealed record ItemAffixView(
    uint InventoryId,
    uint ItemId,
    string ItemName,
    string BaseType,
    ItemRarity Rarity,
    string ItemClass,
    int ItemLevel,
    bool IsCorrupted,
    bool IsMirrored,
    bool IsIdentified,
    int MaxPrefixes,
    int MaxSuffixes,
    IReadOnlyList<AffixSnapshot> Affixes);

internal sealed record StoredAffix(
    string ModId,
    IReadOnlyList<int> RolledValues,
    string DisplayText,
    bool IsPrefix,
    bool IsSuffix,
    string Group,
    ushort ModHash16,
    string DisplayName,
    int Tier,
    bool IsCrafted)
{
    public string SlotTag => IsPrefix ? "Prefix" : IsSuffix ? "Suffix" : "Mod";

    public SiphonStoredAffixDto ToDto() => new(
        ModId: ModId,
        DisplayName: DisplayName,
        StatText: DisplayText,
        IsPrefix: IsPrefix,
        IsSuffix: IsSuffix,
        Group: Group,
        Tier: Tier,
        RolledValues: [.. RolledValues]);
}

internal sealed record StealCommitResult(
    bool Success,
    string? Error,
    StoredAffix? StolenAffix = null,
    uint CreatedChargedItemId = 0);

internal sealed record ImbueCommitResult(
    bool Success,
    string? Error,
    AffixSnapshot? ReplacedAffix = null,
    StoredAffix? AppliedAffix = null);

/// <summary>
/// Strongly-typed LocalExile Gateway item inspection, stat formatting, affix validation, and atomic
/// inventory/stash transactions for Orb of Siphoning (zero reflection, zero external dependencies).
/// </summary>
internal sealed class SiphonAffixService
{
    private const byte StashInventoryRow = 26;

    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?::([^}]+))?\}", RegexOptions.Compiled);
    private static readonly Regex TierSuffixRegex = new(@"(\d+)$", RegexOptions.Compiled);
    private static readonly ConditionalWeakTable<ItemRolls, WordLookup> WordLookupCache = new();

    private readonly StatDescriptions? _statDescriptions;

    public SiphonAffixService(StatDescriptions? statDescriptions)
    {
        _statDescriptions = statDescriptions;
    }

    public static (int MaxPrefixes, int MaxSuffixes) GetAffixCaps(ItemRarity rarity, string itemClass)
    {
        if (rarity == ItemRarity.Magic)
            return (1, 1);

        if (rarity == ItemRarity.Rare)
        {
            bool smallClass = itemClass is "Jewel" or "AbyssJewel" or "AtlasRelic";
            return smallClass ? (2, 2) : (3, 3);
        }

        return (0, 0);
    }

    public static bool IsWornRow(byte row) =>
        row == PlayerInventories.PassiveJewels
        || row is >= PlayerInventories.BodyArmour and <= PlayerInventories.Flask
        || row is 54 or 78 or PlayerInventories.Ring3;

    public static PlayerInventories.Shape? ShapeOf(ItemCatalog catalog, Item item)
    {
        if (catalog.ByHash(item.TypeHash) is not { } t)
            return null;

        Func<Item>? fullStack = t.BecomesWhenFull && catalog.Row(t.FullStackRow) is { Supported: true } full
            ? () => ItemCatalog.Create(full)
            : null;
        return new PlayerInventories.Shape(t.Width, t.Height, t.Class, Math.Max((ushort)1, t.MaxStack), fullStack, t.IsFossil);
    }

    public static (uint InventoryId, uint ItemId)? LocateCurrencyStack(
        PlayerInventories inventories,
        AccountStash? stash,
        uint typeHash)
    {
        foreach (InventoryItem invItem in inventories.Items(PlayerInventories.MainInventory))
        {
            if (invItem.Item.TypeHash == typeHash && invItem.Item.StackSize > 0)
            {
                return (PlayerInventories.InventoryId(PlayerInventories.MainInventory), invItem.Id);
            }
        }

        if (stash is null)
            return null;

        int tabCount = stash.Count;
        for (int tab = 0; tab < tabCount; tab++)
        {
            if (stash.IsPublic(tab))
                continue;

            var (_, items) = stash.Inventory(tab);
            foreach (InventoryItem invItem in items)
            {
                if (invItem.Item.TypeHash == typeHash && invItem.Item.StackSize > 0)
                {
                    return (stash.InventoryOf(tab), invItem.Id);
                }
            }
        }

        return null;
    }

    public static ItemLocation? LocateItem(
        PlayerInventories inventories,
        AccountStash? stash,
        uint inventoryId,
        uint itemId)
    {
        if (stash is not null && stash.TabOf(inventoryId) is int tab && tab >= 0)
        {
            var (_, items) = stash.Inventory(tab);
            foreach (InventoryItem invItem in items)
            {
                if (invItem.Id == itemId)
                {
                    return new ItemLocation(tab, StashInventoryRow, inventoryId, itemId, invItem, invItem.Item, IsWorn: false);
                }
            }

            return null;
        }

        if (inventories.RowOf(itemId) is byte row)
        {
            uint resolvedInvId = PlayerInventories.InventoryId(row);
            foreach (InventoryItem invItem in inventories.Items(row))
            {
                if (invItem.Id == itemId)
                {
                    return new ItemLocation(null, row, resolvedInvId, itemId, invItem, invItem.Item, IsWornRow(row));
                }
            }
        }

        return null;
    }

    public ItemAffixView InspectItem(
        uint inventoryId,
        uint itemId,
        Item item,
        ItemCatalog catalog,
        ItemRolls? itemRolls)
    {
        ItemCatalog.BaseType? baseType = catalog.ByHash(item.TypeHash);
        string baseName = baseType?.Name ?? $"Item 0x{item.TypeHash:X8}";
        string itemClass = baseType?.Class ?? string.Empty;
        var (maxP, maxS) = GetAffixCaps(item.Rarity, itemClass);

        var affixes = new List<AffixSnapshot>();
        int explicitIdx = 0;
        foreach (ItemMod mod in item.Mods)
        {
            if (mod.Section != ModSection.Explicit)
                continue;

            int[] values = [.. mod.Values];
            (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, int tier, bool isCrafted) =
                DescribeMod(catalog.Mods, mod.Hash, values);

            affixes.Add(new AffixSnapshot(
                Index: explicitIdx,
                ModId: modId,
                DisplayName: displayName,
                StatText: statText,
                IsPrefix: isPrefix,
                IsSuffix: isSuffix,
                Group: group,
                Tier: tier,
                RolledValues: values,
                ModHash16: mod.Hash,
                IsFractured: explicitIdx < item.FracturedCount,
                IsCrafted: isCrafted));
            explicitIdx++;
        }

        string displayNameResolved = ResolveDisplayName(item, baseName, affixes, itemRolls);
        return new ItemAffixView(
            InventoryId: inventoryId,
            ItemId: itemId,
            ItemName: displayNameResolved,
            BaseType: baseName,
            Rarity: item.Rarity,
            ItemClass: itemClass,
            ItemLevel: item.ItemLevel,
            IsCorrupted: item.Corrupted,
            IsMirrored: item.Mirrored,
            IsIdentified: item.Identified,
            MaxPrefixes: maxP,
            MaxSuffixes: maxS,
            Affixes: affixes);
    }

    public StoredAffix? ReadStoredAffix(Item chargedOrb, ItemCatalog catalog)
    {
        ItemMod? chosen = null;
        int bestPriority = int.MaxValue;
        foreach (ItemMod mod in chargedOrb.Mods)
        {
            int priority = mod.Section switch
            {
                ModSection.Enchant => 0,
                ModSection.Implicit => 1,
                ModSection.Explicit => 2,
                _ => 99,
            };

            if (priority < bestPriority)
            {
                bestPriority = priority;
                chosen = mod;
            }
        }

        if (chosen is null || bestPriority >= 99)
            return null;

        int[] values = [.. chosen.Values];
        (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, int tier, bool isCrafted) =
            DescribeMod(catalog.Mods, chosen.Hash, values);

        return new StoredAffix(
            ModId: modId,
            RolledValues: values,
            DisplayText: statText,
            IsPrefix: isPrefix,
            IsSuffix: isSuffix,
            Group: group,
            ModHash16: chosen.Hash,
            DisplayName: displayName,
            Tier: tier,
            IsCrafted: isCrafted);
    }

    public static string? ValidateStealTarget(ItemAffixView view)
    {
        if (view.IsCorrupted)
            return "Target item is corrupted and cannot be modified.";
        if (view.IsMirrored)
            return "Target item is mirrored and cannot be modified.";
        if (!view.IsIdentified)
            return "Target item must be identified before siphoning modifiers.";
        if (view.Rarity is not (ItemRarity.Magic or ItemRarity.Rare))
            return "Only Magic or Rare items can be siphoned.";
        if (view.Affixes.Count == 0)
            return "Target item has no explicit modifiers to siphon.";
        if (view.Affixes.All(a => a.IsFractured))
            return "All explicit modifiers on this item are fractured and cannot be siphoned.";
        return null;
    }

    public static (bool Allowed, string? Reason) CanReplaceAffix(
        ItemAffixView targetView,
        int replaceIndex,
        StoredAffix stored,
        bool allowCrossSlotReplacement)
    {
        if (targetView.IsCorrupted)
            return (false, "Target item is corrupted.");
        if (targetView.IsMirrored)
            return (false, "Target item is mirrored.");
        if (!targetView.IsIdentified)
            return (false, "Target item must be identified.");
        if (targetView.Rarity is not (ItemRarity.Magic or ItemRarity.Rare))
            return (false, "Only Magic or Rare items can be imbued.");
        if (replaceIndex < 0 || replaceIndex >= targetView.Affixes.Count)
            return (false, "Selected modifier index is out of range.");

        AffixSnapshot targetAffix = targetView.Affixes[replaceIndex];
        if (targetAffix.IsFractured)
            return (false, "Fractured modifiers cannot be replaced.");

        if (!allowCrossSlotReplacement)
        {
            if (stored.IsPrefix && !targetAffix.IsPrefix)
                return (false, "Cross-slot replacement is disabled: a Prefix can only replace a Prefix.");
            if (stored.IsSuffix && !targetAffix.IsSuffix)
                return (false, "Cross-slot replacement is disabled: a Suffix can only replace a Suffix.");
        }

        int prefixesAfter = 0;
        int suffixesAfter = 0;
        for (int i = 0; i < targetView.Affixes.Count; i++)
        {
            if (i == replaceIndex)
                continue;

            AffixSnapshot remaining = targetView.Affixes[i];
            if (remaining.IsPrefix) prefixesAfter++;
            if (remaining.IsSuffix) suffixesAfter++;

            if (!string.IsNullOrWhiteSpace(stored.Group)
                && string.Equals(remaining.Group, stored.Group, StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Item already has another modifier in group '{stored.Group}'.");
            }

            if (string.Equals(remaining.ModId, stored.ModId, StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Item already has modifier '{stored.ModId}'.");
            }
        }

        if (stored.IsPrefix) prefixesAfter++;
        if (stored.IsSuffix) suffixesAfter++;

        if (prefixesAfter > targetView.MaxPrefixes)
            return (false, $"Cannot replace a Suffix with a Prefix when Prefixes are already full ({targetView.MaxPrefixes}/{targetView.MaxPrefixes}).");
        if (suffixesAfter > targetView.MaxSuffixes)
            return (false, $"Cannot replace a Prefix with a Suffix when Suffixes are already full ({targetView.MaxSuffixes}/{targetView.MaxSuffixes}).");

        return (true, null);
    }

    public static async Task<(bool Success, string Message)> GrantEmptyOrbsAsync(Player player, ushort count)
    {
        ItemCatalog catalog = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        ItemCatalog.BaseType? baseType = catalog.ByHash(SiphonProtocol.EmptyOrbTypeHash);
        if (baseType is null)
            return (false, $"{SiphonProtocol.EmptyOrbDisplayName} is not registered in the live item catalog.");

        ushort clamped = Math.Clamp(count, (ushort)1, SiphonProtocol.EmptyOrbMaxStack);
        Item template = ItemCatalog.Create(baseType) with { Identified = true, StackSize = clamped };

        var removedIds = new List<uint>();
        var newlyAddedIds = new HashSet<uint>();
        var addedItems = new List<InventoryItem>();
        int remaining = clamped;

        RunAtomically(() =>
        {
            while (remaining > 0)
            {
                ushort chunk = (ushort)Math.Min(remaining, SiphonProtocol.EmptyOrbMaxStack);
                PlayerInventories.Stacking stacking = inventories.AddStacked(
                    PlayerInventories.MainInventory,
                    template with { StackSize = chunk },
                    item => ShapeOf(catalog, item));

                int grantedThisChunk = chunk - stacking.Left;
                remaining -= grantedThisChunk;
                if (!stacking.Any || grantedThisChunk == 0)
                    break;

                foreach (InventoryItem changed in stacking.Changed)
                {
                    if (!newlyAddedIds.Contains(changed.Id) && !removedIds.Contains(changed.Id))
                        removedIds.Add(changed.Id);
                    addedItems.RemoveAll(existing => existing.Id == changed.Id);
                    addedItems.Add(changed);
                }

                foreach (InventoryItem added in stacking.Added)
                {
                    newlyAddedIds.Add(added.Id);
                    addedItems.Add(added);
                }
            }
        });

        int granted = clamped - remaining;
        if (granted == 0)
            return (false, $"No free space in main inventory for {SiphonProtocol.EmptyOrbDisplayName}.");

        await SendInventoryDiffsAsync(
            player,
            inventories,
            stash: null,
            [(null, PlayerInventories.MainInventory, removedIds, addedItems)],
            $"siphon-orb grant {granted}x").ConfigureAwait(false);

        return (true, $"Granted {granted}x {SiphonProtocol.EmptyOrbDisplayName} to your inventory.");
    }

    public async Task<StealCommitResult> CommitStealAsync(
        Player player,
        uint currencyInventoryId,
        uint currencyItemId,
        uint targetInventoryId,
        uint targetItemId,
        int affixIndex)
    {
        ItemCatalog catalog = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        AccountStash stash = Game.StashOf(player);

        ItemLocation? usedLoc = LocateItem(inventories, stash, currencyInventoryId, currencyItemId);
        ItemLocation? targetLoc = LocateItem(inventories, stash, targetInventoryId, targetItemId);
        if (usedLoc is null || usedLoc.Item.TypeHash != SiphonProtocol.EmptyOrbTypeHash || usedLoc.Item.StackSize < 1)
            return new StealCommitResult(false, "Orb of Siphoning is no longer in your inventory.");
        if (targetLoc is null)
            return new StealCommitResult(false, "Target item could not be located.");
        if (usedLoc.Tab == targetLoc.Tab && usedLoc.Row == targetLoc.Row && usedLoc.ItemId == targetLoc.ItemId)
            return new StealCommitResult(false, "Currency item and target item cannot be the same item.");
        if (targetLoc.IsWorn)
            return new StealCommitResult(false, "Unequip the target item before siphoning.");

        ItemAffixView view = InspectItem(targetInventoryId, targetItemId, targetLoc.Item, catalog, Game.RollsFor(player));
        if (ValidateStealTarget(view) is { } targetError)
            return new StealCommitResult(false, targetError);
        if (affixIndex < 0 || affixIndex >= view.Affixes.Count)
            return new StealCommitResult(false, $"Selected modifier index {affixIndex} is out of range.");

        AffixSnapshot chosen = view.Affixes[affixIndex];
        if (chosen.IsFractured)
            return new StealCommitResult(false, "Fractured modifiers cannot be siphoned.");

        ItemCatalog.BaseType? chargedBase = catalog.ByHash(SiphonProtocol.ChargedOrbTypeHash);
        if (chargedBase is null)
            return new StealCommitResult(false, $"{SiphonProtocol.ChargedOrbDisplayName} is not registered in the live item catalog.");

        bool orbVacatesMain = usedLoc.Tab is null && usedLoc.Row == PlayerInventories.MainInventory && usedLoc.Item.StackSize <= 1;
        if (!orbVacatesMain && inventories.FreeCell(PlayerInventories.MainInventory, 1, 1, item => ShapeOf(catalog, item)) is null)
            return new StealCommitResult(false, $"Need at least 1 free inventory cell for {SiphonProtocol.ChargedOrbDisplayName}.");

        if (!TryBuildWithoutExplicitMod(targetLoc.Item, affixIndex, out Item? updatedSource, out ushort stolenHash, out int[] stolenValues)
            || updatedSource is null)
            return new StealCommitResult(false, "Could not locate selected explicit modifier on source item.");

        Item chargedOrb = ItemCatalog.Create(chargedBase) with
        {
            Rarity = ItemRarity.Normal,
            Identified = true,
            ItemLevel = 1,
            RequiredLevel = 0,
            StackSize = 1,
            Mods = [new ItemMod(ModSection.Enchant, stolenHash, stolenValues)],
        };

        InventoryItem? usedLeft = null;
        InventoryItem? changedTarget = null;
        InventoryItem? addedCharged = null;
        bool txOk = false;

        RunAtomically(() =>
        {
            (bool consumed, InventoryItem? left) = ConsumeOneAtLocation(inventories, stash, usedLoc);
            if (!consumed)
                return;

            InventoryItem? updatedTargetInv = ChangeItemAtLocation(inventories, stash, targetLoc, updatedSource);
            if (updatedTargetInv is null)
                return;

            (byte X, byte Y)? freeCell = inventories.FreeCell(PlayerInventories.MainInventory, 1, 1, item => ShapeOf(catalog, item));
            if (freeCell is null)
                throw new InvalidOperationException($"No free cell for {SiphonProtocol.ChargedOrbDisplayName}.");

            InventoryItem placed = inventories.Add(PlayerInventories.MainInventory, freeCell.Value.X, freeCell.Value.Y, chargedOrb);
            usedLeft = left;
            changedTarget = updatedTargetInv;
            addedCharged = placed;
            txOk = true;
        });

        if (!txOk || changedTarget is null || addedCharged is null)
            return new StealCommitResult(false, "Failed to commit siphon transaction (item moved or inventory full).");

        var changes = new List<(int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)>
        {
            (usedLoc.Tab, usedLoc.Row, [usedLoc.ItemId], usedLeft is not null ? [usedLeft] : []),
            (targetLoc.Tab, targetLoc.Row, [targetLoc.ItemId], [changedTarget]),
            (null, PlayerInventories.MainInventory, [], [addedCharged]),
        };

        await SendInventoryDiffsAsync(player, inventories, stash, changes, "siphon-orb steal").ConfigureAwait(false);
        await Program.Send(
            player,
            InstanceItems.ItemUsed(usedLoc.Item.TypeHash, currencyInventoryId, currencyItemId),
            "0x0263 siphon-orb empty used").ConfigureAwait(false);

        var stolen = new StoredAffix(
            ModId: chosen.ModId,
            RolledValues: [.. chosen.RolledValues],
            DisplayText: chosen.StatText,
            IsPrefix: chosen.IsPrefix,
            IsSuffix: chosen.IsSuffix,
            Group: chosen.Group,
            ModHash16: stolenHash,
            DisplayName: chosen.DisplayName,
            Tier: chosen.Tier,
            IsCrafted: chosen.IsCrafted);

        return new StealCommitResult(true, null, stolen, addedCharged.Id);
    }

    public async Task<ImbueCommitResult> CommitImbueAsync(
        Player player,
        uint currencyInventoryId,
        uint currencyItemId,
        uint targetInventoryId,
        uint targetItemId,
        int replaceIndex,
        SiphonSettings settings)
    {
        ItemCatalog catalog = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        AccountStash stash = Game.StashOf(player);

        ItemLocation? usedLoc = LocateItem(inventories, stash, currencyInventoryId, currencyItemId);
        ItemLocation? targetLoc = LocateItem(inventories, stash, targetInventoryId, targetItemId);
        if (usedLoc is null || usedLoc.Item.TypeHash != SiphonProtocol.ChargedOrbTypeHash || usedLoc.Item.StackSize < 1)
            return new ImbueCommitResult(false, "Charged Orb of Siphoning is no longer in your inventory.");
        if (targetLoc is null)
            return new ImbueCommitResult(false, "Destination item could not be located.");
        if (usedLoc.Tab == targetLoc.Tab && usedLoc.Row == targetLoc.Row && usedLoc.ItemId == targetLoc.ItemId)
            return new ImbueCommitResult(false, "Currency item and target item cannot be the same item.");
        if (targetLoc.IsWorn)
            return new ImbueCommitResult(false, "Unequip the destination item before imbuing.");

        StoredAffix? stored = ReadStoredAffix(usedLoc.Item, catalog);
        if (stored is null || stored.ModHash16 == 0)
            return new ImbueCommitResult(false, "Charged Orb of Siphoning has no stored modifier.");

        ItemAffixView view = InspectItem(targetInventoryId, targetItemId, targetLoc.Item, catalog, Game.RollsFor(player));
        (bool allowed, string? reason) = CanReplaceAffix(view, replaceIndex, stored, settings.AllowCrossSlotReplacement);
        if (!allowed)
            return new ImbueCommitResult(false, reason ?? "Selected modifier cannot be replaced.");

        AffixSnapshot replacedSnapshot = view.Affixes[replaceIndex];
        int[] appliedValues = settings.PreserveExactRolledValues
            ? [.. stored.RolledValues]
            : RerollValues(catalog.Mods, stored.ModHash16, stored.RolledValues);

        var replacementMod = new ItemMod(ModSection.Explicit, stored.ModHash16, appliedValues);
        if (!TryBuildWithReplacedExplicitMod(targetLoc.Item, replaceIndex, replacementMod, out Item? updatedTarget)
            || updatedTarget is null)
            return new ImbueCommitResult(false, "Could not locate target explicit modifier.");

        InventoryItem? usedLeft = null;
        InventoryItem? changedTarget = null;
        bool txOk = false;

        RunAtomically(() =>
        {
            (bool consumed, InventoryItem? left) = ConsumeOneAtLocation(inventories, stash, usedLoc);
            if (!consumed)
                return;

            InventoryItem? updatedTargetInv = ChangeItemAtLocation(inventories, stash, targetLoc, updatedTarget);
            if (updatedTargetInv is null)
                return;

            usedLeft = left;
            changedTarget = updatedTargetInv;
            txOk = true;
        });

        if (!txOk || changedTarget is null)
            return new ImbueCommitResult(false, "Failed to commit imbue transaction.");

        var changes = new List<(int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)>
        {
            (usedLoc.Tab, usedLoc.Row, [usedLoc.ItemId], usedLeft is not null ? [usedLeft] : []),
            (targetLoc.Tab, targetLoc.Row, [targetLoc.ItemId], [changedTarget]),
        };

        await SendInventoryDiffsAsync(player, inventories, stash, changes, "siphon-orb imbue").ConfigureAwait(false);
        await Program.Send(
            player,
            InstanceItems.ItemUsed(usedLoc.Item.TypeHash, currencyInventoryId, currencyItemId),
            "0x0263 siphon-orb charged used").ConfigureAwait(false);

        StoredAffix applied = settings.PreserveExactRolledValues
            ? stored
            : RebuildStoredAffixForValues(catalog.Mods, stored, appliedValues);

        return new ImbueCommitResult(true, null, replacedSnapshot, applied);
    }

    private StoredAffix RebuildStoredAffixForValues(ModCatalog mods, StoredAffix original, int[] values)
    {
        (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, int tier, bool isCrafted) =
            DescribeMod(mods, original.ModHash16, values);
        return new StoredAffix(modId, values, statText, isPrefix, isSuffix, group, original.ModHash16, displayName, tier, isCrafted);
    }

    private static int[] RerollValues(ModCatalog mods, ushort modHash, IReadOnlyList<int> fallback)
    {
        if (mods.ByHash(modHash) is not { } mod || mod.Stats.Count == 0)
            return [.. fallback];

        int[] rolled = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            var (min, max) = mod.RangeAt(i);
            rolled[i] = min < max ? Random.Shared.Next(min, max + 1) : min;
        }

        return rolled;
    }

    private static void RunAtomically(Action action)
    {
        if (Saves.IsOpen)
            Saves.Atomically(action);
        else
            action();
    }

    private static (bool Consumed, InventoryItem? Left) ConsumeOneAtLocation(
        PlayerInventories inventories,
        AccountStash stash,
        ItemLocation loc)
    {
        if (loc.Tab is int tab)
        {
            if (loc.Item.StackSize <= 1)
            {
                InventoryItem? taken = stash.Take(tab, loc.ItemId);
                return (taken is not null, null);
            }

            InventoryItem? shrunk = stash.Shrink(tab, loc.ItemId, 1);
            return (shrunk is not null, shrunk);
        }

        PlayerInventories.Consumption? consumption = inventories.ConsumeOne(loc.Row, loc.ItemId);
        return consumption is null ? (false, null) : (true, consumption.Left);
    }

    private static InventoryItem? ChangeItemAtLocation(
        PlayerInventories inventories,
        AccountStash stash,
        ItemLocation loc,
        Item updated) =>
        loc.Tab is int tab
            ? stash.Change(tab, loc.ItemId, _ => updated)
            : inventories.Change(loc.Row, loc.ItemId, _ => updated);

    private static async Task SendInventoryDiffsAsync(
        Player player,
        PlayerInventories inventories,
        AccountStash? stash,
        IEnumerable<(int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)> changes,
        string label)
    {
        var order = new List<(int? Tab, byte Row)>();
        var buckets = new Dictionary<(int? Tab, byte Row), (List<uint> Removed, List<InventoryItem> Added)>();

        foreach (var (tab, row, removed, added) in changes)
        {
            var key = (tab, row);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = ([], []);
                buckets[key] = bucket;
                order.Add(key);
            }

            bucket.Removed.AddRange(removed);
            bucket.Added.AddRange(added);
        }

        bool refreshEquipment = false;
        foreach ((int? tab, byte row) in order)
        {
            var (removed, added) = buckets[(tab, row)];
            if (removed.Count == 0 && added.Count == 0)
                continue;

            if (tab is int stashTab)
            {
                if (stash is null)
                    continue;

                await Game.SendTabChange(player, stash, stashTab, removed, added, $"0x00bf stash tab {stashTab}: {label}")
                    .ConfigureAwait(false);
            }
            else
            {
                uint invId = PlayerInventories.InventoryId(row);
                uint rev = inventories.NextRevision(row);
                await Program.Send(
                    player,
                    InstanceItems.InventoryChange(invId, rev, removed, added),
                    $"0x00bf inventory {invId}: {label}").ConfigureAwait(false);

                if (PlayerInventories.ShowsOnModel(row))
                    refreshEquipment = true;
            }
        }

        if (refreshEquipment)
        {
            await Game.SendEquipment(player, inventories).ConfigureAwait(false);
        }
    }

    private static bool TryBuildWithoutExplicitMod(
        Item source,
        int explicitIndex,
        out Item? updated,
        out ushort stolenHash,
        out int[] stolenValues)
    {
        updated = null;
        stolenHash = 0;
        stolenValues = [];

        var kept = new List<ItemMod>(source.Mods.Count);
        int seenExplicit = 0;
        bool found = false;

        foreach (ItemMod mod in source.Mods)
        {
            if (mod.Section == ModSection.Explicit)
            {
                if (seenExplicit == explicitIndex)
                {
                    stolenHash = mod.Hash;
                    stolenValues = [.. mod.Values];
                    found = true;
                    seenExplicit++;
                    continue;
                }

                seenExplicit++;
            }

            kept.Add(mod);
        }

        if (!found)
            return false;

        updated = source with { Mods = kept };
        return true;
    }

    private static bool TryBuildWithReplacedExplicitMod(
        Item target,
        int replaceIndex,
        ItemMod replacement,
        out Item? updated)
    {
        updated = null;
        var nextMods = new List<ItemMod>(target.Mods.Count);
        int seenExplicit = 0;
        bool replaced = false;

        foreach (ItemMod mod in target.Mods)
        {
            if (mod.Section == ModSection.Explicit)
            {
                if (seenExplicit == replaceIndex)
                {
                    nextMods.Add(replacement);
                    replaced = true;
                    seenExplicit++;
                    continue;
                }

                seenExplicit++;
            }

            nextMods.Add(mod);
        }

        if (!replaced)
            return false;

        updated = target with { Mods = nextMods };
        return true;
    }

    private (string ModId, string DisplayName, string StatText, bool IsPrefix, bool IsSuffix, string Group, int Tier, bool IsCrafted)
        DescribeMod(ModCatalog mods, ushort modHash, int[] values)
    {
        ModCatalog.Mod? mod = mods.ByHash(modHash);
        if (mod is null)
        {
            return ($"0x{modHash:X4}", $"Mod 0x{modHash:X4}", $"Modifier 0x{modHash:X4} ({string.Join(", ", values)})",
                false, false, string.Empty, 0, false);
        }

        bool isPrefix = mod.GenerationType == 1;
        bool isSuffix = mod.GenerationType == 2;
        bool isCrafted = mod.Domain == 9;
        string group = mod.Families.Count > 0
            ? "Family:" + string.Join(",", mod.Families.OrderBy(f => f))
            : !string.IsNullOrEmpty(mod.ModType) ? mod.ModType : mod.Id;
        int tier = ParseTrailingTier(mod.Id);

        var statPairs = new List<(string StatName, int Value)>(mod.Stats.Count);
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            ModCatalog.ModStat stat = mod.Stats[i];
            string statName;
            try
            {
                statName = stat.Name;
                if (string.IsNullOrEmpty(statName))
                    statName = stat.Id != 0 ? $"stat_{stat.Id}" : $"stat_{i}";
            }
            catch
            {
                statName = stat.Id != 0 ? $"stat_{stat.Id}" : $"stat_{i}";
            }

            int val = i < values.Length ? values[i] : 0;
            statPairs.Add((statName, val));
        }

        string statText = FormatStats(_statDescriptions, statPairs);
        if (string.IsNullOrWhiteSpace(statText))
            statText = !string.IsNullOrWhiteSpace(mod.Name) ? mod.Name : mod.Id;

        return (mod.Id, mod.Name, statText, isPrefix, isSuffix, group, tier, isCrafted);
    }

    private static string FormatStats(StatDescriptions? descriptions, List<(string StatName, int Value)> stats)
    {
        if (stats.Count == 0)
            return string.Empty;

        var lines = new List<string>();
        var consumed = new bool[stats.Count];

        for (int i = 0; i < stats.Count; i++)
        {
            if (consumed[i])
                continue;

            StatDescriptions.Description? desc = descriptions?.For(stats[i].StatName);
            if (desc is not null && TryFormatDescription(desc, stats, consumed, out string? line) && !string.IsNullOrWhiteSpace(line))
            {
                lines.Add(line);
                continue;
            }

            consumed[i] = true;
            lines.Add(HumanizeFallbackStat(stats[i].StatName, stats[i].Value));
        }

        return string.Join(" / ", lines);
    }

    private static bool TryFormatDescription(
        StatDescriptions.Description desc,
        List<(string StatName, int Value)> stats,
        bool[] consumed,
        out string? formatted)
    {
        formatted = null;
        if (desc.Stats.Count == 0)
            return false;

        int[] matchedValues = new int[desc.Stats.Count];
        var matchedIndices = new List<int>(desc.Stats.Count);

        for (int d = 0; d < desc.Stats.Count; d++)
        {
            for (int s = 0; s < stats.Count; s++)
            {
                if (!consumed[s] && string.Equals(stats[s].StatName, desc.Stats[d], StringComparison.Ordinal))
                {
                    matchedValues[d] = stats[s].Value;
                    matchedIndices.Add(s);
                    break;
                }
            }
        }

        if (matchedIndices.Count == 0)
            return false;

        foreach (StatDescriptions.Variant variant in desc.Variants)
        {
            bool allMatch = true;
            for (int d = 0; d < matchedValues.Length && d < variant.Conditions.Count; d++)
            {
                if (!MatchesStatCondition(variant.Conditions[d], matchedValues[d]))
                {
                    allMatch = false;
                    break;
                }
            }

            if (!allMatch)
                continue;

            formatted = FormatStatTemplate(variant.Text, matchedValues, variant.Handlers);
            foreach (int idx in matchedIndices)
                consumed[idx] = true;
            return true;
        }

        return false;
    }

    private static string FormatStatTemplate(
        string template,
        IReadOnlyList<int> values,
        IReadOnlyList<(string Name, int Stat)> handlers)
    {
        double[] effective = new double[values.Count];
        bool[] isFloat = new bool[values.Count];
        for (int i = 0; i < values.Count; i++)
            effective[i] = values[i];

        foreach (var (name, statIndex1Based) in handlers)
        {
            int idx = statIndex1Based - 1;
            if (idx < 0 || idx >= effective.Length)
                continue;

            switch (name)
            {
                case "negate":
                    effective[idx] = -effective[idx];
                    break;
                case "divide_by_ten":
                case "divide_by_ten_0dp":
                case "divide_by_ten_1dp_if_required":
                    effective[idx] /= 10.0;
                    isFloat[idx] = true;
                    break;
                case "divide_by_one_hundred":
                case "divide_by_one_hundred_2dp":
                case "divide_by_one_hundred_2dp_if_required":
                case "divide_by_one_hundred_and_negate":
                    effective[idx] = name.EndsWith("negate", StringComparison.Ordinal)
                        ? -effective[idx] / 100.0
                        : effective[idx] / 100.0;
                    isFloat[idx] = true;
                    break;
                case "per_minute_to_per_second":
                case "per_minute_to_per_second_0dp":
                case "per_minute_to_per_second_1dp":
                case "per_minute_to_per_second_2dp":
                case "per_minute_to_per_second_2dp_if_required":
                    effective[idx] /= 60.0;
                    isFloat[idx] = true;
                    break;
                case "milliseconds_to_seconds":
                case "milliseconds_to_seconds_0dp":
                case "milliseconds_to_seconds_1dp":
                case "milliseconds_to_seconds_2dp":
                case "milliseconds_to_seconds_2dp_if_required":
                    effective[idx] /= 1000.0;
                    isFloat[idx] = true;
                    break;
                case "times_twenty":
                    effective[idx] *= 20.0;
                    break;
                case "double":
                    effective[idx] *= 2.0;
                    break;
            }
        }

        string formatted = PlaceholderRegex.Replace(template, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                || idx < 0 || idx >= effective.Length)
            {
                return match.Value;
            }

            string spec = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
            double v = effective[idx];
            bool signed = spec.Contains('+', StringComparison.Ordinal);

            if (isFloat[idx] && Math.Abs(v - Math.Round(v)) > 0.0005)
            {
                string sign = signed && v >= 0 ? "+" : string.Empty;
                return sign + v.ToString("0.##", CultureInfo.InvariantCulture);
            }

            long rounded = (long)Math.Round(v);
            if (signed && rounded >= 0)
                return "+" + rounded.ToString(CultureInfo.InvariantCulture);

            return rounded.ToString(CultureInfo.InvariantCulture);
        });

        return formatted.Replace("\\n", " / ", StringComparison.Ordinal).Trim();
    }

    private static bool MatchesStatCondition(string condition, int value)
    {
        if (string.IsNullOrEmpty(condition) || condition == "#")
            return true;

        if (condition.StartsWith('!'))
            return int.TryParse(condition[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int excluded) && value != excluded;

        int bar = condition.IndexOf('|');
        if (bar < 0)
            return int.TryParse(condition, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exact) && value == exact;

        string lo = condition[..bar];
        string hi = condition[(bar + 1)..];
        bool loOk = lo == "#" || (int.TryParse(lo, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minVal) && value >= minVal);
        bool hiOk = hi == "#" || (int.TryParse(hi, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxVal) && value <= maxVal);
        return loOk && hiOk;
    }

    private static string HumanizeFallbackStat(string statName, int value)
    {
        string clean = statName
            .Replace("_+%", "%", StringComparison.Ordinal)
            .Replace("_+", string.Empty, StringComparison.Ordinal)
            .Replace('_', ' ');
        string sign = value >= 0 ? "+" : string.Empty;
        return $"{sign}{value} {clean}".Trim();
    }

    private static string ResolveDisplayName(
        Item item,
        string baseName,
        List<AffixSnapshot> affixes,
        ItemRolls? itemRolls)
    {
        if (!item.Identified)
            return baseName;

        if (!string.IsNullOrWhiteSpace(item.CustomName))
            return item.CustomName;

        if (item.Rarity == ItemRarity.Magic && affixes.Count > 0)
            return BuildMagicDisplayName(baseName, affixes);

        if (item.Rarity is ItemRarity.Rare or ItemRarity.Unique && itemRolls is not null && item.NameWords.Count > 0)
        {
            WordLookup lookup = WordLookupCache.GetValue(itemRolls, BuildWordLookup);
            if (lookup.TryFormatName(item.NameWords, item.Rarity == ItemRarity.Rare) is { Length: > 0 } resolved)
                return resolved;
        }

        return baseName;
    }

    private static string BuildMagicDisplayName(string baseName, IReadOnlyList<AffixSnapshot> affixes)
    {
        string? prefix = affixes.FirstOrDefault(a => a.IsPrefix && !string.IsNullOrWhiteSpace(a.DisplayName))?.DisplayName;
        string? suffix = affixes.FirstOrDefault(a => a.IsSuffix && !string.IsNullOrWhiteSpace(a.DisplayName))?.DisplayName;

        string name = baseName;
        if (!string.IsNullOrWhiteSpace(prefix))
            name = $"{prefix} {name}";
        if (!string.IsNullOrWhiteSpace(suffix))
            name = $"{name} {suffix}";
        return name;
    }

    private static WordLookup BuildWordLookup(ItemRolls rolls)
    {
        var rarePrefixes = new Dictionary<uint, string>();
        var rareSuffixes = new Dictionary<uint, string>();
        var allWords = new Dictionary<uint, string>();

        foreach (ItemRolls.Word word in rolls.Words)
        {
            if (string.IsNullOrWhiteSpace(word.Text))
                continue;

            if (word.List == 1)
                rarePrefixes.TryAdd(word.Key, word.Text);
            else if (word.List == 2)
                rareSuffixes.TryAdd(word.Key, word.Text);

            allWords.TryAdd(word.Key, word.Text);
        }

        return new WordLookup(rarePrefixes, rareSuffixes, allWords);
    }

    private static int ParseTrailingTier(string modId)
    {
        Match match = TierSuffixRegex.Match(modId);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            ? n
            : 0;
    }

    private sealed class WordLookup(
        Dictionary<uint, string> rarePrefixes,
        Dictionary<uint, string> rareSuffixes,
        Dictionary<uint, string> allWords)
    {
        public string? TryFormatName(IReadOnlyList<uint> nameWords, bool isRare)
        {
            var parts = new List<string>(nameWords.Count);
            for (int i = 0; i < nameWords.Count; i++)
            {
                uint key = nameWords[i];
                string? word = null;

                if (isRare)
                {
                    if (i == 0 && rarePrefixes.TryGetValue(key, out string? p))
                        word = p;
                    else if (i == 1 && rareSuffixes.TryGetValue(key, out string? s))
                        word = s;
                }

                if (word is null)
                    allWords.TryGetValue(key, out word);

                if (!string.IsNullOrWhiteSpace(word))
                    parts.Add(word.Trim());
            }

            return parts.Count > 0 ? string.Join(' ', parts) : null;
        }
    }
}
