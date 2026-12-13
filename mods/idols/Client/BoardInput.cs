using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using static GameServer.Modules.Idols.Client.BoardView;

namespace GameServer.Modules.Idols.Client;

/// <summary>Captures only real, currently owned Idols. The server keeps the source intact until a validated drop.</summary>
internal sealed class BoardInput(IGameServices game, BoardView view, Action<PlaceIdolRequest> place,
    Action<RepositionIdolRequest> reposition, Action<RemoveIdolRequest> remove)
{
    sealed record Pickup(PlacedIdolItem Item, int GrabX, int GrabY, float DownX, float DownY);
    readonly record struct Target(bool Board, int Col, int Row, UiRect? Rect, string? Error);
    IdolBoardStateSync _state = null!;
    CameraState _camera = CameraState.Invalid;
    UiRect _grid, _bag, _inventory;
    int _retryMeasure;
    int? _lastBagHash;
    Pickup? _held;
    bool _down;
    InventorySnapshot? _contents;
    bool _ready;

    public bool Holding => _held is not null;

    public void Apply(IdolBoardStateSync sync)
    {
        Cancel();
        _state = sync;
        _lastBagHash = null;
        view.Apply(sync);
    }

    public void Cancel()
    {
        _held = null;
        _contents = null;
        _down = false;
        view.Cancel();
    }

    static bool Contains(UiRect rect, float x, float y) =>
        x >= rect.X && y >= rect.Y && x < rect.X + rect.Width && y < rect.Y + rect.Height;

    static UiRect Footprint(UiRect grid, int x, int y, PlacedIdolItem item) =>
        new(grid.X + x * Pitch, grid.Y + y * Pitch, item.Width * Pitch, item.Height * Pitch);

    static (int Col, int Row) Cell(UiRect grid, float x, float y) =>
        ((int)MathF.Floor((x - grid.X) / Pitch), (int)MathF.Floor((y - grid.Y) / Pitch));

    PlacedIdolItem? At(int col, int row) => _state.Placed.FirstOrDefault(i =>
        i.Col <= col && col < i.Col + i.Width && i.Row <= row && row < i.Row + i.Height);

    // The main bag has no stable SDK control ID. Find its actual 12 by 5 grid, never a
    // hard-coded offset from screen right. Re-measure after a resize or panel change.
    static UiRect MeasureBag(IUiControl inventory)
    {
        var queue = new Queue<IUiControl>();
        queue.Enqueue(inventory);
        int remaining = 512;
        while (queue.TryDequeue(out var parent) && remaining-- > 0)
        {
            foreach (var child in parent.Children)
            {
                if (!child.Visible) continue;
                var r = child.Rect;
                if (r.X >= 984 && Math.Abs(r.Width - 12 * Pitch) <= 3 && Math.Abs(r.Height - 5 * Pitch) <= 3)
                    return new(r.X, r.Y, 12 * Pitch, 5 * Pitch);
                if (r.Width == 0 || (r.Width >= 12 * Pitch - 3 && r.Height >= 5 * Pitch - 3))
                    queue.Enqueue(child);
            }
        }
        return default;
    }

    // An inventory item view is another measured anchor if the native grid is anonymous.
    bool MeasureFromItem(HoveredItemInfo live)
    {
        if (live.InventoryId != _state.MainInventoryId || live.ControlHandle == 0
            || game.Ui.WrapControl(live.ControlHandle) is not { } control) return false;
        var r = control.Rect;
        if (Math.Abs(r.Width - live.Width * Pitch) > 8 || Math.Abs(r.Height - live.Height * Pitch) > 8) return false;
        float x = r.X + (r.Width - live.Width * Pitch) / 2 - live.GridX * Pitch;
        float y = r.Y + (r.Height - live.Height * Pitch) / 2 - live.GridY * Pitch;
        if (x < 984 || y < 0 || y + 5 * Pitch > CameraState.VirtualUiHeight) return false;
        _bag = new(x, y, 12 * Pitch, 5 * Pitch);
        return true;
    }

    public bool BagChanged()
    {
        if (game.Inventory.GetInventory(_state.MainInventoryId) is not { } snapshot) return false;
        var hash = new HashCode();
        foreach (var live in snapshot.Items)
        {
            hash.Add(live.ItemId);
            hash.Add(live.GridX);
            hash.Add(live.GridY);
            hash.Add(live.IsIdentified);
        }
        int current = hash.ToHashCode();
        bool changed = _lastBagHash.HasValue && _lastBagHash != current;
        _lastBagHash = current;
        return changed;
    }

    public void Frame(CameraState camera, IUiControl? inventory)
    {
        var panel = inventory?.Rect ?? default;
        if (_camera.ViewportWidth != camera.ViewportWidth || _camera.ViewportHeight != camera.ViewportHeight || panel != _inventory)
        {
            Cancel();
            _inventory = panel;
            _bag = default;
            _retryMeasure = 0;
        }
        _camera = camera;
        _ready = view.Measure(camera.ViewportWidth * CameraState.VirtualUiHeight / camera.ViewportHeight);
        if (!_ready) return;
        _grid = view.Grid;
        if (inventory is not null && _bag == default && _retryMeasure-- <= 0)
        {
            _bag = MeasureBag(inventory);
            _retryMeasure = 60;
        }

        var (mx, my) = game.Input.MousePosition;
        if (!camera.TryClientPixelsToVirtualUi(mx, my, out float x, out float y)) return;
        if (inventory is not null && _bag == default && game.Hover.HoveredItem is { } native)
            MeasureFromItem(native);
        if (_held is { } held)
        {
            // LECE suppresses both events of a handled down/up pair. Its button state
            // still records the release, including a quick drag between two frames.
            if (_down && !game.Input.IsMouseButtonDown(MouseButton.Left))
            {
                _down = false;
                if (Math.Abs(x - held.DownX) > 10 || Math.Abs(y - held.DownY) > 10)
                {
                    Drop(held, x, y);
                    return;
                }
            }
            Preview(held, x, y);
            return;
        }

        if (Contains(_grid, x, y))
        {
            var (col, row) = Cell(_grid, x, y);
            var item = At(col, row);
            view.Hover(item);
            if (item is not null)
            {
                view.Guidance(Describe(item), "Click or drag to move. Right-click to return.");
                return;
            }
            if (IdolBoardGeometry.IsCornerBlocked(col, row))
            {
                view.Guidance("Locked corner", "All four corners are unavailable.");
                return;
            }
        }
        view.Hover(null);
        view.Guidance("Drag an Idol from Inventory. Ctrl-click to transfer.",
            inventory is null ? "Open Inventory (I) to place Idols." :
            _bag == default ? "Hover an Idol in Inventory to locate the bag." : "Only identified Idols affect maps.");
    }

    public void Mouse(MouseEventArgs e, bool pending)
    {
        if (!_ready || !_camera.TryClientPixelsToVirtualUi(e.X, e.Y, out float x, out float y)) return;
        if (e.Kind == InputEventKind.Wheel)
        {
            if (Contains(new(48, 814, 888, 350), x, y))
            {
                e.Handled = true;
                view.Scroll(-Math.Sign(e.WheelDelta));
            }
            return;
        }
        if (e.Button is not (MouseButton.Left or MouseButton.Right)) return;
        if (_held is { } held)
        {
            e.Handled = true;
            if (e.Button == MouseButton.Right) Cancel();
            else if (!_down) Drop(held, x, y);
            return;
        }

        bool board = Contains(_grid, x, y);
        bool quick = e.Modifiers == KeyModifiers.Control;
        if (e.Modifiers != KeyModifiers.None && !quick) return;
        PlacedIdolItem item;
        if (board)
        {
            e.Handled = true;
            var (c, r) = Cell(_grid, x, y);
            if (pending || !IdolBoardGeometry.IsActiveCell(c, r) || At(c, r) is not { } found) return;
            if (e.Button == MouseButton.Right || quick)
            {
                view.Hover(null);
                remove(new(found.ItemId));
                return;
            }
            item = found;
        }
        else
        {
            if (e.Button != MouseButton.Left || _inventory == default || !game.Screens.IsPanelOpen(GamePanel.Inventory)
                || game.Hover.RefreshHoveredItem() is not { } live || live.InventoryId != _state.MainInventoryId) return;
            var bagItem = _state.Inventory.FirstOrDefault(i => i.SourceInventoryId == live.InventoryId
                && i.ItemId == live.ItemId && i.Col == live.GridX && i.Row == live.GridY);
            if (bagItem is null) return;
            if (_bag == default) MeasureFromItem(live);
            if (!quick && _bag == default)
            {
                e.Handled = true;
                view.Status("Could not locate the bag. Ctrl-click the Idol to transfer it.", true);
                return;
            }
            if (!quick && !Contains(Footprint(_bag, bagItem.Col, bagItem.Row, bagItem), x, y)) return;
            e.Handled = true;
            if (pending) return;
            if (quick)
            {
                if (bagItem.PlacementRefusal is { } reason) view.Status(reason, true);
                else if (IdolBoardGeometry.FindFirstFreeCell(bagItem.Width, bagItem.Height, _state.Placed) is { } cell)
                    place(new(bagItem.SourceInventoryId, bagItem.ItemId, cell.Col, cell.Row));
                else view.Status("There is no space for that Idol on the board.", true);
                return;
            }
            item = bagItem;
        }

        var origin = board ? _grid : _bag;
        var (col, row) = Cell(origin, x, y);
        _held = new(item, col - item.Col, row - item.Row, x, y);
        _down = true;
        _contents = game.Inventory.GetInventory(_state.MainInventoryId);
        view.Begin(item, Footprint(origin, item.Col, item.Row, item));
        Preview(_held, x, y);
    }

    static string Describe(PlacedIdolItem i) =>
        i.Name.Contains(i.BaseName, StringComparison.Ordinal) || i.Name.Length + i.BaseName.Length > 45
            ? $"{i.Name}   ·   {i.Width} × {i.Height}"
            : $"{i.Name}   ·   {i.BaseName}   ·   {i.Width} × {i.Height}";

    void Preview(Pickup held, float x, float y)
    {
        var target = Resolve(held, x, y);
        view.Preview(x - (held.GrabX + 0.5f) * Pitch, y - (held.GrabY + 0.5f) * Pitch,
            target.Rect, Describe(held.Item), target.Error);
    }

    Target Resolve(Pickup held, float x, float y)
    {
        bool board = Contains(_grid, x, y);
        if (!board && !Contains(_bag, x, y)) return default;

        var item = held.Item;
        var grid = board ? _grid : _bag;
        var (c, r) = Cell(grid, x, y);
        c -= held.GrabX;
        r -= held.GrabY;
        var footprint = Footprint(grid, c, r, item);
        string? error = null;
        if (board)
        {
            if (!IdolBoardGeometry.CanPlace(c, r, item.Width, item.Height, _state.Placed, out string reason,
                    item is InventoryIdolItem ? null : item.ItemId))
                error = reason;
            else if (item is InventoryIdolItem bagItem) error = bagItem.PlacementRefusal;
        }
        else if (item is InventoryIdolItem) error = "Drop on the board or right-click to cancel.";
        else if (c < 0 || r < 0 || c > 12 - item.Width || r > 5 - item.Height) error = "Outside Inventory";
        else if (_contents is null) error = "Inventory is unavailable.";
        else if (_contents.Items.Any(i => c < i.GridX + i.Width && c + item.Width > i.GridX
            && r < i.GridY + i.Height && r + item.Height > i.GridY)) error = "That space is occupied.";
        return new(board, c, r, footprint, error);
    }

    void Drop(Pickup held, float x, float y)
    {
        var target = Resolve(held, x, y);
        var item = held.Item;
        Cancel();
        if (!target.Rect.HasValue || (_inventory != default && !game.Screens.IsPanelOpen(GamePanel.Inventory))) return;
        if (target.Board == (item is not InventoryIdolItem) && (target.Col, target.Row) == (item.Col, item.Row)) return;
        if (target.Error is not null)
        {
            view.Status(target.Error, true);
            return;
        }
        if (item is InventoryIdolItem bagItem)
            place(new(bagItem.SourceInventoryId, item.ItemId, target.Col, target.Row));
        else if (target.Board)
            reposition(new(item.ItemId, target.Col, target.Row));
        else
            remove(new(item.ItemId, target.Col, target.Row, _state.MainInventoryId));
    }
}
