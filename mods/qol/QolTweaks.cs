using GameServer.Core.Protocol.Instance;

public sealed partial class QolMod
{
    const string CopiesTab = "Unique Copies";

    /// <summary>The "Unique Copies" quad tab, made the first time a copy needs it.</summary>
    static int CopiesTabOf(AccountStash stash, bool make)
    {
        var tab = stash.Records(null).FirstOrDefault(t => !t.Hidden && t.HiddenKey == 0 && t.Name.Equals(CopiesTab, StringComparison.OrdinalIgnoreCase));
        if (tab is not null) return tab.Index;
        if (!make) return -1;
        int index = stash.AddTabs(7, 1, CopiesTab, 0xaf, 0x60, 0x25)[0];
        stash.Rename(index, CopiesTab);
        return index;
    }

    DateTime _nextRefill;

    /// <summary>A unique tab cell left empty by taking its unique out gets the next copy from the copies tab.</summary>
    async Task RefillUniques(Player player)
    {
        if (!_choices.UniqueCopies || !player.StashOpen || DateTime.UtcNow < _nextRefill) return;
        _nextRefill = DateTime.UtcNow.AddSeconds(1);
        var stash = Game.StashOf(player);
        int copies = CopiesTabOf(stash, make: false);
        var uniqueTab = stash.Records(null).FirstOrDefault(t => t.Type == 4 && !t.Hidden && t.HiddenKey == 0);
        if (copies < 0 || uniqueTab is null) return;
        foreach (var copy in stash.Inventory(copies).Items.ToList())
        {
            if (copy.Item.Rarity != ItemRarity.Unique) continue;
            int page = stash.UniqueDestination(uniqueTab.Index, copy.Item);
            if (page < 0 || stash.Inventory(page).Items.Any(i => stash.Holds(page, i.Item) && SameUnique(i.Item, copy.Item))) continue;
            (InventoryItem Placed, InventoryItem? Displaced)? placed = null;
            Saves.Atomically(() =>
            {
                if (stash.Take(copies, copy.Id) is not { } taken) return;
                placed = stash.Place(page, 0, 0, taken, Game.ShapeOf, out _);
                if (placed is null || placed.Value.Displaced is not null) stash.AddStacked(copies, taken.Item, Game.ShapeOf, out _);
            });
            if (placed is not { Displaced: null } done) continue;
            await Game.SendTabChange(player, stash, copies, [copy.Id], [], "qol: a unique copy leaves the copies tab");
            await Game.SendTabChange(player, stash, page, [], [done.Placed], "qol: a unique copy fills its unique tab cell");
        }
    }

    static bool SameUnique(Item a, Item b) => a.TypeHash == b.TypeHash && a.NameWords.SequenceEqual(b.NameWords);
}
