using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Idols;

/// <summary>
/// Server-authoritative 32-cell Phrecia Idol Board operations backed by real PoE Idol items
/// persisted in <see cref="PlayerInventories"/> (<see cref="IdolRules.BoardRow"/> = row 89, <c>MapRelics1</c>)
/// alongside full backward compatibility with the vanilla 4×5 side panel (<see cref="IdolRules.Row"/> = row 62).
/// </summary>
internal static class IdolBoardService
{
    public static IdolBoardStateSync BuildSync(
        Player player,
        string statusMessage,
        bool succeeded = true,
        bool openPanel = false)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);

        PlacedIdolItem[] placed = SnapshotBoard(items, catalog);
        InventoryIdolItem[] inventory = SnapshotInventoryIdols(items, catalog);
        int legacyCount = items.Items(IdolRules.Row).Count(i => IdolRules.IsIdol(catalog.ByHash(i.Item.TypeHash)));
        int occupied = IdolBoardGeometry.CountOccupiedCells(placed);

        var activeIdols = IdolRules.Placed(items, catalog);
        var activeStats = activeIdols.Count > 0
            ? ItemModStats.Sum(activeIdols, catalog.Mods)
            : new Dictionary<uint, int>();
        string[] activeSummary = IdolRules.FormatStatLines(activeStats, maxLines: 32);

        return new IdolBoardStateSync(
            Placed: placed,
            Inventory: inventory,
            ActiveCellsTotal: IdolBoardGeometry.ActiveCellCount,
            OccupiedCells: occupied,
            LegacyPanelCount: legacyCount,
            ActiveModSummary: activeSummary,
            StatusMessage: statusMessage,
            Succeeded: succeeded,
            OpenPanel: openPanel);
    }

    public static async Task<(IdolBoardStateSync Sync, IdolBoardToast? Toast)> PlaceIdolAsync(
        Player player,
        PlaceIdolRequest request)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);

        if (PlayerInventories.Row(request.SourceInventoryId) is not byte srcRow
            || srcRow is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory or IdolRules.Row))
        {
            string msg = "Idols can only be placed from your inventory or the Atlas side panel.";
            return (BuildSync(player, msg, succeeded: false), new IdolBoardToast("Idol Board", msg, "Warning"));
        }

        InventoryItem? moved = null;
        string? error = null;
        string? displayName = null;
        bool unidentified = false;

        Saves.Atomically(() =>
        {
            if (items.RowOf(request.ItemId) != srcRow)
            {
                error = "That Idol is no longer available in your inventory.";
                return;
            }

            InventoryItem? found = items.Items(srcRow).FirstOrDefault(i => i.Id == request.ItemId);
            if (found is null)
            {
                error = "That Idol was not found in the source inventory.";
                return;
            }

            if (catalog.ByHash(found.Item.TypeHash) is not { } baseType || !IdolRules.IsIdol(baseType))
            {
                error = "Only Idols can be placed on the Idol Board.";
                return;
            }

            PlacedIdolItem[] currentBoard = SnapshotBoard(items, catalog);
            if (!IdolBoardGeometry.CanPlace(request.Col, request.Row, baseType.Width, baseType.Height, currentBoard, out string geomReason))
            {
                error = geomReason;
                return;
            }

            InventoryItem? replaced = srcRow == IdolRules.Row ? found : null;
            if (IdolRules.LimitRefusal(items, found.Item, replaced) is { } limitReason)
            {
                error = limitReason;
                return;
            }

            InventoryItem? removed = items.Remove(srcRow, found.Id);
            if (removed is null)
            {
                error = "Could not take that Idol from the source inventory.";
                return;
            }

            moved = items.Put(IdolRules.BoardRow, removed with { X = (byte)request.Col, Y = (byte)request.Row });
            displayName = IdolRules.DisplayNameOf(moved.Item, baseType, catalog.Mods);
            unidentified = !moved.Item.Identified;
        });

        if (error is not null || moved is null)
        {
            string reason = error ?? "Failed to place Idol.";
            return (BuildSync(player, reason, succeeded: false), new IdolBoardToast("Idol Board", reason, "Warning"));
        }

        await Program.Send(
            player,
            InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(srcRow),
                items.NextRevision(srcRow),
                [moved.Id],
                []),
            $"0x00bf idols: move item {moved.Id} from row {srcRow} to board ({request.Col},{request.Row})").ConfigureAwait(false);

        string name = displayName ?? "Idol";
        string status = unidentified
            ? $"Placed {name} at ({request.Col}, {request.Row}). Identify it so its modifiers apply to maps."
            : $"Placed {name} at ({request.Col}, {request.Row}).";
        IdolBoardToast? toast = unidentified
            ? new IdolBoardToast("Unidentified Idol", $"{name} will not affect maps until identified.", "Warning")
            : null;

        return (BuildSync(player, status, succeeded: true), toast);
    }

    public static async Task<(IdolBoardStateSync Sync, IdolBoardToast? Toast)> RemoveIdolAsync(
        Player player,
        RemoveIdolRequest request)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        PlayerInventories.Shape? ShapeOf(Item item) => IdolRules.ShapeOf(item, catalog);

        byte destRow = PlayerInventories.MainInventory;
        InventoryItem? returned = null;
        string? error = null;
        string? displayName = null;

        Saves.Atomically(() =>
        {
            InventoryItem? found = items.Items(IdolRules.BoardRow).FirstOrDefault(i => i.Id == request.ItemId);
            if (found is null)
            {
                error = "That Idol is no longer on the Idol Board.";
                return;
            }

            if (catalog.ByHash(found.Item.TypeHash) is not { } baseType)
            {
                error = "Unknown Idol base type.";
                return;
            }

            (byte X, byte Y)? free = items.FreeCell(PlayerInventories.MainInventory, baseType.Width, baseType.Height, ShapeOf);
            destRow = PlayerInventories.MainInventory;
            if (free is null && player.ExpandedInventoryMode == 1)
            {
                free = items.FreeCell(PlayerInventories.ExpandedInventory, baseType.Width, baseType.Height, ShapeOf);
                if (free is not null)
                {
                    destRow = PlayerInventories.ExpandedInventory;
                }
            }

            if (free is not { } cell)
            {
                error = $"Not enough space in your inventory for {baseType.Name} ({baseType.Width}x{baseType.Height}).";
                return;
            }

            InventoryItem? removed = items.Remove(IdolRules.BoardRow, found.Id);
            if (removed is null)
            {
                error = "Could not remove that Idol from the Idol Board.";
                return;
            }

            returned = items.Put(destRow, removed with { X = cell.X, Y = cell.Y });
            displayName = IdolRules.DisplayNameOf(returned.Item, baseType, catalog.Mods);
        });

        if (error is not null || returned is null)
        {
            string reason = error ?? "Failed to remove Idol.";
            return (BuildSync(player, reason, succeeded: false), new IdolBoardToast("Inventory Full", reason, "Warning"));
        }

        await Program.Send(
            player,
            InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(destRow),
                items.NextRevision(destRow),
                [],
                [returned]),
            $"0x00bf idols: return item {returned.Id} from board to row {destRow} ({returned.X},{returned.Y})").ConfigureAwait(false);

        string name = displayName ?? "Idol";
        return (BuildSync(player, $"Returned {name} to inventory.", succeeded: true), null);
    }

    public static async Task<(int Moved, int Remaining, IdolBoardStateSync Sync, IdolBoardToast Toast)> MigrateLegacyToBoardAsync(Player player)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);

        var removedIds = new List<uint>();
        int remaining = 0;

        Saves.Atomically(() =>
        {
            var legacy = items.Items(IdolRules.Row)
                .Select(i => (Entry: i, Type: catalog.ByHash(i.Item.TypeHash)))
                .Where(x => x.Type is not null && IdolRules.IsIdol(x.Type))
                .OrderByDescending(x => x.Type!.Width * x.Type.Height)
                .ThenBy(x => x.Entry.Y)
                .ThenBy(x => x.Entry.X)
                .ToList();

            var boardList = SnapshotBoard(items, catalog).ToList();
            foreach (var (entry, baseType) in legacy)
            {
                if (items.RowOf(entry.Id) != IdolRules.Row)
                {
                    remaining++;
                    continue;
                }

                (int Col, int Row)? free = IdolBoardGeometry.FindFirstFreeCell(baseType!.Width, baseType.Height, boardList);
                if (free is null)
                {
                    remaining++;
                    continue;
                }

                if (IdolRules.LimitRefusal(items, entry.Item, replaced: entry) is not null)
                {
                    remaining++;
                    continue;
                }

                InventoryItem? taken = items.Remove(IdolRules.Row, entry.Id);
                if (taken is null)
                {
                    remaining++;
                    continue;
                }

                InventoryItem placed = items.Put(IdolRules.BoardRow, taken with { X = (byte)free.Value.Col, Y = (byte)free.Value.Row });
                removedIds.Add(placed.Id);
                boardList.Add(ToPlacedItem(placed, baseType, catalog));
            }
        });

        if (removedIds.Count > 0)
        {
            await Program.Send(
                player,
                InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(IdolRules.Row),
                    items.NextRevision(IdolRules.Row),
                    removedIds,
                    []),
                $"0x00bf idols: migrated {removedIds.Count} Idol(s) from row 62 to row 89").ConfigureAwait(false);
        }

        string message;
        string severity;
        if (removedIds.Count == 0 && remaining == 0)
        {
            message = "No Idols found in the 4x5 Atlas side panel to migrate.";
            severity = "Info";
        }
        else if (remaining == 0)
        {
            message = string.Create(CultureInfo.InvariantCulture, $"Migrated {removedIds.Count} Idol(s) from the 4x5 side panel to the 32-cell board.");
            severity = "Success";
        }
        else
        {
            message = string.Create(CultureInfo.InvariantCulture, $"Migrated {removedIds.Count} Idol(s); {remaining} remained in the 4x5 side panel (board full).");
            severity = "Warning";
        }

        return (removedIds.Count, remaining, BuildSync(player, message, succeeded: removedIds.Count > 0 || remaining == 0), new IdolBoardToast("Idol Migration", message, severity));
    }

    public static async Task<(int Moved, int Remaining, IdolBoardStateSync Sync)> UnmigrateBoardToLegacyAsync(Player player)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        PlayerInventories.Shape? ShapeOf(Item item) => IdolRules.ShapeOf(item, catalog);

        var addedToLegacy = new List<InventoryItem>();
        int remaining = 0;

        Saves.Atomically(() =>
        {
            var boardItems = items.Items(IdolRules.BoardRow)
                .Select(i => (Entry: i, Type: catalog.ByHash(i.Item.TypeHash)))
                .Where(x => x.Type is not null && IdolRules.IsIdol(x.Type))
                .OrderByDescending(x => x.Type!.Width * x.Type.Height)
                .ThenBy(x => x.Entry.Y)
                .ThenBy(x => x.Entry.X)
                .ToList();

            foreach (var (entry, baseType) in boardItems)
            {
                (byte X, byte Y)? free = items.FreeCell(IdolRules.Row, baseType!.Width, baseType.Height, ShapeOf);
                if (free is null)
                {
                    remaining++;
                    continue;
                }

                InventoryItem? taken = items.Remove(IdolRules.BoardRow, entry.Id);
                if (taken is null)
                {
                    remaining++;
                    continue;
                }

                InventoryItem placed = items.Put(IdolRules.Row, taken with { X = free.Value.X, Y = free.Value.Y });
                addedToLegacy.Add(placed);
            }
        });

        if (addedToLegacy.Count > 0)
        {
            await Program.Send(
                player,
                InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(IdolRules.Row),
                    items.NextRevision(IdolRules.Row),
                    [],
                    addedToLegacy),
                $"0x00bf idols: moved {addedToLegacy.Count} Idol(s) from row 89 back to row 62").ConfigureAwait(false);
        }

        string status = addedToLegacy.Count == 0 && remaining == 0
            ? "No Idols on the 32-cell board to move back."
            : remaining == 0
                ? string.Create(CultureInfo.InvariantCulture, $"Moved {addedToLegacy.Count} Idol(s) back to the 4x5 Atlas side panel.")
                : string.Create(CultureInfo.InvariantCulture, $"Moved {addedToLegacy.Count} Idol(s) to the 4x5 side panel; {remaining} stayed on the 32-cell board (4x5 full).");

        return (addedToLegacy.Count, remaining, BuildSync(player, status, succeeded: true));
    }

    static PlacedIdolItem[] SnapshotBoard(PlayerInventories items, ItemCatalog catalog)
    {
        var result = new List<PlacedIdolItem>();
        foreach (InventoryItem entry in items.Items(IdolRules.BoardRow))
        {
            if (catalog.ByHash(entry.Item.TypeHash) is not { } baseType || !IdolRules.IsIdol(baseType)) continue;
            result.Add(ToPlacedItem(entry, baseType, catalog));
        }
        result.Sort(static (a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col.CompareTo(b.Col));
        return [.. result];
    }

    static InventoryIdolItem[] SnapshotInventoryIdols(PlayerInventories items, ItemCatalog catalog)
    {
        var result = new List<InventoryIdolItem>();
        ReadOnlySpan<byte> rows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];
        foreach (byte row in rows)
        {
            uint invId = PlayerInventories.InventoryId(row);
            foreach (InventoryItem entry in items.Items(row))
            {
                if (items.RowOf(entry.Id) != row) continue; // skip items offered for sale
                if (catalog.ByHash(entry.Item.TypeHash) is not { } baseType || !IdolRules.IsIdol(baseType)) continue;
                result.Add(new InventoryIdolItem(
                    SourceInventoryId: invId,
                    ItemId: entry.Id,
                    Col: entry.X,
                    Row: entry.Y,
                    Width: baseType.Width,
                    Height: baseType.Height,
                    Name: IdolRules.DisplayNameOf(entry.Item, baseType, catalog.Mods),
                    BaseName: baseType.Name,
                    Rarity: (int)entry.Item.Rarity,
                    Identified: entry.Item.Identified,
                    IconPath: IdolRules.IconPathOf(entry.Item, baseType),
                    ModLines: IdolRules.FormatItemModLines(entry.Item, catalog)));
            }
        }
        result.Sort(static (a, b) =>
            a.SourceInventoryId != b.SourceInventoryId ? a.SourceInventoryId.CompareTo(b.SourceInventoryId)
            : a.Row != b.Row ? a.Row.CompareTo(b.Row)
            : a.Col.CompareTo(b.Col));
        return [.. result];
    }

    static PlacedIdolItem ToPlacedItem(InventoryItem entry, ItemCatalog.BaseType baseType, ItemCatalog catalog) =>
        new(
            ItemId: entry.Id,
            Col: entry.X,
            Row: entry.Y,
            Width: baseType.Width,
            Height: baseType.Height,
            Name: IdolRules.DisplayNameOf(entry.Item, baseType, catalog.Mods),
            BaseName: baseType.Name,
            Rarity: (int)entry.Item.Rarity,
            Identified: entry.Item.Identified,
            IconPath: IdolRules.IconPathOf(entry.Item, baseType),
            ModLines: IdolRules.FormatItemModLines(entry.Item, catalog));
}
