using System.Globalization;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ExpandedCurrencies.Client;

/// <summary>
/// LECE native client half of <c>expandedcurrencies</c> targeting <c>LocalExile.Client.Sdk</c> (<c>&gt;=1.3.0 &lt;2.0.0</c>).
/// Mounts an <c>Expanded</c> button in the Currency Stash tab and renders a fast, zero-hover-overhead pop-out panel
/// with real <c>.dds</c> orb icons, search/category/held filters, pixel-exact hit-testing, and push-driven sync over
/// LECE <c>HostRuleset</c> (<c>0xA0</c>).
/// </summary>
public sealed class ExpandedCurrenciesClientMod : IClientMod
{
    const string ButtonUiPath = "Metadata/UI/Mods/ExpandedCurrencies/Button.ui";
    const string PanelUiPath = "Metadata/UI/Mods/ExpandedCurrencies/Panel.ui";
    const string FallbackCurrencyIcon = "Art/2DItems/Currency/CurrencyRerollRare.dds";

    const int ExpCols = 8;
    const int ExpRows = 5;
    const int ExpPageSize = ExpCols * ExpRows; // 40 slots per page

    // Virtual coordinates matching grid_host (780 x 472) in PoE's 1600-high UI coordinate space.
    const float GridHostW = 780f;
    const float GridHostH = 472f;
    const float GridMarginX = 19f;
    const float GridMarginY = 6f;
    const float GridCellSize = 84f;
    const float GridStride = 94f; // 84 + 10px gap

    // Bottom-right corner of the Currency Stash tab (leaves top/left stash toolbars clear for qol & stashqol).
    const float BtnX = -184f;
    const float BtnY = 1236f;
    const float BtnW = 166f;
    const float BtnH = 36f;

    // Main inventory (row 0 -> id 1) and Wildwood expanded backpack (row 84 -> id 85).
    const uint MainInventoryId = 1;
    const uint ExpandedInventoryId = 85;

    static readonly string[] Categories =
        ["All", "Mod Orbs", "Ducats", "Special", "Reports", "Runes", "Omens", "Tattoos"];

    sealed record DisplaySlot(
        string Id,
        string Name,
        string Category,
        string Mod,
        string Icon,
        string Description,
        int MaxStack,
        long Count);

    IClientContext? _ctx;
    bool _unloading;
    bool _areaTransition;
    bool _dirty = true;
    bool _renderDirty = true;
    int _settle = 15;
    int _panelSeq;
    int _uiFailTries;
    int _uiRetryTicks;
    bool _uiFailed;
    double _sinceApply;
    double _sinceHeartbeat;
    nint _hudHandle;

    // Currency-tab "Expanded" button state
    IUiWindow? _btnWindow;
    IButton? _btnFace;
    nint _btnParentHandle;
    float _btnSetX = float.NaN;
    float _btnSetY = float.NaN;
    string _btnText = "";
    string _btnUiTemplate = "";

    // Pop-out Expanded Currencies panel state
    IUiWindow? _panelWindow;
    IUiControl? _gridHost;
    ITextBox? _searchBox;
    ILabel? _summaryLabel;
    ILabel? _pageLabel;
    ILabel? _infoTitle;
    ILabel? _infoDesc;
    readonly ILabel?[] _cellCounts = new ILabel?[ExpPageSize];
    readonly IUiControl?[] _cellControls = new IUiControl?[ExpPageSize];
    readonly UiRect[] _cellRects = new UiRect[ExpPageSize];
    readonly DisplaySlot?[] _pageSlots = new DisplaySlot?[ExpPageSize];
    readonly string[] _renderedCounts = new string[ExpPageSize];
    string _layoutSig = "";
    nint _panelParentHandle;
    UiRect _gridRect;
    bool _cellRectsValid;
    int _rectSettleTicks;
    int _hoverCell = -1;

    volatile bool _showPanel;
    volatile bool _stashOpen;
    bool _heldOnly;
    int _categoryIndex;
    int _page;
    string _search = "";
    string _searchPending = "";
    double _searchTimer;
    bool _searchDirty;
    bool _panelFailed;

    // Synced catalog & counts (protected by _dataLock)
    readonly object _dataLock = new();
    int _catalogVersion;
    int _requestedCatalogVersion = -1;
    int _pendingCatalogVersion;
    readonly Dictionary<int, List<ExpandedSlotMeta>> _pendingChunks = [];
    List<ExpandedSlotMeta> _catalogSlots = [];
    List<ExpandedSlotMeta> _extraSlots = [];
    Dictionary<string, long> _countsById = new(StringComparer.OrdinalIgnoreCase);
    int _storedKinds;
    long _totalUnits;
    volatile HashSet<string> _knownIds = new(StringComparer.OrdinalIgnoreCase);

    readonly List<DisplaySlot> _filteredScratch = [];

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ctx = context;
        _unloading = false;
        IGameServices game = context.Game;

        _btnUiTemplate = BuildButtonTemplate("Expanded", BtnW, BtnH);
        context.TrackDisposable(game.Files.RegisterVirtualTextFile(ButtonUiPath, _btnUiTemplate, priority: 50));

        context.TrackDisposable(game.Input.Keybinds.Register(
            "expandedcurrencies.toggle",
            "Expanded Currencies: toggle panel",
            KeyChord.None,
            TogglePanel,
            allowWhenTextInputFocused: false,
            suppressGameInput: false));

        context.TrackDisposable(game.Input.OnMouse(OnMouse, priority: 20, allowWhenTextInputFocused: false));

        context.TrackDisposable(context.Net.On<ExpandedCatalogChunk>(
            chunk => context.Scheduler.RunOnGameThread(() => OnCatalogChunk(chunk)),
            ExpandedCurrenciesProtocol.CatalogChunkType));

        context.TrackDisposable(context.Net.On<ExpandedCountsUpdate>(
            update => context.Scheduler.RunOnGameThread(() => OnCountsUpdate(update)),
            ExpandedCurrenciesProtocol.CountsUpdateType));

        context.TrackDisposable(context.Net.On<ExpandedToastNotice>(
            toast => context.Scheduler.RunOnGameThread(() => OnToastNotice(toast)),
            ExpandedCurrenciesProtocol.ToastNoticeType));

        game.Frame += OnFrame;
        game.Screens.ScreenChanged += OnScreenChanged;
        game.Screens.ActiveStashTabChanged += OnActiveStashTabChanged;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;

        if (!string.IsNullOrEmpty(game.Lifecycle.CurrentAreaId))
            RequestSync(forceCatalog: false);

        context.Logger.Info("expandedcurrencies: client plugin initialized.");
    }

    public void Unload()
    {
        _unloading = true;
        _showPanel = false;
        _stashOpen = false;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
            ctx.Game.Screens.ActiveStashTabChanged -= OnActiveStashTabChanged;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        ClosePanel();
        try { _btnWindow?.Close(); } catch (Exception) { }
        _btnWindow = null;
        _btnFace = null;
        _btnParentHandle = 0;
        _ctx = null;
    }

    void TogglePanel()
    {
        if (!_stashOpen) return;
        _showPanel = !_showPanel;
        if (_showPanel)
        {
            _panelFailed = false;
            _renderDirty = true;
            RequestSync(forceCatalog: false);
        }
        _dirty = true;
    }

    void OnScreenChanged(ScreenChangedEventArgs _) => _dirty = true;
    void OnActiveStashTabChanged(ActiveStashTabChangedEventArgs _) => _dirty = true;

    void OnAreaLeft(string _)
    {
        _areaTransition = true;
        _showPanel = false;
        _stashOpen = false;
        _dirty = true;
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        _areaTransition = true;
        _dirty = true;
        RequestSync(forceCatalog: false);
    }

    void OnDisconnected(string? _)
    {
        _showPanel = false;
        _stashOpen = false;
        ClosePanel();
        lock (_dataLock)
        {
            _countsById.Clear();
            _extraSlots.Clear();
            _storedKinds = 0;
            _totalUnits = 0;
        }
        _dirty = true;
    }

    void RequestSync(bool forceCatalog)
    {
        if (_unloading || _ctx is null) return;
        int ver;
        lock (_dataLock)
        {
            ver = forceCatalog ? 0 : _catalogVersion;
            if (forceCatalog) _requestedCatalogVersion = -1;
        }
        SendAction(new ExpandedActionRequest("sync", CatalogVersion: ver));
    }

    void SendAction(ExpandedActionRequest request)
    {
        if (_unloading || _ctx is null) return;
        try { _ctx.Net.Send(request, ExpandedCurrenciesProtocol.ActionRequestType); }
        catch (Exception) { }
    }

    // ---- Incoming server pushes ----

    void OnCatalogChunk(ExpandedCatalogChunk chunk)
    {
        if (_unloading || chunk.TotalChunks <= 0) return;

        bool assembled = false;
        lock (_dataLock)
        {
            if (chunk.CatalogVersion != _pendingCatalogVersion)
            {
                _pendingCatalogVersion = chunk.CatalogVersion;
                _pendingChunks.Clear();
            }
            _pendingChunks[chunk.ChunkIndex] = chunk.Slots ?? [];

            if (_pendingChunks.Count >= chunk.TotalChunks)
            {
                var merged = new List<ExpandedSlotMeta>(chunk.TotalChunks * 30);
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < chunk.TotalChunks; i++)
                {
                    if (!_pendingChunks.TryGetValue(i, out var part)) continue;
                    foreach (var s in part)
                    {
                        merged.Add(s);
                        ids.Add(s.Id);
                    }
                }
                _catalogSlots = merged;
                _knownIds = ids;
                _catalogVersion = chunk.CatalogVersion;
                _requestedCatalogVersion = chunk.CatalogVersion;
                _pendingChunks.Clear();
                assembled = true;
            }
        }

        if (assembled)
        {
            _renderDirty = true;
            _dirty = true;
        }
    }

    void OnCountsUpdate(ExpandedCountsUpdate update)
    {
        if (_unloading) return;

        bool needCatalog = false;
        lock (_dataLock)
        {
            _countsById = update.Counts is not null
                ? new Dictionary<string, long>(update.Counts, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _extraSlots = update.ExtraSlots ?? [];
            _storedKinds = update.StoredKinds;
            _totalUnits = update.TotalUnits;

            if (update.CatalogVersion != _catalogVersion && _requestedCatalogVersion != update.CatalogVersion)
            {
                _requestedCatalogVersion = update.CatalogVersion;
                needCatalog = true;
            }
        }

        if (needCatalog)
            RequestSync(forceCatalog: true);

        _renderDirty = true;
        _dirty = true;
    }

    void OnToastNotice(ExpandedToastNotice toast)
    {
        if (_unloading || _ctx is null || string.IsNullOrWhiteSpace(toast.Message)) return;
        ToastSeverity sev = toast.Severity.ToLowerInvariant() switch
        {
            "warning" => ToastSeverity.Warning,
            "error" => ToastSeverity.Error,
            "success" => ToastSeverity.Success,
            _ => ToastSeverity.Info,
        };
        try { _ctx.Game.Toasts.Show(toast.Title, toast.Message, sev, TimeSpan.FromSeconds(3)); }
        catch (Exception) { }
    }

    // ---- Event-driven game-thread tick (zero per-frame work while idle) ----

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is null) return;

        if (_searchDirty)
        {
            _searchTimer -= dt;
            if (_searchTimer <= 0)
            {
                _searchDirty = false;
                if (!string.Equals(_search, _searchPending, StringComparison.Ordinal))
                {
                    _search = _searchPending;
                    _page = 0;
                    _renderDirty = true;
                    _dirty = true;
                }
            }
        }

        _sinceApply += dt;
        _sinceHeartbeat += dt;
        bool needWork = _dirty || _renderDirty || _areaTransition || _settle > 0 || _uiFailed || _rectSettleTicks > 0;
        if (!needWork)
        {
            if (_sinceHeartbeat < 1.5) return;
        }
        else if (_sinceApply < 0.08)
        {
            return;
        }

        _sinceApply = 0;
        _sinceHeartbeat = 0;
        try { Apply(); }
        catch (Exception e) { _ctx.Logger.Warn("expandedcurrencies: " + e.Message); }
    }

    void ForgetAllWindows()
    {
        _settle = 15;
        _uiFailTries = 0;
        _uiFailed = false;
        _btnWindow = null;
        _btnFace = null;
        _btnParentHandle = 0;
        _btnSetX = _btnSetY = float.NaN;
        ForgetPanelRefs();
    }

    void ForgetPanelRefs()
    {
        _panelWindow = null;
        _gridHost = null;
        _searchBox = null;
        _summaryLabel = null;
        _pageLabel = null;
        _infoTitle = null;
        _infoDesc = null;
        Array.Clear(_cellCounts);
        Array.Clear(_cellControls);
        Array.Clear(_cellRects);
        Array.Clear(_pageSlots);
        Array.Clear(_renderedCounts);
        _layoutSig = "";
        _panelParentHandle = 0;
        _gridRect = default;
        _cellRectsValid = false;
        _rectSettleTicks = 0;
        _hoverCell = -1;
        _panelFailed = false;
        _renderDirty = true;
    }

    void ClosePanel()
    {
        var old = _panelWindow;
        ForgetPanelRefs();
        try { old?.Close(); } catch (Exception) { }
    }

    void Apply()
    {
        var ctx = _ctx!;
        _dirty = false;

        if (_areaTransition)
        {
            _areaTransition = false;
            _settle = Math.Max(_settle, 15);
        }
        if (!ctx.Game.Screens.IsInGame)
        {
            _settle = Math.Max(_settle, 15);
            return;
        }

        IUiControl? hud = null;
        UiRect hudRect = default;
        try
        {
            hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud);
            if (hud is not null && hud.NativeHandle != 0) hudRect = hud.Rect;
        }
        catch (Exception) { }

        if (hud is null || hud.NativeHandle == 0 || hudRect.Width <= 100f || hudRect.Height <= 100f)
        {
            _settle = Math.Max(_settle, 15);
            return;
        }

        if (_hudHandle != 0 && _hudHandle != hud.NativeHandle)
            ForgetAllWindows();
        _hudHandle = hud.NativeHandle;

        if (_settle > 0) { _settle--; return; }

        if (_uiFailed && _uiFailTries < 2 && --_uiRetryTicks <= 0)
            _uiFailed = false;

        StashTabInfo? activeTab = null;
        try { activeTab = ctx.Game.Screens.ActiveStashTab; } catch (Exception) { }

        bool stashPanelOpen = false;
        IUiControl? stashPanel = null;
        UiRect stashRect = default;
        try
        {
            stashPanelOpen = activeTab is not null || ctx.Game.Screens.IsPanelOpen(GamePanel.Stash);
            if (stashPanelOpen || _btnWindow is { IsOpen: true })
            {
                stashPanel = ctx.Game.Screens.GetPanelControl(GamePanel.Stash);
                if (stashPanel is not null && stashPanel.NativeHandle != 0)
                {
                    stashRect = stashPanel.Rect;
                    if (!stashPanel.Visible) stashPanelOpen = false;
                }
                else
                {
                    stashPanelOpen = false;
                }
            }
        }
        catch (Exception) { }

        bool currencyTab = stashPanelOpen && activeTab?.Type == StashTabType.Currency;
        _stashOpen = stashPanelOpen;

        int storedKinds;
        lock (_dataLock) storedKinds = _storedKinds;
        string btnLabel = storedKinds > 0 ? $"Expanded ({storedKinds})" : "Expanded";
        SyncCurrencyTabButton(currencyTab, stashPanel, stashRect, btnLabel);

        if (!stashPanelOpen)
            _showPanel = false;

        if (_panelWindow is { IsOpen: true } && _panelParentHandle != _hudHandle)
            ForgetPanelRefs();

        if (!_showPanel || !stashPanelOpen)
        {
            if (_panelWindow is { IsOpen: true })
                ClosePanel();
            return;
        }

        if (_panelFailed) return;

        if (_renderDirty || _panelWindow is not { IsOpen: true })
        {
            _renderDirty = false;
            RenderOrRebuildPanel(ScreenWidth(), stashRect);
        }

        if (_panelWindow is { IsOpen: true })
        {
            if (_rectSettleTicks > 0) _rectSettleTicks--;
            RefreshGridAndCellRects();
        }
    }

    void SyncCurrencyTabButton(bool visible, IUiControl? stashPanel, UiRect stashRect, string label)
    {
        if (_uiFailed) return;

        if (stashPanel is null || stashPanel.NativeHandle == 0)
        {
            if (!visible && _btnWindow is { IsOpen: true } w && w.Visible)
                try { w.Visible = false; } catch (Exception) { }
            return;
        }

        if (_btnWindow is { IsOpen: true } && _btnParentHandle != stashPanel.NativeHandle)
        {
            _btnWindow = null;
            _btnFace = null;
            _btnParentHandle = 0;
            _btnSetX = _btnSetY = float.NaN;
        }

        if (_btnWindow is not { IsOpen: true })
        {
            if (!visible || !stashPanel.Visible || stashRect.Width <= 100f || stashRect.Height <= 100f) return;
            try
            {
                int seq = ++_panelSeq;
                string fresh = FreshPanel(ButtonUiPath, _btnUiTemplate, seq);
                _btnWindow = _ctx!.Game.Ui.CreateWindowInto(stashPanel, fresh, $"ec_btn_p{seq}");
                _btnWindow.Visible = false;
                _btnFace = _btnWindow.Find<IButton>("btn");
                if (_btnWindow.NativeHandle == 0 || _btnFace is null)
                {
                    try { _btnWindow.Close(); } catch (Exception) { }
                    _btnWindow = null;
                    _btnFace = null;
                    MarkUiFailed("could not attach Expanded button to Stash panel");
                    return;
                }
                _btnFace.Clicked += TogglePanel;
                _btnParentHandle = stashPanel.NativeHandle;
                _btnSetX = _btnSetY = float.NaN;
                _btnText = "Expanded";
            }
            catch (Exception e)
            {
                _btnWindow = null;
                _btnFace = null;
                _btnParentHandle = 0;
                MarkUiFailed($"Expanded button failed: {e.Message}");
                return;
            }
        }

        if (visible)
        {
            float panelW = stashRect.Width > 100f ? stashRect.Width : 986f;
            float panelH = stashRect.Height > 100f ? stashRect.Height : 1600f;
            float x = (BtnX < 0 ? panelW + BtnX : BtnX) - (panelW - BtnW) / 2f;
            float y = BtnY - (panelH - BtnH) / 2f;
            if (!(Math.Abs(_btnSetX - x) < 0.5f && Math.Abs(_btnSetY - y) < 0.5f))
            {
                _btnWindow.SetPosition(x, y);
                _btnSetX = x;
                _btnSetY = y;
            }
            if (_btnFace is not null && _btnText != label)
            {
                _btnFace.Text = label;
                _btnText = label;
            }
        }

        if (_btnWindow.Visible != visible)
            _btnWindow.Visible = visible;
    }

    void MarkUiFailed(string reason)
    {
        _uiFailed = true;
        _uiFailTries++;
        _uiRetryTicks = 100;
        _ctx?.Logger.Warn($"expandedcurrencies: {reason}");
    }

    // ---- Coordinate scaling & pure-C# mouse hit-testing (zero Win32 P/Invoke, zero TooltipService overhead) ----

    float ScreenWidth()
    {
        try
        {
            if (_ctx is { } ctx)
            {
                var cam = ctx.Game.Camera.GetState();
                if (cam.ViewportWidth >= 320f && cam.ViewportHeight >= 200f)
                    return 1600f * cam.ViewportWidth / cam.ViewportHeight;
            }
        }
        catch (Exception) { }
        return 1600f * 16f / 9f;
    }

    (float X, float Y) PixelsToUi(float x, float y)
    {
        if (_ctx is { } ctx)
        {
            try
            {
                var cam = ctx.Game.Camera.GetState();
                if (cam.TryScreenToUiPosition(x, y, out float ux, out float uy))
                    return (ux, uy);
                if (cam.ViewportHeight >= 200f)
                {
                    float s = 1600f / cam.ViewportHeight;
                    return (x * s, y * s);
                }
            }
            catch (Exception) { }
        }
        return (x * (1600f / 1080f), y * (1600f / 1080f));
    }

    void RefreshGridAndCellRects()
    {
        if (_gridHost is null) return;
        try
        {
            UiRect r = _gridHost.Rect;
            if (r.Width <= 10f || r.Height <= 10f) return;

            bool moved = !_cellRectsValid
                || Math.Abs(r.X - _gridRect.X) > 0.5f
                || Math.Abs(r.Y - _gridRect.Y) > 0.5f
                || Math.Abs(r.Width - _gridRect.Width) > 0.5f
                || Math.Abs(r.Height - _gridRect.Height) > 0.5f;

            _gridRect = r;
            if (!moved) return;

            int validCells = 0;
            for (int i = 0; i < ExpPageSize; i++)
            {
                if (_cellControls[i] is { NativeHandle: not 0 } cc)
                {
                    UiRect cr = cc.Rect;
                    if (cr.Width > 10f && cr.Height > 10f)
                    {
                        _cellRects[i] = cr;
                        validCells++;
                        continue;
                    }
                }
                _cellRects[i] = default;
            }
            _cellRectsValid = validCells > 0;
        }
        catch (Exception) { }
    }

    int HitTestCell(float mouseX, float mouseY)
    {
        UiRect r = _gridRect;
        if (r.Width <= 10f || r.Height <= 10f) return -1;

        var (mx, my) = PixelsToUi(mouseX, mouseY);
        if (mx < r.X || my < r.Y || mx >= r.X + r.Width || my >= r.Y + r.Height) return -1;

        if (_cellRectsValid)
        {
            for (int i = 0; i < ExpPageSize; i++)
            {
                if (_pageSlots[i] is null) continue;
                UiRect cr = _cellRects[i];
                if (cr.Width > 10f && mx >= cr.X && my >= cr.Y && mx < cr.X + cr.Width && my < cr.Y + cr.Height)
                    return i;
            }
            return -1;
        }

        float vx = (mx - r.X) * (GridHostW / r.Width);
        float vy = (my - r.Y) * (GridHostH / r.Height);
        float lx = vx - GridMarginX;
        float ly = vy - GridMarginY;
        if (lx < 0f || ly < 0f) return -1;

        int col = (int)(lx / GridStride);
        int row = (int)(ly / GridStride);
        if (col < 0 || col >= ExpCols || row < 0 || row >= ExpRows) return -1;
        if (lx - col * GridStride > GridCellSize || ly - row * GridStride > GridCellSize) return -1;

        int idx = row * ExpCols + col;
        return idx >= 0 && idx < ExpPageSize && _pageSlots[idx] is not null ? idx : -1;
    }

    void OnMouse(MouseEventArgs e)
    {
        if (_unloading || !_stashOpen) return;

        // 1. When Expanded Currencies panel is open: pure C# hit-test against cached grid_host.Rect.
        if (_showPanel && _panelWindow is { IsOpen: true })
        {
            if (e.Kind == InputEventKind.Move)
            {
                int cell = HitTestCell(e.X, e.Y);
                if (cell != _hoverCell)
                {
                    _hoverCell = cell;
                    if (cell >= 0 && _pageSlots[cell] is { } hoveredSlot)
                        ShowSlotInfo(hoveredSlot);
                }
                return;
            }

            if (e.Kind == InputEventKind.Down && !e.IsTextInputFocused
                && (e.Button == MouseButton.Left || e.Button == MouseButton.Right))
            {
                int cell = HitTestCell(e.X, e.Y);
                if (cell >= 0 && _pageSlots[cell] is { } slot)
                {
                    e.Handled = true;
                    HandleCellClick(slot, e.Button, e.Modifiers);
                    return;
                }
            }
        }

        // 2. Quick-deposit from inventory: Shift+RMB (anytime stash is open) or Shift+LMB (when panel is open).
        if (e.Kind != InputEventKind.Down || e.IsTextInputFocused) return;
        bool shiftOnly = (e.Modifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Shift;
        if (!shiftOnly) return;

        bool isRight = e.Button == MouseButton.Right;
        bool isLeft = e.Button == MouseButton.Left && _showPanel;
        if (!isRight && !isLeft) return;

        var ctx = _ctx;
        var known = _knownIds;
        if (ctx is null || known.Count == 0) return;

        try
        {
            var cursor = ctx.Game.Hover.RefreshCursorItem();
            if (cursor is not null && cursor.Mode != CursorMode.Empty) return;

            var hovered = ctx.Game.Hover.RefreshHoveredItem();
            if (hovered is null || hovered.ItemId == 0) return;
            if (hovered.InventoryId != MainInventoryId && hovered.InventoryId != ExpandedInventoryId) return;
            if (string.IsNullOrEmpty(hovered.MetadataPath) || !known.Contains(hovered.MetadataPath)) return;

            e.Handled = true;
            SendAction(new ExpandedActionRequest("item", ItemId: hovered.ItemId, All: isRight));
        }
        catch (Exception) { }
    }

    void HandleCellClick(DisplaySlot slot, MouseButton button, KeyModifiers mods)
    {
        if (button == MouseButton.Right)
        {
            bool all = (mods & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;
            SendAction(new ExpandedActionRequest("put", Id: slot.Id, All: all));
            return;
        }

        if (slot.Count <= 0)
        {
            SetInfo($"{slot.Name}  (0 stored)", "None stored yet — right-click this slot (or Shift+RMB in inventory) to deposit.");
            return;
        }

        int amount;
        if ((mods & KeyModifiers.Control) != 0)
            amount = (mods & KeyModifiers.Shift) != 0 ? Math.Min(slot.MaxStack, 100) : Math.Min(slot.MaxStack, 20);
        else if ((mods & KeyModifiers.Shift) != 0)
            amount = Math.Min(slot.MaxStack, 10);
        else
            amount = 1;

        SendAction(new ExpandedActionRequest("take", Id: slot.Id, Count: Math.Max(1, amount)));
    }

    void ShowSlotInfo(DisplaySlot slot)
    {
        string title = $"{slot.Name}  —  {slot.Count:N0} stored  ({slot.Category})";
        string desc = !string.IsNullOrWhiteSpace(slot.Description)
            ? slot.Description
            : "Right-click to deposit from inventory, or left-click to withdraw into inventory.";
        SetInfo(title, desc);
    }

    void SetInfo(string title, string desc)
    {
        if (_infoTitle is not null && _infoTitle.Text != title) _infoTitle.Text = title;
        if (_infoDesc is not null && _infoDesc.Text != desc) _infoDesc.Text = desc;
    }

    // ---- Dynamic .ui builder (embeds real .dds icons natively via source_texture) ----

    static string EscapeUiString(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "'").Replace("\r", "").Replace("\n", " ");

    static string FormatCount(long count)
    {
        if (count <= 0) return "";
        if (count >= 1_000_000) return $"{count / 1_000_000.0:0.#}M";
        if (count >= 10_000) return $"{count / 1_000.0:0.#}k";
        return count.ToString(CultureInfo.InvariantCulture);
    }

    static bool MatchesSearch(DisplaySlot s, string[] terms)
    {
        for (int i = 0; i < terms.Length; i++)
        {
            string t = terms[i];
            if (!s.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.Category.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.Description.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.Mod.Contains(t, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    static string BuildButtonTemplate(string label, float w, float h)
    {
        string esc = EscapeUiString(label);
        return $$"""
            // Expanded Currencies button
            <DEFINITIONS>
            begin Frame
            	id = ec_btn_p__SEQ__;
            	size = {{w.ToString("0.##", CultureInfo.InvariantCulture)}}, {{h.ToString("0.##", CultureInfo.InvariantCulture)}};
            	visible = false;
            	mouse_enabled = true;
            	begin Button
            		id = btn;
            		location = 0, 0;
            		size = {{w.ToString("0.##", CultureInfo.InvariantCulture)}}, {{h.ToString("0.##", CultureInfo.InvariantCulture)}};
            		text = "{{esc}}";
            	end
            end
            """;
    }

    string FreshPanel(string virtualPath, string text, int seq)
    {
        string seqText = seq.ToString(CultureInfo.InvariantCulture);
        string body = text.Replace("__SEQ__", seqText, StringComparison.Ordinal);
        string path = virtualPath.Replace(".ui", $"_{seqText}.ui", StringComparison.OrdinalIgnoreCase);
        _ctx!.Game.Files.RegisterVirtualTextFile(path, body, priority: 60);
        return path;
    }

    string BuildPanelUi(List<DisplaySlot> pageSlots, int totalKinds, int storedKinds, long totalUnits, int totalPages, int filteredCount)
    {
        var sb = new StringBuilder(16384);
        string sumText = EscapeUiString($"{storedKinds} / {totalKinds} kinds ({totalUnits:N0} total)");
        string pageText = EscapeUiString($"Page {_page + 1} of {totalPages} ({filteredCount})");
        string heldText = _heldOnly ? "Held: On" : "Held: Off";

        sb.Append("// Expanded Currencies dynamic stash panel\r\n");
        sb.Append("<DEFINITIONS>\r\n\r\n");
        sb.Append("begin Frame\r\n");
        sb.Append("\tid = ec_panel_p__SEQ__;\r\n");
        sb.Append("\taspect_mode = scaley;\r\n");
        sb.Append("\tsize = 820, 962;\r\n");
        sb.Append("\tfloat = centre;\r\n");
        sb.Append("\ty = 258;\r\n");
        sb.Append("\tvisible = true;\r\n");
        sb.Append("\taccepts_focus = true;\r\n");
        sb.Append("\tmouse_enabled = true;\r\n");
        sb.Append("\tkeyboard_enabled = true;\r\n");
        sb.Append("\tpropagate_properties = false;\r\n");
        sb.Append("\tbackground_colour = argb( 244, 12, 13, 18 );\r\n");
        sb.Append("\tpixel_border_colour = rgb( 152, 114, 68 );\r\n\r\n");
        sb.Append("\tbegin StackLayout\r\n");
        sb.Append("\t\tid = ec_body;\r\n");
        sb.Append("\t\tauto_size = true, true;\r\n");
        sb.Append("\t\tmargin = 20, 14, 20, 14;\r\n");
        sb.Append("\t\tfloat = centre;\r\n\r\n");

        // Title bar
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_title_bar;\r\n\t\t\tsize = 780, 42;\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = title_label;\r\n\t\t\t\tlocation = 0, 0;\r\n\t\t\t\tsize = 390, 42;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = Fonts.LargeSC;\r\n\t\t\t\tforeground_colour = rgb( 236, 202, 142 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Expanded Currencies\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = summary_label;\r\n\t\t\t\tlocation = 394, 0;\r\n\t\t\t\tsize = 338, 42;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleRight;\r\n\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\tforeground_colour = rgb( 196, 212, 224 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{sumText}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin BasicButton\r\n\t\t\t\tid = close_button;\r\n\t\t\t\tlocation = 740, 1;\r\n\t\t\t\tsize = 40, 40;\r\n\t\t\t\tmouse_enabled = true;\r\n\t\t\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_1;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_divider;\r\n\t\t\tsize = 780, 2;\r\n\t\t\tbackground_colour = rgb( 132, 98, 58 );\r\n\t\tend\r\n");
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_2;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Search bar
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_search_bar;\r\n\t\t\tsize = 780, 42;\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = search_label;\r\n\t\t\t\tlocation = 0, 0;\r\n\t\t\t\tsize = 114, 40;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = Fonts.NormalSC;\r\n\t\t\t\tforeground_colour = rgb( 227, 194, 146 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Search:\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin TextBox\r\n\t\t\t\tid = search_box;\r\n\t\t\t\tlocation = 118, 2;\r\n\t\t\t\tsize = 382, 38;\r\n\t\t\t\tfont = Fonts[ \"TextBox\" ].Normal;\r\n\t\t\t\tforeground_colour = rgb( 245, 245, 245 );\r\n\t\t\t\tcaret_colour = Colours.White;\r\n\t\t\t\tbackground_colour = argb( 235, 8, 9, 13 );\r\n\t\t\t\tpixel_border_colour = rgb( 128, 102, 70 );\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Button\r\n\t\t\t\tid = clear_button;\r\n\t\t\t\tlocation = 510, 1;\r\n\t\t\t\tsize = 120, 40;\r\n\t\t\t\ttext = \"Clear\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = held_button;\r\n\t\t\t\tlocation = 640, 1;\r\n\t\t\t\tsize = 140, 40;\r\n\t\t\t\ttext = \"{heldText}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_3;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Category Row 1 (0..3)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_cat_row1;\r\n\t\t\tsize = 780, 38;\r\n");
        for (int i = 0; i < 4; i++)
        {
            string lbl = i == _categoryIndex ? $"[{Categories[i]}]" : Categories[i];
            sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = cat_{i};\r\n\t\t\t\tlocation = {i * 198}, 0;\r\n\t\t\t\tsize = 186, 38;\r\n\t\t\t\ttext = \"{lbl}\";\r\n\t\t\tend\r\n");
        }
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_4;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");

        // Category Row 2 (4..7)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_cat_row2;\r\n\t\t\tsize = 780, 38;\r\n");
        for (int i = 4; i < 8; i++)
        {
            string lbl = i == _categoryIndex ? $"[{Categories[i]}]" : Categories[i];
            sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = cat_{i};\r\n\t\t\t\tlocation = {(i - 4) * 198}, 0;\r\n\t\t\t\tsize = 186, 38;\r\n\t\t\t\ttext = \"{lbl}\";\r\n\t\t\tend\r\n");
        }
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_5;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Grid host
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = grid_host;\r\n\t\t\tsize = 780, 472;\r\n\t\t\tbackground_colour = argb( 226, 8, 10, 15 );\r\n\t\t\tpixel_border_colour = rgb( 96, 76, 54 );\r\n");
        for (int i = 0; i < pageSlots.Count; i++)
        {
            var slot = pageSlots[i];
            int col = i % ExpCols;
            int row = i / ExpCols;
            int x = 19 + col * 94;
            int y = 6 + row * 94;
            string iconPath = EscapeUiString(!string.IsNullOrWhiteSpace(slot.Icon) ? slot.Icon : FallbackCurrencyIcon);
            string cnt = FormatCount(slot.Count);
            string borderRgb = slot.Count > 0 ? "rgb( 194, 152, 82 )" : "rgb( 70, 58, 44 )";
            string bgArgb = slot.Count > 0 ? "argb( 224, 24, 26, 36 )" : "argb( 196, 14, 16, 22 )";

            sb.Append($"\t\t\tbegin Frame\r\n\t\t\t\tid = cell_{i};\r\n\t\t\t\tlocation = {x}, {y};\r\n\t\t\t\tsize = 84, 84;\r\n\t\t\t\tbackground_colour = {bgArgb};\r\n\t\t\t\tpixel_border_colour = {borderRgb};\r\n");
            sb.Append($"\t\t\t\tbegin Picture\r\n\t\t\t\t\tid = icon_{i};\r\n\t\t\t\t\tsource_texture = \"{iconPath}\";\r\n\t\t\t\t\tlocation = 3, 3;\r\n\t\t\t\t\tsize = 78, 78;\r\n\t\t\t\tend\r\n");
            sb.Append($"\t\t\t\tbegin Label\r\n\t\t\t\t\tid = cnt_{i};\r\n\t\t\t\t\tlocation = 2, 56;\r\n\t\t\t\t\tsize = 78, 26;\r\n\t\t\t\t\tauto_size = false;\r\n\t\t\t\t\ttext_align = MiddleRight;\r\n\t\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\t\tforeground_colour = rgb( 255, 232, 160 );\r\n\t\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\t\ttext = \"{cnt}\";\r\n\t\t\t\tend\r\n");
            sb.Append("\t\t\tend\r\n");
        }
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_6;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Info box (108px high)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_info_box;\r\n\t\t\tsize = 780, 108;\r\n\t\t\tbackground_colour = argb( 228, 14, 16, 23 );\r\n\t\t\tpixel_border_colour = rgb( 92, 74, 52 );\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = info_title;\r\n\t\t\t\tlocation = 12, 6;\r\n\t\t\t\tsize = 756, 28;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = Fonts.Normal;\r\n\t\t\t\tforeground_colour = rgb( 242, 212, 142 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Hover any currency slot to inspect\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = info_desc;\r\n\t\t\t\tlocation = 12, 36;\r\n\t\t\t\tsize = 756, 66;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = TopLeft;\r\n\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\tforeground_colour = rgb( 192, 208, 224 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"Right-click a slot to deposit from inventory, or Shift+RMB any registered orb in inventory.\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_7;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Footer buttons
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_footer;\r\n\t\t\tsize = 780, 42;\r\n");
        sb.Append("\t\t\tbegin Button\r\n\t\t\t\tid = prev_button;\r\n\t\t\t\tlocation = 0, 1;\r\n\t\t\t\tsize = 130, 40;\r\n\t\t\t\ttext = \"Prev\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = page_label;\r\n\t\t\t\tlocation = 136, 1;\r\n\t\t\t\tsize = 216, 40;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = Fonts.Normal;\r\n\t\t\t\tforeground_colour = rgb( 212, 198, 168 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{pageText}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Button\r\n\t\t\t\tid = next_button;\r\n\t\t\t\tlocation = 358, 1;\r\n\t\t\t\tsize = 130, 40;\r\n\t\t\t\ttext = \"Next\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Button\r\n\t\t\t\tid = deposit_button;\r\n\t\t\t\tlocation = 508, 1;\r\n\t\t\t\tsize = 160, 40;\r\n\t\t\t\ttext = \"Deposit All\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Button\r\n\t\t\t\tid = refresh_button;\r\n\t\t\t\tlocation = 678, 1;\r\n\t\t\t\tsize = 102, 40;\r\n\t\t\t\ttext = \"Sync\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_8;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");

        // Controls hint bar cleanly below footer (generous 34px spacing between lines)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_controls_bar;\r\n\t\t\tsize = 780, 74;\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = info_hint_1;\r\n\t\t\t\tlocation = 0, 4;\r\n\t\t\t\tsize = 780, 30;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\tforeground_colour = rgb( 150, 208, 162 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"LMB: Take 1   |   Shift+LMB: Take 10   |   Ctrl+LMB: Take 20\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin Label\r\n\t\t\t\tid = info_hint_2;\r\n\t\t\t\tlocation = 0, 38;\r\n\t\t\t\tsize = 780, 30;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\tforeground_colour = rgb( 150, 208, 162 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"RMB: Deposit Stack   |   Shift+RMB: Deposit All (Slot / Inv)\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tend\r\n");
        sb.Append("end\r\n");
        return sb.ToString();
    }

    void RenderOrRebuildPanel(float screenWidth, UiRect stashRect)
    {
        List<DisplaySlot> all;
        int storedKinds;
        long totalUnits;
        lock (_dataLock)
        {
            all = new List<DisplaySlot>(_catalogSlots.Count + _extraSlots.Count);
            for (int i = 0; i < _catalogSlots.Count; i++)
            {
                var s = _catalogSlots[i];
                long c = _countsById.GetValueOrDefault(s.Id);
                all.Add(new DisplaySlot(s.Id, s.Name, s.Cat, s.Mod, s.Icon, s.Desc, s.MaxStack, c));
            }
            for (int i = 0; i < _extraSlots.Count; i++)
            {
                var s = _extraSlots[i];
                long c = _countsById.GetValueOrDefault(s.Id);
                if (c > 0)
                    all.Add(new DisplaySlot(s.Id, s.Name, s.Cat, s.Mod, s.Icon, s.Desc, s.MaxStack, c));
            }
            storedKinds = _storedKinds;
            totalUnits = _totalUnits;
        }

        string activeCat = Categories[Math.Clamp(_categoryIndex, 0, Categories.Length - 1)];
        string[] searchTerms = string.IsNullOrWhiteSpace(_search)
            ? []
            : _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        _filteredScratch.Clear();
        for (int i = 0; i < all.Count; i++)
        {
            var s = all[i];
            if (_heldOnly && s.Count <= 0) continue;
            if (_categoryIndex == 1)
            {
                if (string.Equals(s.Mod, "vanilla", StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (_categoryIndex > 1)
            {
                if (!string.Equals(s.Category, activeCat, StringComparison.OrdinalIgnoreCase)) continue;
            }
            if (searchTerms.Length > 0 && !MatchesSearch(s, searchTerms)) continue;
            _filteredScratch.Add(s);
        }

        int totalPages = Math.Max(1, (_filteredScratch.Count + ExpPageSize - 1) / ExpPageSize);
        _page = Math.Clamp(_page, 0, totalPages - 1);
        int start = _page * ExpPageSize;
        int pageCount = Math.Min(ExpPageSize, Math.Max(0, _filteredScratch.Count - start));

        var pageList = new List<DisplaySlot>(pageCount);
        var sigBuilder = new StringBuilder(512);
        sigBuilder.Append(_categoryIndex).Append('|').Append(_heldOnly ? '1' : '0').Append('|').Append(_page).Append('|');
        for (int i = 0; i < pageCount; i++)
        {
            var s = _filteredScratch[start + i];
            pageList.Add(s);
            sigBuilder.Append(s.Id).Append(s.Count > 0 ? '+' : '-').Append(';');
        }
        string sig = sigBuilder.ToString();

        bool needRebuild = _panelWindow is not { IsOpen: true } || !string.Equals(_layoutSig, sig, StringComparison.Ordinal);

        if (needRebuild)
        {
            if (_panelWindow is { IsOpen: true })
                ClosePanel();

            string uiText = BuildPanelUi(pageList, all.Count, storedKinds, totalUnits, totalPages, _filteredScratch.Count);
            if (!MountPanel(uiText, pageList, sig, screenWidth, stashRect))
            {
                _panelFailed = true;
                _showPanel = false;
            }
            return;
        }

        // Fast in-place count update (zero window rebuild, zero flicker).
        if (_summaryLabel is not null)
        {
            string sum = $"{storedKinds} / {all.Count} kinds ({totalUnits:N0} total)";
            if (_summaryLabel.Text != sum) _summaryLabel.Text = sum;
        }
        if (_pageLabel is not null)
        {
            string pt = $"Page {_page + 1} of {totalPages} ({_filteredScratch.Count})";
            if (_pageLabel.Text != pt) _pageLabel.Text = pt;
        }

        for (int i = 0; i < ExpPageSize; i++)
        {
            if (i >= pageList.Count)
            {
                _pageSlots[i] = null;
                continue;
            }
            var slot = pageList[i];
            _pageSlots[i] = slot;
            string countText = FormatCount(slot.Count);
            if (!string.Equals(_renderedCounts[i], countText, StringComparison.Ordinal)
                && _cellCounts[i] is { } lbl)
            {
                lbl.Text = countText;
                _renderedCounts[i] = countText;
            }
        }

        if (_hoverCell >= 0 && _hoverCell < ExpPageSize && _pageSlots[_hoverCell] is { } cur)
            ShowSlotInfo(cur);
    }

    IUiWindow? LoadIntoHud(string virtualPath, string text, string windowIdPrefix, out nint parentHandle)
    {
        parentHandle = 0;
        if (_uiFailed || _ctx is null) return null;
        IUiControl? hud = null;
        try { hud = _ctx.Game.Screens.GetPanelControl(GamePanel.Hud); } catch (Exception) { }
        if (hud is null || hud.NativeHandle == 0 || hud.Rect.Width <= 100f || hud.Rect.Height <= 100f) return null;
        try
        {
            int seq = ++_panelSeq;
            var w = _ctx.Game.Ui.CreateWindowInto(hud, FreshPanel(virtualPath, text, seq), $"{windowIdPrefix}_p{seq}");
            if (w.NativeHandle == 0)
            {
                try { w.Close(); } catch (Exception) { }
                MarkUiFailed($"the game did not create {windowIdPrefix}");
                return null;
            }
            parentHandle = hud.NativeHandle;
            return w;
        }
        catch (Exception e)
        {
            MarkUiFailed($"{windowIdPrefix} failed: {e.Message}");
            return null;
        }
    }

    bool MountPanel(string uiText, List<DisplaySlot> pageList, string layoutSig, float screenWidth, UiRect stashRect)
    {
        var w = LoadIntoHud(PanelUiPath, uiText, "ec_panel", out _panelParentHandle);
        if (w is null) return false;

        _panelWindow = w;
        _layoutSig = layoutSig;
        _hoverCell = -1;
        Array.Clear(_pageSlots);
        Array.Clear(_cellCounts);
        Array.Clear(_cellControls);
        Array.Clear(_cellRects);
        Array.Clear(_renderedCounts);
        _cellRectsValid = false;
        _rectSettleTicks = 4;

        w.Closed += () =>
        {
            if (ReferenceEquals(_panelWindow, w))
            {
                _showPanel = false;
                ForgetPanelRefs();
            }
        };

        if (w.Find<IButton>("close_button") is { } closeBtn)
            closeBtn.Clicked += () => { _showPanel = false; _dirty = true; };

        if (w.Find<IButton>("deposit_button") is { } depBtn)
            depBtn.Clicked += () => SendAction(new ExpandedActionRequest("deposit"));

        if (w.Find<IButton>("refresh_button") is { } refBtn)
            refBtn.Clicked += () => RequestSync(forceCatalog: true);

        if (w.Find<IButton>("prev_button") is { } prevBtn)
            prevBtn.Clicked += () =>
            {
                if (_page > 0) { _page--; _renderDirty = true; _dirty = true; }
            };

        if (w.Find<IButton>("next_button") is { } nextBtn)
            nextBtn.Clicked += () =>
            {
                _page++;
                _renderDirty = true;
                _dirty = true;
            };

        if (w.Find<IButton>("held_button") is { } heldBtn)
            heldBtn.Clicked += () =>
            {
                _heldOnly = !_heldOnly;
                _page = 0;
                _renderDirty = true;
                _dirty = true;
            };

        _searchBox = w.Find<ITextBox>("search_box");
        if (_searchBox is not null)
        {
            _searchBox.MaxLength = 64;
            _searchBox.Text = _search;
            _searchBox.TextChanged += txt =>
            {
                _searchPending = txt ?? "";
                _searchTimer = 0.40;
                _searchDirty = true;
            };
            _searchBox.Submitted += txt =>
            {
                _searchDirty = false;
                _searchPending = txt ?? "";
                _search = _searchPending;
                _page = 0;
                _renderDirty = true;
                _dirty = true;
            };
        }

        if (w.Find<IButton>("clear_button") is { } clearBtn)
        {
            clearBtn.Clicked += () =>
            {
                _searchDirty = false;
                _searchPending = "";
                _search = "";
                if (_searchBox is not null) _searchBox.Text = "";
                _page = 0;
                _renderDirty = true;
                _dirty = true;
            };
        }

        for (int i = 0; i < Categories.Length; i++)
        {
            int idx = i;
            if (w.Find<IButton>($"cat_{i}") is { } cb)
            {
                cb.Clicked += () =>
                {
                    if (_categoryIndex != idx)
                    {
                        _categoryIndex = idx;
                        _page = 0;
                        _renderDirty = true;
                        _dirty = true;
                    }
                };
            }
        }

        _summaryLabel = w.Find<ILabel>("summary_label");
        _pageLabel = w.Find<ILabel>("page_label");
        _infoTitle = w.Find<ILabel>("info_title");
        _infoDesc = w.Find<ILabel>("info_desc");
        _gridHost = w.Find("grid_host");

        for (int i = 0; i < pageList.Count; i++)
        {
            _pageSlots[i] = pageList[i];
            _cellControls[i] = w.Find($"cell_{i}");
            _cellCounts[i] = w.Find<ILabel>($"cnt_{i}");
            _renderedCounts[i] = FormatCount(pageList[i].Count);
        }

        if (screenWidth > 3000f)
        {
            float stashRight = stashRect.Width > 100f ? stashRect.X + stashRect.Width : 986f;
            float x = stashRight + 18f - (screenWidth - 820f) / 2f;
            float y = 258f - (1600f - 962f) / 2f;
            try { w.SetPosition(x, y); } catch (Exception) { }
        }

        RefreshGridAndCellRects();
        return true;
    }
}
