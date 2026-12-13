using System.Globalization;
using System.Text;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ExpandedCurrencies.Client;

/// <summary>
/// LECE native client half of <c>expandedcurrencies</c> targeting <c>LocalExile.Client.Sdk</c> (<c>&gt;=1.6.0 &lt;2.0.0</c>).
/// Mounts an <c>Expanded</c> button in the Currency Stash tab and renders a fast, zero-hover-overhead pop-out panel
/// with real <c>.dds</c> orb icons, search/category/held filters, pixel-exact hit-testing, and push-driven sync over
/// LECE <c>HostRuleset</c> (<c>0xA0</c>).
/// </summary>
public sealed class ExpandedCurrenciesClientMod : IClientMod
{
    const string ButtonUiPath = "Metadata/UI/Mods/ExpandedCurrencies/Button.ui";
    const string PanelUiPath = "Metadata/UI/Mods/ExpandedCurrencies/Panel.ui";
    const string GridUiPath = "Metadata/UI/Mods/ExpandedCurrencies/Grid.ui";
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

    static readonly string[] CategoryLabelsZh =
        ["全部", "模组通货", "达卡币", "特殊通货", "侦察报告", "符文", "预兆", "纹身"];

    sealed record DisplaySlot(
        string Id,
        string Name,
        string Category,
        string Mod,
        string Icon,
        string Description,
        int MaxStack,
        long Count,
        string RawName,
        string RawDescription);

    // Built and used on the game thread. LECE owns the tables and indexes BaseItemTypes by Id.
    IDatTable? _baseTypes;
    IDatTable? _currencyItems;
    Dictionary<ulong, string> _descriptions = [];
    bool _isZh;
    bool _currencyTabVisible;
    bool _refreshLocalization;

    string L(string en, string zh) => _isZh ? zh : en;

    string CategoryDisplay(int index) => _isZh ? CategoryLabelsZh[index] : Categories[index];

    string CategoryDisplayByName(string category)
    {
        if (_isZh)
        {
            if (category.Equals("Stored", StringComparison.OrdinalIgnoreCase)) return "已存";
            for (int i = 0; i < Categories.Length; i++)
            {
                if (string.Equals(Categories[i], category, StringComparison.OrdinalIgnoreCase))
                    return CategoryLabelsZh[i];
            }
        }
        return category;
    }

    IClientContext? _ctx;
    volatile bool _unloading;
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
    IDisposable? _btnFileReg;
    nint _btnParentHandle;
    float _btnSetX = float.NaN;
    float _btnSetY = float.NaN;
    string _btnText = "";
    string _btnUiTemplate = "";

    // Pop-out Expanded Currencies panel state (static outer shell + dynamic 40-slot grid child)
    IUiWindow? _panelWindow;
    IUiWindow? _gridWindow;
    IDisposable? _panelFileReg;
    IDisposable? _gridFileReg;
    IUiControl? _gridHost;
    IUiControl? _searchBoxControl;
    ILabel? _searchLabel;
    ILabel? _summaryLabel;
    ILabel? _pageLabel;
    ILabel? _infoTitle;
    ILabel? _infoDesc;
    IButton? _heldBtn;
    readonly IButton?[] _catBtns = new IButton?[Categories.Length];
    readonly ILabel?[] _cellCounts = new ILabel?[ExpPageSize];
    readonly IUiControl?[] _cellControls = new IUiControl?[ExpPageSize];
    readonly UiRect[] _cellRects = new UiRect[ExpPageSize];
    readonly DisplaySlot?[] _pageSlots = new DisplaySlot?[ExpPageSize];
    readonly string[] _renderedCounts = new string[ExpPageSize];
    int _pageSlotCount;
    string _layoutSig = "";
    nint _panelParentHandle;
    UiRect _gridRect;
    UiRect _searchBoxRect;
    bool _cellRectsValid;
    int _rectSettleTicks;
    int _hoverCell = -1;

    volatile bool _showPanel;
    volatile bool _stashOpen;
    bool _searchFocused;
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

        RefreshLocalization();

        context.TrackDisposable(game.Input.Keybinds.Register(
            "expandedcurrencies.toggle",
            L("Expanded Currencies: toggle panel", "扩展通货：切换面板"),
            KeyChord.None,
            TogglePanel,
            allowWhenTextInputFocused: false,
            suppressGameInput: false));

        context.TrackDisposable(game.Input.OnKey(OnKey, priority: -100, allowWhenTextInputFocused: true));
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
        _searchFocused = false;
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
        ReplaceReg(ref _btnFileReg, null);
        _ctx = null;
        _baseTypes = _currencyItems = null;
        _descriptions = [];
        _filteredScratch.Clear();
        _isZh = _currencyTabVisible = _refreshLocalization = false;
    }

    static void ReplaceReg(ref IDisposable? slot, IDisposable? next)
    {
        var old = slot;
        slot = next;
        try { old?.Dispose(); } catch (Exception) { }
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
        _stashOpen = _currencyTabVisible = false;
        _searchFocused = false;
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
        _stashOpen = _currencyTabVisible = false;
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

    void RequestSync(bool forceCatalog, int? targetCatalogVersion = null)
    {
        if (_unloading || _ctx is null) return;
        int ver;
        lock (_dataLock)
        {
            ver = forceCatalog ? 0 : _catalogVersion;
            _requestedCatalogVersion = targetCatalogVersion ?? (forceCatalog ? -1 : _requestedCatalogVersion);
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
        if (_unloading || chunk.TotalChunks <= 0 || (uint)chunk.ChunkIndex >= (uint)chunk.TotalChunks) return;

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
                var merged = new List<ExpandedSlotMeta>();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < chunk.TotalChunks; i++)
                {
                    if (!_pendingChunks.TryGetValue(i, out var part)) continue;
                    foreach (var s in part)
                    {
                        if (s is null || string.IsNullOrWhiteSpace(s.Id)) continue;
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
            RequestSync(forceCatalog: true, targetCatalogVersion: update.CatalogVersion);

        _renderDirty = true;
        _dirty = true;
    }

    void OnToastNotice(ExpandedToastNotice toast)
    {
        if (_unloading || _ctx is null || string.IsNullOrWhiteSpace(toast.Message)) return;
        ToastSeverity sev = toast.Severity?.ToLowerInvariant() switch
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
        bool needWork = _dirty || (_showPanel && _renderDirty) || _areaTransition || _settle > 0 || _uiFailed || _rectSettleTicks > 0;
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
        ReplaceReg(ref _btnFileReg, null);
        _btnParentHandle = 0;
        _btnSetX = _btnSetY = float.NaN;
        ForgetPanelRefs();
    }

    void ForgetPanelRefs()
    {
        _panelWindow = null;
        _gridWindow = null;
        ReplaceReg(ref _gridFileReg, null);
        ReplaceReg(ref _panelFileReg, null);
        _gridHost = null;
        _searchBoxControl = null;
        _searchLabel = null;
        _summaryLabel = null;
        _pageLabel = null;
        _infoTitle = null;
        _infoDesc = null;
        _heldBtn = null;
        Array.Clear(_catBtns);
        Array.Clear(_cellCounts);
        Array.Clear(_cellControls);
        Array.Clear(_cellRects);
        Array.Clear(_pageSlots);
        Array.Clear(_renderedCounts);
        _pageSlotCount = 0;
        _layoutSig = "";
        _panelParentHandle = 0;
        _gridRect = default;
        _searchBoxRect = default;
        _cellRectsValid = false;
        _rectSettleTicks = 0;
        _hoverCell = -1;
        _searchFocused = false;
        _panelFailed = false;
        _renderDirty = true;
    }

    void CloseGrid()
    {
        var old = _gridWindow;
        _gridWindow = null;
        Array.Clear(_cellCounts);
        Array.Clear(_cellControls);
        Array.Clear(_cellRects);
        Array.Clear(_pageSlots);
        Array.Clear(_renderedCounts);
        _pageSlotCount = 0;
        _layoutSig = "";
        _cellRectsValid = false;
        _hoverCell = -1;
        try { old?.Close(); } catch (Exception) { }
        ReplaceReg(ref _gridFileReg, null);
    }

    void ClosePanel()
    {
        var oldGrid = _gridWindow;
        var oldPanel = _panelWindow;
        ForgetPanelRefs();
        try { oldGrid?.Close(); } catch (Exception) { }
        try { oldPanel?.Close(); } catch (Exception) { }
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

        bool vendorOrTradeOpen = false;
        try
        {
            vendorOrTradeOpen = ctx.Game.Screens.IsPanelOpen(GamePanel.Vendor)
                || ctx.Game.Screens.IsPanelOpen(GamePanel.PlayerTrade)
                || ctx.Game.Screens.IsPanelOpen(GamePanel.NpcDialogue);
        }
        catch (Exception) { }

        bool stashPanelOpen = false;
        IUiControl? stashPanel = null;
        UiRect stashRect = default;
        if (!vendorOrTradeOpen && activeTab is { IsGuild: false })
        {
            try
            {
                stashPanel = ctx.Game.Screens.GetPanelControl(GamePanel.Stash);
                if (stashPanel is not null && stashPanel.NativeHandle != 0 && stashPanel.Visible
                    && !IsForeignStashPanel(stashPanel))
                {
                    stashRect = stashPanel.Rect;
                    if (stashRect.Width > 100f && stashRect.Height > 100f)
                        stashPanelOpen = true;
                }
            }
            catch (Exception) { }
            if (!stashPanelOpen)
                stashPanel = null;
        }

        bool currencyTab = stashPanelOpen && activeTab?.Type == StashTabType.Currency;
        _stashOpen = stashPanelOpen;
        // Retry unavailable tables on open or manual sync, never on every frame.
        bool openingPanel = _showPanel && stashPanelOpen && _panelWindow is not { IsOpen: true };
        if (openingPanel || _refreshLocalization || (currencyTab && !_currencyTabVisible))
        {
            _refreshLocalization = false;
            RefreshLocalization();
        }
        _currencyTabVisible = currencyTab;

        int storedKinds;
        lock (_dataLock) storedKinds = _storedKinds;
        string btnBase = L("Expanded", "扩展通货");
        string btnLabel = storedKinds > 0 ? $"{btnBase} ({storedKinds})" : btnBase;
        SyncCurrencyTabButton(currencyTab, stashPanel, stashRect, btnLabel);

        if (!stashPanelOpen)
        {
            _showPanel = false;
            _searchFocused = false;
        }

        if (_panelWindow is { IsOpen: true } && _panelParentHandle != _hudHandle)
            ForgetPanelRefs();

        if (!_showPanel || !stashPanelOpen)
        {
            _searchFocused = false;
            if (_panelWindow is { IsOpen: true })
                ClosePanel();
            return;
        }

        if (_panelFailed) return;

        if (_renderDirty || _panelWindow is not { IsOpen: true } || _gridWindow is not { IsOpen: true })
        {
            _renderDirty = false;
            RenderOrRebuildPanel(ScreenWidth(), stashRect);
        }

        if (_panelWindow is { IsOpen: true })
        {
            RefreshGridAndCellRects();
            if (_rectSettleTicks > 0) _rectSettleTicks--;
        }
    }

    static bool IsForeignStashPanel(IUiControl panel)
    {
        static bool HasForeignMarker(string? value) =>
            !string.IsNullOrEmpty(value) && (
                value.Contains("Trade", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Vendor", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Merchant", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Guild", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Market", StringComparison.OrdinalIgnoreCase));
        try
        {
            return HasForeignMarker(panel.ControlType)
                || HasForeignMarker(panel.Id)
                || HasForeignMarker(panel.Path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    void SyncCurrencyTabButton(bool visible, IUiControl? stashPanel, UiRect stashRect, string label)
    {
        if (_uiFailed) return;

        if (!visible)
        {
            if (_btnWindow is { IsOpen: true } w && w.Visible)
                try { w.Visible = false; } catch (Exception) { }
            return;
        }

        if (stashPanel is null || stashPanel.NativeHandle == 0)
            return;

        if (_btnWindow is { IsOpen: true } && _btnParentHandle != stashPanel.NativeHandle)
        {
            try { _btnWindow.Visible = false; } catch (Exception) { }
            try { _btnWindow.Close(); } catch (Exception) { }
            _btnWindow = null;
            _btnFace = null;
            _btnParentHandle = 0;
            ReplaceReg(ref _btnFileReg, null);
            _btnSetX = _btnSetY = float.NaN;
        }

        if (_btnWindow is not { IsOpen: true })
        {
            if (!visible || !stashPanel.Visible || stashRect.Width <= 100f || stashRect.Height <= 100f) return;
            try
            {
                int seq = ++_panelSeq;
                string fresh = FreshPanel(ButtonUiPath, _btnUiTemplate, seq, ref _btnFileReg);
                _btnWindow = _ctx!.Game.Ui.CreateWindowInto(stashPanel, fresh, $"ec_btn_p{seq}");
                _btnWindow.Visible = false;
                _btnFace = _btnWindow.Find<IButton>("btn");
                if (_btnWindow.NativeHandle == 0 || _btnFace is null)
                {
                    try { _btnWindow.Close(); } catch (Exception) { }
                    _btnWindow = null;
                    _btnFace = null;
                    ReplaceReg(ref _btnFileReg, null);
                    MarkUiFailed("could not attach Expanded button to Stash panel");
                    return;
                }
                _btnFace.Clicked += TogglePanel;
                _btnParentHandle = stashPanel.NativeHandle;
                _btnSetX = _btnSetY = float.NaN;
                _btnText = L("Expanded", "扩展通货");
            }
            catch (Exception e)
            {
                _btnWindow = null;
                _btnFace = null;
                _btnParentHandle = 0;
                ReplaceReg(ref _btnFileReg, null);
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
        if (_searchBoxControl is { NativeHandle: not 0 } sb)
        {
            try
            {
                UiRect sr = sb.Rect;
                if (sr.Width > 10f && sr.Height > 10f)
                    _searchBoxRect = sr;
            }
            catch (Exception) { }
        }

        if (_gridHost is null) return;
        try
        {
            UiRect r = _gridHost.Rect;
            if (r.Width <= 10f || r.Height <= 10f) return;

            bool moved = _rectSettleTicks > 0
                || (!_cellRectsValid && _pageSlotCount > 0)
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

    bool HitTestSearchBox(float mouseX, float mouseY)
    {
        if (_searchBoxControl is { NativeHandle: not 0 } sb)
        {
            try
            {
                UiRect sr = sb.Rect;
                if (sr.Width > 10f && sr.Height > 10f)
                    _searchBoxRect = sr;
            }
            catch (Exception) { }
        }
        UiRect r = _searchBoxRect;
        if (r.Width <= 10f || r.Height <= 10f) return false;
        var (mx, my) = PixelsToUi(mouseX, mouseY);
        return mx >= r.X && my >= r.Y && mx < r.X + r.Width && my < r.Y + r.Height;
    }

    // LECE labels have fixed bounds and no glyph metrics. Keep full text for filtering,
    // and budget roughly two Latin characters for each wide glyph in the visible label.
    static int FittingLength(ReadOnlySpan<char> text, int columns)
    {
        int offset = 0;
        while (offset < text.Length)
        {
            columns -= text[offset] >= '\u2e80' ? 2 : 1;
            if (columns < 0) break;
            offset += StringInfo.GetNextTextElementLength(text[offset..]);
        }
        return offset;
    }

    static string FitLine(string text, int columns) =>
        FittingLength(text, columns) == text.Length ? text : text[..FittingLength(text, columns - 2)] + "…";

    static string FitDescription(string text)
    {
        const int columns = 64;
        int split = FittingLength(text, columns);
        if (split == text.Length) return text;
        int space = text.LastIndexOf(' ', split);
        if (space > split / 2) split = space;
        return text[..split] + "\n" + FitLine(text[split..].TrimStart(), columns);
    }

    string SearchDisplay()
    {
        if (!_searchFocused && _searchPending.Length == 0)
            return L("Click or Ctrl+F to search...", "点击或按 Ctrl+F 搜索...");

        string text = _searchPending + (_searchFocused ? "|" : "");
        int columns = _isZh ? 30 : 26;
        if (FittingLength(text, columns) == text.Length) return text;
        var starts = StringInfo.ParseCombiningCharacters(text);
        int start = text.Length;
        columns -= 2;
        for (int i = starts.Length - 1; i >= 0; i--)
        {
            columns -= text[starts[i]] >= '\u2e80' ? 2 : 1;
            if (columns < 0) break;
            start = starts[i];
        }
        return "…" + text[start..];
    }

    void UpdateSearchDisplay()
    {
        if (_searchLabel is null) return;
        string text = SearchDisplay();
        if (_searchLabel.Text != text)
            _searchLabel.Text = text;
    }

    void ScheduleSearchUpdate()
    {
        UpdateSearchDisplay();
        _searchTimer = 0.14;
        _searchDirty = true;
    }

    void CommitSearchNow()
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

    static bool IsModifierVirtualKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x14 or (>= 0xA0 and <= 0xA5);

    static bool TryMapVirtualKeyToChar(int vk, bool shift, out char ch)
    {
        if (vk == 0x20) { ch = ' '; return true; }
        if (vk is >= 0x41 and <= 0x5A)
        {
            ch = (char)(shift ? vk : vk + 32);
            return true;
        }
        if (vk is >= 0x30 and <= 0x39)
        {
            if (!shift) { ch = (char)vk; return true; }
            ch = (vk - 0x30) switch
            {
                0 => ')',
                1 => '!',
                2 => '@',
                3 => '#',
                4 => '$',
                5 => '%',
                6 => '^',
                7 => '&',
                8 => '*',
                9 => '(',
                _ => '\0',
            };
            return ch != '\0';
        }
        if (vk is >= 0x60 and <= 0x69) { ch = (char)('0' + (vk - 0x60)); return true; }
        ch = vk switch
        {
            0x6B => '+',
            0x6D => '-',
            0x6E => '.',
            0x6F => '/',
            0xBA => shift ? ':' : ';',
            0xBB => shift ? '+' : '=',
            0xBC => shift ? '<' : ',',
            0xBD => shift ? '_' : '-',
            0xBE => shift ? '>' : '.',
            0xBF => shift ? '?' : '/',
            0xDE => shift ? '"' : '\'',
            _ => '\0',
        };
        return ch != '\0';
    }

    void OnKey(KeyEventArgs e)
    {
        if (_unloading) return;

        if (!_showPanel || !_stashOpen || _panelWindow is not { IsOpen: true })
        {
            _searchFocused = false;
            return;
        }

        bool ctrl = (e.Modifiers & KeyModifiers.Control) != 0;
        bool alt = (e.Modifiers & KeyModifiers.Alt) != 0;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;

        // Ctrl+F focuses our managed search bar whenever the panel is open (and PoE chat/text isn't focused).
        if (!_searchFocused)
        {
            if (e.IsDown && !e.IsRepeat && !e.IsTextInputFocused && e.VirtualKey == 0x46 && ctrl && !alt && !shift)
            {
                e.Handled = true;
                _searchFocused = true;
                UpdateSearchDisplay();
            }
            return;
        }

        // Leave pure modifier keys alone so OS/SDK modifier state stays accurate.
        if (IsModifierVirtualKey(e.VirtualKey)) return;

        // Swallow ALL non-modifier keys (both down and up) so PoE hotkeys and other mod keybinds cannot fire while typing.
        e.Handled = true;
        if (!e.IsDown) return;

        int vk = e.VirtualKey;
        if (vk == 0x1B) // Escape: exit search cleanly without closing stash or panel
        {
            _searchFocused = false;
            UpdateSearchDisplay();
            return;
        }

        if (vk == 0x0D) // Enter: apply filter immediately and exit search
        {
            _searchFocused = false;
            CommitSearchNow();
            UpdateSearchDisplay();
            return;
        }

        if (vk == 0x08) // Backspace (Ctrl+Backspace clears all)
        {
            if (ctrl)
                _searchPending = "";
            else if (_searchPending.Length > 0)
                _searchPending = _searchPending[..StringInfo.ParseCombiningCharacters(_searchPending)[^1]];
            ScheduleSearchUpdate();
            return;
        }

        if (vk == 0x2E) // Delete: clear search
        {
            _searchPending = "";
            ScheduleSearchUpdate();
            return;
        }

        if (ctrl && !alt)
        {
            if (vk == 0x56) // Ctrl+V paste
            {
                try
                {
                    string? clip = _ctx?.Game.Clipboard.GetText();
                    if (!string.IsNullOrEmpty(clip))
                    {
                        var sb = new StringBuilder(_searchPending, 64);
                        foreach (var rune in clip.EnumerateRunes())
                        {
                            if (sb.Length + rune.Utf16SequenceLength > 64) break;
                            if (Rune.IsWhiteSpace(rune)) sb.Append(' ');
                            else if (!Rune.IsControl(rune) && rune != Rune.ReplacementChar)
                                sb.Append(rune.ToString());
                        }
                        _searchPending = sb.ToString();
                        ScheduleSearchUpdate();
                    }
                }
                catch (Exception) { }
            }
            else if (vk == 0x43 && _searchPending.Length > 0) // Ctrl+C copy
            {
                try { _ctx?.Game.Clipboard.SetText(_searchPending); } catch (Exception) { }
            }
            else if (vk == 0x58 && _searchPending.Length > 0) // Ctrl+X cut
            {
                try { _ctx?.Game.Clipboard.SetText(_searchPending); } catch (Exception) { }
                _searchPending = "";
                ScheduleSearchUpdate();
            }
            return;
        }

        if (alt) return;

        if (_searchPending.Length < 64 && TryMapVirtualKeyToChar(vk, shift, out char ch))
        {
            _searchPending += ch;
            ScheduleSearchUpdate();
        }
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
                if (e.Button == MouseButton.Left && HitTestSearchBox(e.X, e.Y))
                {
                    _searchFocused = true;
                    e.Handled = true;
                    UpdateSearchDisplay();
                    return;
                }

                if (_searchFocused)
                {
                    _searchFocused = false;
                    UpdateSearchDisplay();
                }

                int cell = HitTestCell(e.X, e.Y);
                if (cell >= 0 && _pageSlots[cell] is { } slot)
                {
                    e.Handled = true;
                    HandleCellClick(slot, e.Button, e.Modifiers);
                    return;
                }
            }
        }

        // 2. Quick-deposit from inventory: Shift+RMB while stash is open (leaves Shift+LMB native stack-splitting intact).
        if (e.Kind != InputEventKind.Down || e.IsTextInputFocused) return;
        bool shiftOnly = (e.Modifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Shift;
        if (!shiftOnly || e.Button != MouseButton.Right) return;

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
            SendAction(new ExpandedActionRequest("item", ItemId: hovered.ItemId, All: true));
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
            SetInfo(
                L($"{slot.Name}  (0 stored)", $"{slot.Name} (未持有)"),
                L("None stored yet — right-click this slot (or Shift+RMB in inventory) to deposit.",
                  "暂无库存 —— 右键点击此槽位（或在背包中 Shift+右键）即可存入。"));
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
        string suffix = L($"  —  {slot.Count:N0} stored", $" - 库存 {slot.Count:N0}");
        int columns = _isZh ? 62 : 54;
        string title = FitLine(slot.Name, columns - suffix.Length - (_isZh ? 2 : 0)) + suffix;
        string category = $" ({CategoryDisplayByName(slot.Category)})";
        if (FittingLength(title + category, columns) == title.Length + category.Length)
            title += category;
        string desc = !string.IsNullOrWhiteSpace(slot.Description)
            ? slot.Description
            : L("Right-click to deposit from inventory, or left-click to withdraw into inventory.",
                "右键可从背包存入，左键可取出到背包。");
        SetInfo(title, desc);
    }

    void SetInfo(string title, string desc)
    {
        title = FitLine(CleanText(title) ?? "", _isZh ? 62 : 54);
        desc = FitDescription(CleanText(desc) ?? "");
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

    static bool UseChineseUi(string? language, IDatTable? items)
    {
        // Community patches can replace the English tables. Han characters alone also
        // occur in Japanese and in custom items, so probe specific stock translations.
        string locale = (language ?? "").Trim().Replace('_', '-').ToLowerInvariant();
        if (locale == "zh" || locale.StartsWith("zh-", StringComparison.Ordinal)
            || locale is "chinese" or "simplified chinese" or "traditional chinese"
                or "chinesesimplified" or "chinesetraditional" or "simplifiedchinese" or "traditionalchinese"
                or "chinese (simplified)" or "chinese (traditional)" or "中文" or "简体中文" or "繁體中文")
            return true;
        if (locale is not ("" or "english" or "en") && !locale.StartsWith("en-", StringComparison.Ordinal))
            return false;

        if (items is null) return false;

        string? Probe(string id)
        {
            try { return items.FindById("Metadata/Items/Currency/" + id)?.GetString("Name")?.Trim(); }
            catch (Exception) { return null; }
        }

        return Probe("CurrencyRerollRare")
                is "混沌石" or "混沌宝珠" or "混沌寶珠"
            || Probe("CurrencyIdentification")
                is "知识卷轴" or "知識卷軸" or "智慧卷軸" or "智慧卷轴";
    }

    void RefreshLocalization()
    {
        if (_unloading || _ctx is not { } ctx) return;
        IDatTable? items = null;
        IDatTable? currencies = null;
        bool zh = false;
        Dictionary<ulong, string> descriptions = [];
        try
        {
            var tables = ctx.Game.DatTables;
            string? language = tables.ActiveLanguage;
            zh = UseChineseUi(language, null);
            items = tables.GetTable("BaseItemTypes", language);
            if (items is not null)
            {
                zh = UseChineseUi(string.IsNullOrWhiteSpace(language) ? items.Language : language, items);
                currencies = tables.GetTable("CurrencyItems", language);
                if (currencies is not null)
                    descriptions = ReferenceEquals(currencies, _currencyItems)
                        ? _descriptions : ReadDescriptions(currencies);
            }
        }
        catch (Exception ex)
        {
            // Keep names available even if CurrencyItems failed. Retry on the next open.
            currencies = null;
            descriptions = [];
            ctx.Logger.Warn($"expandedcurrencies: client localization unavailable: {ex.Message}");
        }

        if (_unloading || _ctx != ctx) return;
        _baseTypes = items;
        _currencyItems = currencies;
        _descriptions = descriptions;
        if (_isZh != zh && _panelWindow is not null)
            ClosePanel(); // Static labels and control widths belong to the previous language.
        _isZh = zh;
        _btnUiTemplate = BuildButtonTemplate(L("Expanded", "扩展通货"), BtnW, BtnH);
        _renderDirty = true;
    }

    static Dictionary<ulong, string> ReadDescriptions(IDatTable currencies)
    {
        Dictionary<ulong, string> descriptions = [];
        foreach (var row in currencies.Rows)
        {
            try
            {
                if (row?.GetForeignRow("BaseItemTypesKey") is not ulong index) continue;
                string? text = CleanText(row.GetString("Description"));
                if (text is not null) descriptions[index] = text;
            }
            catch (Exception) { /* A bad row only loses its own translation. */ }
        }
        return descriptions;
    }

    static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string text = value.ReplaceLineEndings(" ").Replace('\0', ' ').Trim();
        return text.Length == 0 ? null : text;
    }

    DisplaySlot MakeDisplaySlot(ExpandedSlotMeta s, long count)
    {
        string rawName = string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name;
        string rawDesc = s.Desc ?? "";
        string name = rawName, desc = rawDesc;
        // A registered mod may override a stock base type with its own name and effect.
        if (string.Equals(s.Mod, "vanilla", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Mod, "saved", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (_baseTypes?.FindById(s.Id) is { } row)
                {
                    if (_descriptions.TryGetValue((ulong)row.RowIndex, out string? localized))
                        desc = localized;
                    name = CleanText(row.GetString("Name")) ?? rawName;
                }
            }
            catch (Exception) { /* Fall back to the synced fields for this item. */ }
        }
        return new DisplaySlot(s.Id, name, s.Cat ?? "", s.Mod ?? "", s.Icon ?? "", desc,
            s.MaxStack, count, rawName, rawDesc);
    }

    bool MatchesSearch(DisplaySlot s, string[] terms)
    {
        string catLabel = CategoryDisplayByName(s.Category);
        for (int i = 0; i < terms.Length; i++)
        {
            string t = terms[i];
            if (!s.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.Description.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !catLabel.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.RawName.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.RawDescription.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !s.Category.Contains(t, StringComparison.OrdinalIgnoreCase)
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

    string FreshPanel(string virtualPath, string text, int seq, ref IDisposable? regSlot)
    {
        string seqText = seq.ToString(CultureInfo.InvariantCulture);
        string body = text.Replace("__SEQ__", seqText, StringComparison.Ordinal);
        string path = virtualPath.Replace(".ui", $"_{seqText}.ui", StringComparison.OrdinalIgnoreCase);
        var reg = _ctx!.Game.Files.RegisterVirtualTextFile(path, body, priority: 60);
        ReplaceReg(ref regSlot, reg);
        return path;
    }

    string SummaryText(int totalKinds, int storedKinds, long totalUnits)
    {
        string summary = L($"{storedKinds} / {totalKinds} kinds ({totalUnits:N0} total)",
            $"已存 {storedKinds} / {totalKinds} 种（共 {totalUnits:N0} 个）");
        int columns = _isZh ? 40 : 32;
        if (FittingLength(summary, columns) == summary.Length) return summary;
        string compact = $"{storedKinds}/{totalKinds} ({totalUnits})";
        return compact.Length <= columns ? compact : $"{storedKinds}/{totalKinds}";
    }

    string BuildPanelShellUi(int totalKinds, int storedKinds, long totalUnits, int totalPages, int filteredCount)
    {
        var sb = new StringBuilder(8192);
        string sumText = EscapeUiString(SummaryText(totalKinds, storedKinds, totalUnits));
        string pageText = EscapeUiString(L(
            $"Page {_page + 1} of {totalPages} ({filteredCount})",
            $"第 {_page + 1} / {totalPages} 页（共 {filteredCount} 项）"));
        string heldText = L(
            _heldOnly ? "Held: On" : "Held: Off",
            _heldOnly ? "仅看持有：开" : "仅看持有：关");
        string searchText = EscapeUiString(SearchDisplay());

        int titleW = _isZh ? 290 : 390;
        string titleFont = _isZh ? "Fonts.NormalSC" : "Fonts.LargeSC";
        int sumX = _isZh ? 294 : 394;
        int sumW = _isZh ? 438 : 338;
        string sumFont = _isZh ? "Fonts.Small" : "Fonts.SmallNormal";
        int searchLabelW = _isZh ? 76 : 114;
        string searchLabelFont = _isZh ? "Fonts.SmallNormal" : "Fonts.NormalSC";
        int searchBoxX = _isZh ? 80 : 118;
        int searchBoxW = _isZh ? 402 : 382;
        int searchTextW = _isZh ? 382 : 362;
        string searchTextFont = _isZh ? "Fonts.SmallNormal" : "Fonts.Normal";
        int clearX = _isZh ? 492 : 510;
        int clearW = _isZh ? 100 : 120;
        int heldX = _isZh ? 602 : 640;
        int heldW = _isZh ? 178 : 140;
        string infoTitleFont = _isZh ? "Fonts.SmallNormal" : "Fonts.Normal";
        int infoDescY = _isZh ? 38 : 36;
        int prevW = _isZh ? 104 : 130;
        int pageX = _isZh ? 108 : 136;
        int pageW = _isZh ? 300 : 216;
        string pageFont = _isZh ? "Fonts.Small" : "Fonts.Normal";
        int nextX = _isZh ? 412 : 358;
        int nextW = _isZh ? 104 : 130;
        int depX = _isZh ? 532 : 508;
        int depW = _isZh ? 148 : 160;
        int refX = _isZh ? 690 : 678;
        int refW = _isZh ? 90 : 102;
        string hintFont = _isZh ? "Fonts.Small" : "Fonts.SmallNormal";

        sb.Append("// Expanded Currencies static panel shell\r\n");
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
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = title_label;\r\n\t\t\t\tlocation = 0, 0;\r\n\t\t\t\tsize = {titleW}, 42;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = {titleFont};\r\n\t\t\t\tforeground_colour = rgb( 236, 202, 142 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("Expanded Currencies", "扩展通货仓库"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = summary_label;\r\n\t\t\t\tlocation = {sumX}, 0;\r\n\t\t\t\tsize = {sumW}, 42;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleRight;\r\n\t\t\t\tfont = {sumFont};\r\n\t\t\t\tforeground_colour = rgb( 196, 212, 224 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{sumText}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\t\tbegin BasicButton\r\n\t\t\t\tid = close_button;\r\n\t\t\t\tlocation = 740, 1;\r\n\t\t\t\tsize = 40, 40;\r\n\t\t\t\tmouse_enabled = true;\r\n\t\t\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_1;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_divider;\r\n\t\t\tsize = 780, 2;\r\n\t\t\tbackground_colour = rgb( 132, 98, 58 );\r\n\t\tend\r\n");
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_2;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Search bar (managed keybind-proof input box backed by IInputService.OnKey)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_search_bar;\r\n\t\t\tsize = 780, 42;\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = search_label;\r\n\t\t\t\tlocation = 0, 0;\r\n\t\t\t\tsize = {searchLabelW}, 40;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = {searchLabelFont};\r\n\t\t\t\tforeground_colour = rgb( 227, 194, 146 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("Search:", "搜索："))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Frame\r\n\t\t\t\tid = search_box;\r\n\t\t\t\tlocation = {searchBoxX}, 2;\r\n\t\t\t\tsize = {searchBoxW}, 38;\r\n\t\t\t\tbackground_colour = argb( 235, 8, 9, 13 );\r\n\t\t\t\tpixel_border_colour = rgb( 148, 118, 78 );\r\n");
        sb.Append($"\t\t\t\tbegin Label\r\n\t\t\t\t\tid = search_text;\r\n\t\t\t\t\tlocation = 10, 0;\r\n\t\t\t\t\tsize = {searchTextW}, 38;\r\n\t\t\t\t\tauto_size = false;\r\n\t\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\t\tfont = {searchTextFont};\r\n\t\t\t\t\tforeground_colour = rgb( 245, 245, 245 );\r\n\t\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\t\ttext = \"{searchText}\";\r\n\t\t\t\tend\r\n");
        sb.Append("\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = clear_button;\r\n\t\t\t\tlocation = {clearX}, 1;\r\n\t\t\t\tsize = {clearW}, 40;\r\n\t\t\t\ttext = \"{EscapeUiString(L("Clear", "清空"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = held_button;\r\n\t\t\t\tlocation = {heldX}, 1;\r\n\t\t\t\tsize = {heldW}, 40;\r\n\t\t\t\ttext = \"{heldText}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_3;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Category Row 1 (0..3)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_cat_row1;\r\n\t\t\tsize = 780, 38;\r\n");
        for (int i = 0; i < 4; i++)
        {
            string cat = CategoryDisplay(i);
            string lbl = i == _categoryIndex ? $"[{cat}]" : cat;
            sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = cat_{i};\r\n\t\t\t\tlocation = {i * 198}, 0;\r\n\t\t\t\tsize = 186, 38;\r\n\t\t\t\ttext = \"{lbl}\";\r\n\t\t\tend\r\n");
        }
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_4;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");

        // Category Row 2 (4..7)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_cat_row2;\r\n\t\t\tsize = 780, 38;\r\n");
        for (int i = 4; i < 8; i++)
        {
            string cat = CategoryDisplay(i);
            string lbl = i == _categoryIndex ? $"[{cat}]" : cat;
            sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = cat_{i};\r\n\t\t\t\tlocation = {(i - 4) * 198}, 0;\r\n\t\t\t\tsize = 186, 38;\r\n\t\t\t\ttext = \"{lbl}\";\r\n\t\t\tend\r\n");
        }
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_5;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Empty grid host: dynamic 40-slot Grid.ui child window mounts inside this container so typing never destroys the panel shell.
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = grid_host;\r\n\t\t\tsize = 780, 472;\r\n\t\t\tbackground_colour = argb( 226, 8, 10, 15 );\r\n\t\t\tpixel_border_colour = rgb( 96, 76, 54 );\r\n\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_6;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Info box (108px high)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_info_box;\r\n\t\t\tsize = 780, 108;\r\n\t\t\tbackground_colour = argb( 228, 14, 16, 23 );\r\n\t\t\tpixel_border_colour = rgb( 92, 74, 52 );\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = info_title;\r\n\t\t\t\tlocation = 12, 6;\r\n\t\t\t\tsize = 756, 28;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleLeft;\r\n\t\t\t\tfont = {infoTitleFont};\r\n\t\t\t\tforeground_colour = rgb( 242, 212, 142 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("Hover any currency slot to inspect", "将鼠标悬停在任意通货槽位上查看详情"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = info_desc;\r\n\t\t\t\tlocation = 12, {infoDescY};\r\n\t\t\t\tsize = 756, 66;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = TopLeft;\r\n\t\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\t\tforeground_colour = rgb( 192, 208, 224 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("Right-click a slot or Shift+RMB an orb in your inventory.", "右键槽位或在背包中按 Shift+右键存入通货。"))}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_7;\r\n\t\t\tsize = 10, 8;\r\n\t\tend\r\n");

        // Footer buttons
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_footer;\r\n\t\t\tsize = 780, 42;\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = prev_button;\r\n\t\t\t\tlocation = 0, 1;\r\n\t\t\t\tsize = {prevW}, 40;\r\n\t\t\t\ttext = \"{EscapeUiString(L("Prev", "上一页"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = page_label;\r\n\t\t\t\tlocation = {pageX}, 1;\r\n\t\t\t\tsize = {pageW}, 40;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = {pageFont};\r\n\t\t\t\tforeground_colour = rgb( 212, 198, 168 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{pageText}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = next_button;\r\n\t\t\t\tlocation = {nextX}, 1;\r\n\t\t\t\tsize = {nextW}, 40;\r\n\t\t\t\ttext = \"{EscapeUiString(L("Next", "下一页"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = deposit_button;\r\n\t\t\t\tlocation = {depX}, 1;\r\n\t\t\t\tsize = {depW}, 40;\r\n\t\t\t\ttext = \"{EscapeUiString(L("Deposit All", "全部存入"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Button\r\n\t\t\t\tid = refresh_button;\r\n\t\t\t\tlocation = {refX}, 1;\r\n\t\t\t\tsize = {refW}, 40;\r\n\t\t\t\ttext = \"{EscapeUiString(L("Sync", "刷新"))}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_sp_8;\r\n\t\t\tsize = 10, 6;\r\n\t\tend\r\n");

        // Controls hint bar cleanly below footer (generous 34px spacing between lines)
        sb.Append("\t\tbegin Frame\r\n\t\t\tid = ec_controls_bar;\r\n\t\t\tsize = 780, 74;\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = info_hint_1;\r\n\t\t\t\tlocation = 0, 4;\r\n\t\t\t\tsize = 780, 30;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = {hintFont};\r\n\t\t\t\tforeground_colour = rgb( 150, 208, 162 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("LMB: Take 1   |   Shift+LMB: Take 10   |   Ctrl+LMB: Take 20", "左键: 取出1个 | Shift+左键: 取出10个 | Ctrl+左键: 取出20个"))}\";\r\n\t\t\tend\r\n");
        sb.Append($"\t\t\tbegin Label\r\n\t\t\t\tid = info_hint_2;\r\n\t\t\t\tlocation = 0, 38;\r\n\t\t\t\tsize = 780, 30;\r\n\t\t\t\tauto_size = false;\r\n\t\t\t\ttext_align = MiddleCentre;\r\n\t\t\t\tfont = {hintFont};\r\n\t\t\t\tforeground_colour = rgb( 150, 208, 162 );\r\n\t\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\t\ttext = \"{EscapeUiString(L("RMB: Deposit Stack   |   Shift+RMB: Deposit All (Slot / Inv)", "右键: 存入一组 | Shift+右键: 全部存入（槽位/背包）"))}\";\r\n\t\t\tend\r\n");
        sb.Append("\t\tend\r\n");

        sb.Append("\t\tend\r\n");
        sb.Append("end\r\n");
        return sb.ToString();
    }

    static string BuildGridUi(List<DisplaySlot> pageSlots)
    {
        var sb = new StringBuilder(12288);
        sb.Append("// Expanded Currencies dynamic slot grid\r\n");
        sb.Append("<DEFINITIONS>\r\n\r\n");
        sb.Append("begin Frame\r\n");
        sb.Append("\tid = ec_grid_p__SEQ__;\r\n");
        sb.Append("\tsize = 780, 472;\r\n");
        sb.Append("\tvisible = true;\r\n");
        sb.Append("\tmouse_enabled = false;\r\n");
        sb.Append("\tpropagate_properties = false;\r\n");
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

            sb.Append($"\tbegin Frame\r\n\t\tid = cell_{i};\r\n\t\tlocation = {x}, {y};\r\n\t\tsize = 84, 84;\r\n\t\tbackground_colour = {bgArgb};\r\n\t\tpixel_border_colour = {borderRgb};\r\n");
            sb.Append($"\t\tbegin Picture\r\n\t\t\tid = icon_{i};\r\n\t\t\tsource_texture = \"{iconPath}\";\r\n\t\t\tlocation = 3, 3;\r\n\t\t\tsize = 78, 78;\r\n\t\tend\r\n");
            sb.Append($"\t\tbegin Label\r\n\t\t\tid = cnt_{i};\r\n\t\t\tlocation = 2, 56;\r\n\t\t\tsize = 78, 26;\r\n\t\t\tauto_size = false;\r\n\t\t\ttext_align = MiddleRight;\r\n\t\t\tfont = Fonts.SmallNormal;\r\n\t\t\tforeground_colour = rgb( 255, 232, 160 );\r\n\t\t\toutline_colour = rgb( 0, 0, 0 );\r\n\t\t\ttext = \"{cnt}\";\r\n\t\tend\r\n");
            sb.Append("\tend\r\n");
        }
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
                all.Add(MakeDisplaySlot(s, c));
            }
            for (int i = 0; i < _extraSlots.Count; i++)
            {
                var s = _extraSlots[i];
                if (s is null || string.IsNullOrWhiteSpace(s.Id)) continue;
                long c = _countsById.GetValueOrDefault(s.Id);
                if (c > 0)
                    all.Add(MakeDisplaySlot(s, c));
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
        sigBuilder.Append(_page).Append('|');
        for (int i = 0; i < pageCount; i++)
        {
            var s = _filteredScratch[start + i];
            pageList.Add(s);
            sigBuilder.Append(s.Id).Append(s.Count > 0 ? '+' : '-').Append(';');
        }
        string sig = sigBuilder.ToString();

        // Mount outer shell ONCE when opened; never destroy/recreate it while typing or filtering.
        if (_panelWindow is not { IsOpen: true })
        {
            string shellUi = BuildPanelShellUi(all.Count, storedKinds, totalUnits, totalPages, _filteredScratch.Count);
            if (!MountPanelShell(shellUi, screenWidth, stashRect))
            {
                _panelFailed = true;
                _showPanel = false;
                return;
            }
        }

        // Update static shell labels & filter button states in place (zero flicker, preserves search focus).
        if (_summaryLabel is not null)
        {
            string sum = SummaryText(all.Count, storedKinds, totalUnits);
            if (_summaryLabel.Text != sum) _summaryLabel.Text = sum;
        }
        if (_pageLabel is not null)
        {
            string pt = L(
                $"Page {_page + 1} of {totalPages} ({_filteredScratch.Count})",
                $"第 {_page + 1} / {totalPages} 页（共 {_filteredScratch.Count} 项）");
            if (_pageLabel.Text != pt) _pageLabel.Text = pt;
        }
        if (_heldBtn is not null)
        {
            string ht = L(
                _heldOnly ? "Held: On" : "Held: Off",
                _heldOnly ? "仅看持有：开" : "仅看持有：关");
            if (_heldBtn.Text != ht) _heldBtn.Text = ht;
        }
        for (int i = 0; i < Categories.Length; i++)
        {
            if (_catBtns[i] is { } cb)
            {
                string cat = CategoryDisplay(i);
                string lbl = i == _categoryIndex ? $"[{cat}]" : cat;
                if (cb.Text != lbl) cb.Text = lbl;
            }
        }
        UpdateSearchDisplay();

        // Only rebuild the inner 40-slot child grid window when the page's visible icons/borders change.
        bool needGridRebuild = _gridWindow is not { IsOpen: true }
            || !string.Equals(_layoutSig, sig, StringComparison.Ordinal);

        if (needGridRebuild)
        {
            string gridUi = BuildGridUi(pageList);
            if (!MountGrid(gridUi, pageList, sig))
            {
                _panelFailed = true;
                _showPanel = false;
            }
            return;
        }

        // Fast in-place count update (zero window rebuild, zero flicker).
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
            var w = _ctx.Game.Ui.CreateWindowInto(hud, FreshPanel(virtualPath, text, seq, ref _panelFileReg), $"{windowIdPrefix}_p{seq}");
            if (w.NativeHandle == 0)
            {
                try { w.Close(); } catch (Exception) { }
                ReplaceReg(ref _panelFileReg, null);
                MarkUiFailed($"the game did not create {windowIdPrefix}");
                return null;
            }
            parentHandle = hud.NativeHandle;
            return w;
        }
        catch (Exception e)
        {
            ReplaceReg(ref _panelFileReg, null);
            MarkUiFailed($"{windowIdPrefix} failed: {e.Message}");
            return null;
        }
    }

    bool MountPanelShell(string uiText, float screenWidth, UiRect stashRect)
    {
        var w = LoadIntoHud(PanelUiPath, uiText, "ec_panel", out _panelParentHandle);
        if (w is null) return false;

        _panelWindow = w;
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
            closeBtn.Clicked += () => { _showPanel = false; _searchFocused = false; _dirty = true; };

        if (w.Find<IButton>("deposit_button") is { } depBtn)
            depBtn.Clicked += () => SendAction(new ExpandedActionRequest("deposit"));

        if (w.Find<IButton>("refresh_button") is { } refBtn)
            refBtn.Clicked += () =>
            {
                _refreshLocalization = _dirty = true;
                RequestSync(forceCatalog: true);
            };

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

        _heldBtn = w.Find<IButton>("held_button");
        if (_heldBtn is not null)
        {
            _heldBtn.Clicked += () =>
            {
                _heldOnly = !_heldOnly;
                _page = 0;
                _renderDirty = true;
                _dirty = true;
            };
        }

        _searchBoxControl = w.Find("search_box");
        _searchLabel = w.Find<ILabel>("search_text");

        if (w.Find<IButton>("clear_button") is { } clearBtn)
        {
            clearBtn.Clicked += () =>
            {
                _searchDirty = false;
                _searchPending = "";
                _search = "";
                UpdateSearchDisplay();
                _page = 0;
                _renderDirty = true;
                _dirty = true;
            };
        }

        for (int i = 0; i < Categories.Length; i++)
        {
            int idx = i;
            var cb = w.Find<IButton>($"cat_{i}");
            _catBtns[i] = cb;
            if (cb is not null)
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

    bool MountGrid(string gridUi, List<DisplaySlot> pageList, string layoutSig)
    {
        if (_ctx is null || _gridHost is not { NativeHandle: not 0 }) return false;

        CloseGrid();

        try
        {
            int seq = ++_panelSeq;
            var w = _ctx.Game.Ui.CreateWindowInto(_gridHost, FreshPanel(GridUiPath, gridUi, seq, ref _gridFileReg), $"ec_grid_p{seq}");
            if (w.NativeHandle == 0)
            {
                try { w.Close(); } catch (Exception) { }
                ReplaceReg(ref _gridFileReg, null);
                MarkUiFailed("the game did not create ec_grid");
                return false;
            }

            _gridWindow = w;
            _layoutSig = layoutSig;
            _pageSlotCount = pageList.Count;
            _hoverCell = -1;
            _cellRectsValid = false;
            _rectSettleTicks = 4;

            w.Closed += () =>
            {
                if (ReferenceEquals(_gridWindow, w))
                {
                    _gridWindow = null;
                    _layoutSig = "";
                    ReplaceReg(ref _gridFileReg, null);
                }
            };

            for (int i = 0; i < pageList.Count; i++)
            {
                _pageSlots[i] = pageList[i];
                _cellControls[i] = w.Find($"cell_{i}");
                _cellCounts[i] = w.Find<ILabel>($"cnt_{i}");
                _renderedCounts[i] = FormatCount(pageList[i].Count);
            }

            RefreshGridAndCellRects();
            return true;
        }
        catch (Exception e)
        {
            MarkUiFailed($"ec_grid failed: {e.Message}");
            return false;
        }
    }
}
