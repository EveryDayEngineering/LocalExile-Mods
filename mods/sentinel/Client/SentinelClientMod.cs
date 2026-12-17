using System.Globalization;
using GameServer.Mods.Sentinel;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.Sentinel.Client;

/// <summary>
/// LECE client half of the sentinel mod: the Sentinel Assembly window. 3.18 combined two Sentinels with a Power Core,
/// and two items with a Recombinator, in a window the 3.29 client no longer has. The server sends the core's text and
/// the items that fit (<see cref="SentinelAssemblyOpen"/>); the player picks two of the same kind and assembles them,
/// and the server answers with the result (<see cref="SentinelAssemblyResult"/>). The window is closed on leaving an area
/// and forgotten on a disconnect, and every use loads a fresh one, since the game destroys its native controls then.
/// Without this half the server offers the same assembly in chat.
/// </summary>
public sealed class SentinelClientMod : IClientMod
{
    const int Rows = SentinelAssemblyProtocol.Rows;
    const int ModLines = SentinelAssemblyProtocol.ModLines;
    const int MaxTokenLength = 128, MaxNameLength = 1024, MaxTextLength = 4096, MaxCandidates = 512, MaxMods = 64;
    /// <summary>UI units kept free left of the window for its frame, which the .ui draws outside its rectangle.</summary>
    const float BorderRoom = 40;

    IClientContext? _context;
    IUiWindow? _window;
    SentinelAssemblyOpen? _active;
    int _first;
    int _second;
    int _page;
    int _loadCount;
    bool _busy;
    bool _unloading;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _unloading = false;
        _context = context;
        context.TrackDisposable(context.Net.On<SentinelAssemblyOpen>(o => DispatchOnGameThread(() => HandleOpen(o))));
        context.TrackDisposable(context.Net.On<SentinelAssemblyResult>(r => DispatchOnGameThread(() => HandleResult(r))));
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;
        context.Game.Lifecycle.Disconnected += OnDisconnected;
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is not null)
        {
            _context.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            _context.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        CloseWindow("unload", touchNative: true);
        _context = null;
    }

    void OnAreaLeft(string _) => DispatchOnGameThread(() => CloseWindow("area left", touchNative: true));

    void OnDisconnected(string? _) => DispatchOnGameThread(() => CloseWindow("disconnected", touchNative: false));

    void DispatchOnGameThread(Action action)
    {
        var context = _context;
        if (_unloading || context is null) return;
        void Run()
        {
            if (_unloading || _context is null) return;
            try { action(); }
            catch (Exception ex) { context.Logger.Warn($"[sentinel] assembly handler failed: {ex.Message}"); }
        }
        if (context.Scheduler.IsOnGameThread) Run();
        else context.Scheduler.RunOnGameThread(Run);
    }

    static bool ValidText(string? text, int max) => text is not null && text.Length <= max;

    static bool ValidCandidate(SentinelAssemblyCandidate? c) =>
        c is not null && c.Index > 0 && ValidText(c.Name, MaxNameLength) && ValidText(c.BaseType, MaxNameLength)
        && ValidText(c.Detail, MaxTextLength) && c.Mods is not null && c.Mods.Count <= MaxMods
        && c.Mods.All(m => ValidText(m, MaxTextLength));

    static bool ValidOpen(SentinelAssemblyOpen? open)
    {
        if (open is null || !ValidText(open.SessionToken, MaxTokenLength) || open.SessionToken.Length == 0
            || !ValidText(open.Title, 512) || !ValidText(open.Description, MaxTextLength) || !ValidText(open.Prompt, MaxTextLength)
            || open.Candidates is not { Count: > 0 and <= MaxCandidates })
            return false;
        var seen = new HashSet<int>();
        foreach (var candidate in open.Candidates)
            if (!ValidCandidate(candidate) || !seen.Add(candidate.Index)) return false;
        return true;
    }

    void HandleOpen(SentinelAssemblyOpen open)
    {
        if (_unloading || _context is null) return;
        if (!ValidOpen(open))
        {
            Log("ignored a malformed assembly window message; use the core again", warn: true);
            return;
        }
        _active = open;
        _first = 0;
        _second = 0;
        _page = 0;
        _busy = false;
        Log($"assembly {open.SessionToken} ({open.Title}, {open.Candidates.Count} item(s))");

        if (!EnsureWindowLoaded() || _window is not { IsOpen: true })
        {
            Log("the assembly window did not open; falling back to chat", warn: true);
            _active = null;
            _first = _second = 0;
            try { _context.Net.Send(new SentinelAssemblyUnavailable(open.SessionToken)); }
            catch (Exception ex) { Log($"could not report the unavailable window: {ex.Message}", warn: true); }
            return;
        }
        _window.Visible = true;
        SetLabel("title_label", open.Title);
        SetLabel("description_label", open.Description);
        SetLabel("prompt_label", open.Prompt);
        if (_window.Find<IButton>("confirm_button") is { } confirm) confirm.Text = "Assemble";
        if (_window.Find<IButton>("cancel_button") is { } cancel) cancel.Text = "Cancel";
        Refresh();
        Dock(_window);
    }

    /// <summary>Centres the window in the room left of the open inventory, as 3.18's Sentinel Assembly panel sat, so it
    /// never covers the items it lists (the core's stack among them). Without an open inventory it stays centred.</summary>
    void Dock(IUiWindow window)
    {
        if (_context is not { } context) return;
        try
        {
            window.UpdateLayout();
            var rect = window.Rect;
            var view = context.Game.Camera.GetState();
            if (rect.Width <= 0 || view.ViewportWidth <= 0 || view.ViewportHeight <= 0) return;
            float width = 1600f * view.ViewportWidth / view.ViewportHeight;  // UI units: the screen is 1600 high
            float right = context.Game.Screens.GetPanelControl(GamePanel.Inventory) is { Visible: true } inventory
                && inventory.Rect is { Width: > 0 } panel ? panel.X : width;
            float x = Math.Max(BorderRoom, (right - rect.Width) / 2);
            if (Math.Abs(rect.X - x) > 1f) window.MoveTo(x, rect.Y);
        }
        catch (Exception ex)
        {
            Log($"placing the assembly window failed: {ex.Message}", warn: true);
        }
    }

    void HandleResult(SentinelAssemblyResult result)
    {
        if (_unloading || _context is null || _active is null || result is null
            || result.SessionToken != _active.SessionToken || !ValidText(result.Message, MaxTextLength)) return;
        _busy = false;
        SetLabel("status_label", result.Message);
        SetColour("status_label", result.Success ? 0x7DE17DFFu : 0xFF7A6AFFu);
        if (result.Close) HideWindow();
        else SetReady();
    }

    static bool HasBoundControls(IUiWindow window)
    {
        bool Bound<T>(string id) where T : class, IUiControl => window.Find<T>(id) is { NativeHandle: not 0 };

        if (!window.IsOpen || window.NativeHandle == 0
            || !Bound<IButton>("confirm_button") || !Bound<IButton>("cancel_button") || !Bound<IButton>("close_button")
            || !Bound<IButton>("page_prev") || !Bound<IButton>("page_next")
            || !Bound<ILabel>("title_label") || !Bound<ILabel>("description_label") || !Bound<ILabel>("prompt_label")
            || !Bound<ILabel>("status_label") || !Bound<ILabel>("page_label")
            || !Bound<ILabel>("first_name") || !Bound<ILabel>("first_base") || !Bound<ILabel>("first_detail")
            || !Bound<ILabel>("second_name") || !Bound<ILabel>("second_base") || !Bound<ILabel>("second_detail"))
            return false;
        for (int i = 0; i < Rows; i++)
            if (!Bound<IUiControl>($"cand_row_{i}") || !Bound<IButton>($"cand_btn_{i}")
                || !Bound<IUiControl>($"cand_sel_bg_{i}") || !Bound<IUiControl>($"cand_sel_border_{i}")
                || !Bound<IUiControl>($"cand_lock_bg_{i}")
                || !Bound<ILabel>($"cand_name_{i}") || !Bound<ILabel>($"cand_title_{i}")
                || !Bound<ILabel>($"cand_base_{i}") || !Bound<ILabel>($"cand_detail_{i}")
                || !Bound<ILabel>($"cand_state_{i}"))
                return false;
        for (int i = 0; i < ModLines; i++)
            if (!Bound<ILabel>($"first_mod_{i}") || !Bound<ILabel>($"second_mod_{i}"))
                return false;
        return true;
    }

    void ReleaseWindow()
    {
        if (_window is not { } old) return;
        _window = null;
        old.Closed -= OnWindowClosed;
        try { if (old.IsOpen) old.Close(); }
        catch (Exception) { }
    }

    bool EnsureWindowLoaded()
    {
        if (_unloading || _context is null) return false;
        if (_window is { IsOpen: true } && HasBoundControls(_window)) return true;
        ReleaseWindow();
        try
        {
            // A fresh id per load: re-using one would make Ui.Load replace a window that may be destroyed natively.
            _loadCount++;
            string id = string.Create(CultureInfo.InvariantCulture, $"{SentinelAssemblyProtocol.WindowId}_{_loadCount}");
            var ui = _context.Game.Ui;
            var root = ui.GetRootControl();
            // Into the game's active UI root: Ui.Load mounts under the control the game last loaded unparented, which
            // using an item can leave a piece that never shows. Ui.Load stays the fallback without an active root.
            var loaded = root is { NativeHandle: not 0 }
                ? ui.CreateWindowInto(root, SentinelAssemblyProtocol.WindowPath, id)
                : ui.Load(SentinelAssemblyProtocol.WindowPath, id);
            // LECE can return an open managed tree even when native creation failed; check the whole bound layout.
            if (!HasBoundControls(loaded) || (root is { } parent && loaded.NativeHandle == parent.NativeHandle))
            {
                try { loaded.Close(); }
                catch (Exception) { }
                return false;
            }
            _window = loaded;
        }
        catch (Exception ex)
        {
            _window = null;
            _context.Logger.Error($"[sentinel] loading '{SentinelAssemblyProtocol.WindowPath}' failed; use /assemble in chat.", ex);
            return false;
        }
        _window.Closed += OnWindowClosed;
        for (int i = 0; i < Rows; i++)
        {
            int row = i;
            if (_window.Find<IButton>($"cand_btn_{row}") is { } button) button.Clicked += () => Pick(row);
        }
        if (_window.Find<IButton>("page_prev") is { } prev) prev.Clicked += () => Turn(-1);
        if (_window.Find<IButton>("page_next") is { } next) next.Clicked += () => Turn(1);
        if (_window.Find<IButton>("confirm_button") is { } confirm) confirm.Clicked += () => Confirm();
        if (_window.Find<IButton>("cancel_button") is { } cancel) cancel.Clicked += Cancel;
        if (_window.Find<IButton>("close_button") is { } close) close.Clicked += Cancel;
        return true;
    }

    /// <summary>A click on a row: the first item, then the second; clicking a chosen one puts it back.</summary>
    bool Pick(int row)
    {
        if (_active is null || _busy || Candidate(_page * Rows + row) is not { } c) return false;
        if (c.Index == _first) { _first = _second; _second = 0; }
        else if (c.Index == _second) _second = 0;
        else if (!Fits(c))
        {
            SetStatus(_first == 0 ? "Nothing else of this kind can go in with it." : "Choose an item of the same kind as the first.", warn: true);
            return false;
        }
        else if (_first == 0) _first = c.Index;
        else _second = c.Index;
        Refresh();
        return true;
    }

    bool Turn(int by)
    {
        if (_active is null) return false;
        int pages = Pages();
        int page = Math.Clamp(_page + by, 0, pages - 1);
        if (page == _page) return false;
        _page = page;
        Refresh();
        return true;
    }

    bool Confirm()
    {
        if (_context is null || _active is null || _busy) return false;
        if (_first == 0 || _second == 0)
        {
            SetStatus("Choose two items of the same kind first.", warn: true);
            return false;
        }
        _busy = true;
        SetReady();
        SetStatus("Assembling...");
        try { _context.Net.Send(new SentinelAssemblyRequest(_active.SessionToken, _first, _second)); }
        catch (Exception ex)
        {
            _busy = false;
            SetStatus("Could not send the request; try again.", warn: true);
            SetReady();
            Log($"could not send the assembly request: {ex.Message}", warn: true);
            return false;
        }
        return true;
    }

    void Cancel()
    {
        var token = _active?.SessionToken;
        HideWindow();
        if (token is null || _context is null) return;
        try { _context.Net.Send(new SentinelAssemblyCancel(token)); }
        catch (Exception ex) { Log($"could not send the assembly cancel: {ex.Message}", warn: true); }
    }

    void OnWindowClosed()
    {
        if (_window is { } closed) closed.Closed -= OnWindowClosed;
        _window = null;
        var token = _active?.SessionToken;
        _active = null;
        if (_unloading || token is null || _context is null) return;
        try { _context.Net.Send(new SentinelAssemblyCancel(token)); }
        catch (Exception ex) { Log($"could not send the assembly cancel: {ex.Message}", warn: true); }
    }

    /// <summary>Closes and forgets the window: never write to a window the game destroyed.</summary>
    void CloseWindow(string reason, bool touchNative)
    {
        var window = _window;
        _window = null;
        _active = null;
        _first = _second = 0;
        if (window is null) return;
        window.Closed -= OnWindowClosed;
        if (!touchNative) { Log($"assembly window forgotten ({reason})"); return; }
        try
        {
            window.Visible = false;
            if (window.IsOpen) window.Close();
        }
        catch (Exception ex)
        {
            _context?.Logger.Warn($"[sentinel] closing the assembly window ({reason}) failed: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Log($"assembly window closed ({reason})");
    }

    void HideWindow()
    {
        _active = null;
        _first = _second = 0;
        _busy = false;
        if (_window is { IsOpen: true } window) window.Visible = false;
    }

    SentinelAssemblyCandidate? Candidate(int position) =>
        _active is { } a && position >= 0 && position < a.Candidates.Count ? a.Candidates[position] : null;

    SentinelAssemblyCandidate? ByIndex(int index) => index == 0 ? null : _active?.Candidates.FirstOrDefault(c => c.Index == index);

    int Pages() => _active is null ? 1 : Math.Max(1, (_active.Candidates.Count + Rows - 1) / Rows);

    /// <summary>Whether this item may go in next: of the first item's kind, or, for the first, of a kind with a partner.</summary>
    bool Fits(SentinelAssemblyCandidate c)
    {
        if (_active is null) return false;
        if (ByIndex(_first) is { } first) return c.Group == first.Group;
        return _active.Candidates.Count(o => o.Group == c.Group) >= 2;
    }

    void Refresh()
    {
        if (_window is not { IsOpen: true } || _active is null) return;
        for (int i = 0; i < Rows; i++)
        {
            var c = Candidate(_page * Rows + i);
            bool shown = c is not null;
            bool named = c is not null && c.BaseType.Length > 0 && c.BaseType != c.Name;
            SetVisible($"cand_row_{i}", shown);
            SetVisible($"cand_btn_{i}", shown);
            SetVisible($"cand_name_{i}", shown && !named);
            SetVisible($"cand_title_{i}", named);
            SetVisible($"cand_base_{i}", named);
            SetVisible($"cand_detail_{i}", shown);
            SetVisible($"cand_state_{i}", shown);
            if (c is null)
            {
                SetVisible($"cand_sel_bg_{i}", false);
                SetVisible($"cand_sel_border_{i}", false);
                SetVisible($"cand_lock_bg_{i}", false);
                continue;
            }
            bool chosen = c.Index == _first || c.Index == _second;
            bool locked = !chosen && !Fits(c);
            SetVisible($"cand_sel_bg_{i}", chosen);
            SetVisible($"cand_sel_border_{i}", chosen);
            SetVisible($"cand_lock_bg_{i}", locked);
            uint colour = locked ? 0x8A8A8AFFu : RarityColour(c.Rarity);
            string name = named ? $"cand_title_{i}" : $"cand_name_{i}";
            SetLabel(name, c.Name);
            SetColour(name, colour);
            SetLabel($"cand_base_{i}", named ? c.BaseType : "");
            SetLabel($"cand_detail_{i}", c.Detail);
            SetLabel($"cand_state_{i}", c.Index == _first ? "FIRST" : c.Index == _second ? "SECOND" : locked ? "OTHER KIND" : "");
        }

        int pages = Pages();
        SetLabel("page_label", string.Create(CultureInfo.InvariantCulture, $"{_page + 1} / {pages}"));
        SetVisible("page_prev", _page > 0);
        SetVisible("page_next", _page < pages - 1);

        ShowCard("first", ByIndex(_first), "Click an item below");
        ShowCard("second", ByIndex(_second), _first == 0 ? "Then a second of its kind" : "Click a second item of its kind");

        if (_first != 0 && _second != 0) SetStatus("Assemble the two items: they are consumed, and the result goes to your inventory.");
        else SetStatus(_first == 0 ? "Choose the first item." : "Choose the second item.");
        SetReady();
    }

    /// <summary>ASSEMBLE responds only with two items chosen and no assembly under way.</summary>
    void SetReady()
    {
        if (_window?.Find<IButton>("confirm_button") is { } confirm) confirm.Enabled = _first != 0 && _second != 0 && !_busy;
    }

    void ShowCard(string slot, SentinelAssemblyCandidate? c, string empty)
    {
        SetLabel($"{slot}_name", c?.Name ?? empty);
        SetColour($"{slot}_name", c is null ? 0x8A8A8AFFu : RarityColour(c.Rarity));
        bool named = c is not null && c.BaseType.Length > 0 && c.BaseType != c.Name;
        SetLabel($"{slot}_base", named ? c!.BaseType : "");
        SetVisible($"{slot}_base", named);
        SetLabel($"{slot}_detail", c?.Detail ?? "");
        SetVisible($"{slot}_detail", c is not null);
        var mods = c?.Mods ?? [];
        for (int i = 0; i < ModLines; i++)
        {
            string text = i < mods.Count ? mods[i] : "";
            if (i == ModLines - 1 && mods.Count > ModLines)
                text = string.Create(CultureInfo.InvariantCulture, $"... and {mods.Count - ModLines + 1} more");
            SetLabel($"{slot}_mod_{i}", text);
            SetVisible($"{slot}_mod_{i}", text.Length > 0);
        }
    }

    /// <summary>The item name colours of the game's item headers (normal, magic, rare, unique).</summary>
    static uint RarityColour(int rarity) => rarity switch
    {
        1 => 0x8888FFFFu,
        2 => 0xFFFF77FFu,
        3 => 0xAF6025FFu,
        _ => 0xC8C8C8FFu,
    };

    void SetStatus(string text, bool warn = false)
    {
        SetLabel("status_label", text);
        SetColour("status_label", warn ? 0xFF7A6AFFu : 0xEBE1C8FFu);
    }

    void SetLabel(string id, string text)
    {
        if (_window is { IsOpen: true } window && window.Find<ILabel>(id) is { } label) label.Text = text;
    }

    void SetColour(string id, uint rgba)
    {
        if (_window is { IsOpen: true } window && window.Find<ILabel>(id) is { } label) label.SetForegroundColorRgba(rgba);
    }

    void SetVisible(string id, bool visible)
    {
        if (_window is { IsOpen: true } window && window.Find<IUiControl>(id) is { } control) control.Visible = visible;
    }

    void Log(string message, bool warn = false)
    {
        if (_context?.Logger is not { } logger) return;
        if (warn) logger.Warn($"[sentinel] {message}");
        else logger.Info($"[sentinel] {message}");
    }
}
