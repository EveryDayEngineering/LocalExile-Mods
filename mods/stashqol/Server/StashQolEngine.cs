using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

internal sealed partial class StashQolEngine
{
    internal sealed record Rectangle(uint Id, int Width, int Height);

    // Identical shapes can be placed in increasing cell order without losing a solution.
    // Try the usual area order first, then tall items first, with a bounded search in each.
    internal static (byte X, byte Y)[]? PackGrid(Rectangle[] shapes, int width, int height)
    {
        if (shapes.Any(s => s.Width < 1 || s.Height < 1 || s.Width > width || s.Height > height)
            || shapes.Sum(s => s.Width * s.Height) > width * height) return null;
        var occupied = new bool[width, height];
        var cells = new (byte X, byte Y)[shapes.Length];
        int attempts = 0;
        bool Place(int index)
        {
            if (index == shapes.Length) return true;
            var shape = shapes[index];
            int start = index > 0 && shapes[index - 1].Width == shape.Width && shapes[index - 1].Height == shape.Height
                ? cells[index - 1].X * height + cells[index - 1].Y + 1 : 0;
            for (int n = start; n < width * height; n++)
            {
                if (++attempts > 250_000) return false;
                int x = n / height, y = n % height;
                if (x + shape.Width > width || y + shape.Height > height) continue;
                bool free = true;
                for (int i = x; free && i < x + shape.Width; i++)
                    for (int j = y; j < y + shape.Height; j++)
                        if (occupied[i, j]) { free = false; break; }
                if (!free) continue;
                void Mark(bool used)
                {
                    for (int i = x; i < x + shape.Width; i++)
                        for (int j = y; j < y + shape.Height; j++)
                            occupied[i, j] = used;
                }
                Mark(true);
                cells[index] = ((byte)x, (byte)y);
                if (Place(index + 1)) return true;
                Mark(false);
                if (shape.Width == 1 && shape.Height == 1) break;
            }
            return false;
        }
        return Place(0) ? cells : null;
    }

    public async Task<string> Sort(Player player, InventorySortRequest request)
    {
        Ready(player);
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var plans = new Dictionary<byte, (InventoryItem[] Before, InventoryItem[] After)>();
        byte[] rows = request.IncludeExpanded && Game.ExpandedInventoryGranted(player) ? [Main, Expanded] : [Main];
        foreach (byte row in rows)
        {
            var slot = InstanceInventories.PlayerDefaults[row];
            var before = items.Items(row).ToArray();
            Require(!before.Any(i => Protected(i.Item)), "Remove protected items before sorting.");
            var ordered = before.Select(i => (Entry: i, Shape: Game.ShapeOf(i.Item) ?? throw new Refusal("Unknown item size.")))
                .OrderByDescending(i => i.Shape.Width * i.Shape.Height).ThenByDescending(i => i.Shape.Height)
                .ThenByDescending(i => i.Shape.Width).ThenBy(i => i.Shape.Class, StringComparer.Ordinal)
                .ThenBy(i => catalog.ByHash(i.Entry.Item.TypeHash)?.Name, StringComparer.Ordinal)
                .ThenByDescending(i => i.Entry.Item.Rarity).ThenByDescending(i => i.Entry.Item.StackSize)
                .ThenBy(i => i.Entry.Id).ToArray();
            (byte X, byte Y)[]? Pack() => PackGrid([.. ordered.Select(i =>
                new Rectangle(i.Entry.Id, i.Shape.Width, i.Shape.Height))], slot.Width, slot.Height);
            var cells = Pack();
            if (cells is null)
            {
                ordered = [.. ordered.OrderByDescending(i => i.Shape.Height).ThenByDescending(i => i.Shape.Width)];
                cells = Pack();
            }
            Require(cells is not null, "No safe arrangement found. Inventory unchanged.");
            var after = ordered.Select((i, n) => i.Entry with { X = cells[n].X, Y = cells[n].Y }).ToArray();
            plans[row] = (before, after);
        }

        var changes = new Dictionary<byte, Diff>();
        Commit(player, () =>
        {
            foreach (var (row, (before, after)) in plans)
            {
                var slot = InstanceInventories.PlayerDefaults[row];
                Require(ReferenceEquals(items, Game.ItemsOf(player)) && !GameEvents.HoldsItems(player, row) &&
                    (row != Expanded || Game.ExpandedInventoryGranted(player)) && items.Items(row).SequenceEqual(before)
                    && before.Length == after.Length && before.Select(i => i.Id).Distinct().Count() == before.Length,
                    "Inventory changed while sorting.");
                var original = before.ToDictionary(i => i.Id);
                var occupied = new HashSet<(int, int)>();
                foreach (var entry in after)
                {
                    var shape = Game.ShapeOf(entry.Item) ?? throw new Refusal("Item size unavailable.");
                    Require(original[entry.Id].Item == entry.Item && shape.Width > 0 && shape.Height > 0 &&
                        entry.X + shape.Width <= slot.Width && entry.Y + shape.Height <= slot.Height, "Invalid placement.");
                    for (int x = entry.X; x < entry.X + shape.Width; x++)
                        for (int y = entry.Y; y < entry.Y + shape.Height; y++)
                            Require(occupied.Add((x, y)), "Overlapping inventory cells.");
                }
                var moved = after.Where(i => i != original[i.Id]).ToArray();
                if (moved.Length == 0) continue;
                var diff = changes[row] = new Diff();
                foreach (var entry in moved)
                    Require(items.Remove(row, entry.Id) == original[entry.Id], "Inventory item moved.");
                foreach (var entry in moved)
                {
                    Require(items.Put(row, entry) == entry, "Could not put the item back.");
                    diff.Replace(entry);
                }
                Require(items.Items(row).OrderBy(i => i.Id).SequenceEqual(after.OrderBy(i => i.Id)), "Inventory changed.");
            }
        });
        foreach (var (row, diff) in changes) await diff.Send(player, row, "stashqol sort");
        return $"Sorted inventory. Moved {changes.Values.Sum(d => d.Added.Count)} items.";
    }

    public async Task<string> UpgradeMaps(Player player, UpgradeMapTiersRequest request)
    {
        var stash = CheckTab(player, request.Tab, StashRules.Map);
        Require(request.SpecificTier is null or >= 1 and <= 16, "Select a tier from 1 to 16.");
        var catalog = Game.ItemsFor(player);
        AtlasCatalog atlas = (ReferenceEquals(catalog, Game.HardModeItems) ? Game.HardModeAtlas : Game.MapDevices.Atlas)
            ?? throw new Refusal("Atlas data unavailable.");
        bool corrupted = settings.UpgradeCorruptedMaps && request.IncludeCorrupted;
        int parent = request.Tab.Index;
        var pages = stash.MapChildren(parent).Where(t => !stash.IsPublic(t) && AccountStash.MapGroupOf(stash.PageKeyOf(t)) == 0)
            .ToDictionary(t => t, t => (Key: stash.PageKeyOf(t), Contents: stash.Inventory(t)));
        var consumed = new List<(int Page, InventoryItem Entry)>();
        var created = new List<Item>();
        for (int tier = 1; tier < 16; tier++)
        {
            if (request.SpecificTier is int selected && tier != selected) continue;
            if (atlas.KeyOfTier(tier) is not uint from || atlas.IsSpecialKey(from) ||
                atlas.KeyOfTier(tier + 1) is not uint to || atlas.IsSpecialKey(to) ||
                catalog.ByHash(to) is not { Supported: true } next) continue;
            var candidates = pages.Where(p => AccountStash.MapTypeHashOf(p.Value.Key) == from)
                .SelectMany(p => p.Value.Contents.Items.Select(entry => (Page: p.Key, Entry: entry)))
                .Where(c => c.Entry.Item is { Rarity: not ItemRarity.Unique, Mirrored: false, StackSize: 1 } map &&
                    map.TypeHash == from && (corrupted || !map.Corrupted) && !Protected(map) &&
                    !catalog.Stash.IsBlightedMap(map) && stash.MapIdentity(map).Group == 0 &&
                    map.SkinTransferSource is null && !map.Sockets.Any(s => s.Gem is not null))
                .OrderBy(c => c.Entry.Item.ItemLevel).ThenBy(c => c.Entry.Id).Chunk(3);
            foreach (var triple in candidates.Where(g => g.Length == 3))
            {
                consumed.AddRange(triple);
                created.Add(ItemCatalog.Create(next) with { ItemLevel = triple[0].Entry.Item.ItemLevel });
            }
        }
        if (created.Count == 0) return "No matching map triples.";
        var removed = consumed.Select(c => (c.Page, c.Entry.Id)).ToHashSet();
        var placements = new List<(int Page, byte X, byte Y, Item Item)>();
        foreach (var group in created.GroupBy(i => i.TypeHash))
        {
            var free = new Queue<(int Page, byte X, byte Y)>();
            foreach (var (page, (key, (slot, entries))) in pages.OrderBy(p => AccountStash.MapPageOf(p.Value.Key)))
            {
                if (AccountStash.MapTypeHashOf(key) != group.Key) continue;
                var occupied = entries.Where(i => !removed.Contains((page, i.Id))).Select(i => (i.X, i.Y)).ToHashSet();
                for (byte x = 0; x < slot.Width; x++)
                    for (byte y = 0; y < slot.Height; y++)
                        if (!occupied.Contains((x, y))) free.Enqueue((page, x, y));
            }
            Require(free.Count >= group.Count(), "Map pages full. No maps changed.");
            foreach (var map in group)
            {
                var (page, x, y) = free.Dequeue();
                placements.Add((page, x, y, map));
            }
        }

        Dictionary<int, Diff> diffs = [];
        Commit(player, () =>
        {
            Require(ReferenceEquals(stash, CheckTab(player, request.Tab, StashRules.Map)), "Stash changed.");
            var children = stash.MapChildren(parent).ToHashSet();
            foreach (int page in consumed.Select(c => c.Page).Union(placements.Select(p => p.Page)))
                Require(children.Contains(page) && !stash.IsPublic(page) && stash.PageKeyOf(page) == pages[page].Key &&
                    stash.Inventory(page).Items.SequenceEqual(pages[page].Contents.Items), "Map pages changed.");
            foreach (var (page, entry) in consumed)
            {
                Require(stash.Take(page, entry.Id) == entry, "Map moved.");
                Changes(diffs, page).Removed.Add(entry.Id);
            }
            foreach (var (page, x, y, map) in placements)
            {
                Require(stash.MapPageTakes(pages[page].Key, map), "Map page no longer accepts this key.");
                var put = stash.Place(page, x, y, new(0, x, y, map), Game.ShapeOf, out _);
                Require(put is { Displaced: null } && put.Value.Placed.X == x && put.Value.Placed.Y == y &&
                    put.Value.Placed.Item == map, "Map placement failed.");
                Changes(diffs, page).Added.Add(put.Value.Placed);
            }
        });
        foreach (var (page, diff) in diffs) await diff.SendTab(player, stash, page, "stashqol maps");
        return $"Upgraded {consumed.Count} maps into {created.Count} higher-tier maps.";
    }

    internal static int StopTier(string? stop)
    {
        var tiers = StashQolProtocol.BlightOilTiers;
        if (stop is null) return tiers.Count - 1;
        var matches = Enumerable.Range(0, tiers.Count)
            .Where(i => tiers[i].StartsWith(stop.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(matches.Length == 1, "Unknown or ambiguous oil tier. Use a name such as Silver Oil.");
        return matches[0];
    }

    internal static int Cascade(int[] counts, int stop)
    {
        int total = 0, pass;
        do
        {
            pass = 0;
            for (int i = 0; i < stop; i++)
            {
                int n = Math.Min(counts[i] / 3, Math.Max(0, StashRules.SlotStack - counts[i + 1]));
                counts[i] -= n * 3;
                counts[i + 1] += n;
                pass += n;
            }
            total += pass;
        } while (pass > 0); // Each conversion removes two oils. Revisit tiers blocked by a full destination.
        return total;
    }

    public async Task<string> UpgradeOils(Player player, UpgradeBlightOilsRequest request)
    {
        var stash = CheckTab(player, request.Tab, StashRules.Blight);
        int tab = request.Tab.Index, stop = StopTier(request.StopAtTier);
        var catalog = Game.ItemsFor(player);
        var before = stash.Inventory(tab).Items;
        var types = StashQolProtocol.BlightOilTiers.Take(stop + 1).Select(name =>
            catalog.Find(name) is { Supported: true } t && t.Name == name ? t : throw new Refusal($"Missing {name}.")).ToArray();
        var stacks = types.Select(t => before.Where(e => e.Item.TypeHash == t.Hash &&
            !CraftCell(catalog, StashRules.Blight, e)).ToArray()).ToArray();
        int[] original = [.. stacks.Select(group => group.Sum(e => e.Item.StackSize))];
        int[] counts = [.. original];
        int total = Cascade(counts, stop);
        if (total == 0) return "No oils can be upgraded.";
        var diff = new Diff();
        Commit(player, () =>
        {
            Require(ReferenceEquals(stash, CheckTab(player, request.Tab, StashRules.Blight)) &&
                before.SequenceEqual(stash.Inventory(tab).Items), "Oil stacks changed.");
            for (int i = 0; i <= stop; i++)
            {
                int delta = counts[i] - original[i];
                if (delta == 0) continue;
                Require(!stacks[i].Any(s => Protected(s.Item)), "A required oil stack is protected.");
                if (delta > 0)
                {
                    var added = stash.AddStacked(tab, ItemCatalog.Create(types[i]) with { StackSize = checked((ushort)delta) },
                        Game.ShapeOf, out _);
                    Require(added is { Left: 0 }, "Not enough room for the upgraded oils.");
                    foreach (var change in added.Changed) diff.Replace(change);
                    diff.Added.AddRange(added.Added);
                }
                else
                {
                    foreach (var stack in stacks[i])
                    {
                        if (delta == 0) break;
                        int take = Math.Min(-delta, stack.Item.StackSize);
                        if (take == stack.Item.StackSize)
                        {
                            Require(stash.Take(tab, stack.Id) == stack, "Oil stack moved.");
                            diff.Removed.Add(stack.Id);
                        }
                        else
                            diff.Replace(stash.Shrink(tab, stack.Id, take) ?? throw new Refusal("Oil stack changed."));
                        delta += take;
                    }
                    Require(delta == 0, "Oil count changed.");
                }
                var actual = stash.Inventory(tab).Items.Where(e => e.Item.TypeHash == types[i].Hash &&
                    !CraftCell(catalog, StashRules.Blight, e)).Sum(e => e.Item.StackSize);
                Require(actual == counts[i], "Unexpected oil balance.");
            }
        });
        await diff.SendTab(player, stash, tab, "stashqol oils");
        return $"Completed {total} oil upgrades.";
    }
}
