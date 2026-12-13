// Derived from Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/Server/SiphonAffixService.cs. Licensed under the Apache License, Version 2.0.
// Modified by Gerden for Forbidden Crafting: rewritten as shared helpers for its currencies. See docs/SIPHON_ORIGIN.md.
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>Inventory helpers taken from Siphon Orb 1.1.1 (SiphonAffixService): one atomic save transaction for every
/// change of a craft, and the client's inventory and stash diffs after it.</summary>
public static class Inventory
{
    const byte StashRow = 26;

    /// <summary>Where an item is: a stash tab, or a row of the character's inventories.</summary>
    public sealed record Location(int? Tab, byte Row, uint InventoryId, uint ItemId, Item Item, bool IsWorn);

    public static bool IsWornRow(byte row) =>
        row == PlayerInventories.PassiveJewels
        || row is >= PlayerInventories.BodyArmour and <= PlayerInventories.Flask
        || row is 54 or 78 or PlayerInventories.Ring3;

    public static bool CanUseStash(Player player) =>
        Game.StashItemsUsable(player) && !player.GuildStashOpen && !player.TradeStashOpen;

    static bool PrivateTab(AccountStash stash, int tab) =>
        stash.IsShownTab(tab) && !stash.IsPublic(tab) && stash.TabType(tab) is not (StashRules.Trade or StashRules.Folder);

    public static bool Accessible(Player player, PlayerInventories items, AccountStash stash, Location at) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !at.Item.MercenaryLocked
        && Game.ItemsFor(player).ByHash(at.Item.TypeHash) is { Supported: true }
        && (at.Tab is int tab ? CanUseStash(player) && PrivateTab(stash, tab)
            : (at.Row == PlayerInventories.MainInventory || at.Row == PlayerInventories.ExpandedInventory && Game.ExpandedInventoryGranted(player))
                && !items.IsOffered(at.ItemId) && !GameEvents.HoldsItems(player, at.Row));

    public static Location? Locate(PlayerInventories inventories, AccountStash? stash, uint inventoryId, uint itemId)
    {
        if (stash is not null && stash.TabOf(inventoryId) is int tab && tab >= 0)
        {
            var (_, items) = stash.Inventory(tab);
            return items.FirstOrDefault(i => i.Id == itemId) is { } found ? new(tab, StashRow, inventoryId, itemId, found.Item, false) : null;
        }
        if (inventories.RowOf(itemId) is byte row && PlayerInventories.InventoryId(row) == inventoryId && inventories.Items(row).FirstOrDefault(i => i.Id == itemId) is { } item)
            return new(null, row, PlayerInventories.InventoryId(row), itemId, item.Item, IsWornRow(row));
        return null;
    }

    /// <summary>The first stack of a currency, the inventory first, then the private stash tabs.</summary>
    public static (uint InventoryId, uint ItemId)? LocateStack(PlayerInventories inventories, AccountStash? stash, uint typeHash)
    {
        foreach (var i in inventories.Items(PlayerInventories.MainInventory))
            if (i.Item.TypeHash == typeHash && i.Item.StackSize > 0) return (PlayerInventories.InventoryId(PlayerInventories.MainInventory), i.Id);
        if (stash is null) return null;
        for (int tab = 0; tab < stash.Count; tab++)
        {
            if (!PrivateTab(stash, tab)) continue;
            foreach (var i in stash.Inventory(tab).Items)
                if (i.Item.TypeHash == typeHash && i.Item.StackSize > 0) return (stash.InventoryOf(tab), i.Id);
        }
        return null;
    }

    public static (bool Consumed, InventoryItem? Left) ConsumeOne(PlayerInventories inventories, AccountStash stash, Location at)
    {
        if (at.Tab is int tab)
        {
            if (at.Item.StackSize <= 1) return (stash.Take(tab, at.ItemId) is not null, null);
            var shrunk = stash.Shrink(tab, at.ItemId, 1);
            return (shrunk is not null, shrunk);
        }
        var consumption = inventories.ConsumeOne(at.Row, at.ItemId);
        return consumption is null ? (false, null) : (true, consumption.Left);
    }

    public static InventoryItem? Change(PlayerInventories inventories, AccountStash stash, Location at, Item updated) =>
        at.Tab is int tab ? stash.Change(tab, at.ItemId, _ => updated) : inventories.Change(at.Row, at.ItemId, _ => updated);

    public static void RunAtomically(Action action)
    {
        Saves.Atomically(action);
    }

    public static PlayerInventories.Shape? ShapeOf(ItemCatalog catalog, Item item)
    {
        if (catalog.ByHash(item.TypeHash) is not { } t) return null;
        Func<Item>? fullStack = t.BecomesWhenFull && catalog.Row(t.FullStackRow) is { Supported: true } full
            ? () => ItemCatalog.Create(full)
            : null;
        return new PlayerInventories.Shape(t.Width, t.Height, t.Class, Math.Max((ushort)1, t.MaxStack), fullStack, t.IsFossil);
    }

    /// <summary>Adds up to <paramref name="count"/> of a currency to the main inventory, stacking; how many fit.</summary>
    public static async Task<int> Grant(Player player, Currency currency, int count)
    {
        var catalog = Game.ItemsFor(player);
        var inventories = Game.ItemsOf(player);
        if (catalog.ByHash(currency.TypeHash) is not { Supported: true } type || type.Id != currency.Id) return 0;
        var template = ItemCatalog.Create(type) with { Identified = true };
        var removed = new List<uint>();
        var fresh = new HashSet<uint>();
        var added = new List<InventoryItem>();
        int remaining = count;
        RunAtomically(() =>
        {
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, currency.MaxStack);
                var stacking = inventories.AddStacked(PlayerInventories.MainInventory, template with { StackSize = (ushort)chunk },
                    item => ShapeOf(catalog, item));
                int granted = chunk - stacking.Left;
                remaining -= granted;
                foreach (var changed in stacking.Changed)
                {
                    if (!fresh.Contains(changed.Id) && !removed.Contains(changed.Id)) removed.Add(changed.Id);
                    added.RemoveAll(e => e.Id == changed.Id);
                    added.Add(changed);
                }
                foreach (var a in stacking.Added) { fresh.Add(a.Id); added.Add(a); }
                if (!stacking.Any || granted == 0) break;
            }
        });
        int total = count - remaining;
        if (total > 0)
            await SendDiffs(player, inventories, null, [(null, PlayerInventories.MainInventory, removed, added)], $"forbiddencrafting grant {total}x {currency.Name}");
        return total;
    }

    public static async Task SendDiffs(Player player, PlayerInventories inventories, AccountStash? stash,
        IEnumerable<(int? Tab, byte Row, IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Added)> changes, string label)
    {
        var order = new List<(int? Tab, byte Row)>();
        var buckets = new Dictionary<(int? Tab, byte Row), (List<uint> Removed, List<InventoryItem> Added)>();
        foreach (var (tab, row, removed, added) in changes)
        {
            if (!buckets.TryGetValue((tab, row), out var bucket)) { bucket = ([], []); buckets[(tab, row)] = bucket; order.Add((tab, row)); }
            bucket.Removed.AddRange(removed);
            bucket.Added.AddRange(added);
        }
        bool equipment = false;
        foreach (var (tab, row) in order)
        {
            var (removed, added) = buckets[(tab, row)];
            if (removed.Count == 0 && added.Count == 0) continue;
            if (tab is int stashTab)
            {
                if (stash is not null) await Game.SendTabChange(player, stash, stashTab, removed, added, $"0x00bf stash tab {stashTab}: {label}");
            }
            else
            {
                uint inv = PlayerInventories.InventoryId(row);
                await Program.Send(player, InstanceItems.InventoryChange(inv, inventories.NextRevision(row), removed, added), $"0x00bf inventory {inv}: {label}");
                if (PlayerInventories.ShowsOnModel(row)) equipment = true;
            }
        }
        if (equipment) await Game.SendEquipment(player, inventories);
    }
}
