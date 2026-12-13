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

    /// <summary>A unique tab cell left empty by taking its unique out gets the next copy from the copies tab.</summary>
    async Task RefillUniques(Player player, PlayerState state)
    {
        if (!_choices.UniqueCopies || !player.StashOpen || player.TradeStashOpen || player.GuildStashOpen || DateTime.UtcNow < state.NextRefill) return;
        state.NextRefill = DateTime.UtcNow.AddSeconds(1);
        var stash = Game.PersonalStashOf(player);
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
                if (placed is null)
                {
                    stash.Place(copies, copy.X, copy.Y, taken, Game.ShapeOf, out _);
                }
                else if (placed.Value.Displaced is { } displaced)
                {
                    stash.Take(page, placed.Value.Placed.Id);
                    stash.Place(page, 0, 0, displaced, Game.ShapeOf, out _);
                    stash.Place(copies, copy.X, copy.Y, taken, Game.ShapeOf, out _);
                }
            });
            if (placed is not { Displaced: null } done) continue;
            await Game.SendTabChange(player, stash, copies, [copy.Id], [], "qol: a unique copy leaves the copies tab");
            await Game.SendTabChange(player, stash, page, [], [done.Placed], "qol: a unique copy fills its unique tab cell");
        }
    }

    static bool SameUnique(Item a, Item b) => a.TypeHash == b.TypeHash && a.NameWords.SequenceEqual(b.NameWords);

    /// <summary>Unlocks every Crafting Bench recipe in the player's current league and syncs the flags live to the client.</summary>
    async Task UnlockAllCraftingRecipes(Player player)
    {
        var all = new HashSet<int>();
        foreach (int id in Program.Bench.UnlockFlags)
            if (id > 0) all.Add(id);
        if (GameServer.Core.ClientTables.Has("RecipeUnlockDisplay"))
        {
            foreach (var r in GameServer.Core.ClientTables.Table("RecipeUnlockDisplay"))
            {
                int id = r.Int("RecipeId");
                if (id > 0) all.Add(id);
            }
        }
        if (all.Count == 0)
        {
            Tell(player, "no crafting bench recipes found in client data.");
            return;
        }
        var stashFlags = Game.PersonalStashOf(player).LeagueQuestFlags;
        var playerFlags = player.Character.LeagueQuestFlags;
        var missing = all.Where(id => !stashFlags.Contains(id) || !playerFlags.Contains(id)).OrderBy(id => id).ToList();
        if (missing.Count == 0)
        {
            Tell(player, $"all {all.Count} crafting bench recipes are already unlocked in this league.");
            return;
        }
        await Game.SetLeagueQuestFlags(player, missing, on: true);
        Tell(player, $"unlocked {missing.Count} crafting bench recipe(s) ({all.Count} total unlocked in this league).");
    }
}
