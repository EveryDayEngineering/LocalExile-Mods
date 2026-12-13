using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SiphonOrb;

internal sealed record ItemLocation(
    AccountStash? Stash,
    int? Tab,
    byte Row,
    uint InventoryId,
    uint ItemId,
    InventoryItem InventoryItem)
{
    public Item Item => InventoryItem.Item;

    // Both containers return the immutable placement itself. A move, a stack edit, a
    // same-id replacement or a cache reload must invalidate the original selection.
    public bool Matches(ItemLocation live) =>
        ReferenceEquals(Stash, live.Stash) && Tab == live.Tab && Row == live.Row
        && InventoryId == live.InventoryId && ItemId == live.ItemId
        && ReferenceEquals(InventoryItem, live.InventoryItem);
}

internal sealed record AffixSnapshot(
    int Index,
    string ModId,
    string DisplayName,
    string StatText,
    bool IsPrefix,
    bool IsSuffix,
    string Group,
    IReadOnlyList<int> Families,
    int Tier,
    IReadOnlyList<int> RolledValues,
    ushort ModHash16,
    string? LockedReason,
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
    bool IsVestigial,
    bool IsIdentified,
    bool IsUnmodifiable,
    bool HasModsComponent,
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
    IReadOnlyList<int> Families,
    ushort ModHash16,
    string DisplayName,
    int Tier,
    bool IsCrafted,
    string? SourceClass = null)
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

internal sealed record PurgePinnedOrb(AccountStash? Stash, int Tab, byte Row, InventoryItem Placement);

internal sealed record PurgeScanSummary(
    int EmptyCount,
    int ChargedCount,
    int InventoryCount,
    int PersonalStashCount,
    int GuildStashCount,
    int TradeStashCount,
    IReadOnlyList<PurgePinnedOrb> PinnedOrbs)
{
    public int TotalCount => EmptyCount + ChargedCount;
}

internal sealed record PurgeCommitResult(
    bool Success,
    string Message,
    int RemovedEmpty = 0,
    int RemovedCharged = 0);

/// <summary>
/// Strongly-typed LocalExile Gateway item inspection, stat formatting, affix validation, and atomic
/// inventory/stash transactions for Orb of Siphoning (zero reflection, zero external dependencies).
/// </summary>
internal sealed class SiphonAffixService
{
    private const byte StashInventoryRow = 26;
    private const string SourceClassContentKey = "siphon.source_class";

    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?::([^}]+))?\}", RegexOptions.Compiled);
    private static readonly ConditionalWeakTable<ItemRolls, WordLookup> WordLookupCache = new();
    private static readonly ConditionalWeakTable<ItemRolls, TierCache> TierLookupCache = new();
    private static readonly ItemInfluence AllInfluences =
        ItemInfluence.Shaper | ItemInfluence.Elder | ItemInfluence.Crusader
        | ItemInfluence.Redeemer | ItemInfluence.Hunter | ItemInfluence.Warlord;

    /// <summary>
    /// Dedicated exception thrown inside <see cref="Saves.Atomically{T}(Func{T})"/> whenever a pre-commit or
    /// mid-transaction invariant fails, guaranteeing SQLite rollback and stale-cache eviction before returning
    /// a structured failure result to the caller.
    /// </summary>
    private sealed class AbortTransactionException(string reason) : Exception(reason);

    private readonly StatDescriptions? _statDescriptions;

    private readonly CancellationToken _stopping;

    public SiphonAffixService(StatDescriptions? statDescriptions, CancellationToken stopping = default)
    {
        _stopping = stopping;
        _statDescriptions = statDescriptions;
    }

    public static (int MaxPrefixes, int MaxSuffixes) GetAffixCaps(Item item, ItemRolls? itemRolls, string itemClass)
    {
        if (item.Rarity == ItemRarity.Magic)
            return (1, 1);

        if (item.Rarity == ItemRarity.Rare)
        {
            if (itemRolls is not null)
                return itemRolls.RareMaxAffixes(item);

            bool smallClass = itemClass is "Jewel" or "AbyssJewel" or "AtlasRelic";
            return smallClass ? (2, 2) : (3, 3);
        }

        return (0, 0);
    }

    public static PlayerInventories.Shape? ShapeOf(ItemCatalog catalog, Item item)
    {
        if (catalog.ByHash(item.TypeHash) is not { } t)
            return null;

        Func<Item>? fullStack = t.BecomesWhenFull && catalog.Row(t.FullStackRow) is { Supported: true } full
            ? () => ItemCatalog.Create(full)
            : null;
        return new PlayerInventories.Shape(t.Width, t.Height, t.Class, Math.Max((ushort)1, t.MaxStack), fullStack, t.IsFossil);
    }

    /// <summary>
    /// Peeks the <see cref="Item.TypeHash"/> of the item referenced by <paramref name="inventoryId"/> /
    /// <paramref name="itemId"/> strictly within its named container, without side effects, so packet
    /// interception claims ONLY Orb of Siphoning items and leaves all vanilla currencies untouched.
    /// </summary>
    public static uint? TryPeekItemTypeHash(Player player, uint inventoryId, uint itemId)
    {
        if (inventoryId >= AccountStash.TradeFirstInventoryId)
        {
            if (player.Character.Ssf)
                return null;
            AccountStash trade = Game.TradeStashOf(player);
            if (trade.TabOf(inventoryId) is int tradeTab && tradeTab >= 0 && tradeTab < trade.Count)
                return trade.Inventory(tradeTab).Items.FirstOrDefault(i => i.Id == itemId)?.Item.TypeHash;
            return null;
        }

        if (inventoryId >= AccountStash.GuildFirstInventoryId)
        {
            if (player.Character.Ssf)
                return null;
            AccountStash guild = Game.GuildStashOf(player);
            if (guild.TabOf(inventoryId) is int guildTab && guildTab >= 0 && guildTab < guild.Count)
                return guild.Inventory(guildTab).Items.FirstOrDefault(i => i.Id == itemId)?.Item.TypeHash;
            return null;
        }

        if (inventoryId >= AccountStash.FirstInventoryId)
        {
            AccountStash personal = Game.PersonalStashOf(player);
            if (personal.TabOf(inventoryId) is int tab && tab >= 0 && tab < personal.Count)
                return personal.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId)?.Item.TypeHash;
            return null;
        }

        if (PlayerInventories.Row(inventoryId) is byte row)
            return Game.ItemsOf(player).Items(row).FirstOrDefault(i => i.Id == itemId)?.Item.TypeHash;

        return null;
    }

    /// <summary>
    /// Locates an empty Orb of Siphoning stack for Shift-repeat (<c>C→S 0x0072</c>) following LocalExile's
    /// canonical search order and stash/public-tab/offered guards (never used for single-use Charged Orbs).
    /// </summary>
    public static (uint InventoryId, uint ItemId)? LocateEmptyOrbForRepeat(
        Player player,
        uint targetInventoryId,
        uint targetItemId)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Trade is not null || player.Sale is not null)
            return null;

        PlayerInventories inventories = Game.ItemsOf(player);
        AccountStash? openStash = ResolveUsableStash(player);

        // 1. If targeting inside an open usable non-public stash tab, take from that tab first.
        if (openStash is not null
            && openStash.TabOf(targetInventoryId) is int targetTab
            && openStash.IsShownTab(targetTab)
            && !openStash.IsPublic(targetTab)
            && openStash.TabType(targetTab) is not (StashRules.Trade or StashRules.Folder))
        {
            InventoryItem? sameTab = openStash.Inventory(targetTab).Items.FirstOrDefault(i =>
                i.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash
                && i.Item.StackSize > 0
                && !i.Item.Stolen
                && i.Id != targetItemId);
            if (sameTab is not null)
                return (openStash.InventoryOf(targetTab), sameTab.Id);
        }

        // 2. Carried inventory (MainInventory, then ExpandedInventory when granted), respecting offered/held checks.
        byte[] rows = Game.ExpandedInventoryGranted(player)
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
            : [PlayerInventories.MainInventory];

        foreach (byte row in rows)
        {
            if (GameEvents.HoldsItems(player, row))
                continue;

            uint invId = PlayerInventories.InventoryId(row);
            InventoryItem? found = inventories.Items(row).LastOrDefault(i =>
                i.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash
                && i.Item.StackSize > 0
                && !i.Item.Stolen
                && !inventories.IsOffered(i.Id)
                && (invId != targetInventoryId || i.Id != targetItemId));
            if (found is not null)
                return (invId, found.Id);
        }

        // 3. Open usable non-public stash tabs.
        if (openStash is not null)
        {
            int tabCount = openStash.Count;
            for (int tab = 0; tab < tabCount; tab++)
            {
                if (!openStash.IsShownTab(tab)
                    || openStash.IsPublic(tab)
                    || openStash.TabType(tab) is (StashRules.Trade or StashRules.Folder))
                {
                    continue;
                }

                uint tabInvId = openStash.InventoryOf(tab);
                InventoryItem? found = openStash.Inventory(tab).Items.FirstOrDefault(i =>
                    i.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash
                    && i.Item.StackSize > 0
                    && !i.Item.Stolen
                    && (tabInvId != targetInventoryId || i.Id != targetItemId));
                if (found is not null)
                    return (tabInvId, found.Id);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the currently open stash that <paramref name="player"/> is permitted to use for currency crafting
    /// (personal stash when open, guild stash when open + non-SSF + permitted; never async-trade merchant stash).
    /// </summary>
    public static AccountStash? ResolveUsableStash(Player player)
    {
        if (!Game.StashItemsUsable(player) || player.TradeStashOpen)
            return null;

        if (player.StashOpen)
            return Game.PersonalStashOf(player);

        if (player.GuildStashOpen && !player.Character.Ssf && GameEvents.CanManageGuildStash(player))
            return Game.GuildStashOf(player);

        return null;
    }

    /// <summary>
    /// Locates an item strictly inside its requested container (<paramref name="inventoryId"/>), enforcing
    /// personal stash reach, guild stash permissions, trade/folder/hidden tab checks, and exact character row
    /// matching (never ignoring a requested non-stash <paramref name="inventoryId"/>).
    /// </summary>
    public static ItemLocation? LocateItem(
        Player player,
        PlayerInventories inventories,
        uint inventoryId,
        uint itemId,
        out string? refusalReason)
    {
        refusalReason = null;

        if (inventoryId >= AccountStash.TradeFirstInventoryId)
        {
            refusalReason = "Merchant stash items cannot be modified with Orb of Siphoning.";
            return null;
        }

        if (inventoryId >= AccountStash.GuildFirstInventoryId)
        {
            if (player.Character.Ssf || player.TradeStashOpen || player.StashOpen || !player.GuildStashOpen || !GameEvents.CanManageGuildStash(player) || !Game.StashItemsUsable(player))
            {
                refusalReason = "Guild stash is closed or you do not have permission to use guild stash items.";
                return null;
            }

            AccountStash guild = Game.GuildStashOf(player);
            if (guild.TabOf(inventoryId) is not int guildTab || guildTab < 0 || guildTab >= guild.Count)
            {
                refusalReason = "Guild stash tab could not be found.";
                return null;
            }

            if (!guild.IsShownTab(guildTab) || guild.TabType(guildTab) is (StashRules.Trade or StashRules.Folder))
            {
                refusalReason = "Items in hidden, folder, or trade stash tabs cannot be used.";
                return null;
            }

            InventoryItem? guildInvItem = guild.Inventory(guildTab).Items.FirstOrDefault(i => i.Id == itemId);
            if (guildInvItem is null)
                return null;

            return new ItemLocation(guild, guildTab, StashInventoryRow, inventoryId, itemId, guildInvItem);
        }

        if (inventoryId >= AccountStash.FirstInventoryId)
        {
            if (!player.StashOpen || player.TradeStashOpen || player.GuildStashOpen || !Game.StashItemsUsable(player))
            {
                refusalReason = "Personal stash must be open to use items inside it.";
                return null;
            }

            AccountStash personal = Game.PersonalStashOf(player);
            if (personal.TabOf(inventoryId) is not int tab || tab < 0 || tab >= personal.Count)
            {
                refusalReason = "Stash tab could not be found.";
                return null;
            }

            if (!personal.IsShownTab(tab) || personal.TabType(tab) is (StashRules.Trade or StashRules.Folder))
            {
                refusalReason = "Items in hidden, folder, or trade stash tabs cannot be used.";
                return null;
            }

            InventoryItem? stashInvItem = personal.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId);
            if (stashInvItem is null)
                return null;

            return new ItemLocation(personal, tab, StashInventoryRow, inventoryId, itemId, stashInvItem);
        }

        if (PlayerInventories.Row(inventoryId) is not byte row)
            return null;

        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory))
        {
            refusalReason = "Move the item to your backpack or an open stash tab first.";
            return null;
        }

        if (row == PlayerInventories.ExpandedInventory && !Game.ExpandedInventoryGranted(player))
        {
            refusalReason = "Expanded inventory is not available.";
            return null;
        }

        InventoryItem? invItem = inventories.Items(row).FirstOrDefault(i => i.Id == itemId);
        if (invItem is null)
            return null;

        return new ItemLocation(null, null, row, inventoryId, itemId, invItem);
    }

    /// <summary>
    /// Authoritative LocalExile currency-use eligibility checks applied at BOTH picker open AND inside
    /// <see cref="Saves.Atomically{T}(Func{T})"/> at commit time.
    /// </summary>
    public static string? ValidateUseEligibility(
        Player player,
        PlayerInventories inventories,
        ItemLocation currencyLoc,
        ItemLocation targetLoc,
        ItemCatalog catalog)
    {
        if (player.Closed || player.LeavingArea)
            return "Connection is closing or leaving the area.";
        if (player.PlayerLife == 0)
            return "Cannot use Orb of Siphoning while dead.";
        if (player.Trade is not null)
            return "Close the active player trade window before using Orb of Siphoning.";
        if (player.Sale is not null)
            return "Close the vendor sell window before using Orb of Siphoning.";

        if (currencyLoc.Stash is not null
            && ReferenceEquals(currencyLoc.Stash, targetLoc.Stash)
            && currencyLoc.Tab == targetLoc.Tab
            && currencyLoc.ItemId == targetLoc.ItemId)
        {
            return "Currency item and target item cannot be the same item.";
        }

        if (currencyLoc.Stash is null
            && targetLoc.Stash is null
            && currencyLoc.Row == targetLoc.Row
            && currencyLoc.ItemId == targetLoc.ItemId)
        {
            return "Currency item and target item cannot be the same item.";
        }

        // Public stash tab restriction on currency (matching LocalExile Items.UseItemOn).
        if (currencyLoc.Tab is int curTab && currencyLoc.Stash is { } curStash && curStash.IsPublic(curTab))
            return "Cannot consume an Orb of Siphoning from a public stash tab.";

        // Offered / reserved items in active trade or vendor sale.
        if (currencyLoc.Tab is null && inventories.IsOffered(currencyLoc.ItemId))
            return "Currency orb is currently offered in a trade or sale.";
        if (targetLoc.Tab is null && inventories.IsOffered(targetLoc.ItemId))
            return "Target item is currently offered in a trade or sale.";

        // Stolen items.
        if (currencyLoc.Item.Stolen)
            return "Stolen currency cannot be used.";
        if (targetLoc.Item.Stolen)
            return "Stolen items cannot be modified.";

        // Held/sealed crafting slots.
        if (currencyLoc.Tab is null && GameEvents.HoldsItems(player, currencyLoc.Row))
            return "Currency cannot be consumed from a locked crafting slot.";
        if (targetLoc.Tab is null && GameEvents.HoldsItems(player, targetLoc.Row))
            return "Items in a locked crafting slot cannot be modified.";

        if (currencyLoc.Item.StackSize == 0 || currencyLoc.Item.MercenaryLocked || targetLoc.Item.MercenaryLocked
            || currencyLoc.Item.Reservation is not null || targetLoc.Item.Reservation is not null)
            return "Reserved or locked items cannot be used.";
        if (targetLoc.Item.TypeHash is SiphonProtocol.EmptyOrbTypeHash or SiphonProtocol.ChargedOrbTypeHash)
            return "A Siphon Orb cannot be the target.";

        // Item state protections: Vestigial, Mirrored, Corrupted (including corruption-locking mods), Unmodifiable.
        if (targetLoc.Item.Vestigial)
            return "Vestigial items cannot be modified.";
        if (targetLoc.Item.Mirrored)
            return "Target item is mirrored and cannot be modified.";
        if (targetLoc.Item.Corrupted || ItemModStats.IsLockedByCorruption(targetLoc.Item, catalog.Mods))
            return "Target item is corrupted and cannot be modified.";
        if (!targetLoc.Item.Identified)
            return "Target item must be identified before modifying its modifiers.";

        ItemCatalog.BaseType? baseType = catalog.ByHash(targetLoc.Item.TypeHash);
        if (baseType is null || !baseType.Supported || !targetLoc.Item.Components.Contains("Mods") || !baseType.Components.Contains("Mods"))
            return "Target item cannot hold explicit modifiers.";
        if (baseType.Unmodifiable)
            return "Target item base type is unmodifiable.";

        if (GameEvents.FirstCurrencyRefusal(player, targetLoc.Item, currencyLoc.Item.TypeHash) is { } modRefusal)
            return modRefusal;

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
        var (maxP, maxS) = GetAffixCaps(item, itemRolls, itemClass);
        var protections = new MetacraftRules(item, catalog.Mods);
        Dictionary<ushort, int>? tierMap = baseType is not null && itemRolls is not null
            ? GetTierMap(itemRolls, catalog.Mods, baseType, item.Influences)
            : null;

        var affixes = new List<AffixSnapshot>();
        int explicitIdx = 0;
        for (int rawIdx = 0; rawIdx < item.Mods.Count; rawIdx++)
        {
            ItemMod mod = item.Mods[rawIdx];
            if (mod.Section != ModSection.Explicit)
                continue;

            int[] values = [.. mod.Values];
            (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, IReadOnlyList<int> families, bool isCrafted) =
                DescribeMod(catalog.Mods, mod.Hash, values);

            int tier = tierMap is not null && tierMap.TryGetValue(mod.Hash, out int resolvedTier)
                ? resolvedTier
                : 0;

            affixes.Add(new AffixSnapshot(
                Index: explicitIdx,
                ModId: modId,
                DisplayName: displayName,
                StatText: statText,
                IsPrefix: isPrefix,
                IsSuffix: isSuffix,
                Group: group,
                Families: families,
                Tier: tier,
                RolledValues: values,
                ModHash16: mod.Hash,
                LockedReason: item.FracturedIndexes().Contains(rawIdx) ? "Fractured modifier cannot be changed."
                    : protections.Protected(rawIdx) ? "A crafted modifier protects this slot."
                    : InvalidAffix(catalog.Mods.ByHash(mod.Hash), values),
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
            IsCorrupted: item.Corrupted || ItemModStats.IsLockedByCorruption(item, catalog.Mods),
            IsMirrored: item.Mirrored,
            IsVestigial: item.Vestigial,
            IsIdentified: item.Identified,
            IsUnmodifiable: baseType?.Unmodifiable == true,
            HasModsComponent: item.Components.Contains("Mods") && baseType?.Components.Contains("Mods") == true,
            MaxPrefixes: maxP,
            MaxSuffixes: maxS,
            Affixes: affixes);
    }

    private static string? InvalidAffix(ModCatalog.Mod? mod, IReadOnlyList<int> values)
    {
        if (mod is null || mod.Hash == 0 || mod.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix))
            return "Unknown or unsupported explicit modifier.";
        if (mod.Domain == 26)
            return "Unveil this modifier first.";
        if (values.Count != mod.Stats.Count)
            return "Modifier stat count does not match the catalog.";
        for (int i = 0; i < values.Count; i++)
        {
            var (min, max) = mod.RangeAt(i);
            if (mod.Stats[i].Id == 0 || mod.Stats[i].Id > Program.Stats.Names.Count || values[i] < min || values[i] > max)
                return "Invalid stat or roll outside the modifier's tier.";
        }
        return null;
    }

    public StoredAffix? ReadStoredAffix(Item chargedOrb, ItemCatalog catalog)
    {
        if (chargedOrb.TypeHash != SiphonProtocol.ChargedOrbTypeHash || chargedOrb.StackSize != 1
            || chargedOrb.Mods is not [{ Section: ModSection.Enchant } chosen]
            || InvalidAffix(catalog.Mods.ByHash(chosen.Hash), chosen.Values) is not null)
            return null;

        int[] values = [.. chosen.Values];
        (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, IReadOnlyList<int> families, bool isCrafted) =
            DescribeMod(catalog.Mods, chosen.Hash, values);

        string? sourceClass = null;
        if (chargedOrb.ContentData is { } contentData
            && contentData.TryGetValue(SourceClassContentKey, out string? savedClass)
            && !string.IsNullOrWhiteSpace(savedClass))
        {
            sourceClass = savedClass;
        }

        // Tier depends on item base type (not stored on the Charged Orb), so omit tier rather than showing a fake digit.
        return new StoredAffix(
            ModId: modId,
            RolledValues: values,
            DisplayText: statText,
            IsPrefix: isPrefix,
            IsSuffix: isSuffix,
            Group: group,
            Families: families,
            ModHash16: chosen.Hash,
            DisplayName: displayName,
            Tier: 0,
            IsCrafted: isCrafted,
            SourceClass: sourceClass);
    }

    public static string? ValidateStealTarget(ItemAffixView view)
    {
        if (view.IsVestigial)
            return "Target item is vestigial and cannot be modified.";
        if (view.IsCorrupted)
            return "Target item is corrupted and cannot be modified.";
        if (view.IsMirrored)
            return "Target item is mirrored and cannot be modified.";
        if (view.IsUnmodifiable || !view.HasModsComponent)
            return "Target item cannot be modified.";
        if (!view.IsIdentified)
            return "Target item must be identified before siphoning modifiers.";
        if (view.Rarity is not (ItemRarity.Magic or ItemRarity.Rare))
            return "Only Magic or Rare items can be siphoned.";
        if (view.Affixes.Count > SiphonProtocol.MaxAffixes)
            return "Too many explicit modifiers.";
        if (view.Affixes.Count == 0)
            return "Target item has no explicit modifiers to siphon.";
        if (view.Affixes.Any(a => !a.IsPrefix && !a.IsSuffix))
            return "Item has an unknown or unsupported explicit modifier.";
        if (view.Affixes.All(a => a.LockedReason is not null))
            return view.Affixes[0].LockedReason;
        return null;
    }

    /// <summary>
    /// Validates whether <paramref name="stored"/> is compatible with <paramref name="targetItem"/>'s item class,
    /// mod domain, and tags when <paramref name="allowCrossClassImbue"/> is <c>false</c>.
    /// </summary>
    public static string? ValidateImbueItemCompatibility(
        Player player,
        Item targetItem,
        StoredAffix stored,
        ItemCatalog catalog,
        ItemRolls? itemRolls,
        bool allowCrossClassImbue)
    {
        ModCatalog.Mod? mod = catalog.Mods.ByHash(stored.ModHash16);
        if (mod is null)
            return "Stored modifier is unknown to the live item catalog.";

        if (InvalidAffix(mod, stored.RolledValues) is { } invalid)
            return invalid;
        if (targetItem.ItemLevel < mod.Level || targetItem.ItemLevel > mod.MaxLevel)
            return $"Stored modifier requires item level {mod.Level}–{mod.MaxLevel}.";
        if (!new MetacraftRules(targetItem, catalog.Mods).Allows(mod))
            return "A crafted modifier prevents this modifier from rolling.";

        if (allowCrossClassImbue)
            return null;

        ItemCatalog.BaseType? targetBase = catalog.ByHash(targetItem.TypeHash);
        if (targetBase is null)
            return "Destination item base type is unknown.";

        // 1. Crafted mods (Domain 9): check BenchCrafting class allowlist.
        if (mod.Domain == 9)
        {
            BenchCrafting? bench = Program.Bench;
            if (bench is not null)
            {
                bool matchedAnyRecipe = false;
                foreach (BenchCrafting.Recipe recipe in bench.All)
                {
                    if (recipe.Mod?.Hash != mod.Hash)
                        continue;

                    matchedAnyRecipe = true;
                    if (recipe.Classes.Contains(targetBase.ClassRow))
                        return null;
                }

                if (matchedAnyRecipe)
                {
                    return $"Crafted modifier cannot be applied to {targetBase.Class} items (enable allowCrossClassImbue to override).";
                }
            }

            // Fail closed for unmapped crafted modifiers unless source class matches target class.
            if (!string.IsNullOrWhiteSpace(stored.SourceClass)
                && string.Equals(stored.SourceClass, targetBase.Class, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return $"Unmapped crafted modifier cannot be verified for {targetBase.Class} items (enable allowCrossClassImbue to override).";
        }

        // 2. Domain check (prevents e.g. Flask/Map/Jewel/AbyssJewel/Equipment cross-domain imbuing).
        if (mod.Domain != targetBase.ModDomain)
        {
            return $"Stored modifier cannot be applied to {targetBase.Class} items (incompatible item domain; enable allowCrossClassImbue to override).";
        }

        // 3. Essence-only mods: match against EssenceCrafting per-class mod table when available.
        if (mod.EssenceOnly)
        {
            EssenceCrafting? essences = Game.EssencesFor(player);
            if (essences is not null)
            {
                bool foundInEssences = false;
                foreach (EssenceCrafting.Essence essence in essences.All)
                {
                    foreach (KeyValuePair<string, int> kv in essence.ModRows)
                    {
                        if (kv.Value != mod.Row)
                            continue;

                        foundInEssences = true;
                        if (string.Equals(kv.Key, targetBase.Class, StringComparison.OrdinalIgnoreCase))
                            return null;
                    }
                }

                if (foundInEssences)
                {
                    return $"Stored essence modifier is not valid for {targetBase.Class} items (enable allowCrossClassImbue to override).";
                }
            }
        }

        // 4. Tag & spawn-weight compatibility against target item tags (including influences, cluster themes, and implicit AddedTags).
        bool hasPositiveSpawnWeight = false;
        for (int i = 0; i < mod.SpawnWeights.Count; i++)
        {
            if (mod.SpawnWeights[i].Weight > 0)
            {
                hasPositiveSpawnWeight = true;
                break;
            }
        }

        if (!hasPositiveSpawnWeight)
        {
            // Fail closed for zero-weight special/drop-only modifiers unless source item class matches target class.
            if (!string.IsNullOrWhiteSpace(stored.SourceClass)
                && string.Equals(stored.SourceClass, targetBase.Class, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return $"Special modifier cannot be verified for {targetBase.Class} items (enable allowCrossClassImbue to override).";
        }

        IReadOnlySet<string> targetTags = BuildTargetItemTags(targetBase, targetItem, catalog.Mods, itemRolls, targetItem.Influences);
        if (mod.WeightFor(targetTags) > 0)
            return null;

        if (itemRolls is not null)
        {
            IReadOnlySet<string> allInfTags = BuildTargetItemTags(targetBase, targetItem, catalog.Mods, itemRolls, AllInfluences);
            if (mod.WeightFor(allInfTags) > 0)
            {
                return $"Stored influenced modifier requires matching influence on {targetBase.Name} (enable allowCrossClassImbue to override).";
            }
        }

        return $"Stored modifier cannot roll on {targetBase.Class} ({targetBase.Name}); enable allowCrossClassImbue in settings to allow cross-class imbuing.";
    }

    public static (bool Allowed, string? Reason) CanReplaceAffix(
        ItemAffixView targetView,
        int replaceIndex,
        StoredAffix stored,
        bool allowCrossSlotReplacement,
        string? itemCompatibilityError = null)
    {
        if (targetView.IsVestigial)
            return (false, "Target item is vestigial.");
        if (targetView.IsCorrupted)
            return (false, "Target item is corrupted.");
        if (targetView.IsMirrored)
            return (false, "Target item is mirrored.");
        if (targetView.IsUnmodifiable || !targetView.HasModsComponent)
            return (false, "Target item cannot be modified.");
        if (!targetView.IsIdentified)
            return (false, "Target item must be identified.");
        if (targetView.Rarity is not (ItemRarity.Magic or ItemRarity.Rare))
            return (false, "Only Magic or Rare items can be imbued.");
        if (!string.IsNullOrWhiteSpace(itemCompatibilityError))
            return (false, itemCompatibilityError);
        if (replaceIndex < 0 || replaceIndex >= targetView.Affixes.Count)
            return (false, "Selected modifier index is out of range.");

        AffixSnapshot targetAffix = targetView.Affixes[replaceIndex];
        if (targetAffix.LockedReason is { } locked)
            return (false, locked);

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

            if (HasFamilyConflict(stored, remaining))
            {
                return (false, "Item already has another modifier in the same modifier family.");
            }

            if (remaining.ModHash16 == stored.ModHash16
                || string.Equals(remaining.ModId, stored.ModId, StringComparison.OrdinalIgnoreCase))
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

    // Evaluate the resulting item, since removing a craft can lower its own
    // limits. Both the picker preview and the transaction use this check.
    public static string? PreviewResult(Item item, int index, ItemCatalog catalog, ItemRolls? rolls, StoredAffix? stored = null)
    {
        ItemMod? replacement = stored is null ? null : new(ModSection.Explicit, stored.ModHash16, stored.RolledValues);
        Item? result;
        bool found = replacement is null
            ? TryBuildWithoutExplicitMod(item, index, out result, out _, out _)
            : TryBuildWithReplacedExplicitMod(item, index, replacement, out result);
        return found && result is not null ? ValidateResult(result, catalog, rolls, replacement) : "Invalid modifier slot.";
    }

    private static string? ValidateResult(Item item, ItemCatalog catalog, ItemRolls? rolls, ItemMod? replacement = null)
    {
        if (catalog.ByHash(item.TypeHash) is not { } type)
            return "Unknown base item.";
        int prefixes = 0, suffixes = 0, crafted = 0, limit = 1;
        var retained = new List<ModCatalog.Mod>();
        foreach (var affix in item.Mods)
        {
            if (catalog.Mods.ByHash(affix.Hash) is not { } row || row.Stats.Count != affix.Values.Count)
                return "Unknown modifier or incorrect number of stats.";
            if (affix.Section == ModSection.Explicit)
            {
                if (row.GenerationType == ItemRolls.Prefix) prefixes++;
                else if (row.GenerationType == ItemRolls.Suffix) suffixes++;
                else return "Unsupported explicit modifier.";
                if (row.Domain == 9) crafted++;
                if (!ReferenceEquals(affix, replacement)) retained.Add(row);
            }
            for (int i = 0; i < row.Stats.Count; i++)
            {
                if (row.Stats[i].Id == Stat.ItemGenerationCanHaveMultipleCraftedMods && affix.Values[i] > 0)
                    limit = Math.Max(limit, 3);
                else if (row.Stats[i].Id == Stat.LocalCanHaveAdditionalCraftedMods)
                    limit += affix.Values[i];
            }
        }
        if (crafted > limit)
            return "Too many crafted modifiers would remain.";
        var (maxP, maxS) = GetAffixCaps(item, rolls, type.Class);
        if (prefixes > maxP || suffixes > maxS)
            return "The resulting item exceeds its prefix or suffix limit.";
        if (replacement is not null && catalog.Mods.ByHash(replacement.Hash) is { } incoming
            && !incoming.CanGenerateWith(type.Tags, retained))
            return "Another modifier blocks this modifier from rolling.";
        return null;
    }

    public async Task<(bool Success, string Message)> GrantEmptyOrbsAsync(Player player, ushort count)
    {
        if (player.Closed || player.LeavingArea)
            return (false, "Connection is closing.");
        if (player.Trade is not null || player.Sale is not null)
            return (false, "Close any active trade or vendor window before running /siphon give.");

        ItemCatalog catalog = Game.ItemsFor(player);
        ItemCatalog.BaseType? baseType = catalog.ByHash(SiphonProtocol.EmptyOrbTypeHash);
        if (baseType is null)
            return (false, $"{SiphonProtocol.EmptyOrbDisplayName} is not registered in the live item catalog.");

        ushort clamped = Math.Clamp(count, (ushort)1, SiphonProtocol.EmptyOrbMaxStack);
        Item template = ItemCatalog.Create(baseType) with { Identified = true, StackSize = clamped };

        PlayerInventories inventories = Game.ItemsOf(player);
        var removedIds = new List<uint>();
        var newlyAddedIds = new HashSet<uint>();
        var addedItems = new List<InventoryItem>();
        int granted = 0;

        try
        {
            RunAtomically(player, () =>
            {
                inventories = Game.ItemsOf(player);
                int remaining = clamped;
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

                granted = clamped - remaining;
                if (granted == 0)
                    throw new AbortTransactionException($"No free space in main inventory for {SiphonProtocol.EmptyOrbDisplayName}.");
            });
        }
        catch (AbortTransactionException ex)
        {
            return (false, ex.Message);
        }

        await SendInventoryDiffsAsync(
            player,
            inventories,
            [(null, null, PlayerInventories.MainInventory, removedIds, addedItems)],
            $"siphon-orb grant {granted}x").ConfigureAwait(false);

        return (true, $"Granted {granted}x {SiphonProtocol.EmptyOrbDisplayName} to your inventory.");
    }

    public async Task<StealCommitResult> CommitStealAsync(
        Player player,
        ItemLocation expectedCurrency,
        ItemLocation expectedTarget,
        int affixIndex)
    {
        ItemCatalog catalog = Game.ItemsFor(player);
        ItemRolls? rolls = Game.RollsFor(player);

        PlayerInventories? committedInventories = null;
        ItemLocation? committedUsedLoc = null;
        ItemLocation? committedTargetLoc = null;
        InventoryItem? usedLeft = null;
        InventoryItem? changedTarget = null;
        InventoryItem? addedCharged = null;
        StoredAffix? stolenAffix = null;
        bool targetWasForeseeing = false;

        try
        {
            RunAtomically(player, () =>
            {
                // Re-read ALL live state inside Saves.Atomically so concurrent modifications (including guild stash)
                // are strictly serialized and validated against the exact pinned session fingerprints.
                PlayerInventories inventories = Game.ItemsOf(player);
                ItemLocation? usedLoc = LocateItem(player, inventories, expectedCurrency.InventoryId, expectedCurrency.ItemId, out string? curErr);
                if (usedLoc is null)
                    throw new AbortTransactionException(curErr ?? "Orb of Siphoning is no longer available.");
                if (!expectedCurrency.Matches(usedLoc) || usedLoc.Item.TypeHash != SiphonProtocol.EmptyOrbTypeHash)
                    throw new AbortTransactionException("Orb of Siphoning moved or changed since the picker opened. Right-click the orb again.");

                ItemLocation? targetLoc = LocateItem(player, inventories, expectedTarget.InventoryId, expectedTarget.ItemId, out string? tgtErr);
                if (targetLoc is null)
                    throw new AbortTransactionException(tgtErr ?? "Target item could not be located.");
                if (!expectedTarget.Matches(targetLoc))
                    throw new AbortTransactionException("Target item changed or moved since the Siphon Picker opened. Right-click the orb again.");

                if (ValidateUseEligibility(player, inventories, usedLoc, targetLoc, catalog) is { } eligibilityError)
                    throw new AbortTransactionException(eligibilityError);

                ItemAffixView view = InspectItem(expectedTarget.InventoryId, expectedTarget.ItemId, targetLoc.Item, catalog, rolls);
                if (ValidateStealTarget(view) is { } targetError)
                    throw new AbortTransactionException(targetError);
                if (affixIndex < 0 || affixIndex >= view.Affixes.Count)
                    throw new AbortTransactionException($"Selected modifier index {affixIndex} is out of range.");

                AffixSnapshot chosen = view.Affixes[affixIndex];
                if (chosen.LockedReason is { } locked)
                    throw new AbortTransactionException(locked);

                ItemCatalog.BaseType? chargedBase = catalog.ByHash(SiphonProtocol.ChargedOrbTypeHash);
                if (chargedBase is null)
                    throw new AbortTransactionException($"{SiphonProtocol.ChargedOrbDisplayName} is not registered in the live item catalog.");

                bool orbVacatesMain = usedLoc.Tab is null && usedLoc.Row == PlayerInventories.MainInventory && usedLoc.Item.StackSize <= 1;
                if (!orbVacatesMain && inventories.FreeCell(PlayerInventories.MainInventory, 1, 1, item => ShapeOf(catalog, item)) is null)
                    throw new AbortTransactionException($"Need at least 1 free inventory cell for {SiphonProtocol.ChargedOrbDisplayName}.");

                if (!TryBuildWithoutExplicitMod(targetLoc.Item, affixIndex, out Item? updatedSource, out ushort stolenHash, out int[] stolenValues)
                    || updatedSource is null)
                {
                    throw new AbortTransactionException("Could not locate selected explicit modifier on source item.");
                }

                if (ValidateResult(updatedSource, catalog, rolls) is { } invalid)
                    throw new AbortTransactionException(invalid);

                Item chargedOrb = ItemCatalog.Create(chargedBase) with
                {
                    Rarity = ItemRarity.Normal,
                    Identified = true,
                    ItemLevel = 1,
                    StackSize = 1,
                    Mods = [new ItemMod(ModSection.Enchant, stolenHash, stolenValues)],
                    ContentData = !string.IsNullOrWhiteSpace(view.ItemClass)
                        ? new Dictionary<string, string>(StringComparer.Ordinal) { [SourceClassContentKey] = view.ItemClass }
                        : null,
                    RequiredLevel = 0,
                };

                Item expectedLiveTargetItem = targetLoc.Item;
                Item expectedLiveCurrencyItem = usedLoc.Item;
                targetWasForeseeing = expectedLiveTargetItem.Foreseeing;

                // Begin mutations: ANY failure from here throws AbortTransactionException, rolling back SQLite
                // and evicting stale in-memory copies of both PlayerInventories and AccountStash.
                (bool consumed, InventoryItem? left) = ConsumeOneAtLocation(inventories, usedLoc, expectedLiveCurrencyItem);
                if (!consumed)
                    throw new AbortTransactionException("Orb of Siphoning changed concurrently before consumption.");

                InventoryItem? updatedTargetInv = ChangeItemAtLocation(inventories, targetLoc, expectedLiveTargetItem, updatedSource);
                if (updatedTargetInv is null)
                    throw new AbortTransactionException("Target item changed concurrently before siphon completed.");

                (byte X, byte Y)? freeCell = inventories.FreeCell(PlayerInventories.MainInventory, 1, 1, item => ShapeOf(catalog, item));
                if (freeCell is null)
                    throw new AbortTransactionException($"Need at least 1 free inventory cell for {SiphonProtocol.ChargedOrbDisplayName}.");

                InventoryItem placed = inventories.Add(PlayerInventories.MainInventory, freeCell.Value.X, freeCell.Value.Y, chargedOrb);

                committedInventories = inventories;
                committedUsedLoc = usedLoc;
                committedTargetLoc = targetLoc;
                usedLeft = left;
                changedTarget = updatedTargetInv;
                addedCharged = placed;
                stolenAffix = new StoredAffix(
                    ModId: chosen.ModId,
                    RolledValues: [.. stolenValues],
                    DisplayText: chosen.StatText,
                    IsPrefix: chosen.IsPrefix,
                    IsSuffix: chosen.IsSuffix,
                    Group: chosen.Group,
                    Families: chosen.Families,
                    ModHash16: stolenHash,
                    DisplayName: chosen.DisplayName,
                    Tier: 0,
                    IsCrafted: chosen.IsCrafted);
            });
        }
        catch (AbortTransactionException ex)
        {
            return new StealCommitResult(false, ex.Message);
        }

        if (committedInventories is null || committedUsedLoc is null || committedTargetLoc is null || changedTarget is null || addedCharged is null || stolenAffix is null)
            return new StealCommitResult(false, "Failed to commit siphon transaction.");

        if (targetWasForeseeing)
            player.ForesightRequest = null;

        var changes = new List<(AccountStash? Stash, int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)>
        {
            (committedUsedLoc.Stash, committedUsedLoc.Tab, committedUsedLoc.Row, [committedUsedLoc.ItemId], usedLeft is not null ? [usedLeft] : []),
            (committedTargetLoc.Stash, committedTargetLoc.Tab, committedTargetLoc.Row, [committedTargetLoc.ItemId], [changedTarget]),
            (null, null, PlayerInventories.MainInventory, [], [addedCharged]),
        };

        await SendInventoryDiffsAsync(player, committedInventories, changes, "siphon-orb steal").ConfigureAwait(false);
        await Program.Send(
            player,
            InstanceItems.ItemUsed(committedUsedLoc.Item.TypeHash, committedUsedLoc.InventoryId, committedUsedLoc.ItemId),
            "0x0263 siphon-orb empty used").ConfigureAwait(false);

        return new StealCommitResult(true, null, stolenAffix, addedCharged.Id);
    }

    public async Task<ImbueCommitResult> CommitImbueAsync(
        Player player,
        ItemLocation expectedCurrency,
        ItemLocation expectedTarget,
        int replaceIndex,
        SiphonSettings settings)
    {
        ItemCatalog catalog = Game.ItemsFor(player);
        ItemRolls? rolls = Game.RollsFor(player);

        PlayerInventories? committedInventories = null;
        ItemLocation? committedUsedLoc = null;
        ItemLocation? committedTargetLoc = null;
        InventoryItem? usedLeft = null;
        InventoryItem? changedTarget = null;
        AffixSnapshot? replacedSnapshot = null;
        StoredAffix? appliedAffix = null;
        bool targetWasForeseeing = false;

        try
        {
            RunAtomically(player, () =>
            {
                PlayerInventories inventories = Game.ItemsOf(player);
                ItemLocation? usedLoc = LocateItem(player, inventories, expectedCurrency.InventoryId, expectedCurrency.ItemId, out string? curErr);
                if (usedLoc is null)
                    throw new AbortTransactionException(curErr ?? "Charged Orb of Siphoning is no longer available.");

                StoredAffix? stored = ReadStoredAffix(usedLoc.Item, catalog);
                if (!expectedCurrency.Matches(usedLoc) || stored is null || stored.ModHash16 == 0)
                    throw new AbortTransactionException("Charged Orb of Siphoning changed or moved since the picker opened. Right-click the orb again.");

                ItemLocation? targetLoc = LocateItem(player, inventories, expectedTarget.InventoryId, expectedTarget.ItemId, out string? tgtErr);
                if (targetLoc is null)
                    throw new AbortTransactionException(tgtErr ?? "Destination item could not be located.");
                if (!expectedTarget.Matches(targetLoc))
                    throw new AbortTransactionException("Destination item changed or moved since the Siphon Picker opened. Right-click the orb again.");

                if (ValidateUseEligibility(player, inventories, usedLoc, targetLoc, catalog) is { } eligibilityError)
                    throw new AbortTransactionException(eligibilityError);

                string? compatibilityError = ValidateImbueItemCompatibility(
                    player,
                    targetLoc.Item,
                    stored,
                    catalog,
                    rolls,
                    settings.AllowCrossClassImbue);

                ItemAffixView view = InspectItem(expectedTarget.InventoryId, expectedTarget.ItemId, targetLoc.Item, catalog, rolls);
                if (ValidateStealTarget(view) is { } targetError)
                    throw new AbortTransactionException(targetError);
                (bool allowed, string? reason) = CanReplaceAffix(
                    view,
                    replaceIndex,
                    stored,
                    settings.AllowCrossSlotReplacement,
                    compatibilityError);
                if (!allowed)
                    throw new AbortTransactionException(reason ?? "Selected modifier cannot be replaced.");

                AffixSnapshot targetSnapshot = view.Affixes[replaceIndex];
                int[] appliedValues = settings.PreserveExactRolledValues
                    ? [.. stored.RolledValues]
                    : RerollValues(catalog.Mods, stored.ModHash16, stored.RolledValues);

                var replacementMod = new ItemMod(ModSection.Explicit, stored.ModHash16, appliedValues);
                if (!TryBuildWithReplacedExplicitMod(targetLoc.Item, replaceIndex, replacementMod, out Item? updatedTarget)
                    || updatedTarget is null)
                {
                    throw new AbortTransactionException("Could not locate target explicit modifier.");
                }

                if (ValidateResult(updatedTarget, catalog, rolls, replacementMod) is { } invalid)
                    throw new AbortTransactionException(invalid);

                Item expectedLiveTargetItem = targetLoc.Item;
                Item expectedLiveCurrencyItem = usedLoc.Item;
                targetWasForeseeing = expectedLiveTargetItem.Foreseeing;

                (bool consumed, InventoryItem? left) = ConsumeOneAtLocation(inventories, usedLoc, expectedLiveCurrencyItem);
                if (!consumed)
                    throw new AbortTransactionException("Charged Orb of Siphoning changed concurrently before consumption.");

                InventoryItem? updatedTargetInv = ChangeItemAtLocation(inventories, targetLoc, expectedLiveTargetItem, updatedTarget);
                if (updatedTargetInv is null)
                    throw new AbortTransactionException("Destination item changed concurrently before imbue completed.");

                committedInventories = inventories;
                committedUsedLoc = usedLoc;
                committedTargetLoc = targetLoc;
                usedLeft = left;
                changedTarget = updatedTargetInv;
                replacedSnapshot = targetSnapshot;
                appliedAffix = settings.PreserveExactRolledValues
                    ? stored
                    : RebuildStoredAffixForValues(catalog.Mods, stored, appliedValues);
            });
        }
        catch (AbortTransactionException ex)
        {
            return new ImbueCommitResult(false, ex.Message);
        }

        if (committedInventories is null || committedUsedLoc is null || committedTargetLoc is null || changedTarget is null || replacedSnapshot is null || appliedAffix is null)
            return new ImbueCommitResult(false, "Failed to commit imbue transaction.");

        if (targetWasForeseeing)
            player.ForesightRequest = null;

        var changes = new List<(AccountStash? Stash, int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)>
        {
            (committedUsedLoc.Stash, committedUsedLoc.Tab, committedUsedLoc.Row, [committedUsedLoc.ItemId], usedLeft is not null ? [usedLeft] : []),
            (committedTargetLoc.Stash, committedTargetLoc.Tab, committedTargetLoc.Row, [committedTargetLoc.ItemId], [changedTarget]),
        };

        await SendInventoryDiffsAsync(player, committedInventories, changes, "siphon-orb imbue").ConfigureAwait(false);
        await Program.Send(
            player,
            InstanceItems.ItemUsed(committedUsedLoc.Item.TypeHash, committedUsedLoc.InventoryId, committedUsedLoc.ItemId),
            "0x0263 siphon-orb charged used").ConfigureAwait(false);

        return new ImbueCommitResult(true, null, replacedSnapshot, appliedAffix);
    }

    public static PurgeScanSummary ScanSiphonOrbs(Player player)
    {
        int empty = 0, charged = 0;
        var pinned = new List<PurgePinnedOrb>();

        void Count(InventoryItem placement, AccountStash? stash, int tab, byte row)
        {
            int qty = Math.Max(1, (int)placement.Item.StackSize);
            if (placement.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash) empty += qty;
            else if (placement.Item.TypeHash == SiphonProtocol.ChargedOrbTypeHash) charged += qty;
            else return;
            pinned.Add(new(stash, tab, row, placement));
        }

        int CountStash(AccountStash stash)
        {
            int before = empty + charged;
            for (int tab = 0; tab < stash.Count; tab++)
                foreach (InventoryItem item in stash.Inventory(tab).Items)
                    Count(item, stash, tab, 0);
            return empty + charged - before;
        }

        PlayerInventories inventories = Game.ItemsOf(player);
        for (int row = 0; row < InstanceInventories.PlayerDefaults.Length; row++)
            foreach (InventoryItem item in inventories.Items((byte)row))
                Count(item, null, -1, (byte)row);

        int inventory = empty + charged;
        int personal = CountStash(Game.PersonalStashOf(player));
        int trade = player.Character.Ssf ? 0 : CountStash(Game.TradeStashOf(player));
        int guild = !player.Character.Ssf && GameEvents.CanManageGuildStash(player)
            ? CountStash(Game.GuildStashOf(player)) : 0;
        return new(empty, charged, inventory, personal, guild, trade, pinned);
    }

    public async Task<PurgeCommitResult> PurgeSiphonOrbsAsync(Player player, PurgeScanSummary expectedScan)
    {
        if (player.Closed || player.LeavingArea)
            return new PurgeCommitResult(false, "Connection is closing.");
        if (player.Trade is not null || player.Sale is not null)
            return new PurgeCommitResult(false, "Close any active trade or vendor sell window before running /siphon purge confirm.");

        PlayerInventories? committedInventories = null;
        var rowRemovals = new List<(byte Row, List<uint> Removed)>();
        var stashRemovals = new List<(AccountStash Stash, int Tab, List<uint> Removed)>();
        int removedEmpty = expectedScan.EmptyCount;
        int removedCharged = expectedScan.ChargedCount;

        try
        {
            RunAtomically(player, () =>
            {
                // Recheck access, then remove only the reviewed immutable placements.
                var live = ScanSiphonOrbs(player).PinnedOrbs;
                if (live.Count != expectedScan.PinnedOrbs.Count || live.Zip(expectedScan.PinnedOrbs).Any(pair =>
                    !ReferenceEquals(pair.First.Stash, pair.Second.Stash) || pair.First.Tab != pair.Second.Tab
                    || pair.First.Row != pair.Second.Row || !ReferenceEquals(pair.First.Placement, pair.Second.Placement)))
                    throw new AbortTransactionException("Orbs or stash access changed. Run '/siphon purge' again to review.");

                PlayerInventories inventories = Game.ItemsOf(player);
                foreach (var group in live.GroupBy(o => (o.Stash, o.Tab, o.Row)))
                {
                    var (stash, tab, row) = group.Key;
                    if (group.Any(o => o.Placement.Item.Reservation is not null || o.Placement.Item.Stolen))
                        throw new AbortTransactionException("Cannot purge a reserved or stolen Siphon Orb.");

                    var ids = group.Select(o => o.Placement.Id).ToList();
                    if (stash is null)
                    {
                        if (GameEvents.HoldsItems(player, row) || ids.Any(inventories.IsOffered))
                            throw new AbortTransactionException("Cannot purge a held or offered Siphon Orb.");
                        var taken = inventories.RemoveMany([.. ids.Select(id => (row, id))]);
                        if (taken.Count != ids.Count || taken.Zip(group).Any(pair => !ReferenceEquals(pair.First.Item, pair.Second.Placement)))
                            throw new AbortTransactionException("Inventory changed during purge. Please scan again.");
                        rowRemovals.Add((row, ids));
                    }
                    else
                    {
                        foreach (var orb in group)
                            if (!ReferenceEquals(stash.Take(tab, orb.Placement.Id), orb.Placement))
                                throw new AbortTransactionException("Stash changed during purge. Please scan again.");
                        stashRemovals.Add((stash, tab, ids));
                    }
                }
                committedInventories = inventories;
            });
        }
        catch (AbortTransactionException ex)
        {
            return new PurgeCommitResult(false, ex.Message);
        }

        if (committedInventories is null)
            return new PurgeCommitResult(false, "Purge transaction did not commit.");

        bool refreshEquipment = false;
        foreach ((byte row, List<uint> removed) in rowRemovals)
        {
            if (removed.Count == 0)
                continue;

            uint invId = PlayerInventories.InventoryId(row);
            uint rev = committedInventories.NextRevision(row);
            await Program.Send(
                player,
                InstanceItems.InventoryChange(invId, rev, removed, []),
                $"0x00bf inventory {invId}: siphon-orb purge").ConfigureAwait(false);

            if (PlayerInventories.ShowsOnModel(row))
                refreshEquipment = true;

            await GameEvents.RunInventoryChanged(player, row).ConfigureAwait(false);
        }

        if (refreshEquipment)
            await Game.SendEquipment(player, committedInventories).ConfigureAwait(false);

        foreach ((AccountStash stash, int tab, List<uint> removed) in stashRemovals)
        {
            if (removed.Count == 0)
                continue;

            // Only emit 0x00bf for tabs already loaded on this connection (avoid loading closed stashes).
            if (Game.HasTabSent(player, stash, tab))
            {
                await Game.SendTabChange(player, stash, tab, removed, [], $"0x00bf stash tab {tab}: siphon-orb purge")
                    .ConfigureAwait(false);
            }
        }

        int total = removedEmpty + removedCharged;
        string summary = total == 0
            ? "No Empty or Charged Orbs of Siphoning were found to purge. Your character and league stash are clean."
            : $"Purged {removedEmpty} Empty and {removedCharged} Charged Orb(s) of Siphoning ({total} total). If other characters on your account also carry Siphon Orbs, run '/siphon purge' on them before disabling siphon-orb.";

        return new PurgeCommitResult(true, summary, removedEmpty, removedCharged);
    }

    private StoredAffix RebuildStoredAffixForValues(ModCatalog mods, StoredAffix original, int[] values)
    {
        (string modId, string displayName, string statText, bool isPrefix, bool isSuffix, string group, IReadOnlyList<int> families, bool isCrafted) =
            DescribeMod(mods, original.ModHash16, values);
        return new StoredAffix(modId, values, statText, isPrefix, isSuffix, group, families, original.ModHash16, displayName, 0, isCrafted, original.SourceClass);
    }

    private static bool HasFamilyConflict(StoredAffix stored, AffixSnapshot remaining)
    {
        if (stored.Families.Count > 0 && remaining.Families.Count > 0)
        {
            for (int i = 0; i < stored.Families.Count; i++)
            {
                int fam = stored.Families[i];
                for (int j = 0; j < remaining.Families.Count; j++)
                {
                    if (remaining.Families[j] == fam)
                        return true;
                }
            }

            return false;
        }

        return !string.IsNullOrWhiteSpace(stored.Group)
            && string.Equals(remaining.Group, stored.Group, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlySet<string> BuildTargetItemTags(
        ItemCatalog.BaseType targetBase,
        Item targetItem,
        ModCatalog mods,
        ItemRolls? itemRolls,
        ItemInfluence influences)
    {
        IReadOnlySet<string> baseTags = itemRolls is not null
            ? itemRolls.TagsWith(targetBase, influences)
            : targetBase.Tags;

        HashSet<string>? merged = null;
        string? clusterTheme = ClusterJewels.ThemeOf(targetBase, targetItem)?.Tag;
        if (!string.IsNullOrEmpty(clusterTheme))
        {
            merged ??= new HashSet<string>(baseTags, StringComparer.Ordinal);
            merged.Add(clusterTheme);
        }

        foreach (ItemMod mod in targetItem.Mods)
        {
            if (mod.Section != ModSection.Explicit && mods.ByHash(mod.Hash) is { AddedTags.Count: > 0 } row)
            {
                merged ??= new HashSet<string>(baseTags, StringComparer.Ordinal);
                merged.UnionWith(row.AddedTags);
            }
        }

        return merged ?? baseTags;
    }

    private static int[] RerollValues(ModCatalog mods, ushort modHash, IReadOnlyList<int> fallback)
    {
        if (mods.ByHash(modHash) is not { } mod || mod.Stats.Count == 0)
            return [.. fallback];

        int[] rolled = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            var (min, max) = mod.RangeAt(i);
            rolled[i] = min < max ? (int)Random.Shared.NextInt64(min, (long)max + 1) : min;
        }

        return rolled;
    }

    private void RunAtomically(Player player, Action action)
    {
        // A nested transaction joins its caller. Catching an abort here would then
        // allow the outer transaction to commit a partially completed craft.
        if (!Saves.IsOpen || Saves.Db.InAtomic)
            throw new AbortTransactionException("The save store is unavailable or busy. Please retry.");

        try
        {
            Saves.Atomically(() =>
            {
                if (player.Closed || player.LeavingArea || player.Trade is not null || player.Sale is not null)
                    throw new AbortTransactionException("Connection or trade state changed. Please retry.");
                if (_stopping.IsCancellationRequested)
                    throw new AbortTransactionException("Orb of Siphoning is unloading.");
                action();
                if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea)
                    throw new AbortTransactionException("The session ended before the transaction completed.");
            });
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Console.WriteLine($"[siphon-orb] Save failed: {ex.Message}");
            throw new AbortTransactionException("Could not save the transaction. Reopen the picker or retry the command.");
        }
    }

    private static (bool Consumed, InventoryItem? Left) ConsumeOneAtLocation(
        PlayerInventories inventories,
        ItemLocation loc,
        Item expectedLiveItem)
    {
        if (loc.Tab is int tab && loc.Stash is { } stash)
        {
            if (expectedLiveItem.StackSize == 1)
            {
                InventoryItem? taken = stash.TakeMatching(tab, loc.ItemId,
                    (_, current) => ReferenceEquals(current, loc.InventoryItem));
                return (taken is not null, null);
            }

            InventoryItem? shrunk = stash.Change(tab, loc.ItemId, current =>
                ReferenceEquals(current, expectedLiveItem) && current.StackSize > 1
                    ? current with { StackSize = (ushort)(current.StackSize - 1) }
                    : throw new AbortTransactionException("Orb stack in stash changed concurrently."));
            return (shrunk is not null, shrunk);
        }

        InventoryItem? liveInv = inventories.Items(loc.Row).FirstOrDefault(i => i.Id == loc.ItemId);
        if (liveInv is null || !ReferenceEquals(liveInv.Item, expectedLiveItem) || liveInv.Item.StackSize < 1)
            return (false, null);

        PlayerInventories.Consumption? consumption = inventories.ConsumeOne(loc.Row, loc.ItemId);
        return consumption is null ? (false, null) : (true, consumption.Left);
    }

    private static InventoryItem? ChangeItemAtLocation(
        PlayerInventories inventories,
        ItemLocation loc,
        Item expectedLiveItem,
        Item updated)
    {
        if (loc.Tab is int tab && loc.Stash is { } stash)
        {
            return stash.Change(tab, loc.ItemId, current =>
                ReferenceEquals(current, expectedLiveItem)
                    ? updated
                    : throw new AbortTransactionException("Target item in stash changed concurrently."));
        }

        return inventories.Change(loc.Row, loc.ItemId, current =>
            ReferenceEquals(current, expectedLiveItem)
                ? updated
                : throw new AbortTransactionException("Target item in inventory changed concurrently."));
    }

    private static async Task SendInventoryDiffsAsync(
        Player player,
        PlayerInventories inventories,
        IEnumerable<(AccountStash? Stash, int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)> changes,
        string label)
    {
        var order = new List<(AccountStash? Stash, int? Tab, byte Row)>();
        var buckets = new Dictionary<(AccountStash? Stash, int? Tab, byte Row), (List<uint> Removed, List<InventoryItem> Added)>();

        foreach (var (stash, tab, row, removed, added) in changes)
        {
            var key = (stash, tab, row);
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
        foreach (var key in order)
        {
            var (stash, tab, row) = key;
            var (removed, added) = buckets[key];
            if (removed.Count == 0 && added.Count == 0)
                continue;

            if (tab is int stashTab && stash is not null)
            {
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

                await GameEvents.RunInventoryChanged(player, row).ConfigureAwait(false);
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

        // Clear Hinekora's Lock foreseeing state whenever an item is modified (SO-08).
        updated = ItemRolls.ClearForesee(source with { Mods = kept });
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

        // Clear Hinekora's Lock foreseeing state whenever an item is modified (SO-08).
        updated = ItemRolls.ClearForesee(target with { Mods = nextMods });
        return true;
    }

    private (string ModId, string DisplayName, string StatText, bool IsPrefix, bool IsSuffix, string Group, IReadOnlyList<int> Families, bool IsCrafted)
        DescribeMod(ModCatalog mods, ushort modHash, int[] values)
    {
        ModCatalog.Mod? mod = mods.ByHash(modHash);
        if (mod is null)
        {
            return ($"0x{modHash:X4}", $"Mod 0x{modHash:X4}", $"Modifier 0x{modHash:X4} ({string.Join(", ", values)})",
                false, false, string.Empty, [], false);
        }

        bool isPrefix = mod.GenerationType == ItemRolls.Prefix;
        bool isSuffix = mod.GenerationType == ItemRolls.Suffix;
        bool isCrafted = mod.Domain == 9;
        IReadOnlyList<int> families = mod.Families;
        string group = families.Count > 0
            ? "Family:" + string.Join(",", families.OrderBy(f => f))
            : !string.IsNullOrEmpty(mod.ModType) ? mod.ModType : mod.Id;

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

        return (mod.Id, mod.Name, statText, isPrefix, isSuffix, group, families, isCrafted);
    }

    /// <summary>
    /// Computes true PoE affix tiers (T1 = highest level tier in that mod's family/ModType for the item base
    /// at ilvl 100) so trailing internal digits in mod IDs are never displayed as fake tiers (SO-10).
    /// Single-tier or special/crafted mods receive tier 0 (badge omitted).
    /// </summary>
    private static Dictionary<ushort, int> GetTierMap(
        ItemRolls rolls,
        ModCatalog mods,
        ItemCatalog.BaseType baseType,
        ItemInfluence influences)
    {
        TierCache cache = TierLookupCache.GetValue(rolls, static _ => new TierCache());
        return cache.GetOrBuild(rolls, mods.Revision, baseType, influences);
    }

    private sealed class TierCache
    {
        private readonly ConcurrentDictionary<(int BaseRow, ItemInfluence Influences, long ModRevision), Dictionary<ushort, int>> _maps = new();

        public Dictionary<ushort, int> GetOrBuild(
            ItemRolls rolls,
            long modRevision,
            ItemCatalog.BaseType baseType,
            ItemInfluence influences)
        {
            return _maps.GetOrAdd((baseType.Row, influences, modRevision), _ =>
            {
                IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool = rolls.Pool(baseType, itemLevel: 100, influences);
                var groups = new Dictionary<(int Domain, int GenType, string ModType, string FamiliesKey), List<ModCatalog.Mod>>();

                for (int i = 0; i < pool.Count; i++)
                {
                    ModCatalog.Mod m = pool[i].Mod;
                    if (m.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix) || m.Families.Count == 0)
                        continue;

                    string famKey = string.Join(',', m.Families.OrderBy(f => f));
                    var key = (m.Domain, m.GenerationType, m.ModType, famKey);
                    if (!groups.TryGetValue(key, out List<ModCatalog.Mod>? list))
                    {
                        list = [];
                        groups[key] = list;
                    }

                    list.Add(m);
                }

                var result = new Dictionary<ushort, int>();
                foreach (List<ModCatalog.Mod> ladder in groups.Values)
                {
                    if (ladder.Count < 2)
                        continue;

                    ladder.Sort(static (a, b) =>
                    {
                        int cmp = b.Level.CompareTo(a.Level);
                        if (cmp != 0) return cmp;
                        int aMag = a.Stats.Count > 0 ? Math.Abs(a.RangeAt(0).Max) : 0;
                        int bMag = b.Stats.Count > 0 ? Math.Abs(b.RangeAt(0).Max) : 0;
                        cmp = bMag.CompareTo(aMag);
                        return cmp != 0 ? cmp : b.Row.CompareTo(a.Row);
                    });

                    for (int idx = 0; idx < ladder.Count; idx++)
                        result[ladder[idx].Hash] = idx + 1;
                }

                return result;
            });
        }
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
