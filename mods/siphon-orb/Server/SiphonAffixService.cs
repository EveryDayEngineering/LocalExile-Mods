using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SiphonOrb;

internal sealed record ItemLocation(
    AccountStash? Stash,
    int? Tab,
    byte StashKind,
    byte Row,
    uint InventoryId,
    uint ItemId,
    InventoryItem InventoryItem,
    Item Item,
    bool IsWorn)
{
    public ItemMoves.Spot ToSpot() => new(Tab, Row, ItemId);
}

internal sealed record ModFingerprint(ushort Hash, int[] Values)
{
    public bool Matches(ItemMod mod) =>
        mod.Hash == Hash && mod.Values.SequenceEqual(Values);
}

internal sealed record ItemFingerprint(
    byte? StashKind,
    int? StashTab,
    byte InventoryRow,
    uint InventoryId,
    uint ItemId,
    byte X,
    byte Y,
    uint TypeHash,
    ItemRarity Rarity,
    bool Identified,
    bool Corrupted,
    bool Mirrored,
    bool Vestigial,
    int FracturedCount,
    IReadOnlyList<ModFingerprint> ExplicitMods)
{
    public static ItemFingerprint Capture(ItemLocation loc)
    {
        var explicits = new List<ModFingerprint>();
        foreach (ItemMod mod in loc.Item.Mods)
        {
            if (mod.Section == ModSection.Explicit)
                explicits.Add(new ModFingerprint(mod.Hash, [.. mod.Values]));
        }

        return new ItemFingerprint(
            StashKind: loc.Stash is not null ? loc.StashKind : null,
            StashTab: loc.Tab,
            InventoryRow: loc.Row,
            InventoryId: loc.InventoryId,
            ItemId: loc.ItemId,
            X: loc.InventoryItem.X,
            Y: loc.InventoryItem.Y,
            TypeHash: loc.Item.TypeHash,
            Rarity: loc.Item.Rarity,
            Identified: loc.Item.Identified,
            Corrupted: loc.Item.Corrupted,
            Mirrored: loc.Item.Mirrored,
            Vestigial: loc.Item.Vestigial,
            FracturedCount: loc.Item.FracturedCount,
            ExplicitMods: explicits);
    }

    public bool Matches(ItemLocation live)
    {
        byte? liveKind = live.Stash is not null ? live.StashKind : null;
        if (liveKind != StashKind
            || live.Tab != StashTab
            || live.Row != InventoryRow
            || live.InventoryId != InventoryId
            || live.ItemId != ItemId
            || live.InventoryItem.X != X
            || live.InventoryItem.Y != Y)
        {
            return false;
        }

        Item item = live.Item;
        if (item.TypeHash != TypeHash
            || item.Rarity != Rarity
            || item.Identified != Identified
            || item.Corrupted != Corrupted
            || item.Mirrored != Mirrored
            || item.Vestigial != Vestigial
            || item.FracturedCount != FracturedCount)
        {
            return false;
        }

        int explicitIdx = 0;
        foreach (ItemMod mod in item.Mods)
        {
            if (mod.Section != ModSection.Explicit)
                continue;

            if (explicitIdx >= ExplicitMods.Count || !ExplicitMods[explicitIdx].Matches(mod))
                return false;

            explicitIdx++;
        }

        return explicitIdx == ExplicitMods.Count;
    }
}

internal sealed record CurrencyFingerprint(
    byte? StashKind,
    int? StashTab,
    byte InventoryRow,
    uint InventoryId,
    uint ItemId,
    uint TypeHash,
    ushort StoredModHash16,
    int[] StoredModValues)
{
    public static CurrencyFingerprint Capture(ItemLocation loc, StoredAffix? stored) =>
        new(
            StashKind: loc.Stash is not null ? loc.StashKind : null,
            StashTab: loc.Tab,
            InventoryRow: loc.Row,
            InventoryId: loc.InventoryId,
            ItemId: loc.ItemId,
            TypeHash: loc.Item.TypeHash,
            StoredModHash16: stored?.ModHash16 ?? 0,
            StoredModValues: stored is not null ? [.. stored.RolledValues] : []);

    public bool Matches(ItemLocation live, StoredAffix? liveStored)
    {
        byte? liveKind = live.Stash is not null ? live.StashKind : null;
        if (liveKind != StashKind
            || live.Tab != StashTab
            || live.Row != InventoryRow
            || live.InventoryId != InventoryId
            || live.ItemId != ItemId
            || live.Item.TypeHash != TypeHash
            || live.Item.StackSize < 1)
        {
            return false;
        }

        if (TypeHash == SiphonProtocol.ChargedOrbTypeHash)
        {
            if (liveStored is null
                || liveStored.ModHash16 != StoredModHash16
                || !liveStored.RolledValues.SequenceEqual(StoredModValues))
            {
                return false;
            }
        }

        return true;
    }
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

internal enum PurgeContainerKind : byte
{
    Inventory = 0,
    PersonalStash = 1,
    TradeStash = 2,
    GuildStash = 3,
}

internal sealed record PurgePinnedOrb(
    PurgeContainerKind Container,
    byte Row,
    int Tab,
    uint ItemId,
    uint TypeHash,
    ushort StackSize,
    string ContentFingerprint);

internal sealed record PurgeScanSummary(
    int EmptyCount,
    int ChargedCount,
    int InventoryCount,
    int PersonalStashCount,
    int GuildStashCount,
    int TradeStashCount,
    bool IncludedGuildStash,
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
    private const byte AtlasRelicLegacyRow = 62;
    private const byte AtlasRelicBoard1Row = 89;
    private const byte AtlasRelicBoard2Row = 90;
    private const byte AtlasRelicBoard3Row = 91;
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

    public SiphonAffixService(StatDescriptions? statDescriptions)
    {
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

    public static bool IsProtectedEquippedOrSpecialRow(byte row, uint itemId)
    {
        if (Game.Worn(new ItemMoves.Spot(null, row, itemId)))
            return true;

        return PlayerInventories.IsMercenaryRow(row)
            || row == PlayerInventories.AnimatedGuardianEquipment
            || row == PlayerInventories.Cursor
            || row is AtlasRelicLegacyRow or AtlasRelicBoard1Row or AtlasRelicBoard2Row or AtlasRelicBoard3Row;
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
            if (player.Character.Ssf || !player.GuildStashOpen || !GameEvents.CanManageGuildStash(player) || !Game.StashItemsUsable(player))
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

            return new ItemLocation(guild, guildTab, InstanceStash.Guild, StashInventoryRow, inventoryId, itemId, guildInvItem, guildInvItem.Item, IsWorn: false);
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

            return new ItemLocation(personal, tab, InstanceStash.Personal, StashInventoryRow, inventoryId, itemId, stashInvItem, stashInvItem.Item, IsWorn: false);
        }

        if (PlayerInventories.Row(inventoryId) is not byte row)
            return null;

        if (row == PlayerInventories.ExpandedInventory && !Game.ExpandedInventoryGranted(player))
        {
            refusalReason = "Expanded inventory is not available.";
            return null;
        }

        InventoryItem? invItem = inventories.Items(row).FirstOrDefault(i => i.Id == itemId);
        if (invItem is null)
            return null;

        bool isWorn = Game.Worn(new ItemMoves.Spot(null, row, itemId));
        return new ItemLocation(null, null, 0, row, inventoryId, itemId, invItem, invItem.Item, isWorn);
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

        // Equipped / worn / mercenary / cursor / relic slots.
        if (currencyLoc.Tab is null && IsProtectedEquippedOrSpecialRow(currencyLoc.Row, currencyLoc.ItemId))
            return "Currency orb must be in your inventory or an open stash tab.";

        if (targetLoc.Item.MercenaryLocked
            || (targetLoc.Tab is null && PlayerInventories.IsMercenaryRow(targetLoc.Row)))
        {
            return "Mercenary gear cannot be modified while equipped or locked.";
        }

        if (targetLoc.Tab is null && IsProtectedEquippedOrSpecialRow(targetLoc.Row, targetLoc.ItemId))
            return "Unequip the item before modifying it with Orb of Siphoning.";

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
        IReadOnlySet<int> fracturedIndexes = item.FracturedIndexes();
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
                IsFractured: fracturedIndexes.Contains(rawIdx),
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
        if (view.Affixes.Count == 0)
            return "Target item has no explicit modifiers to siphon.";
        if (view.Affixes.All(a => a.IsFractured))
            return "All explicit modifiers on this item are fractured and cannot be siphoned.";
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

        if (mod.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix))
            return "Stored modifier is not an explicit Prefix or Suffix.";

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

    public static async Task<(bool Success, string Message)> GrantEmptyOrbsAsync(Player player, ushort count)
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
            RunAtomically(() =>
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
        CurrencyFingerprint expectedCurrency,
        ItemFingerprint expectedTarget,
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
            RunAtomically(() =>
            {
                // Re-read ALL live state inside Saves.Atomically so concurrent modifications (including guild stash)
                // are strictly serialized and validated against the exact pinned session fingerprints.
                PlayerInventories inventories = Game.ItemsOf(player);
                ItemLocation? usedLoc = LocateItem(player, inventories, expectedCurrency.InventoryId, expectedCurrency.ItemId, out string? curErr);
                if (usedLoc is null)
                    throw new AbortTransactionException(curErr ?? "Orb of Siphoning is no longer available.");
                if (!expectedCurrency.Matches(usedLoc, liveStored: null))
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
                if (chosen.IsFractured)
                    throw new AbortTransactionException("Fractured modifiers cannot be siphoned.");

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

                Item chargedOrb = ItemCatalog.Create(chargedBase) with
                {
                    Rarity = ItemRarity.Normal,
                    Identified = true,
                    ItemLevel = 1,
                    RequiredLevel = 0,
                    StackSize = 1,
                    Mods = [new ItemMod(ModSection.Enchant, stolenHash, stolenValues)],
                    ContentData = !string.IsNullOrWhiteSpace(view.ItemClass)
                        ? new Dictionary<string, string>(StringComparer.Ordinal) { [SourceClassContentKey] = view.ItemClass }
                        : null,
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
        CurrencyFingerprint expectedCurrency,
        ItemFingerprint expectedTarget,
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
            RunAtomically(() =>
            {
                PlayerInventories inventories = Game.ItemsOf(player);
                ItemLocation? usedLoc = LocateItem(player, inventories, expectedCurrency.InventoryId, expectedCurrency.ItemId, out string? curErr);
                if (usedLoc is null)
                    throw new AbortTransactionException(curErr ?? "Charged Orb of Siphoning is no longer available.");

                StoredAffix? stored = ReadStoredAffix(usedLoc.Item, catalog);
                if (!expectedCurrency.Matches(usedLoc, stored) || stored is null || stored.ModHash16 == 0)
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

    private static string BuildPurgeOrbFingerprint(Item item)
    {
        var sb = new System.Text.StringBuilder();
        foreach (ItemMod m in item.Mods)
        {
            sb.Append((int)m.Section).Append(':').Append(m.Hash).Append(':');
            for (int i = 0; i < m.Values.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(m.Values[i]);
            }
            sb.Append(';');
        }
        if (item.ContentData is { Count: > 0 } data)
        {
            foreach (KeyValuePair<string, string> kv in data.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value);
            }
        }
        return sb.ToString();
    }

    public static PurgeScanSummary ScanSiphonOrbs(Player player)
    {
        int empty = 0, charged = 0;
        int invCount = 0, personalCount = 0, guildCount = 0, tradeCount = 0;
        var pinned = new List<PurgePinnedOrb>();
        bool includeGuild = !player.Character.Ssf && GameEvents.CanManageGuildStash(player);

        PlayerInventories inventories = Game.ItemsOf(player);
        for (int row = 0; row < InstanceInventories.PlayerDefaults.Length; row++)
        {
            foreach (InventoryItem item in inventories.Items((byte)row))
            {
                if (item.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash)
                {
                    int qty = Math.Max(1, (int)item.Item.StackSize);
                    empty += qty;
                    invCount += qty;
                    pinned.Add(new PurgePinnedOrb(PurgeContainerKind.Inventory, (byte)row, -1, item.Id, item.Item.TypeHash, item.Item.StackSize, BuildPurgeOrbFingerprint(item.Item)));
                }
                else if (item.Item.TypeHash == SiphonProtocol.ChargedOrbTypeHash)
                {
                    int qty = Math.Max(1, (int)item.Item.StackSize);
                    charged += qty;
                    invCount += qty;
                    pinned.Add(new PurgePinnedOrb(PurgeContainerKind.Inventory, (byte)row, -1, item.Id, item.Item.TypeHash, item.Item.StackSize, BuildPurgeOrbFingerprint(item.Item)));
                }
            }
        }

        CountStash(Game.PersonalStashOf(player), PurgeContainerKind.PersonalStash, pinned, ref empty, ref charged, ref personalCount);

        if (!player.Character.Ssf)
        {
            CountStash(Game.TradeStashOf(player), PurgeContainerKind.TradeStash, pinned, ref empty, ref charged, ref tradeCount);
            if (includeGuild)
                CountStash(Game.GuildStashOf(player), PurgeContainerKind.GuildStash, pinned, ref empty, ref charged, ref guildCount);
        }

        return new PurgeScanSummary(empty, charged, invCount, personalCount, guildCount, tradeCount, includeGuild, pinned);

        static void CountStash(AccountStash stash, PurgeContainerKind kind, List<PurgePinnedOrb> outPinned, ref int emptyTotal, ref int chargedTotal, ref int bucketTotal)
        {
            int count = stash.Count;
            for (int tab = 0; tab < count; tab++)
            {
                foreach (InventoryItem item in stash.Inventory(tab).Items)
                {
                    if (item.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash)
                    {
                        int qty = Math.Max(1, (int)item.Item.StackSize);
                        emptyTotal += qty;
                        bucketTotal += qty;
                        outPinned.Add(new PurgePinnedOrb(kind, 0, tab, item.Id, item.Item.TypeHash, item.Item.StackSize, BuildPurgeOrbFingerprint(item.Item)));
                    }
                    else if (item.Item.TypeHash == SiphonProtocol.ChargedOrbTypeHash)
                    {
                        int qty = Math.Max(1, (int)item.Item.StackSize);
                        chargedTotal += qty;
                        bucketTotal += qty;
                        outPinned.Add(new PurgePinnedOrb(kind, 0, tab, item.Id, item.Item.TypeHash, item.Item.StackSize, BuildPurgeOrbFingerprint(item.Item)));
                    }
                }
            }
        }
    }

    public static async Task<PurgeCommitResult> PurgeSiphonOrbsAsync(Player player, PurgeScanSummary expectedScan)
    {
        if (player.Closed || player.LeavingArea)
            return new PurgeCommitResult(false, "Connection is closing.");
        if (player.Trade is not null || player.Sale is not null)
            return new PurgeCommitResult(false, "Close any active trade or vendor sell window before running /siphon purge confirm.");

        PlayerInventories? committedInventories = null;
        var rowRemovals = new List<(byte Row, List<uint> Removed)>();
        var stashRemovals = new List<(AccountStash Stash, int Tab, List<uint> Removed)>();
        int removedEmpty = 0;
        int removedCharged = 0;

        try
        {
            RunAtomically(() =>
            {
                if (player.Trade is not null || player.Sale is not null)
                    throw new AbortTransactionException("Close any active trade or vendor sell window before purging.");

                // Re-scan every accessible container inside Saves.Atomically and verify exact equality against
                // the reviewed scan snapshot (including guild stash permissions, item IDs, quantities, and stored rolls).
                PurgeScanSummary liveScan = ScanSiphonOrbs(player);
                if (liveScan.IncludedGuildStash != expectedScan.IncludedGuildStash
                    || liveScan.PinnedOrbs.Count != expectedScan.PinnedOrbs.Count
                    || !new HashSet<PurgePinnedOrb>(liveScan.PinnedOrbs).SetEquals(expectedScan.PinnedOrbs))
                {
                    throw new AbortTransactionException(
                        "Siphon Orbs in your inventory or accessible stashes (including Guild Stash) changed since '/siphon purge' scan. Run '/siphon purge' again to review before confirming.");
                }

                PlayerInventories inventories = Game.ItemsOf(player);
                for (int rowIdx = 0; rowIdx < InstanceInventories.PlayerDefaults.Length; rowIdx++)
                {
                    byte row = (byte)rowIdx;
                    var toRemove = new List<(byte Row, uint Id, uint TypeHash, ushort StackSize)>();
                    foreach (InventoryItem item in inventories.Items(row))
                    {
                        if (item.Item.TypeHash is not (SiphonProtocol.EmptyOrbTypeHash or SiphonProtocol.ChargedOrbTypeHash))
                            continue;

                        if (inventories.IsOffered(item.Id))
                            throw new AbortTransactionException("Cannot purge while a Siphon Orb is offered in a trade or vendor sale.");

                        toRemove.Add((row, item.Id, item.Item.TypeHash, item.Item.StackSize));
                    }

                    if (toRemove.Count == 0)
                        continue;

                    (byte Row, uint Id)[] ids = [.. toRemove.Select(x => (x.Row, x.Id))];
                    IReadOnlyList<(byte Row, InventoryItem Item)> taken = inventories.RemoveMany(ids, includeReserved: true);
                    if (taken.Count != ids.Length)
                        throw new AbortTransactionException("Inventory changed concurrently during purge. Please retry.");

                    var removedIds = new List<uint>(taken.Count);
                    foreach ((_, InventoryItem item) in taken)
                    {
                        removedIds.Add(item.Id);
                        int qty = Math.Max(1, (int)item.Item.StackSize);
                        if (item.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash) removedEmpty += qty;
                        else removedCharged += qty;
                    }

                    rowRemovals.Add((row, removedIds));
                }

                PurgeStash(Game.PersonalStashOf(player), stashRemovals, ref removedEmpty, ref removedCharged);

                if (!player.Character.Ssf)
                {
                    PurgeStash(Game.TradeStashOf(player), stashRemovals, ref removedEmpty, ref removedCharged);
                    if (expectedScan.IncludedGuildStash)
                        PurgeStash(Game.GuildStashOf(player), stashRemovals, ref removedEmpty, ref removedCharged);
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

        static void PurgeStash(
            AccountStash stash,
            List<(AccountStash Stash, int Tab, List<uint> Removed)> outRemovals,
            ref int emptyRemoved,
            ref int chargedRemoved)
        {
            int tabCount = stash.Count;
            for (int tab = 0; tab < tabCount; tab++)
            {
                List<uint>? matchingIds = null;
                foreach (InventoryItem item in stash.Inventory(tab).Items)
                {
                    if (item.Item.TypeHash is SiphonProtocol.EmptyOrbTypeHash or SiphonProtocol.ChargedOrbTypeHash)
                    {
                        matchingIds ??= [];
                        matchingIds.Add(item.Id);
                    }
                }

                if (matchingIds is null)
                    continue;

                var takenIds = new List<uint>(matchingIds.Count);
                foreach (uint id in matchingIds)
                {
                    InventoryItem? taken = stash.Take(tab, id);
                    if (taken is null)
                        throw new AbortTransactionException("Stash contents changed concurrently during purge. Please retry.");

                    takenIds.Add(taken.Id);
                    int qty = Math.Max(1, (int)taken.Item.StackSize);
                    if (taken.Item.TypeHash == SiphonProtocol.EmptyOrbTypeHash) emptyRemoved += qty;
                    else chargedRemoved += qty;
                }

                outRemovals.Add((stash, tab, takenIds));
            }
        }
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
        ItemLocation loc,
        Item expectedLiveItem)
    {
        if (loc.Tab is int tab && loc.Stash is { } stash)
        {
            InventoryItem? live = stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == loc.ItemId);
            if (live is null || !ReferenceEquals(live.Item, expectedLiveItem) || live.Item.StackSize < 1)
                return (false, null);

            if (live.Item.StackSize <= 1)
            {
                InventoryItem? taken = stash.Take(tab, loc.ItemId);
                return (taken is not null && ReferenceEquals(taken.Item, expectedLiveItem), null);
            }

            InventoryItem? shrunk = stash.Shrink(tab, loc.ItemId, 1);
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
