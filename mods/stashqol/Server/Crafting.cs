using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

internal sealed partial class StashQolEngine
{
    // Locate alone can fall back to an unrelated inventory row. Resolve the specified inventory and cell
    // first. Only a UsingItem cursor can omit its id, and then only for an unambiguous metadata match.
    private (ItemMoves.Spot Spot, InventoryItem Entry) Resolve(Player player, ItemLocation location,
        StashIdentity? tab, bool cursor = false, bool allowWorn = false)
    {
        Ready(player);
        Require(location is not null && (cursor || location.ItemId != 0) && !string.IsNullOrEmpty(location.MetadataPath),
            "Missing item identity.");
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var stash = Game.PersonalStashOf(player);
        int? index = stash.TabOf(location.InventoryId);
        byte row = 0;
        IReadOnlyList<InventoryItem> entries;
        if (index is int t)
        {
            Require(tab is not null && tab.Index == t && tab.Id == location.InventoryId, "Select the source stash tab.");
            entries = CheckTab(player, tab).Inventory(t).Items;
        }
        else
        {
            row = PlayerInventories.Row(location.InventoryId) ?? throw new Refusal("Unknown inventory.");
            Require((row == Main || row == Expanded && Game.ExpandedInventoryGranted(player) ||
                allowWorn && Game.Worn(new(null, row, location.ItemId))) &&
                !GameEvents.HoldsItems(player, row), "This inventory is protected.");
            entries = items.Items(row);
        }
        var matches = entries.Where(i => i.X == location.GridX && i.Y == location.GridY &&
            (location.ItemId == 0 || i.Id == location.ItemId) && catalog.ByHash(i.Item.TypeHash)?.Id == location.MetadataPath)
            .Take(2).ToArray();
        Require(matches.Length == 1, "Item moved or changed. Choose it again.");
        var entry = matches[0];
        Require(!Protected(entry.Item) && (index is null ? !items.IsOffered(entry.Id)
            : !CraftCell(catalog, (byte)tab!.Type, entry)), "Protected item or crafting slot.");
        return (new(index, row, entry.Id), entry);
    }

    private sealed record Capture(Guid Revision, Guid Character, CaptureRequest Request, InventoryItem Target,
        long InventoryRevision, IReadOnlyList<InventoryItem>? TabRevision);

    private readonly ConcurrentDictionary<Player, Capture> captures = new();

    private static ItemCatalog.BaseType Currency(ItemCatalog catalog, string path)
    {
        Require(path is CurrencyEffects.ChaosOrb or CurrencyEffects.OrbOfAlteration or CurrencyEffects.OrbOfAlchemy
            or CurrencyEffects.OrbOfTransmutation or CurrencyEffects.OrbOfAugmentation or CurrencyEffects.OrbOfScouring
            or CurrencyEffects.RegalOrb or CurrencyEffects.ExaltedOrb or CurrencyEffects.OrbOfAnnulment
            or CurrencyEffects.ChromaticOrb or CurrencyEffects.JewellersOrb or CurrencyEffects.OrbOfFusing,
            "Choose a supported rolling currency.");
        return catalog.Find(path) is { Supported: true } type && type.Id == path
            ? type : throw new Refusal("Currency unavailable.");
    }

    private static void Rollable(Player player, Item item, uint currency)
    {
        Require(!item.Mirrored && !item.Corrupted && !item.Vestigial && item.Identified && !Protected(item) &&
            Game.ItemsFor(player).ByHash(item.TypeHash) is { Unmodifiable: false } &&
            !Game.ItemsFor(player).Stash.IsQuestItem(item.TypeHash), "This item cannot be rolled.");
        if (GameEvents.FirstCurrencyRefusal(player, item, currency) is { } reason) throw new Refusal(reason);
    }

    private static IEnumerable<(int? Tab, InventoryItem Entry)> Funds(Player player, AccountStash stash, uint hash)
    {
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        bool Spendable(InventoryItem i) => i.Item.TypeHash == hash && i.Item.StackSize > 0 && !Protected(i.Item);
        foreach (var e in items.Items(Main))
            if (Spendable(e) && !items.IsOffered(e.Id) && !GameEvents.HoldsItems(player, Main)) yield return (null, e);
        foreach (var t in stash.Records(null).Where(Writable))
            foreach (var e in stash.Inventory(t.Index).Items)
                if (Spendable(e) && !CraftCell(catalog, t.Type, e)) yield return (t.Index, e);
    }

    public CaptureNotification CaptureTarget(Player player, CaptureRequest request)
    {
        captures.TryRemove(player, out _);
        var stash = CheckTab(player, request.Tab);
        var catalog = Game.ItemsFor(player);
        var orb = Currency(catalog, request.CurrencyMetadataPath);
        var (spot, entry) = Resolve(player, request.Target, request.Tab);
        Rollable(player, entry.Item, orb.Hash);
        var capture = new Capture(Guid.NewGuid(), player.Character.Id ?? throw new Refusal("Character unavailable."),
            request, entry, Game.ItemsOf(player).Mutations, spot.Tab is int tab ? stash.Inventory(tab).Items : null);
        captures[player] = capture;
        return new(request.RequestId, capture.Revision, catalog.ByHash(entry.Item.TypeHash)!.Name, orb.Name,
            Funds(player, stash, orb.Hash).Sum(f => f.Entry.Item.StackSize));
    }

    private static Item? Roll(Player player, Item working, string currency)
    {
        var catalog = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        var rng = Game.AreaRng(player);
        return currency switch
        {
            CurrencyEffects.ChaosOrb => CurrencyEffects.Chaos(working, rolls, rng),
            CurrencyEffects.OrbOfAlteration => CurrencyEffects.Alteration(working, rolls, rng),
            CurrencyEffects.OrbOfAlchemy => CurrencyEffects.Alchemy(working, rolls, rng),
            CurrencyEffects.OrbOfTransmutation => CurrencyEffects.Transmutation(working, rolls, rng),
            CurrencyEffects.OrbOfAugmentation => CurrencyEffects.Augmentation(working, rolls, rng),
            CurrencyEffects.OrbOfScouring => CurrencyEffects.Scouring(working, rolls),
            CurrencyEffects.RegalOrb => CurrencyEffects.Regal(working, rolls, rng),
            CurrencyEffects.ExaltedOrb => CurrencyEffects.Exalted(working, rolls, rng),
            CurrencyEffects.OrbOfAnnulment => CurrencyEffects.Annulment(working, rolls, rng),
            CurrencyEffects.ChromaticOrb => CurrencyEffects.Chromatic(working, catalog.Requirements(catalog.ByHash(working.TypeHash)!), rng),
            CurrencyEffects.JewellersOrb => CurrencyEffects.Jewellers(working, catalog.ByHash(working.TypeHash)!, rng),
            CurrencyEffects.OrbOfFusing => CurrencyEffects.Fusing(working, catalog.ByHash(working.TypeHash)!, rng),
            _ => null
        };
    }

    public async Task<string> RollUntilMatch(Player player, RollUntilRegexRequest request)
    {
        Require(!string.IsNullOrWhiteSpace(request.Pattern) && request.Pattern.Length <= 256 && request.MaxRolls > 0,
            "Enter a pattern and a positive roll limit.");
        Regex pattern;
        try
        {
            pattern = new Regex(request.Pattern, RegexOptions.CultureInvariant | (request.IgnoreCase ? RegexOptions.IgnoreCase : 0),
                TimeSpan.FromMilliseconds(StashQolProtocol.RegexTimeoutMilliseconds));
        }
        catch (ArgumentException) { throw new Refusal("Invalid regular expression."); }
        Require(captures.TryRemove(player, out var capture) && capture.Character == player.Character.Id &&
            capture.Revision == request.Revision && capture.Request.Target == request.Target &&
            capture.Request.Tab == request.Tab && capture.Request.CurrencyMetadataPath == request.CurrencyMetadataPath,
            "Choose the target again.");
        var stash = CheckTab(player, request.Tab);
        var catalog = Game.ItemsFor(player);
        var orb = Currency(catalog, request.CurrencyMetadataPath);
        var items = Game.ItemsOf(player);
        ItemMoves.Spot Validate()
        {
            Require(ReferenceEquals(stash, CheckTab(player, request.Tab)) && capture.Character == player.Character.Id &&
                ReferenceEquals(items, Game.ItemsOf(player)), "Session changed.");
            var (spot, current) = Resolve(player, request.Target, request.Tab);
            Require(current == capture.Target && (spot.Tab is int t
                ? capture.TabRevision!.SequenceEqual(stash.Inventory(t).Items)
                : items.Mutations == capture.InventoryRevision), "Target changed. Choose it again.");
            Rollable(player, current.Item, orb.Hash);
            return spot;
        }
        Validate();
        Item final = capture.Target.Item;
        bool Match()
        {
            var lines = text.Lines(catalog, final);
            return request.MatchFullCard ? pattern.IsMatch(string.Join('\n', lines)) : lines.Any(line => pattern.IsMatch(line));
        }

        int used = 0;
        bool matched = false;
        // Simulate locally, outside the database lock. No payment, cached result or item change on timeout.
        try
        {
            if (Match()) return "Already matches. No currency spent.";
            int budget = Math.Min(Math.Min(request.MaxRolls, settings.MaxRegexRolls),
                Funds(player, stash, orb.Hash).Sum(f => f.Entry.Item.StackSize));
            Require(budget > 0, $"No available {orb.Name}.");
            while (used < budget)
            {
                Ready(player);
                if (Roll(player, final, orb.Id) is not { } next) break;
                final = next;
                used++;
                if (Match()) { matched = true; break; }
            }
        }
        catch (RegexMatchTimeoutException) { throw new Refusal("Regex timed out. No currency spent."); }
        Require(used > 0, "Currency cannot be applied to this item.");

        Dictionary<int, Diff> tabs = [], rows = [];
        Commit(player, () =>
        {
            var spot = Validate();
            int left = used;
            foreach (var (tab, entry) in Funds(player, stash, orb.Hash).ToArray())
            {
                if (left == 0) break;
                int cost = Math.Min(left, entry.Item.StackSize);
                var diff = tab is int page ? Changes(tabs, page) : Changes(rows, Main);
                if (cost == entry.Item.StackSize)
                {
                    var taken = tab is int t ? stash.Take(t, entry.Id) : items.Remove(Main, entry.Id);
                    Require(taken == entry, "Currency moved.");
                    diff.Removed.Add(entry.Id);
                }
                else
                {
                    int size = entry.Item.StackSize - cost;
                    var reduced = tab is int t ? stash.Shrink(t, entry.Id, cost) : items.SetStackSize(Main, entry.Id, size);
                    Require(reduced is not null && reduced.Item.StackSize == size && reduced.Item.TypeHash == orb.Hash,
                        "Currency stack changed.");
                    diff.Replace(reduced);
                }
                left -= cost;
            }
            Require(left == 0, "Insufficient currency. Nothing spent.");
            Item Replace(Item current) => current == capture.Target.Item ? final : throw new Refusal("Target changed.");
            const string failed = "Target moved. Nothing spent.";
            if (spot.Tab is int targetTab)
                Changes(tabs, targetTab).Replace(stash.Change(targetTab, capture.Target.Id, Replace) ?? throw new Refusal(failed));
            else
                Changes(rows, spot.Row).Replace(items.Change(spot.Row, capture.Target.Id, Replace) ?? throw new Refusal(failed));
        });
        foreach (var (row, diff) in rows) await diff.Send(player, (byte)row, "stashqol craft");
        foreach (var (tab, diff) in tabs) await diff.SendTab(player, stash, tab, "stashqol craft");
        return $"{(matched ? "Matched" : "No match")} after {used} rolls. Spent {used} × {orb.Name}.";
    }

    public async Task<string> BulkUse(Player player, BulkUseRequest request)
    {
        Ready(player);
        Require(!player.GuildStashOpen && !player.TradeStashOpen, "Close the guild or merchant stash first.");
        if (request.Tab is not null) CheckTab(player, request.Tab);
        bool targeted = request.CursorSource is not null;
        var source = request.CursorSource ?? request.Hovered;
        Require(request.MaxActions > 0 && source is not null && (targeted
            ? StashQolProtocol.Targeted(source.MetadataPath) : StashQolProtocol.SelfUse(source.MetadataPath)),
            "Unsupported stack.");
        int limit = Math.Min(request.MaxActions, settings.BulkUseMaxActions);
        var (_, initial) = Resolve(player, source, request.Tab, cursor: targeted);
        source = source with { ItemId = initial.Id };
        Require(Game.ShapeOf(initial.Item) is { MaxStack: > 1 }, "Choose a stackable item.");
        limit = Math.Min(limit, initial.Item.StackSize);
        var use = new InstanceItems.UseItemRequest(source.InventoryId, source.ItemId)
        {
            Flag = source.MetadataPath == Game.StackedDeck ? Game.DeckOpenToInventory : (byte)0
        };
        int used = 0;
        string reason = "stack exhausted";
        while (used < limit && !stopping.IsCancellationRequested)
        {
            Require(!player.GuildStashOpen && !player.TradeStashOpen, "Stash changed during bulk use.");
            var (_, before) = Resolve(player, source, request.Tab);
            if (targeted)
            {
                var (target, entry) = Resolve(player, request.Hovered, request.Tab, allowWorn: true);
                Require(before.Id != entry.Id && !Game.RefusedOnWorn(player, before.Item, target), "Invalid target.");
                await Game.UseItemOn(player, new(source.InventoryId, before.Id, request.Hovered.InventoryId, entry.Id), "stashqol");
            }
            else
            {
                if (source.MetadataPath == Game.StackedDeck && Game.ItemsOf(player).FreeCell(Main, 1, 1, Game.ShapeOf) is null)
                {
                    reason = "inventory full";
                    break;
                }
                await Game.UseItem(player, use, "stashqol");
            }
            if (stopping.IsCancellationRequested || player.Closed || player.LeavingArea) break;
            var (_, after) = Game.Locate(Game.ItemsOf(player), Game.PersonalStashOf(player), source.InventoryId, before.Id);
            if ((after?.Item.StackSize ?? 0) >= before.Item.StackSize) { reason = "no further uses"; break; }
            used++;
            if (after is null) break;
            reason = "action limit";
        }
        return $"Used {used} items ({reason}).";
    }
}
