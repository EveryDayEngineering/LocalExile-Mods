using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace GameServer.Modules.Idols.Client;

/// <summary>One native window for the lifetime of the plugin, with a reusable pool of inert item pictures.</summary>
internal sealed class BoardView : IDisposable
{
    public const int Pitch = 78;
    const int VisibleLines = 8;
    const string Gold = "rgb(227, 194, 146)", Bone = "rgb(232, 223, 208)", Muted = "rgb(183, 171, 152)";
    const string Green = "rgb(164, 221, 124)", Red = "rgb(242, 121, 103)", Magic = "rgb(136, 136, 255)";
    readonly IGameServices _game;
    readonly IUiWindow _panel, _drag;
    readonly IUiControl _slots, _source, _valid, _invalid;
    readonly IButton _migrate;
    readonly ILabel[] _effects;
    readonly Dictionary<(string Path, int Index), IUiWindow> _pictures = [];
    readonly List<IDisposable> _files = [];
    readonly Dictionary<uint, (string Path, IUiWindow Window)> _placed = [];
    readonly List<string> _lines = [];
    IUiWindow? _ghost;
    IdolBoardStateSync? _state;
    PlacedIdolItem? _hover;
    int _offset;
    float _screenWidth;
    bool _tip;
    int _layoutAttempts;
    (string Text, string Hint, string Color) _guidance;

    public nint HudHandle { get; }
    public UiRect Grid => _slots.Rect;
    public bool IsLiveFor(nint hudHandle) => HudHandle == hudHandle && _panel.IsOpen && _drag.IsOpen;

    public BoardView(IGameServices game, IUiControl hud, Action close, Action migrate)
    {
        _game = game;
        HudHandle = hud.NativeHandle;
        _panel = game.Ui.CreateWindowInto(hud, IdolBoardProtocol.PanelUiPath, IdolBoardProtocol.PanelWindowId);
        try
        {
            _slots = Require<IUiControl>(_panel, "slots");
            _migrate = Require<IButton>(_panel, "migrate");
            _effects = Enumerable.Range(0, VisibleLines).Select(i => Label($"effect_{i}")).ToArray();
            Require<IButton>(_panel, "close_button").Clicked += close;
            _migrate.Clicked += migrate;
            _drag = game.Ui.CreateWindowInto(hud, "Metadata/UI/Mods/Idols/IdolsDrag.ui", "idols_drag");
            _source = Require<IUiControl>(_drag, "drag_source");
            _valid = Require<IUiControl>(_drag, "drag_valid");
            _invalid = Require<IUiControl>(_drag, "drag_invalid");
        }
        catch
        {
            if (_drag is { IsOpen: true }) _drag.Close();
            if (_panel.IsOpen) _panel.Close();
            throw;
        }
    }

    static T Require<T>(IUiWindow window, string id) where T : class, IUiControl
    {
        if (window.NativeHandle == 0 || window.Find<T>(id) is not { NativeHandle: not 0 } control)
            throw new InvalidOperationException($"Missing native control {id} in {window.Id}.");
        return control;
    }

    ILabel Label(string id) => Require<ILabel>(_panel, id);

    public void Show()
    {
        _screenWidth = 0;
        _layoutAttempts = 0;
        _panel.Visible = true;
        _panel.MoveTo(0, 0);
        _panel.UpdateLayout();
        _offset = 0;
        Status("");
    }

    public bool Measure(float width)
    {
        if (!_panel.IsOpen || !_panel.Visible) throw new InvalidOperationException("Board was closed by the host.");
        var rect = _panel.Rect;
        if (Math.Abs(rect.X) > 1 || Math.Abs(rect.Y) > 1 || width != _screenWidth)
        {
            _panel.MoveTo(0, 0);
            _panel.UpdateLayout();
            _screenWidth = width;
            rect = _panel.Rect;
        }
        var grid = Grid;
        if (Math.Abs(rect.X) > 1 || Math.Abs(rect.Y) > 1 || Math.Abs(rect.Width - 984) > 2
            || Math.Abs(grid.Width - 468) > 2 || Math.Abs(grid.Height - 468) > 2
            || Math.Abs(grid.X - 258) > 2 || Math.Abs(grid.Y - 220) > 2)
        {
            if (++_layoutAttempts > 3)
                throw new InvalidOperationException($"Unexpected panel {rect} or slot bounds {grid}.");
            _slots.MoveTo(258, 220);
            return false;
        }
        _layoutAttempts = 0;
        return true;
    }

    public void Apply(IdolBoardStateSync state)
    {
        Hover(null);
        _state = state;
        Label("cells").Text = $"{state.OccupiedCells} / {state.ActiveCellsTotal} cells";
        Label("count").Text = state.Placed.Length == 1 ? "1 Idol" : $"{state.Placed.Length} Idols";
        foreach (var (id, art) in _placed.ToArray())
        {
            if (state.Placed.Any(p => p.ItemId == id && p.IconPath == art.Path
                && IdolBoardGeometry.CanPlace(p.Col, p.Row, p.Width, p.Height, [], out _))) continue;
            art.Window.Visible = false;
            _placed.Remove(id);
        }
        foreach (var item in state.Placed)
        {
            // Old invalid saves can still be recovered with /idols unmigrate.
            if (!IdolBoardGeometry.CanPlace(item.Col, item.Row, item.Width, item.Height, [], out _)) continue;
            if (!_placed.TryGetValue(item.ItemId, out var art))
            {
                int index = 0;
                while (_pictures.TryGetValue((item.IconPath, index), out var existing) && _placed.ContainsValue((item.IconPath, existing))) index++;
                art = _placed[item.ItemId] = (item.IconPath, Picture(item, index));
            }
            var grid = Grid;
            Position(art.Window, grid.X + Pitch * item.Col, grid.Y + Pitch * item.Row);
        }

        SetEffects(state.ActiveModSummary);
        Status(state.StatusMessage, !state.Succeeded);
    }

    // Construct with source_texture. Changing a live Picture's texture can leave a blank face
    // on 3.29.3. Index -1 is the one cursor ghost for this art, above both inventories.
    IUiWindow Picture(PlacedIdolItem item, int index)
    {
        var key = (item.IconPath, index);
        if (_pictures.TryGetValue(key, out var window)) return window;
        if (!item.IconPath.StartsWith("Art/2DItems/Relics/", StringComparison.OrdinalIgnoreCase)
            || !item.IconPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
            || item.IconPath.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '/' or '.')))
            throw new InvalidOperationException("Unknown Idol art path.");

        int w = item.Width * Pitch, h = item.Height * Pitch;
        static int Texels(int size) => size switch { 1 => 80, 2 => 156, _ => 236 };
        float scale = Math.Min((w - 8f) / Texels(item.Width), (h - 8f) / Texels(item.Height));
        int iw = (int)Math.Round(Texels(item.Width) * scale), ih = (int)Math.Round(Texels(item.Height) * scale);
        string id = $"idols_art_{_pictures.Count}";
        string path = $"Metadata/UI/Mods/Idols/{id}.ui";
        string markup = $"""
            // Reusable inert Idol picture
            <DEFINITIONS>
            begin Frame
                id = {id};
                size = {w}, {h};
                mouse_enabled = false;
                begin Picture
                    id = face;
                    location = {(w - iw) / 2}, {(h - ih) / 2};
                    size = {iw}, {ih};
                    source_texture = "{item.IconPath}";
                    mouse_enabled = false;
                end
            end
            """;
        _files.Add(_game.Files.RegisterVirtualTextFile(path, markup));
        window = _game.Ui.CreateWindowInto(index < 0 ? _drag : _slots, path, id);
        _pictures.Add(key, window);
        Require<IPicture>(window, "face");
        return window;
    }

    static void Position(IUiControl control, float x, float y)
    {
        float rx = MathF.Round(x), ry = MathF.Round(y);
        if (!control.Visible) control.Visible = true;
        var r = control.Rect;
        if (Math.Abs(r.X - rx) <= 1f && Math.Abs(r.Y - ry) <= 1f) return;
        control.UpdateLayout();
        if (!control.MoveTo(rx, ry))
        {
            var actual = control.Rect;
            if (actual.Width <= 0 || Math.Abs(actual.X - rx) > 2 || Math.Abs(actual.Y - ry) > 2)
                throw new InvalidOperationException($"Could not position {control.Id} at ({rx}, {ry}).");
        }
    }

    public void Begin(PlacedIdolItem item, UiRect from)
    {
        Hover(null);
        _drag.Visible = true;
        _drag.SetSize(MathF.Round(_screenWidth), CameraState.VirtualUiHeight);
        _drag.UpdateLayout();
        Position(_drag, 0, 0);
        _source.SetSize(MathF.Round(from.Width), MathF.Round(from.Height));
        Position(_source, from.X, from.Y);
        _ghost = Picture(item, -1);
    }

    public void Preview(float x, float y, UiRect? target, string message, string? error)
    {
        if (_ghost is null) return;
        Position(_ghost, MathF.Round(x), MathF.Round(y));
        _valid.Visible = target.HasValue && error is null;
        _invalid.Visible = target.HasValue && error is not null;
        if (target is { } r)
        {
            var tint = error is null ? _valid : _invalid;
            tint.SetSize(r.Width, r.Height);
            Position(tint, r.X, r.Y);
        }
        Guidance(message, error ?? (target.HasValue ? "Fits here" : "Drop on the board or in Inventory."), error is not null ? Red : Green);
    }

    public void Cancel()
    {
        Hover(null);
        if (_drag.IsOpen)
        {
            if (_ghost is { IsOpen: true }) _ghost.Visible = false;
            _drag.Visible = false;
            _valid.Visible = _invalid.Visible = _source.Visible = false;
        }
        _ghost = null;
    }

    public void Guidance(string text, string hint, string color = Muted)
    {
        if (_guidance == (text, hint, color)) return;
        _guidance = (text, hint, color);
        Label("context").Text = text;
        var line = Label("hint");
        line.Text = hint;
        line.ForegroundColor = color;
    }

    public void Status(string text, bool warning = false)
    {
        var status = Label("status");
        status.Text = text;
        status.ForegroundColor = warning ? Red : Green;
        bool offer = string.IsNullOrEmpty(text) && _state is { LegacyPanelCount: > 0 };
        status.Visible = !offer;
        _migrate.Visible = offer;
        if (offer) Label("migrate_label").Text = $"Migrate from Atlas panel ({_state!.LegacyPanelCount})";
    }

    public void Hover(PlacedIdolItem? item)
    {
        if (ReferenceEquals(_hover, item)) return;
        if (_tip) _game.Tooltips.HideTooltip();
        else if (_hover is not null && _state is not null) SetEffects(_state.ActiveModSummary);
        _tip = false;
        _hover = item;
        if (item is null) return;

        // LECE caches a 580 VU tooltip window, which may have been mounted before the panel.
        // Keep the entire card in the clear space beside it, even with that older z-order.
        if (_screenWidth < 1580)
        {
            SetEffects(item.ModLines, item.Name);
            return;
        }
        var rarity = (ItemRarity)item.Rarity;
        string color = rarity switch { ItemRarity.Unique => "rgb(175, 96, 37)", ItemRarity.Rare => "rgb(255, 255, 119)", ItemRarity.Magic => Magic, _ => Bone };
        List<TooltipLine> lines = [];
        if (item.Name != item.BaseName) lines.Add(new(item.BaseName, color));
        lines.Add(new($"{item.Width}x{item.Height}   ·   {(item.Identified ? "Identified" : "Unidentified")}", Muted));
        foreach (string line in item.ModLines)
            lines.Add(new(line, line.StartsWith("Limited to ", StringComparison.Ordinal) ? Bone : item.Identified ? Magic : Red));
        lines.Add(new("Right-click to return to Inventory.", Muted));
        _game.Tooltips.ShowTooltip(TooltipContent.FromLines(item.Name, lines, rarity, color),
            _panel.Rect.X + _panel.Rect.Width + 16, Grid.Y + item.Row * Pitch);
        _tip = true;
    }

    string _heading = "";
    void SetEffects(string[] effects, string? title = null)
    {
        _heading = title ?? $"Active Modifiers ({effects.Length})";
        _lines.Clear();
        foreach (string effect in effects) Wrap(effect);
        if (_lines.Count == 0) _lines.Add("Identified Idols apply their modifiers to maps you open.");
        Scroll(0);
    }

    // Native Labels wrap independently. Reserve a separate line for each continuation
    // so a long stat never covers the next one or disappears below the viewport.
    void Wrap(string text)
    {
        while (text.Length > 0)
        {
            int width = 0, split = 0, i = 0;
            for (; i < text.Length; i++)
            {
                char c = text[i];
                width += c switch
                {
                    'W' or 'M' or '%' or '@' or > '\x7f' => 26,
                    'm' or 'w' => 22,
                    'i' or 'l' or 'j' or '.' or ',' or '!' => 7,
                    ' ' or 't' or 'f' or 'r' => 11,
                    _ => 16
                };
                if (width > 850) break;
                if (c == ' ') split = i;
            }
            if (i < text.Length && split > 0) i = split;
            _lines.Add(text[..i]);
            text = text[i..].TrimStart();
        }
    }

    public void Scroll(int delta)
    {
        _offset = Math.Clamp(_offset + delta, 0, Math.Max(0, _lines.Count - VisibleLines));
        Label("effects").Text = _lines.Count <= VisibleLines ? _heading
            : $"{_heading}    ·    {_offset + 1}–{_offset + VisibleLines} of {_lines.Count}    ·    Scroll";
        for (int i = 0; i < VisibleLines; i++)
            _effects[i].Text = _offset + i < _lines.Count ? _lines[_offset + i] : "";
    }

    public void Hide()
    {
        Cancel();
        if (_panel.IsOpen) _panel.Visible = false;
    }

    public void Dispose() => Dispose(nativeFreed: false);

    public void Dispose(bool nativeFreed)
    {
        if (_tip)
        {
            _game.Tooltips.HideTooltip();
            _tip = false;
        }
        _hover = null;
        _ghost = null;
        if (!nativeFreed)
        {
            foreach (var picture in _pictures.Values)
                if (picture.IsOpen) picture.Close();
            if (_drag.IsOpen) _drag.Close();
            if (_panel.IsOpen) _panel.Close();
        }
        _pictures.Clear();
        _placed.Clear();
        foreach (var file in _files) file.Dispose();
        _files.Clear();
    }
}
