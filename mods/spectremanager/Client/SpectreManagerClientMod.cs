using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.SpectreManager.Client;

/// <summary>
/// LECE client half of <c>spectremanager</c>: a window showing the library as cards, a page at a time, with a filter.
/// Each card shows the monster at idle, its name, a Raise button (casts the player's Raise Spectre on a corpse spawned at
/// their feet) and a Forget button (asks for a second click). The Summoned tab lists the spectres standing now, to
/// unsummon them or, when Raise is clicked at the limit, to pick the one replaced. Alt+L toggles it, as does /spectres panel. The server does the work and answers with the library
/// and a result line.
/// </summary>
public sealed class SpectreManagerClientMod : IClientMod
{
    const int Columns = 6, CardRows = 2, Cards = Columns * CardRows;
    const int CardWidth = 190, CardHeight = 250, Gap = 8;
    const int Pad = 30; // clears the ornate border
    const int Width = (Pad * 2) + (Columns * CardWidth) + ((Columns - 1) * Gap);
    const int Inner = Width - (Pad * 2);
    const int TitleHeight = 36;
    const int FrameMs = 83; // the idle loop's 16 frames at 12 per second
    const string Gold = "rgb( 244, 192, 118 )";
    const string Parchment = "rgb( 224, 188, 146 )";
    // Without the game's decoder (LECE DecompressOodle) new cards get no picture: say so where the chat hint goes.
    string Hint => _context?.Game.Files.CanDecompressOodle() == false ? "No new previews (see log)" : "/spectres in chat";
    const int FilterButtonW = 110;
    const int SettingsButtonW = 130; // in the title bar, left of the close button
    const int SettingsW = 640, SettingsH = 330; // the settings popup, drawn over the cards
    const int DetailRows = 13; // rows per page of the info popup

    IClientContext? _context;
    bool _unloading;
    SpectreManagerState? _state;
    readonly SpectreStateAssembler _parts = new();
    SpectreFilter _filter = new("");
    string _typed = ""; // the box's text, applied by Enter or Apply
    int _page;
    string? _armedForget; // stable across library reordering
    const int SpectresTab = 0, ItemsTab = 1, SummonedTab = 2;
    int _tab; // spectres raised from ordinary corpses, from corpse items, or the ones summoned now
    // Raise at the limit: the library number waiting for the player to pick the summoned spectre it replaces.
    (int Number, string Name, int Tab, string Variety)? _replacing;

    IUiWindow? _window;
    IHudMenuEntry? _menuEntry; // the row in the HUD's Menu popup, kept by LECE across HUDs
    IUiControl? _frame;
    // The HUD the window was built into: once the game frees it (select -> play), its handles point at freed controls
    // and must be dropped unread (ForgetFreedUi).
    nint _windowHud;
    ILabel? _scope, _hint, _pageLabel, _empty, _filterCaption, _prompt;
    ITextBox? _filterBox;
    IButton? _prev, _next, _normalTab, _itemTab, _summonTab, _filterApply, _filterReset, _cancel;
    // The settings popup: a hidden frame inside the window (a second window fails to build in this client).
    IUiControl? _settings;
    IButton? _scopeCharacter, _scopeAccount;
    bool _settingsOpen; // kept across rebuilds; closing the window closes it
    readonly IUiControl?[] _card = new IUiControl?[Cards];
    readonly ILabel?[] _name = new ILabel?[Cards];
    readonly ILabel?[] _info = new ILabel?[Cards];
    readonly ArtButton?[] _lay = new ArtButton?[Cards];
    readonly ArtButton?[] _forget = new ArtButton?[Cards];
    readonly ArtButton?[] _unsummon = new ArtButton?[Cards]; // full width, Summoned tab only
    readonly IButton?[] _favOn = new IButton?[Cards];
    readonly IButton?[] _favOff = new IButton?[Cards];
    readonly IButton?[] _infoButton = new IButton?[Cards];
    // The info popup (a card's info button): kept across rebuilds like the settings popup.
    SpectreManagerInfo? _detail; // null while the server works it out
    bool _detailOpen;
    int _detailTab, _detailPage; // Stats, Skills, Modifiers
    static readonly string[] DetailTabNames = ["Stats", "Skills", "Modifiers"];
    IUiControl? _detailPanel;
    ILabel? _detailTitle, _detailSubtitle, _detailNote, _detailPageLabel, _detailHead, _detailHeadBase;
    IButton? _detailPrev, _detailNext;
    readonly IButton?[] _detailTabs = new IButton?[3];
    readonly ILabel?[] _rowName = new ILabel?[DetailRows], _rowBase = new ILabel?[DetailRows], _rowSummoned = new ILabel?[DetailRows],
        _rowHeading = new ILabel?[DetailRows], _rowLine = new ILabel?[DetailRows];

    /// <summary>A green or red game button: the game sets those images only from its own code, so the markup lays them
    /// out itself (an image button for the middle, end caps per state on top, then the caption).</summary>
    sealed record ArtButton(IButton Button, ILabel? Text, IUiControl? Caps, IUiControl? HoverCaps)
    {
        public static ArtButton? Find(IUiWindow window, string id) => window.Find<IButton>(id) is { } button
            ? new(button, window.Find<ILabel>(id + "_text"), window.Find<IUiControl>(id + "_caps"), window.Find<IUiControl>(id + "_hcaps"))
            : null;

        public void Hover(bool on)
        {
            if (HoverCaps is null || HoverCaps.Visible == on) return;
            HoverCaps.Visible = on;
            Caps?.Visible = !on;
        }
    }
    readonly IUiControl?[][] _pictures = new IUiControl?[Cards][];
    // Dragging by the title bar: the window's offset (SetPosition units) and the cursor's start, in UI units.
    (float X, float Y) _offset;
    bool _placed; // _offset is set: reopening or rebuilding keeps the window where it was
    (float X, float Y)? _dragFrom;
    readonly int[] _shown = new int[Cards]; // the library number on each visible card
    readonly uint[] _shownSummon = new uint[Cards]; // the summoned spectre's id on each card of the Summoned tab
    long _lastClickAt;

    PreviewCache? _previews;
    IDisposable? _panelFile;
    // The previews named in the current window's markup, per card: the game reads textures only when it builds the window.
    readonly (string Key, int Frames)?[] _built = new (string, int)?[Cards];
    long _rebuildAt; // 0: no rebuild due
    bool _rebuildNow; // Enter in the filter: rebuild even though the box has the focus
    bool _filterTyping; // typed into the filter and not clicked anywhere since, so Enter belongs to it
    int _animFrame;
    long _nextAnimAt;

    bool IsOpen => _window is { IsOpen: true };

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        IGameServices game = context.Game;
        _previews = new PreviewCache(context, OnGameThread);
        // A page waiting on it rebuilds (Render compares); the delay batches previews finishing together.
        _previews.Ready += _ => OnGameThread(() => Render(rebuildDelayMs: 400));
        game.Lifecycle.Frame += OnFrame;
        context.TrackDisposable(game.Input.Keybinds.Register(
            SpectreManagerProtocol.ToggleKeybindId,
            "Toggle Spectre Manager",
            KeyChord.FromKey('L', KeyModifiers.Alt),
            () => OnGameThread(() => { if (IsOpen) Close(); else Open(); }),
            allowWhenTextInputFocused: false,
            suppressGameInput: true));
        // LECE writes the row into hud.ui and routes its click (it closes the popup first, then calls us on the game thread).
        const string art = "Art/2DArt/UIImages/InGame/SpectreManagerMenu";
        _menuEntry = game.Screens.RegisterHudMenuEntry("menu", MenuCaption(), art + "Normal",
            () => OnGameThread(() => { if (IsOpen) Close(); else Open(); }), art + "Hover", art + "Down");
        context.TrackDisposable(_menuEntry);
        context.TrackDisposable(context.Net.On<SpectreManagerState>(part => OnGameThread(() =>
        {
            if (_parts.Add(part) is not { } state) return;   // more parts to come
            _state = state;
            if (state.OpenPanel && !IsOpen) Open(request: false);
            else Render();
        })));
        context.TrackDisposable(context.Net.On<SpectreManagerInfo>(info => OnGameThread(() =>
        {
            if (!_detailOpen) return; // closed while the server worked
            _detail = info;
            Render();
        })));
        context.TrackDisposable(game.Input.OnMouse(OnMouse, priority: 10, allowWhenTextInputFocused: true));
        context.TrackDisposable(game.Input.OnKey(OnKey, priority: 10, allowWhenTextInputFocused: true));
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;
        context.Logger.Info("Spectre Manager client half loaded (Alt+L, /spectres fallback).");
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is { } ctx)
        {
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
            ctx.Game.Lifecycle.Frame -= OnFrame;
        }
        ForgetFreedUi();
        Close();
        _panelFile?.Dispose();
        _panelFile = null;
        _previews?.Dispose(); // after Close: the window no longer shows its textures
        _previews = null;
        _menuEntry = null; // disposed by the context
        _context = null;
    }

    /// <summary>Drops, without touching them, the handles of the window once the HUD it was built into is no longer
    /// the game's HUD: select -> play frees it with every control in it, and Disconnected comes later (debounced) with
    /// no area event in between. Runs first on every frame, input event and game-thread action.</summary>
    void ForgetFreedUi()
    {
        if (_context is not { } ctx || _window is null) return;
        nint hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud)?.NativeHandle ?? 0;
        if (_windowHud != 0 && _windowHud != hud)
        {
            ctx.Logger.Info("The HUD the window was built into is gone; dropping its controls.");
            _detailOpen = _settingsOpen = false;
            _detail = null;
            _window.Closed -= Detach;
            Detach();
        }
    }

    // The window belongs to the area's HUD: close it with the area (Alt+L reopens it).
    // Both events: the window must not outlive its area whichever one the client raises.
    void OnAreaLeft(string area) => CloseForArea("left", area);

    void OnAreaEntered(AreaEventArgs area)
    {
        CloseForArea("entered", area.AreaId);
    }

    void CloseForArea(string how, string? area) => OnGameThread(() =>
    {
        if (_window is null) return;
        _context?.Logger.Info($"Area {how} ({area}): closing the window (open={_window.IsOpen}).");
        Close();
    });

    // On the game thread, so OnGameThread runs it now: freed controls are dropped first, live ones closed or removed.
    void OnDisconnected(string? _) => OnGameThread(() => { _state = null; _parts.Reset(); Close(); });

    void Open(bool request = true)
    {
        if (_unloading || _context is not { } ctx || IsOpen) return;
        // Login and character select: the key does nothing there (LECE fires mod keybinds on every screen).
        if (!ctx.Game.Screens.IsInGame)
        {
            ctx.Logger.Info("Not in game: not opening the window.");
            return;
        }
        // Like the game's own panels: none opens over the pause menu (LECE fires mod keybinds there too).
        if (ctx.Game.Screens.IsPanelOpen(GamePanel.EscapeMenu))
        {
            ctx.Logger.Info("Pause menu open: not opening the window.");
            return;
        }
        IUiControl? hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud);
        // The markup names this page's ready previews; the game reads the .ui again for every window it builds.
        var built = PagePreviews(PageEntries().Page);
        _panelFile?.Dispose();
        _panelFile = ctx.Game.Files.RegisterVirtualTextFile(SpectreManagerProtocol.PanelUiPath, BuildMarkup(built), priority: 60);
        // No window id: LECE would hide and detach the previous window of that id, freed with its HUD after select -> play.
        IUiWindow window = hud is not null
            ? ctx.Game.Ui.CreateWindowInto(hud, SpectreManagerProtocol.PanelUiPath)
            : ctx.Game.Ui.Load(SpectreManagerProtocol.PanelUiPath, SpectreManagerProtocol.PanelWindowId);
        if (!window.IsOpen || window.Find<ILabel>("scope_label") is null)
        {
            // Left attached to the HUD, a half-built window can crash the client later (deathrecap's finding).
            ctx.Logger.Warn($"Spectre Manager window failed to build (open={window.IsOpen}); closing it.");
            Discard(window);
            return;
        }

        _window = window;
        _windowHud = hud?.NativeHandle ?? 0; // 0: built without the HUD, nothing to watch
        window.Closed += Detach;
        _scope = window.Find<ILabel>("scope_label");
        _hint = window.Find<ILabel>("hint_label");
        _pageLabel = window.Find<ILabel>("page_label");
        _empty = window.Find<ILabel>("empty_label");
        _filterBox = window.Find<ITextBox>("filter_box");
        if (_filterBox is not null)
        {
            _filterBox.Text = _typed = _filter.Text; // a rebuild drops unapplied typing
            // Typing waits a moment before a rebuild (which takes the focus from the box).
            _filterBox.TextChanged += text => OnGameThread(() => { _filterTyping = true; _typed = text; }); // applied by Enter or Apply
        }
        _filterCaption = window.Find<ILabel>("filter_caption");
        _prompt = window.Find<ILabel>("prompt_label");
        _cancel = window.Find<IButton>("prompt_cancel");
        _cancel?.Clicked += () => Click(CancelReplace);
        _filterApply = window.Find<IButton>("filter_apply");
        _filterApply?.Clicked += () => Click(() => { _filterTyping = false; ApplyFilter(_typed); });
        _filterReset = window.Find<IButton>("filter_reset");
        if (_filterReset is { } reset)
        {
            reset.Clicked += () => Click(() =>
            {
                _filterTyping = false;
                if (_filterBox is { } box && box.Text.Length > 0) box.Text = "";
                _typed = "";
                ApplyFilter("");
            });
        }
        if (window.Find<IButton>("close_button") is { } close) close.Clicked += () => Click(Close);
        _settings = window.Find<IUiControl>("settings_panel");
        window.Find<IButton>("settings_button")?.Clicked += () => Click(() => { _settingsOpen = !_settingsOpen; Render(); });
        window.Find<IButton>("settings_done")?.Clicked += () => Click(() => { _settingsOpen = false; Render(); });
        _detailPanel = window.Find<IUiControl>("detail_panel");
        _detailTitle = window.Find<ILabel>("detail_title");
        _detailSubtitle = window.Find<ILabel>("detail_subtitle");
        _detailNote = window.Find<ILabel>("detail_note");
        _detailPageLabel = window.Find<ILabel>("detail_page");
        _detailHead = window.Find<ILabel>("detail_head");
        _detailHeadBase = window.Find<ILabel>("detail_head_base");
        _detailPrev = window.Find<IButton>("detail_prev");
        _detailNext = window.Find<IButton>("detail_next");
        _detailPrev?.Clicked += () => Click(() => { _detailPage--; Render(); });
        _detailNext?.Clicked += () => Click(() => { _detailPage++; Render(); });
        window.Find<IButton>("detail_close")?.Clicked += () => Click(CloseDetail);
        for (int t = 0; t < _detailTabs.Length; t++)
        {
            int tab = t;
            _detailTabs[t] = window.Find<IButton>($"detail_tab_{t}");
            _detailTabs[t]?.Clicked += () => Click(() => { _detailTab = tab; _detailPage = 0; Render(); });
        }
        for (int r = 0; r < DetailRows; r++)
        {
            _rowName[r] = window.Find<ILabel>($"row_name_{r}");
            _rowBase[r] = window.Find<ILabel>($"row_base_{r}");
            _rowSummoned[r] = window.Find<ILabel>($"row_sum_{r}");
            _rowHeading[r] = window.Find<ILabel>($"row_head_{r}");
            _rowLine[r] = window.Find<ILabel>($"row_line_{r}");
        }
        _scopeCharacter = window.Find<IButton>("scope_character");
        _scopeAccount = window.Find<IButton>("scope_account");
        _scopeCharacter?.Clicked += () => Click(() => SetScope("character"));
        _scopeAccount?.Clicked += () => Click(() => SetScope("account"));
        _prev = window.Find<IButton>("prev_button");
        _next = window.Find<IButton>("next_button");
        if (_prev is not null) _prev.Clicked += () => Click(() => { _page--; _armedForget = null; Render(); });
        if (_next is not null) _next.Clicked += () => Click(() => { _page++; _armedForget = null; Render(); });
        _normalTab = window.Find<IButton>("tab_normal");
        _itemTab = window.Find<IButton>("tab_items");
        _summonTab = window.Find<IButton>("tab_summoned");
        _normalTab?.Clicked += () => Click(() => ShowTab(SpectresTab));
        _itemTab?.Clicked += () => Click(() => ShowTab(ItemsTab));
        _summonTab?.Clicked += () => Click(() => ShowTab(SummonedTab));
        for (int i = 0; i < Cards; i++)
        {
            int card = i;
            _card[i] = window.Find<IUiControl>($"card_{i}");
            _name[i] = window.Find<ILabel>($"name_{i}");
            _info[i] = window.Find<ILabel>($"info_{i}");
            _lay[i] = ArtButton.Find(window, $"lay_{i}");
            _forget[i] = ArtButton.Find(window, $"forget_{i}");
            _unsummon[i] = ArtButton.Find(window, $"unsummon_{i}");
            _favOn[i] = window.Find<IButton>($"fav_on_{i}");
            _favOff[i] = window.Find<IButton>($"fav_off_{i}");
            _infoButton[i] = window.Find<IButton>($"detail_{i}");
            _infoButton[i]?.Clicked += () => Click(() => InfoRow(card));
            _lay[i]?.Button.Clicked += () => Click(() => LayRow(card));
            _forget[i]?.Button.Clicked += () => Click(() => ForgetRow(card));
            _unsummon[i]?.Button.Clicked += () => Click(() => UnsummonRow(card));
            _favOn[i]?.Clicked += () => Click(() => FavoriteRow(card));
            _favOff[i]?.Clicked += () => Click(() => FavoriteRow(card));
            _built[i] = built[i];
            int frames = built[i]?.Frames ?? 0;
            _pictures[i] = new IUiControl?[frames];
            for (int f = 0; f < frames; f++) _pictures[i][f] = window.Find<IUiControl>($"pic_{i}_{f}");
        }
        if (request) { _replacing = null; _settingsOpen = false; _detailOpen = false; _detail = null; } // opened afresh by the player, not rebuilt
        _animFrame = 0;
        _frame = window.Find<IUiControl>(SpectreManagerProtocol.PanelWindowId) ?? window; // the window is usually the frame itself
        if (_placed && _frame is not null) _frame.SetPosition(_offset.X, _offset.Y);
        else Centre(ctx);
        Render();
        if (request && ctx.Game.Screens.IsInGame) ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.List));
    }

    static void Discard(IUiWindow window)
    {
        try
        {
            window.Visible = false;
            if (window.IsOpen) window.Close();
        }
        catch (Exception) { } // best effort: the window is already broken
    }

    void Close()
    {
        IUiWindow? window = _window;
        _detailOpen = _settingsOpen = false; // closing the window closes its popups
        _detail = null;
        Detach();
        if (window is null) return;
        window.Closed -= Detach;
        window.Visible = false;
        if (window.IsOpen) window.Close();
    }

    void Detach()
    {
        _window = null;
        _windowHud = 0;
        _frame = null;
        _dragFrom = null;
        _scope = _hint = _pageLabel = _empty = _filterCaption = _prompt = null;
        _filterBox = null;
        _prev = _next = _normalTab = _itemTab = _summonTab = _filterApply = _filterReset = _cancel = null;
        _settings = null;
        _scopeCharacter = _scopeAccount = null;
        _detailPanel = null;
        _detailTitle = _detailSubtitle = _detailNote = _detailPageLabel = _detailHead = _detailHeadBase = null;
        _detailPrev = _detailNext = null;
        Array.Clear(_detailTabs);
        foreach (var rows in new[] { _rowName, _rowBase, _rowSummoned, _rowHeading, _rowLine }) Array.Clear(rows);
        Array.Clear(_infoButton);
        Array.Clear(_card);
        Array.Clear(_name);
        Array.Clear(_info);
        Array.Clear(_lay);
        Array.Clear(_forget);
        Array.Clear(_unsummon);
        Array.Clear(_favOn);
        Array.Clear(_favOff);
        Array.Clear(_pictures);
        Array.Clear(_built);
        _rebuildAt = 0;
        _rebuildNow = false;
        _filterTyping = false;
    }

    /// <summary>Builds the window again (same place, same page) so it names the previews ready now.</summary>
    void Rebuild()
    {
        if (!IsOpen) return;
        var (settingsOpen, detailOpen, detail) = (_settingsOpen, _detailOpen, _detail); // Close() closes the popups
        Close();
        (_settingsOpen, _detailOpen, _detail) = (settingsOpen, detailOpen, detail);
        Open(request: false);
    }

    /// <summary>Per frame: a due rebuild, and the next frame of every card's idle loop.</summary>
    void OnFrame(float _)
    {
        if (_unloading) return;
        ForgetFreedUi();
        if (!IsOpen) return;
        long now = Environment.TickCount64;
        // A rebuild drops the text box's focus (the SDK cannot give it back), so it waits until the player stops typing.
        if (_rebuildAt != 0 && now >= _rebuildAt && _dragFrom is null && (_rebuildNow || _context?.Game.Input.IsTextInputFocused != true)) { Rebuild(); return; }
        HoverArtButtons();
        if (now < _nextAnimAt) return;
        _nextAnimAt = now + FrameMs;
        int previous = _animFrame;
        _animFrame = (_animFrame + 1) % PreviewCache.FrameCount;
        foreach (var pictures in _pictures)
        {
            if (pictures is not { Length: > 1 }) continue;
            pictures[previous % pictures.Length]?.Visible = false;
            pictures[_animFrame % pictures.Length]?.Visible = true;
        }
    }

    /// <summary>The green and red buttons' end caps follow the hover (the image button only changes its middle).</summary>
    void HoverArtButtons()
    {
        var hovered = _context?.Game.Hover.HoveredControl;
        // The hovered control can be the button or one of its caps or caption (up to two levels down).
        var h0 = hovered?.NativeHandle;
        var h1 = hovered?.Parent?.NativeHandle;
        var h2 = hovered?.Parent?.Parent?.NativeHandle;
        bool Over(ArtButton b) => hovered is not null && (b.Button.NativeHandle == h0 || b.Button.NativeHandle == h1 || b.Button.NativeHandle == h2);
        for (int i = 0; i < Cards; i++)
        {
            if (_lay[i] is { } lay) lay.Hover(Over(lay));
            if (_forget[i] is { } forget) forget.Hover(Over(forget));
            if (_unsummon[i] is { } unsummon) unsummon.Hover(Over(unsummon));
        }
    }

    void ShowTab(int tab)
    {
        _replacing = null; // another tab: the replace choice is dropped
        if (_tab == tab) { Render(); return; }
        _tab = tab;
        _page = 0;
        _armedForget = null;
        Render();
    }

    void CancelReplace()
    {
        if (_replacing is not { } r) return;
        _replacing = null;
        _tab = r.Tab;
        _page = 0;
        Render();
    }

    /// <summary>Opens in the middle of the screen (the HUD's rect is the whole screen, in UI units).</summary>
    void Centre(IClientContext ctx)
    {
        if (_frame is not { } frame || ctx.Game.Screens.GetPanelControl(GamePanel.Hud) is not { } hud) return;
        frame.SetPosition(0f, 0f);
        UiRect r = frame.Rect, screen = hud.Rect;
        if (r.Width <= 0f || screen.Width <= 0f) return;
        // SetPosition moves the rect one for one (deathrecap's measurement), from where the layout put it.
        _offset = (screen.X + ((screen.Width - r.Width) / 2f) - r.X, screen.Y + ((screen.Height - r.Height) / 2f) - r.Y);
        frame.SetPosition(_offset.X, _offset.Y);
        _placed = true;
    }

    /// <summary>The window's bottom line, naming the current bind.</summary>

    string? Bind() => _context?.Game.Input.Keybinds.GetBinding(SpectreManagerProtocol.ToggleKeybindId) is { IsEmpty: false } c ? c.ToString() : null;

    /// <summary>The menu row's caption names the current bind like the stock entries ("Inventory (I)").</summary>
    string MenuCaption() => Bind() is { } bind ? $"Spectre Manager ({bind})" : "Spectre Manager";

    /// <summary>Renames the menu row after a rebind (no event for that): checked on mouse input, so before any click on it.</summary>
    void RefreshMenuCaption()
    {
        string caption = MenuCaption();
        if (_menuEntry is { } row && row.Label != caption) OnGameThread(() => row.Label = caption); // it invalidates hud.ui
    }

    /// <summary>Esc closes the window like the game's own panels (before the game sees the key); Enter shows a filter's pictures.</summary>
    void OnKey(KeyEventArgs args)
    {
        if (_unloading) return;
        ForgetFreedUi();
        if (!args.IsDown || args.IsRepeat || !IsOpen) return;
        // Enter in the filter shows its pictures now; the game would otherwise open the chat with it.
        if (args.VirtualKey == 0x0D && _filterTyping && _context?.Game.Input.IsTextInputFocused == true)
        {
            args.Handled = true;
            OnGameThread(() => ApplyFilter(_typed));
            return;
        }
        if (args.VirtualKey != 0x1B) return;
        args.Handled = true;
        // Esc closes a popup first (info, then settings), then the window.
        OnGameThread(() =>
        {
            if (_detailOpen) CloseDetail();
            else if (_settingsOpen) { _settingsOpen = false; Render(); }
            else Close();
        });
    }

    /// <summary>Left-drag on the title bar moves the window; the game does not see those clicks.</summary>
    void OnMouse(MouseEventArgs args)
    {
        if (_unloading) return;
        ForgetFreedUi();
        RefreshMenuCaption();
        if (_unloading || _context is not { } ctx || !IsOpen || _frame is not { } frame) return;
        if (args.Kind == InputEventKind.Wheel || (args.Kind != InputEventKind.Up && args.Button is not (MouseButton.Left or MouseButton.None))) return;
        if (!ctx.Game.Camera.GetState().TryScreenToUiPosition(args.X, args.Y, out float x, out float y)) return;
        switch (args.Kind)
        {
            case InputEventKind.Down when args.Button == MouseButton.Left:
                _dragFrom = null; // in case the last release was missed
                _filterTyping = false; // the click may focus something else (the chat box); typing sets it again
                UiRect r = frame.Rect;
                // The title bar, without the Settings and close buttons at its right end.
                bool onTitle = x >= r.X && x < r.X + r.Width - Pad - TitleHeight - 8 - SettingsButtonW && y >= r.Y && y < r.Y + Pad + TitleHeight;
                if (!onTitle) return;
                _dragFrom = (x - _offset.X, y - _offset.Y);
                args.Handled = true;
                break;
            case InputEventKind.Move when _dragFrom is { } from:
                _offset = (x - from.X, y - from.Y);
                frame.SetPosition(_offset.X, _offset.Y);
                break;
            // Any release ends the drag (it can arrive without its button); a missed one ends at the next click.
            case InputEventKind.Up when _dragFrom is not null:
                _dragFrom = null;
                break;
        }
    }

    /// <summary>Filters the cards now; a rebuild for their pictures follows even while the box keeps the focus.</summary>
    void ApplyFilter(string text)
    {
        SetFilter(text);
        Render();
        if (_rebuildAt != 0) _rebuildNow = true;
    }

    /// <summary>Like the game's searches: a case-insensitive regular expression, or plain text while it is not a valid one.</summary>
    void SetFilter(string text)
    {
        _filter = new(text);
        _page = 0;
        _armedForget = null;
    }

    bool Matches(string name) => _filter.Matches(name);

    /// <summary>One click, once: a native button can report a click twice.</summary>
    void Click(Action action) => OnGameThread(() =>
    {
        long now = Environment.TickCount64;
        if (now - _lastClickAt < 200) return;
        _lastClickAt = now;
        action();
    });

    /// <summary>The green button: Raise on a library card; on the Summoned tab while choosing, Replace.</summary>
    void LayRow(int row)
    {
        if (_context is not { } ctx || _state is not { } state) return;
        _armedForget = null;
        if (_tab == SummonedTab)
        {
            if (_replacing is not { } r || _shownSummon[row] is not (> 0 and var replace)) return;
            _replacing = null;
            _tab = r.Tab;
            Render(); // refills the cards for the library tab, _shownSummon included: send the id read before
            ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Raise, r.Number, Replace: replace, Variety: r.Variety));
            return;
        }
        int number = _shown[row];
        if (number == 0 || !state.CanRaise) return;
        // At the limit the player picks which summoned spectre goes (the game would take the oldest).
        if (state.Limit > 0 && (state.Summoned?.Count ?? 0) >= state.Limit)
        {
            string name = state.Entries.FirstOrDefault(e => e.Number == number)?.Name ?? "the spectre";
            _replacing = (number, name, _tab, VarietyOf(number));
            _tab = SummonedTab;
            _page = 0;
            Render();
            return;
        }
        ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Raise, number, Variety: VarietyOf(number)));
    }

    /// <summary>The full-width red button of the Summoned tab.</summary>
    void UnsummonRow(int row)
    {
        if (_tab != SummonedTab || _shownSummon[row] == 0 || _replacing is not null || _context is not { } c) return;
        c.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Unsummon, Id: _shownSummon[row]));
    }

    /// <summary>The red button of a library card: Forget, after a second click.</summary>
    void ForgetRow(int row)
    {
        if (_tab == SummonedTab) return;
        int number = _shown[row];
        if (number == 0 || _context is not { } ctx) return;
        if (_armedForget != VarietyOf(number))
        {
            _armedForget = VarietyOf(number);
            Render();
            return;
        }
        _armedForget = null;
        ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Forget, number, Variety: VarietyOf(number)));
    }

    /// <summary>The monster type of the card numbered <paramref name="number"/>: the server finds that spectre by it, even
    /// when the library was reordered since this page was drawn.</summary>
    string VarietyOf(int number) => _state?.Entries.FirstOrDefault(e => e.Number == number)?.Variety ?? "";

    /// <summary>The settings popup's library choice: this character's own, or shared by the account's characters in the league.</summary>
    void SetScope(string scope)
    {
        if (_context is not { } ctx || _state is null) return;
        ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Scope, Value: scope));
    }

    /// <summary>A card's info button: the popup opens at once ("Working it out...") and fills when the server answers.</summary>
    void InfoRow(int row)
    {
        if (_context is not { } ctx) return;
        uint summon = _tab == SummonedTab ? _shownSummon[row] : 0;
        int number = summon == 0 ? _shown[row] : 0;
        if (summon == 0 && number == 0) return;
        _detail = null;
        _detailOpen = true;
        _detailTab = _detailPage = 0;
        _settingsOpen = false;
        Render();
        ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Info, number, Id: summon, Variety: VarietyOf(number)));
    }

    void CloseDetail()
    {
        _detailOpen = false;
        _detail = null;
        Render();
    }

    /// <summary>The info popup's current tab and page.</summary>
    void RenderDetail()
    {
        _detailPanel?.Visible = _detailOpen;
        if (!_detailOpen) return;
        var d = _detail;
        Set(_detailTitle, d?.Title ?? "Spectre");
        Set(_detailSubtitle, d?.Subtitle ?? "Working it out...");
        Set(_detailNote, d?.Note ?? "");
        for (int t = 0; t < _detailTabs.Length; t++)
            if (_detailTabs[t] is { } b) b.Text = _detailTab == t ? $"> {DetailTabNames[t]} <" : DetailTabNames[t];
        // Each row: a stat with its two columns (0), a skill heading (1) or a modifier line (2).
        List<(string Text, string Base, string Summoned, int Kind)> rows = d is null ? []
            : _detailTab == 2 ? [.. d.Modifiers.Select(m => (m, "", "", 2))]
            : [.. (_detailTab == 0 ? d.Stats : d.Skills).Select(r => (r.Name, r.Base, r.Summoned, r.Heading ? 1 : 0))];
        Set(_detailHeadBase, d is null || _detailTab == 2 ? "" : "Base");
        Set(_detailHead, d is null || _detailTab == 2 ? "" : "Summoned");
        int pages = Math.Max(1, (rows.Count + DetailRows - 1) / DetailRows);
        _detailPage = Math.Clamp(_detailPage, 0, pages - 1);
        for (int r = 0; r < DetailRows; r++)
        {
            int k = (_detailPage * DetailRows) + r;
            bool has = k < rows.Count;
            var row = has ? rows[k] : default;
            Set(_rowName[r], has && row.Kind == 0 ? row.Text : "");
            Set(_rowBase[r], has && row.Kind == 0 ? row.Base : "");
            Set(_rowSummoned[r], has && row.Kind == 0 ? row.Summoned : "");
            Set(_rowHeading[r], has && row.Kind == 1 ? row.Text : "");
            Set(_rowLine[r], has && row.Kind == 2 ? row.Text : "");
        }
        if (d is not null && rows.Count == 0) Set(_rowLine[0], _detailTab == 1 ? "No skill." : "Nothing to show.");
        Set(_detailPageLabel, pages > 1 ? $"Page {_detailPage + 1} / {pages}" : "");
        _detailPrev?.Visible = pages > 1;
        _detailNext?.Visible = pages > 1;
        if (_detailPrev is not null) _detailPrev.IsEnabled = _detailPage > 0;
        if (_detailNext is not null) _detailNext.IsEnabled = _detailPage < pages - 1;
    }

    void FavoriteRow(int row)
    {
        if (_shown[row] == 0 || _context is not { } ctx) return;
        _armedForget = null;
        ctx.Net.Send(new SpectreManagerRequest(SpectreManagerProtocol.Favorite, _shown[row], Variety: VarietyOf(_shown[row])));
    }

    /// <summary>The current tab's entries matching the filter, and the cards of the current page (page clamped).</summary>
    /// <summary>A card: a library entry, or on the Summoned tab a summoned spectre shown as its entry (Summon: its id).</summary>
    sealed record Card(SpectreManagerEntry Entry, uint Summon = 0);

    (List<Card> Tab, List<Card> Matches, Card?[] Page, int Pages) PageEntries()
    {
        List<Card> tab = _tab == SummonedTab
            ? [.. (_state?.Summoned ?? []).Select(s => new Card(new SpectreManagerEntry(s.Number, s.Name, Model: s.Model, Favorite: s.Favorite), s.Id))]
            : [.. (_state?.Entries ?? []).Where(e => e.Item == (_tab == ItemsTab)).Select(e => new Card(e))];
        // Choosing the spectre to replace shows them all, whatever the filter.
        var matches = _replacing is null ? tab.Where(c => Matches(c.Entry.Name)).ToList() : tab;
        int pages = Math.Max(1, (matches.Count + Cards - 1) / Cards);
        _page = Math.Clamp(_page, 0, pages - 1);
        var page = new Card?[Cards];
        for (int i = 0; i < Cards; i++)
        {
            int k = (_page * Cards) + i;
            page[i] = k < matches.Count ? matches[k] : null;
        }
        return (tab, matches, page, pages);
    }

    /// <summary>Per card, the preview ready for its monster (asking for the missing ones to be drawn).</summary>
    (string Key, int Frames)?[] PagePreviews(Card?[] page)
    {
        _previews?.KeepPage(page.Select(c => c?.Entry.Model).OfType<string>());
        var previews = new (string, int)?[Cards];
        for (int i = 0; i < Cards; i++)
        {
            if (page[i]?.Entry is not { Model.Length: > 0 } e || _previews is not { } cache) continue;
            int frames = cache.Frames(e.Model);
            if (frames > 0) previews[i] = (PreviewCache.Key(e.Model), frames);
        }
        return previews;
    }

    void Render() => Render(rebuildDelayMs: 0);

    void Render(int rebuildDelayMs)
    {
        if (!IsOpen) return;
        var all = _state?.Entries ?? [];
        var (tab, matches, page, pages) = PageEntries();
        // Another page, filter or a newly drawn preview: the window must name other textures.
        _rebuildAt = PagePreviews(page).SequenceEqual(_built) ? 0 : Environment.TickCount64 + rebuildDelayMs;

        Set(_scope, _state is null ? "Loading..." : $"{all.Count} spectre(s), shared by {_state.Scope}");
        int items = all.Count(e => e.Item);
        int summoned = _state?.Summoned?.Count ?? 0;
        if (_normalTab is not null) _normalTab.Text = Tab("Spectres", $"{all.Count - items}", _tab == SpectresTab);
        if (_itemTab is not null) _itemTab.Text = Tab("Corpse items", $"{items}", _tab == ItemsTab);
        if (_summonTab is not null) _summonTab.Text = Tab("Summoned", _state is { Limit: > 0 } s ? $"{summoned}/{s.Limit}" : $"{summoned}", _tab == SummonedTab);
        // Choosing the spectre to replace: the prompt and Cancel take the filter row's place.
        bool choosing = _replacing is not null;
        foreach (var c in new IUiControl?[] { _filterCaption, _filterBox, _filterApply, _filterReset }) c?.Visible = !choosing;
        Set(_prompt, _replacing is { } r ? $"Choose the spectre {r.Name} replaces" : "");
        _cancel?.Visible = choosing;
        bool summonedTab = _tab == SummonedTab;
        bool canRaise = _state is { CanRaise: true };
        for (int i = 0; i < Cards; i++)
        {
            var entry = page[i]?.Entry;
            _shown[i] = entry?.Number ?? 0;
            _shownSummon[i] = page[i]?.Summon ?? 0;
            if (_card[i] is { } card) card.Visible = entry is not null;
            // A card shows its own monster only: a preview baked for another entry waits for the rebuild.
            bool own = entry is { Model.Length: > 0 } && _built[i]?.Key == PreviewCache.Key(entry.Model);
            if (!own && _pictures[i] is { Length: > 0 } stale)
            {
                foreach (var picture in stale) picture?.Visible = false;
                _pictures[i] = [];
            }
            Set(_name[i], entry is null ? "" : $"{entry.Number}. {entry.Name}");
            Set(_info[i], entry is { Item: true } ? $"{entry.Available}/{entry.Stored} free" : "");
            bool free = entry is not null && (!entry.Item || entry.Available > 0);
            if (_lay[i] is { } lay)
            {
                // Library: Raise (needs a usable Raise Spectre); Summoned: Replace while choosing, else none.
                lay.Button.Visible = !summonedTab || choosing;
                lay.Button.Enabled = summonedTab ? choosing : free && canRaise;
                Set(lay.Text, summonedTab ? "Replace" : free ? "Raise" : "In use");
            }
            if (_forget[i] is { } forget)
            {
                forget.Button.Visible = !summonedTab;
                Set(forget.Text, entry is not null && entry.Variety == _armedForget ? "Sure?" : "Forget");
            }
            _unsummon[i]?.Button.Visible = summonedTab && !choosing;
            // A summoned spectre forgotten from the library has no number to make a favorite.
            bool starred = entry is not null && entry.Number > 0;
            bool favorite = entry is { Favorite: true };
            _favOn[i]?.Visible = starred && favorite;
            _favOff[i]?.Visible = starred && !favorite;
        }
        Set(_empty, _state is null || matches.Count > 0 ? ""
            : tab.Count > 0 ? "No spectre matches the filter."
            : _tab == SummonedTab ? "No spectre is summoned."
            : _tab == ItemsTab ? "No corpse item stored: raise a spectre from a corpse item to store it."
            : "The library is empty: raise a spectre to add it.");
        Set(_pageLabel, $"Page {_page + 1} / {pages}");
        if (_prev is not null) _prev.IsEnabled = _page > 0;
        if (_next is not null) _next.IsEnabled = _page < pages - 1;
        Set(_hint, Hint);
        _settings?.Visible = _settingsOpen;
        RenderDetail();
        bool shared = _state is { Shared: true };
        if (_scopeCharacter is not null) _scopeCharacter.Text = Choice("This character only", !shared);
        if (_scopeAccount is not null) _scopeAccount.Text = Choice("All characters (account, this league)", shared);
    }

    static string Choice(string text, bool selected) => selected ? $"> {text} <" : text;

    static string Tab(string name, string count, bool selected) => selected ? $"> {name} ({count}) <" : $"{name} ({count})";

    static void Set(ILabel? label, string text)
    {
        if (label is null) return;
        label.Text = text;
        label.Visible = text.Length > 0;
    }

    void OnGameThread(Action action)
    {
        if (_unloading || _context is not { } ctx) return;
        if (ctx.Scheduler.IsOnGameThread) { ForgetFreedUi(); action(); return; }
        ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) { ForgetFreedUi(); action(); } });
    }

    // ------------------------------------------------------------------ layout

    /// <summary>The escape menu's ornate frame: title and close button, the scope line, two tabs, a filter box, two rows
    /// of six cards (idle preview, name, corpse item count, Raise, Forget) and the page buttons.</summary>
    static string BuildMarkup((string Key, int Frames)?[] previews)
    {
        const int titleH = TitleHeight, lineH = 30, tabH = 40, filterH = 40, footerH = 44;
        const int footerGap = 14; // equal space above and below the page row
        int height = Pad + titleH + lineH + 8 + tabH + 8 + filterH + 10 + (CardRows * CardHeight) + ((CardRows - 1) * Gap) + footerGap + footerH + footerGap + Pad;
        var sb = new StringBuilder(65536);
        sb.AppendLine("// Spectre Manager window (3.29.3d)");
        sb.AppendLine("<DEFINITIONS>");
        sb.AppendLine("begin Frame");
        sb.AppendLine($"\tid = {SpectreManagerProtocol.PanelWindowId};");
        sb.AppendLine("\taspect_mode = scaley;");
        sb.AppendLine($"\tsize = {Width}, {height};");
        sb.AppendLine("\tauto_size = false, false;");
        sb.AppendLine("\tvisible = true;");
        sb.AppendLine("\tmouse_enabled = true;");
        sb.AppendLine("\tpropagate_properties = false;");
        sb.AppendLine("\tbackground = \"Art/2DArt/UIImages/Common/Background1\", tile;");
        sb.AppendLine("\tborder = normal,");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateTopLeft\", \"Art/2DArt/UIImages/Common/OrnateTop\", \"Art/2DArt/UIImages/Common/OrnateTopRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateLeft\", \"Art/2DArt/UIImages/Common/OrnateRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateBottomLeft\", \"Art/2DArt/UIImages/Common/OrnateBottom\", \"Art/2DArt/UIImages/Common/OrnateBottomRight\";");
        sb.AppendLine("\tborder_position = inside;");

        int y = Pad - 6;
        Label(sb, "\t", "title_label", Pad + 50, y, Inner - 100, titleH, "MiddleCentre", "Fonts.NormalSC", Gold, "Spectre Manager");
        sb.AppendLine("\tbegin BasicButton");
        sb.AppendLine("\t\tid = close_button;");
        sb.AppendLine($"\t\tlocation = {Width - Pad - titleH}, {y};");
        sb.AppendLine($"\t\tsize = {titleH}, {titleH};");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;");
        sb.AppendLine("\tend");
        Button(sb, "\t", "settings_button", Width - Pad - titleH - 8 - SettingsButtonW, y, SettingsButtonW, titleH, "Settings");
        y += titleH;
        // Action results go to chat; this line holds the scope and the chat hint.
        Label(sb, "\t", "scope_label", Pad, y, Inner / 2, lineH, "MiddleLeft", "Fonts.Small", Parchment);
        Label(sb, "\t", "hint_label", Pad + (Inner / 2), y, Inner / 2, lineH, "MiddleRight", "Fonts.Small", "rgb( 194, 168, 138 )", "/spectres in chat"); // Render sets the real text
        y += lineH + 8;
        const int tabW = (Inner - 20) / 3;
        Button(sb, "\t", "tab_normal", Pad, y, tabW, tabH, "Spectres");
        Button(sb, "\t", "tab_items", Pad + tabW + 10, y, tabW, tabH, "Corpse items");
        Button(sb, "\t", "tab_summoned", Pad + (2 * (tabW + 10)), y, tabW, tabH, "Summoned");
        y += tabH + 8;

        // Raise at the limit: shown instead of the filter row while the player picks the spectre to replace.
        Label(sb, "\t", "prompt_label", Pad, y, Inner - FilterButtonW - 8, filterH, "MiddleLeft", "Fonts.SmallNormalSC", Gold);
        Button(sb, "\t", "prompt_cancel", Pad + Inner - FilterButtonW, y, FilterButtonW, filterH, "Cancel");

        Label(sb, "\t", "filter_caption", Pad, y, 90, filterH, "MiddleLeft", "Fonts.SmallNormalSC", Gold, "Filter");
        sb.AppendLine("\tbegin TextBox");
        sb.AppendLine("\t\tid = filter_box;");
        sb.AppendLine($"\t\tlocation = {Pad + 90}, {y};");
        sb.AppendLine($"\t\tsize = {Inner - 90 - FilterButtonW - 8}, {filterH};");
        sb.AppendLine("\t\tfont = Fonts[ \"TextBox\" ].Normal;");
        sb.AppendLine("\t\tcaret_colour = Colours.White;");
        sb.AppendLine("\t\ttext = \"\";");
        sb.AppendLine("\t\tempty_text = { StashPanelSearchTextboxDefault };"); // the stash search's "Type keywords here..."
        sb.AppendLine("\tend");
        // The stash search's clear cross, inside the box's right end.
        const int clear = 28;
        sb.AppendLine("\tbegin Button");
        sb.AppendLine("\t\tid = filter_reset;");
        sb.AppendLine($"\t\tlocation = {Pad + Inner - FilterButtonW - 8 - clear - 6}, {y + ((filterH - clear) / 2)};");
        sb.AppendLine($"\t\tsize = {clear}, {clear};");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\tdraw_mode = DrawModeStretched;");
        sb.AppendLine("\t\tnormal_image = \"Art/2DArt/UIImages/Common/ButtonClearText\";");
        sb.AppendLine("\t\thover_image = \"Art/2DArt/UIImages/Common/ButtonClearTextHover\";");
        sb.AppendLine("\t\tpressed_image = \"Art/2DArt/UIImages/Common/ButtonClearTextPressed\";");
        sb.AppendLine("\tend");
        Button(sb, "\t", "filter_apply", Pad + Inner - FilterButtonW, y, FilterButtonW, filterH, "Apply");
        y += filterH + 10;

        Label(sb, "\t", "empty_label", Pad, y, Inner, 42, "MiddleCentre", "Fonts.Small", Parchment);
        const int picture = PreviewCache.Size, buttonW = (CardWidth - 12) / 2, buttonH = 34;
        for (int i = 0; i < Cards; i++)
        {
            int cx = Pad + (i % Columns * (CardWidth + Gap)), cy = y + (i / Columns * (CardHeight + Gap));
            sb.AppendLine("\tbegin Frame");
            sb.AppendLine($"\t\tid = card_{i};");
            sb.AppendLine($"\t\tlocation = {cx}, {cy};");
            sb.AppendLine($"\t\tsize = {CardWidth}, {CardHeight};");
            sb.AppendLine("\t\tvisible = false;");
            sb.AppendLine("\t\tbackground_colour = argb( 150, 34, 16, 8 );");
            sb.AppendLine("\t\tmouse_enabled = true;");
            // One picture per frame of the idle loop, stacked; OnFrame shows one at a time.
            // (auto_size on a Picture hangs the client; a texture set after the build never shows.)
            int frames = previews[i]?.Frames ?? 0;
            for (int f = 0; f < frames; f++)
            {
                sb.AppendLine("\t\tbegin Picture");
                sb.AppendLine($"\t\t\tid = pic_{i}_{f};");
                sb.AppendLine($"\t\t\tlocation = {(CardWidth - picture) / 2}, 6;");
                sb.AppendLine($"\t\t\tsize = {picture}, {picture};");
                sb.AppendLine($"\t\t\tsource_texture = \"{PreviewCache.FramePath(previews[i]!.Value.Key, f)}\";");
                if (f > 0) sb.AppendLine("\t\t\tvisible = false;");
                sb.AppendLine("\t\tend");
            }
            int ty = 6 + picture + 2;
            // Two lines for long names ("Perfect Spirit of Fortune"), bottom-aligned so short ones sit on the count.
            Label(sb, "\t\t", $"name_{i}", 4, ty, CardWidth - 8, 48, "BottomCentre", "Fonts.Small", Gold);
            Label(sb, "\t\t", $"info_{i}", 4, ty + 48, CardWidth - 8, 22, "MiddleCentre", "Fonts.Small", Parchment);
            ArtButtonMarkup(sb, "\t\t", $"lay_{i}", "Green", 4, CardHeight - buttonH - 6, buttonW, buttonH, "Raise");
            ArtButtonMarkup(sb, "\t\t", $"forget_{i}", "Red", CardWidth - buttonW - 4, CardHeight - buttonH - 6, buttonW, buttonH, "Forget");
            ArtButtonMarkup(sb, "\t\t", $"unsummon_{i}", "Red", 4, CardHeight - buttonH - 6, CardWidth - 8, buttonH, "Unsummon");
            // Favorite: a star on favorites; a dark slot showing the star on hover on the others.
            const int star = 24;
            StarMarkup(sb, $"fav_on_{i}", CardWidth - star - 6, 6, star, "FourButtonStarFlat", "FourButtonStarFlat");
            StarMarkup(sb, $"fav_off_{i}", CardWidth - star - 6, 6, star, "FourButtonPinFlatBg", "FourButtonStarFlat");
            StarMarkup(sb, $"detail_{i}", 6, 6, star, "HUDInformationNormal", "HUDInformationHover", "InGame", visible: true);
            sb.AppendLine("\tend");
        }
        y += (CardRows * CardHeight) + ((CardRows - 1) * Gap) + footerGap;

        // Previous, page count and Next grouped in the middle of the bottom row.
        const int pageButtonW = 140, pageLabelW = 180, spacing = 10;
        int px = Pad + ((Inner - (2 * pageButtonW) - pageLabelW - (2 * spacing)) / 2);
        Button(sb, "\t", "prev_button", px, y, pageButtonW, footerH, "Previous");
        Label(sb, "\t", "page_label", px + pageButtonW + spacing, y, pageLabelW, footerH, "MiddleCentre", "Fonts.SmallNormalSC", Parchment);
        Button(sb, "\t", "next_button", px + pageButtonW + spacing + pageLabelW + spacing, y, pageButtonW, footerH, "Next");
        SettingsMarkup(sb, (Width - SettingsW) / 2, Pad + titleH + lineH + 8 + tabH + 8);
        int detailY = Pad + titleH + lineH + 8;
        DetailMarkup(sb, Pad, detailY, height - detailY - Pad);
        sb.AppendLine("end");
        return sb.ToString();
    }

    /// <summary>The settings popup: declared last so it draws over the cards; hidden until the Settings button.</summary>
    static void SettingsMarkup(StringBuilder sb, int x, int y)
    {
        const int pad = 24, optionH = 44, doneW = 140;
        const int inner = SettingsW - (2 * pad);
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = settings_panel;");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {SettingsW}, {SettingsH};");
        sb.AppendLine("\t\tvisible = false;");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\tbackground_colour = argb( 245, 22, 12, 6 );");
        // A thin gold edge, as four strips.
        foreach (var (ex, ey, ew, eh) in new[] { (0, 0, SettingsW, 2), (0, SettingsH - 2, SettingsW, 2), (0, 0, 2, SettingsH), (SettingsW - 2, 0, 2, SettingsH) })
        {
            sb.AppendLine("\t\tbegin Frame");
            sb.AppendLine($"\t\t\tlocation = {ex}, {ey};");
            sb.AppendLine($"\t\t\tsize = {ew}, {eh};");
            sb.AppendLine("\t\t\tbackground_colour = argb( 255, 150, 110, 60 );");
            sb.AppendLine("\t\tend");
        }
        int sy = 14;
        Label(sb, "\t\t", "settings_title", pad, sy, inner, 34, "MiddleCentre", "Fonts.NormalSC", Gold, "Settings");
        sy += 44;
        Label(sb, "\t\t", "settings_scope_caption", pad, sy, inner, 28, "MiddleLeft", "Fonts.SmallNormalSC", Gold, "Spectre library");
        sy += 32;
        Button(sb, "\t\t", "scope_character", pad, sy, inner, optionH, "This character only");
        sy += optionH + 8;
        Button(sb, "\t\t", "scope_account", pad, sy, inner, optionH, "All characters (account, this league)");
        sy += optionH + 8;
        Label(sb, "\t\t", "settings_scope_note", pad, sy, inner, 44, "MiddleLeft", "Fonts.Small", Parchment,
            "Each library keeps its own spectres; switching back shows the other again.");
        Button(sb, "\t\t", "settings_done", (SettingsW - doneW) / 2, SettingsH - pad - 40, doneW, 40, "Close");
        sb.AppendLine("\tend");
    }

    /// <summary>The info popup over the tabs and cards: name, level line, Stats/Skills/Modifiers tabs, a page of rows
    /// (stat | Base | Summoned, a skill heading, or a modifier line), the note and Previous/Next/Close.</summary>
    static void DetailMarkup(StringBuilder sb, int x, int y, int h)
    {
        const int pad = 20, w = Inner, inner = w - (2 * pad), rowH = 30, tabH = 38, buttonW = 140, buttonH = 40;
        const int nameW = 520, valueW = (inner - nameW) / 2;
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = detail_panel;");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {w}, {h};");
        sb.AppendLine("\t\tvisible = false;");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\tbackground_colour = argb( 250, 22, 12, 6 );");
        foreach (var (ex, ey, ew, eh) in new[] { (0, 0, w, 2), (0, h - 2, w, 2), (0, 0, 2, h), (w - 2, 0, 2, h) })
        {
            sb.AppendLine("\t\tbegin Frame");
            sb.AppendLine($"\t\t\tlocation = {ex}, {ey};");
            sb.AppendLine($"\t\t\tsize = {ew}, {eh};");
            sb.AppendLine("\t\t\tbackground_colour = argb( 255, 150, 110, 60 );");
            sb.AppendLine("\t\tend");
        }
        int dy = 10;
        Label(sb, "\t\t", "detail_title", pad, dy, inner, 34, "MiddleCentre", "Fonts.NormalSC", Gold);
        dy += 36;
        Label(sb, "\t\t", "detail_subtitle", pad, dy, inner, 24, "MiddleCentre", "Fonts.Small", Parchment);
        dy += 30;
        const int tabW = (inner - 20) / 3;
        for (int t = 0; t < 3; t++) Button(sb, "\t\t", $"detail_tab_{t}", pad + (t * (tabW + 10)), dy, tabW, tabH, DetailTabNames[t]);
        dy += tabH + 8;
        Label(sb, "\t\t", "detail_head_base", pad + nameW, dy, valueW, 28, "MiddleCentre", "Fonts.SmallNormalSC", Gold);
        Label(sb, "\t\t", "detail_head", pad + nameW + valueW, dy, valueW, 28, "MiddleCentre", "Fonts.SmallNormalSC", Gold);
        dy += 30;
        for (int r = 0; r < DetailRows; r++, dy += rowH)
        {
            Label(sb, "\t\t", $"row_name_{r}", pad + 10, dy, nameW - 10, rowH, "MiddleLeft", "Fonts.Small", Parchment);
            Label(sb, "\t\t", $"row_base_{r}", pad + nameW, dy, valueW, rowH, "MiddleCentre", "Fonts.Small", Parchment);
            Label(sb, "\t\t", $"row_sum_{r}", pad + nameW + valueW, dy, valueW, rowH, "MiddleCentre", "Fonts.Small", "Colours.White");
            Label(sb, "\t\t", $"row_head_{r}", pad, dy, inner, rowH, "MiddleLeft", "Fonts.SmallNormalSC", Gold);
            Label(sb, "\t\t", $"row_line_{r}", pad + 10, dy, inner - 10, rowH, "MiddleLeft", "Fonts.Small", Parchment);
        }
        int by = h - pad - buttonH;
        Label(sb, "\t\t", "detail_note", pad, by - 50, inner, 46, "MiddleLeft", "Fonts.Small", "rgb( 194, 168, 138 )");
        const int pageW = 180;
        Button(sb, "\t\t", "detail_prev", pad, by, buttonW, buttonH, "Previous");
        Label(sb, "\t\t", "detail_page", pad + buttonW + 10, by, pageW, buttonH, "MiddleCentre", "Fonts.SmallNormalSC", Parchment);
        Button(sb, "\t\t", "detail_next", pad + buttonW + 10 + pageW + 10, by, buttonW, buttonH, "Next");
        Button(sb, "\t\t", "detail_close", w - pad - buttonW, by, buttonW, buttonH, "Close");
        sb.AppendLine("\tend");
    }

    static void Button(StringBuilder sb, string indent, string id, int x, int y, int w, int h, string text)
    {
        sb.AppendLine($"{indent}begin Button");
        sb.AppendLine($"{indent}\tid = {id};");
        sb.AppendLine($"{indent}\tlocation = {x}, {y};");
        sb.AppendLine($"{indent}\tsize = {w}, {h};");
        sb.AppendLine($"{indent}\tmouse_enabled = true;");
        sb.AppendLine($"{indent}\ttext = \"{text}\";");
        sb.AppendLine($"{indent}end");
    }

    /// <summary>A stock 3-slice button (Button&lt;colour&gt;{Normal,Hover,Pressed}{Left,Middle,Right}): see <see cref="ArtButton"/>.</summary>
    static void ArtButtonMarkup(StringBuilder sb, string indent, string id, string colour, int x, int y, int w, int h, string text)
    {
        const string art = "Art/2DArt/UIImages/Common/Button";
        int cap = (int)Math.Round(31.0 * h / 57); // the caps are 31x57
        sb.AppendLine($"{indent}begin Button");
        sb.AppendLine($"{indent}\tid = {id};");
        sb.AppendLine($"{indent}\tlocation = {x}, {y};");
        sb.AppendLine($"{indent}\tsize = {w}, {h};");
        sb.AppendLine($"{indent}\tmouse_enabled = true;");
        sb.AppendLine($"{indent}\tdraw_mode = DrawModeStretched;");
        sb.AppendLine($"{indent}\tnormal_image = \"{art}{colour}NormalMiddle\";");
        sb.AppendLine($"{indent}\thover_image = \"{art}{colour}HoverMiddle\";");
        sb.AppendLine($"{indent}\tpressed_image = \"{art}{colour}PressedMiddle\";");
        // Children, like the stock buttons' labels: drawn over the middle, and hovering them is hovering the button.
        foreach (var (suffix, state, visible) in new[] { ("_caps", "Normal", true), ("_hcaps", "Hover", false) })
        {
            sb.AppendLine($"{indent}\tbegin Frame");
            sb.AppendLine($"{indent}\t\tid = {id}{suffix};");
            sb.AppendLine($"{indent}\t\tlocation = 0, 0;");
            sb.AppendLine($"{indent}\t\tsize = {w}, {h};");
            if (!visible) sb.AppendLine($"{indent}\t\tvisible = false;");
            foreach (var (side, cx) in new[] { ("Left", 0), ("Right", w - cap) })
            {
                sb.AppendLine($"{indent}\t\tbegin Frame");
                sb.AppendLine($"{indent}\t\t\tlocation = {cx}, 0;");
                sb.AppendLine($"{indent}\t\t\tsize = {cap}, {h};");
                sb.AppendLine($"{indent}\t\t\tbackground = \"{art}{colour}{state}{side}\", stretch;");
                sb.AppendLine($"{indent}\t\tend");
            }
            sb.AppendLine($"{indent}\tend");
        }
        Label(sb, indent + "\t", id + "_text", 0, 0, w, h, "MiddleCentre", "Fonts.SmallNormalSC", "Colours[ \"Button\" ].TextColour", text);
        sb.AppendLine($"{indent}end");
    }

    static void StarMarkup(StringBuilder sb, string id, int x, int y, int size, string normal, string hover, string folder = "Common", bool visible = false)
    {
        sb.AppendLine("\t\tbegin Button");
        sb.AppendLine($"\t\t\tid = {id};");
        sb.AppendLine($"\t\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\t\tsize = {size}, {size};");
        if (!visible) sb.AppendLine("\t\t\tvisible = false;");
        sb.AppendLine("\t\t\tmouse_enabled = true;");
        sb.AppendLine("\t\t\tdraw_mode = DrawModeStretched;");
        sb.AppendLine($"\t\t\tnormal_image = \"Art/2DArt/UIImages/{folder}/{normal}\";");
        sb.AppendLine($"\t\t\thover_image = \"Art/2DArt/UIImages/{folder}/{hover}\";");
        sb.AppendLine($"\t\t\tpressed_image = \"Art/2DArt/UIImages/{folder}/{hover}\";");
        sb.AppendLine("\t\tend");
    }

    static void Label(StringBuilder sb, string indent, string id, int x, int y, int w, int h,
        string align, string font, string colour, string text = "")
    {
        sb.AppendLine($"{indent}begin Label");
        sb.AppendLine($"{indent}\tid = {id};");
        sb.AppendLine($"{indent}\tlocation = {x}, {y};");
        sb.AppendLine($"{indent}\tsize = {w}, {h};");
        sb.AppendLine($"{indent}\tauto_size = false;");
        sb.AppendLine($"{indent}\ttext_align = {align};");
        sb.AppendLine($"{indent}\tfont = {font};");
        sb.AppendLine($"{indent}\tforeground_colour = {colour};");
        sb.AppendLine($"{indent}\ttext = \"{text}\";");
        sb.AppendLine($"{indent}end");
    }
}
