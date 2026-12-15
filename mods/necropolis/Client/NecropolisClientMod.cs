using System.Diagnostics;
using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace Necropolis.Client;

/// <summary>
/// LECE 1.6.0 client-side 2D UI for Necropolis Morgue &amp; Coffin Locker.
/// </summary>
public sealed class NecropolisClientMod : IClientMod
{
    const int GridWidth = 14;
    const int GridHeight = 7;
    const int GraveCount = 64;

    static readonly string[] Layout =
    [
        "###.##..##.###",
        "###.######.###",
        "..#.######.#..",
        "###..####..###",
        "###.######.###",
        ".##.######.##.",
        "......##......",
    ];

    static readonly string[] CorpseFilters = ["All", "Undead", "Beast", "Demon", "Construct", "Humanoid", "Eldritch"];
    static readonly string[] BaseTagFilters =
    [
        "All", "Life", "Mana", "Speed", "Crit", "Fire", "Cold", "Lightning", "Chaos", "Physical", "Defence"
    ];
    static readonly string[] ModTypeFilters = ["All", "More", "Tier Rating", "Scarcer"];
    static readonly string[] ExtraTagFilters =
    [
        "Resistance", "Attribute", "Gem", "Caster", "Attack", "Minion", "Elemental"
    ];
    static readonly string[] GlobalCraftFilters =
    [
        "Mirror", "Fracture", "Split", "Copy", "Unique", "Quality", "Explicit", "Adjacent", "Base"
    ];

    // Path of Exile palette (ABGR packed)
    static readonly uint PoeWindowBg = OverlayColors.Rgba(14, 13, 17, 248);
    static readonly uint PoeChildBg = OverlayColors.Rgba(19, 18, 24, 240);
    static readonly uint PoePopupBg = OverlayColors.Rgba(17, 16, 22, 250);
    static readonly uint PoeBorder = OverlayColors.Rgba(128, 96, 52, 220);
    static readonly uint PoeTitleBg = OverlayColors.Rgba(34, 25, 18, 255);
    static readonly uint PoeTitleActive = OverlayColors.Rgba(52, 37, 22, 255);
    static readonly uint PoeFrameBg = OverlayColors.Rgba(28, 25, 32, 255);
    static readonly uint PoeFrameHover = OverlayColors.Rgba(44, 38, 48, 255);
    static readonly uint PoeFrameActive = OverlayColors.Rgba(58, 48, 34, 255);
    static readonly uint PoeButton = OverlayColors.Rgba(62, 46, 28, 245);
    static readonly uint PoeButtonHover = OverlayColors.Rgba(92, 68, 38, 255);
    static readonly uint PoeButtonActive = OverlayColors.Rgba(118, 86, 44, 255);
    static readonly uint PoeHeader = OverlayColors.Rgba(58, 44, 26, 230);
    static readonly uint PoeHeaderHover = OverlayColors.Rgba(86, 64, 34, 240);
    static readonly uint PoeHeaderActive = OverlayColors.Rgba(110, 82, 42, 255);
    static readonly uint PoeSeparator = OverlayColors.Rgba(96, 72, 40, 200);
    static readonly uint PoeScrollBg = OverlayColors.Rgba(16, 15, 20, 230);
    static readonly uint PoeScrollGrab = OverlayColors.Rgba(92, 70, 42, 230);
    static readonly uint PoeScrollGrabHover = OverlayColors.Rgba(128, 96, 54, 255);
    const uint ChipTextWhite = 0xFFF2F4F8u;
    static readonly uint LevelMutedGray = OverlayColors.Rgba(154, 158, 166);
    static readonly uint SimHeaderColor = OverlayColors.Rgba(138, 202, 238);
    static readonly uint SimMoreLikelyColor = OverlayColors.Rgba(156, 224, 168);
    static readonly uint SimLessLikelyColor = OverlayColors.Rgba(232, 146, 152);
    static readonly uint SimBaseTextColor = OverlayColors.Rgba(205, 209, 216);
    static readonly uint SimTooltipBg = OverlayColors.Rgba(14, 14, 18, 255);
    static readonly uint PoeGoldText = OverlayColors.Rgba(226, 188, 114);
    static readonly uint PoeCraftBtn = OverlayColors.Rgba(46, 98, 52, 255);
    static readonly uint PoeCraftBtnHover = OverlayColors.Rgba(62, 126, 68, 255);
    static readonly uint PoeEstimateBtn = OverlayColors.Rgba(62, 66, 74, 255);
    static readonly uint PoeEstimateBtnHover = OverlayColors.Rgba(78, 83, 93, 255);

    sealed record GraveSlot(int SlotId, int X, int Y, List<int> AdjacentSlotIds);

    static readonly GraveSlot[] Slots;
    static readonly List<(int A, int B)> Edges;

    static NecropolisClientMod()
    {
        var coordToSlot = new Dictionary<(int X, int Y), int>(GraveCount);
        var coords = new List<(int X, int Y)>(GraveCount);
        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                if (Layout[y][x] == '#')
                {
                    coordToSlot[(x, y)] = coords.Count;
                    coords.Add((x, y));
                }
            }
        }

        Slots = new GraveSlot[coords.Count];
        Edges = new List<(int A, int B)>();
        Span<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        for (int i = 0; i < coords.Count; i++)
        {
            var (x, y) = coords[i];
            var adj = new List<int>(4);
            foreach (var (dx, dy) in dirs)
            {
                if (coordToSlot.TryGetValue((x + dx, y + dy), out int nb))
                {
                    adj.Add(nb);
                    if (i < nb)
                        Edges.Add((i, nb));
                }
            }
            Slots[i] = new GraveSlot(i, x, y, adj);
        }
    }

    IClientContext? _ctx;
    bool _unloading;
    bool _open;
    int _activeTab; // 0 = Morgue Craft (default), 1 = Coffin Locker
    bool _hideoutWidgetDismissed;
    bool _moreFiltersExpanded;

    readonly object _stateLock = new();
    MorgueStateSyncMsg _state = new([], [], null, [], "Auto", ["Auto"]);

    readonly object _toastLock = new();
    readonly List<(CoffinToastMsg Msg, long CreatedTicks)> _coffinToasts = [];
    readonly List<(CoffinToastMsg Msg, double Elapsed)> _activeToastsScratch = new(4);
    readonly List<string> _dragBonusSourcesScratch = [];

    string _searchQuery = string.Empty;
    int _corpseFilterIndex;
    int _baseTagFilterIndex;
    int _modTypeFilterIndex;
    string _moreFilterTag = "All";
    long _selectedLockerId;
    CoffinStackKey? _selectedStackKey;
    readonly HashSet<long> _selectedLockerIds = [];
    int _hoveredSlotId = -1;
    int _selectedArchetypeIndex;
    string? _lastStatus;

    // Quick Deposit (Paint) & Drag-and-Drop state
    MorgueLockerItemDto? _draggingLockerItem;
    bool _isPaintingGraves;
    bool _isLmbDown;
    bool _wasLmbDown;
    bool _suppressDragDropUntilLmbUp;
    long _suppressEscapeUntilTicks;
    int _mouseX;
    int _mouseY;
    readonly HashSet<int> _paintedSlotsThisDrag = [];
    readonly HashSet<long> _paintedLockerIdsThisDrag = [];
    readonly HashSet<int> _dragHighlightSlots = [];

    readonly record struct WindowRect(float X, float Y, float W, float H)
    {
        public bool Contains(int px, int py) =>
            W > 0f && H > 0f && px >= X && px <= X + W && py >= Y && py <= Y + H;
    }

    WindowRect _morgueRect;
    WindowRect _widgetRect;
    WindowRect _autoDeleteFilterRect;
    WindowRect _deleteWindowRect;

    bool _showAutoDeleteFilterWindow;
    readonly HashSet<string> _autoDeleteRulesDraft = new(StringComparer.OrdinalIgnoreCase);
    int _autoDeleteMinLevelDraft;
    string _cachedAutoDeleteMinLevelLabel = "Auto-delete below iLvl: Off (all levels kept)";
    string _autoDeleteSearch = string.Empty;
    bool _hasPendingAutoDeleteSync;
    long _autoDeleteSyncDueTicks;

    bool _showDeleteCoffinsWindow;
    bool _confirmBeforeDelete = true;
    readonly HashSet<string> _deleteFilterRules = new(StringComparer.OrdinalIgnoreCase);
    string _deleteSearch = string.Empty;
    readonly HashSet<string> _expandedFilterGroups = new(StringComparer.OrdinalIgnoreCase);
    int _cachedDeleteMatchCount;
    bool _deleteMatchCountDirty = true;

    readonly record struct CoffinStackKey(int CorpseLevel, string CorpseType, string ModId, string ModText);

    sealed class CachedCoffinStack
    {
        public required CoffinStackKey Key { get; init; }
        public required string StackId { get; init; }
        public required List<MorgueLockerItemDto> Items { get; init; }
        public required CorpseKind CorpseKind { get; init; }
        public required TagKind TagKind { get; init; }
        public required uint TagColor { get; init; }
        public required uint PastelTagColor { get; init; }
        public required uint TypeColor { get; init; }
        public required string SidebarCanvasId { get; init; }
        public string SidebarCountText { get; set; } = "";
        public required string SidebarLevelText { get; init; }
        public required string SidebarTypeText { get; init; }
        public required string SidebarModText { get; init; }
        public required string GridHeaderLeft { get; init; }
        public required string GridCatText { get; init; }
        public required string GridCellId { get; init; }
        public required string GridTooltipId { get; init; }
        public required string GridTruncatedSummary { get; init; }
        public required string GridTagLabel { get; init; }
        public required uint GridTagChipBg { get; init; }
        public required uint GridTagChipBorder { get; init; }
        public MorgueLockerItemDto Representative => Items[0];
        public int Count => Items.Count;
    }

    readonly record struct ActiveModLine(string Prefix, string? TagWord, string Suffix, string? MutedSuffix, uint BaseColor, uint TagColor);
    readonly record struct ActiveTagWeightLine(string Tag, TagKind Kind, string TagTitle, string RestLabel, uint BaseColor, uint TagPastelColor);
    readonly record struct SimOddsLine(
        string CanvasId,
        string PctText,
        string MidText,
        string TagWord,
        string TailText,
        uint PctColor,
        uint TagColor,
        string Tooltip1Plus,
        string Tooltip2Plus,
        string Tooltip3Plus);

    readonly Dictionary<int, MorgueGraveDto> _cachedBuriedMap = new(64);
    readonly HashSet<int> _cachedBufferSet = [];
    readonly List<ActiveModLine> _cachedActiveMods = [];
    readonly List<ActiveTagWeightLine> _cachedActiveTagWeights = [];
    string _cachedGlobalTierHintText = "Tier Rating: +0 (all tiers possible)";

    bool _simInFlight;
    long _simInFlightSinceTicks;
    bool _simStale;
    long _lastSimSignature;
    MorgueSimulationDto? _cachedSimulation;
    string _cachedSimMetaSummary = string.Empty;
    readonly List<SimOddsLine> _cachedSimMoreLikely = [];
    readonly List<SimOddsLine> _cachedSimLessLikely = [];
    enum LockerSortMode
    {
        Default = 0,
        Stack = 1,
        Level = 2,
    }

    LockerSortMode _sortMode = LockerSortMode.Default;
    bool _sortDescending = true;

    readonly List<CachedCoffinStack> _cachedStacks = [];
    readonly HashSet<string> _expandedStackKeys = new(StringComparer.Ordinal);
    List<MorgueLockerItemDto>? _cachedCoffinsRef;
    bool _lockerCacheDirty = true;
    int _cachedCorpseFilter = -1;
    int _cachedBaseTagFilter = -1;
    int _cachedModTypeFilter = -1;
    string _cachedMoreFilter = string.Empty;
    string _cachedSearch = string.Empty;
    int _cachedMaxModChars = -1;
    int _cachedMaxSidebarChars = -1;
    LockerSortMode _cachedSortMode = (LockerSortMode)(-1);
    bool _cachedSortDescending;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;

        context.TrackDisposable(context.Net.OnGameThread<MorgueOpenMsg>(msg =>
        {
            _open = msg.Open;
            if (!string.IsNullOrWhiteSpace(msg.Mode))
                _activeTab = msg.Mode.Equals("stash", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (_open)
                RequestState();
            else
                ResetDragAndPaintState();
        }, NecropolisProtocol.MsgOpenMorgue));

        context.TrackDisposable(context.Net.OnGameThread<CoffinToastMsg>(msg =>
        {
            float dur;
            bool autoCollect;
            lock (_stateLock)
            {
                dur = _state.ToastDurationSec;
                autoCollect = _state.AutoCollectEnabled;
            }
            if (!autoCollect || dur <= 0.01f)
                return;

            lock (_toastLock)
            {
                _coffinToasts.Add((msg, Stopwatch.GetTimestamp()));
                if (_coffinToasts.Count > 4)
                    _coffinToasts.RemoveAt(0);
            }
        }, NecropolisProtocol.MsgCoffinToast));

        context.TrackDisposable(context.Net.OnGameThread<MorgueStateSyncMsg>(msg =>
        {
            lock (_stateLock)
            {
                _state = msg;
                _selectedArchetypeIndex = Math.Max(0, msg.AvailableArchetypes.FindIndex(
                    a => a.Equals(msg.SelectedArchetype, StringComparison.OrdinalIgnoreCase)));
                if (_selectedLockerId != 0)
                {
                    var currentSel = msg.LockerCoffins.FirstOrDefault(c => c.Id == _selectedLockerId);
                    if (currentSel is not null)
                    {
                        _selectedStackKey = new CoffinStackKey(
                            currentSel.CorpseLevel, currentSel.CorpseType, currentSel.ModId, currentSel.ModText);
                    }
                    else if (_selectedStackKey is { } sk)
                    {
                        var nextInStack = msg.LockerCoffins.FirstOrDefault(c =>
                            c.CorpseLevel == sk.CorpseLevel &&
                            string.Equals(c.CorpseType, sk.CorpseType, StringComparison.Ordinal) &&
                            string.Equals(c.ModId, sk.ModId, StringComparison.Ordinal) &&
                            string.Equals(c.ModText, sk.ModText, StringComparison.Ordinal));
                        if (nextInStack is not null)
                        {
                            _selectedLockerId = nextInStack.Id;
                        }
                        else
                        {
                            _selectedLockerId = 0;
                            _selectedStackKey = null;
                        }
                    }
                    else
                    {
                        _selectedLockerId = 0;
                    }
                }
                if (_selectedLockerIds.Count > 0)
                {
                    var valid = msg.LockerCoffins.Select(c => c.Id).ToHashSet();
                    _selectedLockerIds.IntersectWith(valid);
                }
                if (_selectedStackKey is { } activeSk && (_selectedLockerIds.Count > 0 || _selectedLockerId != 0 || _isPaintingGraves))
                {
                    bool anyInStack = false;
                    foreach (var c in msg.LockerCoffins)
                    {
                        if (c.CorpseLevel == activeSk.CorpseLevel &&
                            string.Equals(c.CorpseType, activeSk.CorpseType, StringComparison.Ordinal) &&
                            string.Equals(c.ModId, activeSk.ModId, StringComparison.Ordinal) &&
                            string.Equals(c.ModText, activeSk.ModText, StringComparison.Ordinal))
                        {
                            anyInStack = true;
                            if (!_paintedLockerIdsThisDrag.Contains(c.Id))
                                _selectedLockerIds.Add(c.Id);
                        }
                    }
                    if (!anyInStack)
                    {
                        _selectedLockerId = 0;
                        _selectedStackKey = null;
                    }
                }
                if (!_showAutoDeleteFilterWindow && !_hasPendingAutoDeleteSync)
                {
                    _autoDeleteRulesDraft.Clear();
                    if (msg.AutoDeleteRules is { Count: > 0 })
                    {
                        foreach (string r in msg.AutoDeleteRules)
                            _autoDeleteRulesDraft.Add(r);
                    }
                    UpdateAutoDeleteMinLevelDraft(msg.AutoDeleteMinItemLevel);
                }
                RebuildStateCaches(msg);
            }
            if (!string.IsNullOrWhiteSpace(msg.StatusToast))
            {
                _lastStatus = msg.StatusToast;
                try { context.Game.Toasts.Show("Necropolis", msg.StatusToast, ToastSeverity.Info, TimeSpan.FromSeconds(3.5)); }
                catch { }
            }
        }, NecropolisProtocol.MsgMorgueState));

        context.TrackDisposable(context.Game.Overlay.RegisterTab(
            new OverlayTabDescriptor(
                Id: "necropolis.morgue_tab",
                Label: "Necropolis Morgue",
                Group: "MODS",
                Order: 55,
                Summary: "Coffin Locker, 64-grave Morgue map, live craft preview, and Reward Tray.",
                OwnerModId: "necropolis"),
            DrawHubTab));

        context.TrackDisposable(context.Game.Overlay.RegisterRenderer(
            "necropolis.morgue_window",
            DrawMorgueWindow,
            priority: 30,
            drawWhenHidden: true));

        context.TrackDisposable(context.Game.Overlay.RegisterRenderer(
            "necropolis.hideout_widget",
            DrawHideoutWidget,
            priority: 25,
            drawWhenHidden: true));

        context.TrackDisposable(context.Game.Overlay.RegisterRenderer(
            "necropolis.coffin_toast",
            DrawCoffinToast,
            priority: 35,
            drawWhenHidden: true));

        context.TrackDisposable(context.Game.Overlay.RegisterRenderer(
            "necropolis.auto_delete_filter",
            DrawAutoDeleteFilterWindow,
            priority: 32,
            drawWhenHidden: true));

        context.TrackDisposable(context.Game.Overlay.RegisterRenderer(
            "necropolis.delete_coffins",
            DrawDeleteCoffinsWindow,
            priority: 32,
            drawWhenHidden: true));

        context.TrackDisposable(context.Game.Input.OnMouse(
            OnMouseBlockClickThrough,
            priority: 100,
            allowWhenTextInputFocused: true));

        context.TrackDisposable(context.Game.Input.OnKey(
            OnKeyCloseMorgue,
            priority: -10,
            allowWhenTextInputFocused: true));

        context.Net.HandshakeCompleted += OnHandshakeCompleted;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        context.Game.Screens.ScreenChanged += OnScreenChanged;
        context.Game.Overlay.ShortcutPressed += OnOverlayShortcutPressed;
        if (context.Net.IsHandshakeComplete)
            RequestState();

        context.Logger.Info("Necropolis 2D Morgue Client UI loaded (Arimor / Hideout Widget / /necro_morgue).");
    }

    public void Unload()
    {
        _unloading = true;
        _open = false;
        _suppressEscapeUntilTicks = 0;
        ResetDragAndPaintState();
        _showAutoDeleteFilterWindow = false;
        _showDeleteCoffinsWindow = false;
        _morgueRect = default;
        _widgetRect = default;
        _autoDeleteFilterRect = default;
        _deleteWindowRect = default;
        lock (_toastLock) _coffinToasts.Clear();
        _activeToastsScratch.Clear();
        _dragBonusSourcesScratch.Clear();
        _cachedStacks.Clear();
        _cachedBuriedMap.Clear();
        _cachedBufferSet.Clear();
        _cachedActiveMods.Clear();
        _cachedActiveTagWeights.Clear();
        _cachedSimMoreLikely.Clear();
        _cachedSimLessLikely.Clear();
        _cachedSimulation = null;
        _cachedSimMetaSummary = string.Empty;
        _simInFlight = false;
        _simStale = false;
        _lastSimSignature = 0;
        _expandedStackKeys.Clear();
        _selectedLockerIds.Clear();
        _cachedCoffinsRef = null;
        if (_ctx is { } ctx)
        {
            ctx.Net.HandshakeCompleted -= OnHandshakeCompleted;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
            ctx.Game.Overlay.ShortcutPressed -= OnOverlayShortcutPressed;
        }
        _ctx = null;
    }

    void OnHandshakeCompleted(LocalExile.Client.Sdk.Protocol.ServerHandshake _)
    {
        _simInFlight = false;
        _simInFlightSinceTicks = 0;
        RequestState();
    }

    void OnAreaEntered(AreaEventArgs _)
    {
        // Local row IDs can be reused by the next account or league.
        _open = _showAutoDeleteFilterWindow = _showDeleteCoffinsWindow = false;
        _hasPendingAutoDeleteSync = false;
        _selectedLockerIds.Clear();
        _selectedLockerId = 0;
        _selectedStackKey = null;
        _deleteFilterRules.Clear();
        _autoDeleteRulesDraft.Clear();
        ResetDragAndPaintState();
        lock (_toastLock) _coffinToasts.Clear();
        lock (_stateLock)
            _state = new([], [], null, [], "Auto", ["Auto"]);
        RequestState();
    }

    void OnScreenChanged(ScreenChangedEventArgs args)
    {
        if (_unloading || args.Panel is not (GamePanel.Stash or GamePanel.Inventory))
            return;
        if (_open)
            RequestState();
    }

    void OnMouseBlockClickThrough(MouseEventArgs e)
    {
        _mouseX = e.X;
        _mouseY = e.Y;
        if (e.Button == MouseButton.Left)
        {
            if (e.Kind == InputEventKind.Down) _isLmbDown = true;
            else if (e.Kind == InputEventKind.Up) _isLmbDown = false;
        }

        if (_unloading || e.Handled || _ctx is null || !_ctx.Game.Screens.IsInGame)
            return;

        if (e.Kind is not (InputEventKind.Down or InputEventKind.Up or InputEventKind.Wheel))
            return;

        bool overOurUi = (_open && _morgueRect.Contains(e.X, e.Y))
            || _widgetRect.Contains(e.X, e.Y)
            || (_showAutoDeleteFilterWindow && _autoDeleteFilterRect.Contains(e.X, e.Y))
            || (_showDeleteCoffinsWindow && _deleteWindowRect.Contains(e.X, e.Y))
            || ((_open || _showAutoDeleteFilterWindow || _showDeleteCoffinsWindow) && _ctx.Game.Overlay.GetState().WantCaptureMouse);

        if (overOurUi)
            e.Handled = true;
    }

    void OnOverlayShortcutPressed(OverlayShortcut shortcut)
    {
        if (_unloading || shortcut != OverlayShortcut.Escape || _ctx is null || !_ctx.Game.Screens.IsInGame)
            return;

        CloseAllWindowsFromEscape();
    }

    void OnKeyCloseMorgue(KeyEventArgs e)
    {
        const int VkEscape = 0x1B;
        if (_unloading || e.Handled || _ctx is null || !_ctx.Game.Screens.IsInGame)
            return;
        if (!e.IsDown || e.VirtualKey != VkEscape)
            return;

        if (CloseAllWindowsFromEscape() || Stopwatch.GetTimestamp() < _suppressEscapeUntilTicks)
            e.Handled = true;
    }

    bool CloseAllWindowsFromEscape()
    {
        bool anyOpen = _open || _showAutoDeleteFilterWindow || _showDeleteCoffinsWindow;
        if (!anyOpen)
            return false;

        if (_draggingLockerItem is not null || _isPaintingGraves || _isLmbDown)
            _suppressDragDropUntilLmbUp = true;

        _open = false;
        _showAutoDeleteFilterWindow = false;
        _showDeleteCoffinsWindow = false;
        _suppressEscapeUntilTicks = Stopwatch.GetTimestamp() + (long)(0.30 * Stopwatch.Frequency);
        FlushPendingAutoDeleteSync();
        ResetDragAndPaintState();
        return true;
    }

    void RequestState(string? archetypeOverride = null)
    {
        try
        {
            if (_ctx?.Net.IsHandshakeComplete == true)
                _ctx.Net.Send(new MorgueRequestStateMsg(archetypeOverride), NecropolisProtocol.MsgRequestState);
        }
        catch { }
    }

    void SendAction<T>(T msg, string msgType)
    {
        try { _ctx?.Net.Send(msg, msgType); }
        catch { }
    }

    void DrawHubTab(IOverlayDraw ui)
    {
        MorgueStateSyncMsg snap;
        lock (_stateLock) snap = _state;

        ui.TextColored(PoeGoldText, "Necropolis Morgue & Coffin Locker");
        ui.Separator();
        ui.Text($"Locker: {snap.LockerCoffins.Count} coffin(s) | Buried: {snap.BuriedGraves.Count}/64 | Reward Tray: {snap.RewardTray.Count} item(s)");
        ui.Spacing();
        if (ui.Button(_open ? "Close Morgue Window" : "Open Craft Menu", 210f, 34f))
        {
            if (_open)
                _open = false;
            else
            {
                _activeTab = 0;
                _open = true;
                RequestState();
            }
        }
        ui.SameLine();
        if (ui.Button("Open Coffin Locker", 170f, 34f))
        {
            _activeTab = 1;
            _open = true;
            RequestState();
        }
        ui.SameLine();
        if (ui.Button("Refresh State", 120f, 34f))
            RequestState();
    }

    static int PushPoeTheme(IOverlayDraw ui)
    {
        ui.PushStyleColor(OverlayStyleColor.WindowBg, PoeWindowBg);
        ui.PushStyleColor(OverlayStyleColor.ChildBg, PoeChildBg);
        ui.PushStyleColor(OverlayStyleColor.PopupBg, PoePopupBg);
        ui.PushStyleColor(OverlayStyleColor.Border, PoeBorder);
        ui.PushStyleColor(OverlayStyleColor.TitleBg, PoeTitleBg);
        ui.PushStyleColor(OverlayStyleColor.TitleBgActive, PoeTitleActive);
        ui.PushStyleColor(OverlayStyleColor.FrameBg, PoeFrameBg);
        ui.PushStyleColor(OverlayStyleColor.FrameBgHovered, PoeFrameHover);
        ui.PushStyleColor(OverlayStyleColor.FrameBgActive, PoeFrameActive);
        ui.PushStyleColor(OverlayStyleColor.Button, PoeButton);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, PoeButtonHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, PoeButtonActive);
        ui.PushStyleColor(OverlayStyleColor.Header, PoeHeader);
        ui.PushStyleColor(OverlayStyleColor.HeaderHovered, PoeHeaderHover);
        ui.PushStyleColor(OverlayStyleColor.HeaderActive, PoeHeaderActive);
        ui.PushStyleColor(OverlayStyleColor.Separator, PoeSeparator);
        ui.PushStyleColor(OverlayStyleColor.ScrollbarBg, PoeScrollBg);
        ui.PushStyleColor(OverlayStyleColor.ScrollbarGrab, PoeScrollGrab);
        ui.PushStyleColor(OverlayStyleColor.ScrollbarGrabHovered, PoeScrollGrabHover);
        ui.PushStyleColor(OverlayStyleColor.Tab, OverlayColors.Rgba(30, 25, 22, 245));
        ui.PushStyleColor(OverlayStyleColor.TabHovered, OverlayColors.Rgba(88, 66, 36, 255));
        ui.PushStyleColor(OverlayStyleColor.TabSelected, OverlayColors.Rgba(68, 50, 28, 255));
        ui.PushStyleColor(OverlayStyleColor.TabSelectedOverline, PoeGoldText);
        ui.PushStyleColor(OverlayStyleColor.TabDimmed, OverlayColors.Rgba(22, 19, 18, 235));
        ui.PushStyleColor(OverlayStyleColor.TabDimmedSelected, OverlayColors.Rgba(52, 39, 24, 245));
        ui.PushStyleColor(OverlayStyleColor.TabDimmedSelectedOverline, PoeBorder);

        ui.PushStyleVar(OverlayStyleVar.WindowRounding, 4f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 1.5f);
        ui.PushStyleVar(OverlayStyleVar.ChildRounding, 3f);
        ui.PushStyleVar(OverlayStyleVar.ChildBorderSize, 1.0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 2f);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1.0f);
        return 26;
    }

    void DrawHideoutWidget(IOverlayDraw ui)
    {
        if (_hideoutWidgetDismissed || _unloading || _open || _ctx is null || !_ctx.Game.Screens.IsInGame)
            return;

        MorgueStateSyncMsg snap;
        lock (_stateLock) snap = _state;

        // Strictly visible in Hideout only (when enabled in Waypoint); completely hidden on maps/acts.
        if (!snap.IsInHideout || !snap.ShowHideoutWidget)
        {
            _widgetRect = default;
            return;
        }

        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1280f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 720f;

        // Anchored left of Skill Bar and above XP Bar (bottom-right-center HUD).
        ui.SetNextWindowPos(dispW * 0.735f, dispH * 0.915f, OverlayCond.Always, pivotX: 1.0f, pivotY: 1.0f);
        ui.SetNextWindowBgAlpha(0.93f);

        int pushed = PushPoeTheme(ui);
        try
        {
            var flags = OverlayWindowFlags.NoTitleBar
                | OverlayWindowFlags.AlwaysAutoResize
                | OverlayWindowFlags.NoMove
                | OverlayWindowFlags.NoSavedSettings
                | OverlayWindowFlags.NoFocusOnAppearing
                | OverlayWindowFlags.NoNavFocus
                | OverlayWindowFlags.NoNavInputs;
            ui.BeginWindow("##necropolis_hideout_widget", flags);
            var wPos = ui.GetWindowPos();
            var wSize = ui.GetWindowSize();
            _widgetRect = new WindowRect(wPos.X, wPos.Y, wSize.X, wSize.Y);

            // Compact vector coffin icon button (direct click opens Morgue Craft tab)
            float btnW = snap.InventoryCoffinCount > 0 ? 66f : 36f;
            var canvas = ui.BeginCanvas("necro_hw_coffin", btnW, 30f, OverlayColors.Rgba(24, 20, 28, 240));
            uint borderCol = canvas.IsHovered ? PoeGoldText : PoeBorder;
            ui.CanvasRect(0f, 0f, btnW, 30f, borderCol, filled: false, thickness: 1.4f);

            uint coffinFill = snap.InventoryCoffinCount > 0
                ? OverlayColors.Rgba(72, 118, 64, 245)
                : OverlayColors.Rgba(64, 48, 30, 245);
            uint coffinStroke = PoeGoldText;
            ui.CanvasRect(13f, 6f, 23f, 24f, coffinFill, filled: true);
            ui.CanvasLine(14f, 5f, 22f, 5f, coffinStroke, 1.5f);
            ui.CanvasLine(22f, 5f, 25f, 11f, coffinStroke, 1.5f);
            ui.CanvasLine(25f, 11f, 22f, 25f, coffinStroke, 1.5f);
            ui.CanvasLine(22f, 25f, 14f, 25f, coffinStroke, 1.5f);
            ui.CanvasLine(14f, 25f, 11f, 11f, coffinStroke, 1.5f);
            ui.CanvasLine(11f, 11f, 14f, 5f, coffinStroke, 1.5f);
            ui.CanvasLine(18f, 9f, 18f, 21f, coffinStroke, 1.3f);
            ui.CanvasLine(14.5f, 13f, 21.5f, 13f, coffinStroke, 1.3f);

            if (snap.InventoryCoffinCount > 0)
                ui.CanvasText(31f, 8f, OverlayColors.Ok, $"({snap.InventoryCoffinCount})");

            ui.EndCanvas();

            if (canvas.IsHovered)
            {
                ui.BeginTooltip();
                ui.TextColored(PoeGoldText, "Necropolis - Coffin Locker & Morgue");
                ui.TextDisabled("Left-Click to Open Morgue Craft");
                ui.TextDisabled("Right-Click to Remove icon");
                ui.EndTooltip();

                if (canvas.LeftClicked)
                {
                    if (_open)
                    {
                        _open = false;
                        ResetDragAndPaintState();
                    }
                    else
                    {
                        _activeTab = 0;
                        _open = true;
                        RequestState();
                    }
                }
                else if (canvas.RightClicked)
                {
                    _hideoutWidgetDismissed = true;
                }
            }

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleVar(6);
            ui.PopStyleColor(pushed);
        }
    }

    void DrawCoffinToast(IOverlayDraw ui)
    {
        if (_unloading || _ctx is null || !_ctx.Game.Screens.IsInGame)
            return;

        float duration;
        bool autoCollect;
        lock (_stateLock)
        {
            duration = Math.Clamp(_state.ToastDurationSec, 0.0f, 10.0f);
            autoCollect = _state.AutoCollectEnabled;
        }
        if (!autoCollect || duration <= 0.01f)
        {
            lock (_toastLock) _coffinToasts.Clear();
            return;
        }

        _activeToastsScratch.Clear();
        long nowTicks = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        lock (_toastLock)
        {
            if (_coffinToasts.Count == 0)
                return;
            _coffinToasts.RemoveAll(t => (nowTicks - t.CreatedTicks) / freq >= duration);
            if (_coffinToasts.Count == 0)
                return;
            foreach (var (msg, ticks) in _coffinToasts)
                _activeToastsScratch.Add((msg, (nowTicks - ticks) / freq));
        }

        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1280f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 720f;

        float baseY = dispH - 36f;
        const float cardH = 52f;
        float fadeOutDuration = duration >= 2.0f ? Math.Clamp(duration * 0.35f, 0.65f, 1.40f) : 0f;
        for (int i = _activeToastsScratch.Count - 1; i >= 0; i--)
        {
            var (t, elapsed) = _activeToastsScratch[i];
            double remaining = duration - elapsed;
            float alphaMul;
            if (duration < 2.0f)
            {
                alphaMul = 1.0f;
            }
            else
            {
                float fadeIn = Math.Clamp((float)(elapsed / 0.22), 0f, 1f);
                float fadeOut = Math.Clamp((float)(remaining / fadeOutDuration), 0f, 1f);
                alphaMul = MathF.Min(fadeIn, fadeOut);
            }
            if (alphaMul <= 0.01f)
                continue;

            int reverseIdx = _activeToastsScratch.Count - 1 - i;
            ui.SetNextWindowPos(dispW * 0.5f, baseY - reverseIdx * (cardH + 6f), OverlayCond.Always, pivotX: 0.5f, pivotY: 1f);
            ui.SetNextWindowBgAlpha(0.0f);

            int pushed = PushPoeTheme(ui);
            ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
            ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
            ui.PushStyleVar(OverlayStyleVar.Alpha, alphaMul);
            try
            {
                var flags = OverlayWindowFlags.NoTitleBar
                    | OverlayWindowFlags.AlwaysAutoResize
                    | OverlayWindowFlags.NoMove
                    | OverlayWindowFlags.NoSavedSettings
                    | OverlayWindowFlags.NoFocusOnAppearing
                    | OverlayWindowFlags.NoInputs;
                ui.BeginWindow($"##necropolis_coffin_toast_{i}", flags);

                var (kind, tagColor) = ResolveTagStyle($"{t.Tag} {t.SummaryText}");
                uint pastelTagColor = ResolvePastelTagColor(kind);
                string tagLabel = ResolveShortCardTag("", $"{t.Tag} {t.SummaryText}", kind);
                var (chipBg, _, chipBorder) = ComputeChipColors(tagColor, active: true);
                string cleanSummary = t.SummaryText.IndexOfAny(['—', '–', '?']) >= 0
                ? t.SummaryText.Replace('—', '-').Replace('–', '-').Replace("?", "")
                : t.SummaryText;

                string opStr = t.IsDeleted ? "× " : "+ ";
                string lvlStr = $"Lv.{t.ItemLevel} ";
                string catStr = t.Category;
                string ownedStr = $" (Owned: {t.OwnedCount})";

                float opW = ui.CalcTextSize(opStr).X;
                float lvlW = ui.CalcTextSize(lvlStr).X;
                float catW = ui.CalcTextSize(catStr).X;
                float ownedW = ui.CalcTextSize(ownedStr).X;
                float tagChipW = MathF.Max(38f, ui.CalcTextSize(tagLabel).X + 12f);
                float headerW = 12f + opW + lvlW + catW + ownedW + 16f + tagChipW + 10f;
                float modW = 32f + ui.CalcTextSize(cleanSummary).X + 14f;
                float cardW = Math.Clamp(MathF.Max(headerW, modW), 260f, 460f);

                uint cardBg = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(44, 15, 20, 238) : OverlayColors.Rgba(20, 18, 25, 238), alphaMul);
                uint borderCol = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(185, 58, 72, 230) : PoeBorder, alphaMul);
                uint stripeCol = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(235, 78, 92, 255) : OverlayColors.Rgba(96, 205, 112, 255), alphaMul);

                ui.BeginCanvas($"toast_card_{i}", cardW, cardH, cardBg);
                ui.CanvasRect(0f, 0f, cardW, cardH, borderCol, filled: false, thickness: 1.2f);
                ui.CanvasRect(0f, 0f, 3.5f, cardH, stripeCol, filled: true);

                // Row 1: Operation + Level + Monster Category + (Owned: #) + Top-right tag chip
                float curX = 10f;
                uint opCol = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(242, 118, 128) : PoeGoldText, alphaMul);
                uint ownedCol = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(205, 145, 150) : OverlayColors.Rgba(175, 170, 160), alphaMul);
                ui.CanvasText(curX, 6f, opCol, opStr);
                curX += opW;
                ui.CanvasText(curX, 6f, ScaleAlpha(LevelMutedGray, alphaMul), lvlStr);
                curX += lvlW;
                ui.CanvasText(curX, 6f, ScaleAlpha(CorpseColor(t.Category), alphaMul), catStr);
                curX += catW;
                ui.CanvasText(curX, 6f, ownedCol, ownedStr);

                float chipX0 = cardW - 8f - tagChipW;
                DrawTagChipOnActiveCanvas(ui, chipX0, 4f, tagChipW, 16f, ScaleAlpha(chipBg, alphaMul), ScaleAlpha(chipBorder, alphaMul), ScaleAlpha(ChipTextWhite, alphaMul), tagLabel);

                // Subtle divider
                ui.CanvasLine(8f, 24f, cardW - 8f, 24f, ScaleAlpha(OverlayColors.Rgba(68, 56, 44, 145), alphaMul), 1.0f);

                // Row 2: Vector tag icon + Pastel modifier text
                uint modCol = ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(242, 138, 146) : pastelTagColor, alphaMul);
                DrawTagIconOnActiveCanvas(ui, 10f, 29f, kind, ScaleAlpha(t.IsDeleted ? OverlayColors.Rgba(235, 90, 102) : pastelTagColor, alphaMul));
                ui.CanvasText(30f, 30f, modCol, cleanSummary);

                ui.EndCanvas();
                ui.EndWindow();
            }
            finally
            {
                ui.PopStyleVar(9);
                ui.PopStyleColor(pushed);
            }
        }
    }

    void DrawMorgueWindow(IOverlayDraw ui)
    {
        if (_unloading || !_open || _ctx is null || !_ctx.Game.Screens.IsInGame)
        {
            _morgueRect = default;
            if (_draggingLockerItem is not null || _isPaintingGraves || _paintedSlotsThisDrag.Count > 0)
                ResetDragAndPaintState();
            return;
        }

        if (_suppressDragDropUntilLmbUp && !_isLmbDown && !_ctx.Game.Input.IsMouseButtonDown(MouseButton.Left))
            _suppressDragDropUntilLmbUp = false;

        MorgueStateSyncMsg snap;
        lock (_stateLock) snap = _state;

        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1280f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 720f;
        float initW = Math.Clamp(dispW * 0.88f, 960f, MathF.Min(1760f, dispW - 24f));
        float initH = Math.Clamp(dispH * 0.85f, 580f, MathF.Min(1080f, dispH - 24f));

        ui.SetNextWindowSize(initW, initH, OverlayCond.FirstUseEver);
        ui.SetNextWindowSizeConstraints(900f, 540f, dispW - 12f, dispH - 12f);
        ui.SetNextWindowBgAlpha(0.98f);

        int pushedColors = PushPoeTheme(ui);
        try
        {
            bool open = _open;
            if (!ui.BeginWindow("Necropolis - Coffin Locker & Morgue###necropolis_morgue_win", ref open))
            {
                ui.EndWindow();
                _open = open;
                _morgueRect = default;
                if (!open) ResetDragAndPaintState();
                return;
            }
            _open = open;
            if (!open) ResetDragAndPaintState();
            var mPos = ui.GetWindowPos();
            var mSize = ui.GetWindowSize();
            _morgueRect = new WindowRect(mPos.X, mPos.Y, mSize.X, mSize.Y);

            float fontScale = dispW >= 2400f ? 1.06f : (dispW <= 1366f ? 0.95f : 1.0f);
            ui.SetWindowFontScale(fontScale);

            // Top status bar
            ui.TextColored(PoeGoldText, "NECROPOLIS");
            ui.SameLine();
            ui.BadgeChip($"Locker: {snap.LockerCoffins.Count}", OverlayColors.ChipBg, OverlayColors.Text);
            ui.SameLine();
            ui.BadgeChip($"Buried: {snap.BuriedGraves.Count}/64", OverlayColors.ChipOkBg, OverlayColors.Ok);
            ui.SameLine();
            ui.BadgeChip($"Tray: {snap.RewardTray.Count}",
                snap.RewardTray.Count > 0 ? OverlayColors.ChipWarnBg : OverlayColors.ChipBg,
                snap.RewardTray.Count > 0 ? OverlayColors.Warn : OverlayColors.Muted);
            if (!string.IsNullOrWhiteSpace(_lastStatus))
            {
                ui.SameLine();
                ui.TextDisabled($"| {_lastStatus}");
            }

            float fallbackW = MathF.Max(840f, initW - 32f);
            float fallbackH = MathF.Max(420f, initH - 125f);

            // Direct PoE-styled Tab Buttons (zero BeginTabBar/BeginTabItem flicker)
            if (DrawTabButton(ui, "Morgue Craft##poe_tab_craft", active: _activeTab == 0, width: 150f))
                _activeTab = 0;
            ui.SameLine(0f, 6f);
            if (DrawTabButton(ui, $"Coffin Locker ({snap.LockerCoffins.Count})##poe_tab_locker", active: _activeTab == 1, width: 185f))
                _activeTab = 1;
            ui.Separator();

            if (_activeTab == 0)
                DrawMorgueCraftTab(ui, snap, fallbackW, fallbackH);
            else
                DrawCoffinLockerTab(ui, snap, dispW, dispH, fallbackW, fallbackH);

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleVar(6);
            ui.PopStyleColor(pushedColors);
        }
    }

    static bool DrawTabButton(IOverlayDraw ui, string label, bool active, float width)
    {
        uint bg = active ? OverlayColors.Rgba(72, 52, 26, 255) : OverlayColors.Rgba(24, 21, 25, 240);
        uint bgHover = active ? OverlayColors.Rgba(96, 70, 36, 255) : OverlayColors.Rgba(44, 37, 32, 245);
        uint border = active ? PoeGoldText : OverlayColors.Rgba(82, 64, 40, 180);
        uint text = active ? PoeGoldText : OverlayColors.Rgba(175, 148, 102, 220);

        ui.PushStyleColor(OverlayStyleColor.Button, bg);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, bgHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, OverlayColors.Rgba(114, 84, 42, 255));
        ui.PushStyleColor(OverlayStyleColor.Border, border);
        ui.PushStyleColor(OverlayStyleColor.Text, text);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, active ? 1.8f : 1.0f);
        bool clicked = ui.Button(label, width, 30f);
        ui.PopStyleVar();
        ui.PopStyleColor(5);
        return clicked;
    }

    void DrawCoffinLockerTab(IOverlayDraw ui, MorgueStateSyncMsg snap, float dispW, float dispH, float fallbackW, float fallbackH)
    {
        // Top control bar
        bool hasInv = snap.InventoryCoffinCount > 0;
        ui.BeginDisabled(!hasInv);
        if (hasInv)
        {
            ui.PushStyleColor(OverlayStyleColor.Button, PoeCraftBtn);
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, PoeCraftBtnHover);
        }
        if (ui.Button($"Deposit Coffins from Inv ({snap.InventoryCoffinCount})##tab_deposit", 240f, 30f))
            SendAction(new MorgueCollectMsg(), NecropolisProtocol.MsgCollectFromInventory);
        if (hasInv)
            ui.PopStyleColor(2);
        ui.EndDisabled();

        ui.SameLine(0f, 10f);
        int selCount = _selectedLockerIds.Count;
        ui.BeginDisabled(selCount == 0);
        if (ui.Button($"Take Selected to Inv ({selCount})##tab_take_sel", 210f, 30f))
        {
            SendAction(new MorgueWithdrawMsg(0, [.. _selectedLockerIds]), NecropolisProtocol.MsgWithdrawToInventory);
            _selectedLockerIds.Clear();
        }
        ui.EndDisabled();

        ui.SameLine(0f, 10f);
        if (ui.Button("Clear Sel##tab_clear_sel", 85f, 30f))
            _selectedLockerIds.Clear();

        ui.SameLine(0f, 18f);
        bool autoLoot = snap.AutoCollectEnabled;
        if (ui.Checkbox("Auto-Collect Coffins (Radius)##tab_autoloot", ref autoLoot))
            SendAction(new MorgueSetAutoLootMsg(autoLoot), NecropolisProtocol.MsgSetAutoLoot);

        if (snap.AutoCollectEnabled)
        {
            ui.SameLine(0f, 16f);
            ui.SetNextItemWidth(120f);
            float toastDur = snap.ToastDurationSec;
            if (ui.SliderFloat("Toast (s)##tab_toast_dur", ref toastDur, 0.0f, 10.0f, "%.1f"))
            {
                float snapped = MathF.Round(Math.Clamp(toastDur, 0.0f, 10.0f) * 2f) * 0.5f;
                if (MathF.Abs(snapped - snap.ToastDurationSec) > 0.01f)
                {
                    lock (_stateLock)
                        _state = _state with { ToastDurationSec = snapped };
                    SendAction(new MorgueSetToastDurationMsg(snapped), NecropolisProtocol.MsgSetToastDuration);
                }
            }
        }

        // Delete Coffins button strictly in Coffin Locker tab, placed at the far right opposite Deposit/Take.
        float delBtnW = 132f;
        float winW = ui.GetWindowSize().X;
        bool deleteOnRow1 = winW >= 1060f || !snap.AutoCollectEnabled;
        if (deleteOnRow1)
        {
            if (winW >= 1060f)
            {
                ui.SameLine();
                ui.SetCursorPosX(MathF.Max(20f, winW - delBtnW - 18f));
            }
            else
            {
                ui.SameLine(0f, 16f);
            }
            DrawDeleteCoffinsButton(ui, delBtnW);
        }

        // Compact Row 2: Auto-Delete Filtered Coffins + Coffin Auto-Delete Filter button grouped directly under Auto-Collect Coffins
        float autoGroupX = MathF.Min(581f, MathF.Max(16f, winW - 440f));
        ui.SetCursorPosX(autoGroupX);
        bool autoDel = snap.AutoDeleteEnabled;
        ui.PushStyleColor(OverlayStyleColor.Text, OverlayColors.Rgba(244, 152, 128));
        ui.PushStyleColor(OverlayStyleColor.CheckMark, OverlayColors.Rgba(235, 86, 92));
        bool autoDelClicked = ui.Checkbox("Auto-Delete Filtered Coffins##tab_autodel", ref autoDel);
        ui.PopStyleColor(2);
        if (autoDelClicked)
        {
            List<string> rules = snap.AutoDeleteRules is { Count: > 0 } ? [.. snap.AutoDeleteRules] : [.. _autoDeleteRulesDraft];
            int minLvl = snap.AutoDeleteMinItemLevel > 0 ? snap.AutoDeleteMinItemLevel : _autoDeleteMinLevelDraft;
            SendAction(new MorgueSetAutoDeleteFilterMsg(autoDel, rules, minLvl), NecropolisProtocol.MsgSetAutoDeleteFilter);
        }

        if (snap.AutoDeleteEnabled)
        {
            ui.SameLine(0f, 12f);
            int ruleCount = snap.AutoDeleteRules?.Count ?? _autoDeleteRulesDraft.Count;
            string btnLabel = ruleCount > 0
                ? $"Coffin Auto-Delete Filter ({ruleCount})##tab_autodel_btn"
                : "Coffin Auto-Delete Filter##tab_autodel_btn";
            ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(86, 32, 34, 240));
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(118, 44, 46, 255));
            ui.PushStyleColor(OverlayStyleColor.Border, OverlayColors.Rgba(220, 102, 86, 230));
            ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1.2f);
            bool filterBtnClicked = ui.Button(btnLabel, 215f, 26f);
            ui.PopStyleVar();
            ui.PopStyleColor(3);
            if (filterBtnClicked)
                _showAutoDeleteFilterWindow = !_showAutoDeleteFilterWindow;
        }

        if (!deleteOnRow1)
        {
            ui.SameLine();
            ui.SetCursorPosX(MathF.Max(autoGroupX + 410f, winW - delBtnW - 18f));
            DrawDeleteCoffinsButton(ui, delBtnW);
        }

        ui.Separator();

        var (rawW, _) = ui.GetContentRegionAvail();
        float availW = rawW >= 300f ? rawW : fallbackW;
        DrawLockerFilters(ui, availW);
        ui.Separator();

        var (rawGridW, remH) = ui.GetContentRegionAvail();
        float scrollH = MathF.Max(180f, remH >= 120f ? remH : fallbackH - 185f);

        ui.BeginChild("necro_full_locker_scroll", 0f, scrollH, OverlayChildFlags.Borders);
        var (innerW, _) = ui.GetContentRegionAvail();
        float gridAvailW = innerW >= 260f ? innerW : MathF.Max(420f, (rawGridW >= 300f ? rawGridW : availW) - 24f);
        float scale = dispW >= 2400f ? 1.15f : (dispW <= 1366f ? 0.92f : 1.0f);
        float spacingX = 8f;
        float targetCellW = MathF.Floor(225f * scale);
        int columns = Math.Max(3, (int)MathF.Floor((gridAvailW + spacingX) / (targetCellW + spacingX)));
        float cellW = MathF.Max(140f, MathF.Floor((gridAvailW - spacingX * (columns - 1) - 14f) / columns));
        float cellH = MathF.Floor(56f * scale);
        int maxModChars = Math.Max(16, (int)((cellW - 34f) / (6.6f * scale)));

        var stacks = GetCachedFilteredStacks(snap.LockerCoffins, maxModChars);
        if (stacks.Count == 0)
        {
            ui.TextWrapped(snap.LockerCoffins.Count == 0
                ? "Locker is empty. Pick up Filled Coffins on maps or deposit from inventory."
                : "No coffins match the current filters.", OverlayColors.Muted);
        }
        else
        {
            int gridIdx = 0;
            for (int sIdx = 0; sIdx < stacks.Count; sIdx++)
            {
                var stack = stacks[sIdx];
                var c = stack.Representative;
                bool isMulti = stack.Count > 1;
                bool isExpanded = isMulti && _expandedStackKeys.Contains(stack.StackId);

                int selInStack = 0;
                if (isMulti)
                {
                    foreach (var item in stack.Items)
                    {
                        if (_selectedLockerIds.Contains(item.Id))
                            selInStack++;
                    }
                }
                else if (_selectedLockerIds.Contains(c.Id))
                {
                    selInStack = 1;
                }

                bool allSelected = selInStack == stack.Count;
                bool partialSelected = selInStack > 0 && !allSelected;

                if (gridIdx % columns > 0)
                    ui.SameLine(0f, spacingX);
                gridIdx++;

                uint bgCol = allSelected
                    ? OverlayColors.Rgba(58, 44, 24, 248)
                    : (partialSelected ? OverlayColors.Rgba(40, 34, 24, 242) : OverlayColors.Rgba(22, 20, 26, 238));
                var cell = ui.BeginCanvas(stack.GridCellId, cellW, cellH, bgCol);

                uint borderCol = allSelected
                    ? PoeGoldText
                    : (partialSelected ? OverlayColors.Accent : (cell.IsHovered ? OverlayColors.Rgba(196, 156, 86, 245) : OverlayColors.Rgba(78, 62, 44, 195)));
                ui.CanvasRect(0f, 0f, cellW, cellH, borderCol, filled: false, thickness: (allSelected || partialSelected) ? 2.0f : 1.1f);

                float headerX = 8f;
                bool arrowHovered = false;
                if (isMulti)
                {
                    arrowHovered = cell.IsHovered && cell.MouseX >= 2f && cell.MouseX <= 24f && cell.MouseY >= 2f && cell.MouseY <= 24f;
                    uint arrowCol = arrowHovered ? PoeGoldText : OverlayColors.Text;
                    if (isExpanded)
                        ui.CanvasTriangle(7f, 6f, 15f, 11f, 7f, 16f, arrowCol, filled: true);
                    else
                        ui.CanvasTriangle(6f, 8f, 16f, 8f, 11f, 15f, arrowCol, filled: true);
                    ui.CanvasText(22f, 6f, PoeGoldText, $"×{stack.Count}");
                    headerX = 22f + (stack.Count >= 100 ? 32f : stack.Count >= 10 ? 25f : 18f);
                }

                DrawCorpseIconOnActiveCanvas(ui, headerX, 4.5f, stack.CorpseKind, stack.TypeColor);
                float lvlX = headerX + 17f;
                ui.CanvasText(lvlX, 6f, LevelMutedGray, stack.GridHeaderLeft);
                float lvlW = ui.CalcTextSize(stack.GridHeaderLeft).X;
                ui.CanvasText(lvlX + lvlW + 5f, 6f, stack.TypeColor, stack.GridCatText);

                float tagChipW = MathF.Max(34f, ui.CalcTextSize(stack.GridTagLabel).X + 10f);
                float chipX0 = cellW - 6f - tagChipW;
                DrawTagChipOnActiveCanvas(ui, chipX0, 4f, tagChipW, 16f, stack.GridTagChipBg, stack.GridTagChipBorder, ChipTextWhite, stack.GridTagLabel);

                ui.CanvasLine(6f, 24f, cellW - 6f, 24f, OverlayColors.Rgba(64, 54, 42, 140), 1.0f);

                DrawTagIconOnActiveCanvas(ui, 8f, cellH - 22f, stack.TagKind, stack.PastelTagColor);
                ui.CanvasText(27f, cellH - 22f, allSelected ? PoeGoldText : stack.PastelTagColor, stack.GridTruncatedSummary);

                ui.EndCanvas();

                if (cell.IsHovered)
                {
                    ui.BeginTooltip();
                    if (isMulti)
                    {
                        ui.TextColored(stack.TypeColor, $"×{stack.Count} Stack | Lv.{c.CorpseLevel} {c.CorpseType}");
                        DrawTagBadgeAndLabel(ui, stack.GridTooltipId, $"{c.ModId} {c.ModText}", c.ModText, stack.PastelTagColor);
                        ui.TextDisabled($"Selected: {selInStack}/{stack.Count}. Click arrow to {(isExpanded ? "collapse" : "expand")}, click card to {(allSelected ? "deselect" : "select")} stack.");
                    }
                    else
                    {
                        ui.TextColored(stack.TypeColor, $"#{c.Id} | Lv.{c.CorpseLevel} {c.CorpseType} ({c.MonsterName})");
                        DrawTagBadgeAndLabel(ui, stack.GridTooltipId, $"{c.ModId} {c.ModText}", c.ModText, stack.PastelTagColor);
                        ui.TextDisabled(allSelected
                            ? "Selected - Left-Click to deselect."
                            : "Left-Click to select for withdrawal.");
                    }
                    ui.EndTooltip();

                    if (cell.LeftClicked)
                    {
                        if (arrowHovered && isMulti)
                        {
                            if (!_expandedStackKeys.Add(stack.StackId))
                                _expandedStackKeys.Remove(stack.StackId);
                        }
                        else if (allSelected)
                        {
                            foreach (var item in stack.Items)
                                _selectedLockerIds.Remove(item.Id);
                        }
                        else
                        {
                            foreach (var item in stack.Items)
                                _selectedLockerIds.Add(item.Id);
                        }
                    }
                }

                if (isExpanded)
                {
                    for (int k = 0; k < stack.Items.Count; k++)
                    {
                        var item = stack.Items[k];
                        if (gridIdx % columns > 0)
                            ui.SameLine(0f, spacingX);
                        gridIdx++;

                        bool itemSel = _selectedLockerIds.Contains(item.Id);
                        uint subBg = itemSel
                            ? OverlayColors.Rgba(52, 40, 22, 248)
                            : OverlayColors.Rgba(16, 15, 21, 238);
                        var subCell = ui.BeginCanvas($"grid_sub_{item.Id}", cellW, cellH, subBg);

                        uint subBorder = itemSel
                            ? PoeGoldText
                            : (subCell.IsHovered ? OverlayColors.Rgba(196, 156, 86, 245) : OverlayColors.Rgba(62, 54, 44, 185));
                        ui.CanvasRect(0f, 0f, cellW, cellH, subBorder, filled: false, thickness: itemSel ? 2.0f : 1.0f);
                        DrawCorpseIconOnActiveCanvas(ui, 8f, 4.5f, stack.CorpseKind, stack.TypeColor);
                        ui.CanvasText(25f, 6f, LevelMutedGray, $"#{item.Id}");
                        ui.CanvasText(68f, 6f, stack.TypeColor, item.MonsterName);
                        float subChipW = MathF.Max(34f, ui.CalcTextSize(stack.GridTagLabel).X + 10f);
                        float subChipX0 = cellW - 6f - subChipW;
                        DrawTagChipOnActiveCanvas(ui, subChipX0, 4f, subChipW, 16f, stack.GridTagChipBg, stack.GridTagChipBorder, ChipTextWhite, stack.GridTagLabel);
                        ui.CanvasLine(6f, 24f, cellW - 6f, 24f, OverlayColors.Rgba(56, 48, 38, 120), 1.0f);
                        DrawTagIconOnActiveCanvas(ui, 8f, cellH - 22f, stack.TagKind, stack.PastelTagColor);
                        ui.CanvasText(27f, cellH - 22f, itemSel ? PoeGoldText : stack.PastelTagColor, stack.GridTruncatedSummary);
                        ui.EndCanvas();

                        if (subCell.IsHovered)
                        {
                            ui.BeginTooltip();
                            ui.TextColored(stack.TypeColor, $"#{item.Id} | Lv.{item.CorpseLevel} {item.CorpseType} ({item.MonsterName})");
                            DrawTagBadgeAndLabel(ui, $"grid_sub_tt_{item.Id}", $"{item.ModId} {item.ModText}", item.ModText, stack.PastelTagColor);
                            ui.TextDisabled(itemSel ? "Selected - Left-Click to deselect." : "Left-Click to select.");
                            ui.EndTooltip();

                            if (subCell.LeftClicked)
                            {
                                if (itemSel) _selectedLockerIds.Remove(item.Id);
                                else _selectedLockerIds.Add(item.Id);
                            }
                        }
                    }
                }
            }
        }
        ui.EndChild();
    }

    static string TruncateCellText(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
            return text;
        return maxChars > 3 ? text[..(maxChars - 3)] + "..." : text[..maxChars];
    }

    void DrawMorgueCraftTab(IOverlayDraw ui, MorgueStateSyncMsg snap, float fallbackW, float fallbackH)
    {
        var (rawW, rawH) = ui.GetContentRegionAvail();
        float availW = rawW >= 300f ? rawW : fallbackW;
        float availH = rawH >= 200f ? rawH : fallbackH;
        float bodyH = MathF.Max(360f, availH - 6f);
        float colGap = 12f;
        float usableW = MathF.Max(820f, availW - colGap * 2f);

        float lockerW = MathF.Floor(usableW * 0.27f);
        float centerW = MathF.Floor(usableW * 0.43f);

        // Panel 1: Coffin Locker (Left)
        ui.BeginChild("necro_locker_pane", lockerW, bodyH, OverlayChildFlags.Borders);
        DrawCraftLockerSidebar(ui, snap, lockerW, bodyH);
        ui.EndChild();

        ui.SameLine();

        // Center column: Panel 2 (Graveyard Map) + Panel 4 (Reward Tray)
        ui.BeginChild("necro_center_pane", centerW, bodyH, OverlayChildFlags.None);
        float mapH = MathF.Max(180f, MathF.Floor(bodyH * 0.56f));
        float trayH = MathF.Max(120f, bodyH - mapH - 6f);
        ui.BeginChild("necro_map_pane", 0f, mapH, OverlayChildFlags.Borders);
        DrawGraveyardPanel(ui, snap);
        ui.EndChild();

        ui.BeginChild("necro_tray_pane", 0f, trayH, OverlayChildFlags.Borders);
        if (snap.RewardTray.Count > 0)
            DrawRewardTrayPanel(ui, snap);
        else
            DrawEstimatedCraftPanel(ui, snap);
        ui.EndChild();
        ui.EndChild();

        ui.SameLine();

        // Panel 3: Live Preview & Craft (Right)
        ui.BeginChild("necro_preview_pane", 0f, bodyH, OverlayChildFlags.Borders);
        DrawPreviewPanel(ui, snap);
        ui.EndChild();
    }

    void DrawCraftLockerSidebar(IOverlayDraw ui, MorgueStateSyncMsg snap, float fallbackPaneW, float fallbackBodyH)
    {
        ui.TextColored(PoeGoldText, $"Coffin Locker ({snap.LockerCoffins.Count})");
        ui.Separator();

        var (rawPaneW, _) = ui.GetContentRegionAvail();
        float paneW = rawPaneW >= 180f ? rawPaneW : MathF.Max(200f, fallbackPaneW - 16f);
        float btnW = MathF.Max(80f, (paneW - 8f) * 0.5f);

        if (ui.Button("Collect Inv##necro_collect", btnW, 26f))
            SendAction(new MorgueCollectMsg(), NecropolisProtocol.MsgCollectFromInventory);
        ui.SameLine();
        bool hasSelected = _selectedLockerIds.Count > 0 || _selectedLockerId > 0;
        ui.BeginDisabled(!hasSelected);
        int takeCount = _selectedLockerIds.Count > 0 ? _selectedLockerIds.Count : 1;
        if (ui.Button($"Take to Inv ({takeCount})##necro_take", btnW, 26f))
        {
            if (_selectedLockerIds.Count > 0)
            {
                SendAction(new MorgueWithdrawMsg(0, [.. _selectedLockerIds]), NecropolisProtocol.MsgWithdrawToInventory);
                _selectedLockerIds.Clear();
                _selectedLockerId = 0;
                _selectedStackKey = null;
            }
            else
            {
                SendAction(new MorgueWithdrawMsg(_selectedLockerId), NecropolisProtocol.MsgWithdrawToInventory);
            }
        }
        ui.EndDisabled();

        float filterW = MathF.Max(200f, fallbackPaneW - 22f);
        DrawLockerFilters(ui, filterW);
        ui.Separator();

        var (_, remH) = ui.GetContentRegionAvail();
        float scrollH = MathF.Max(120f, remH >= 104f ? remH - 4f : fallbackBodyH - 240f);
        int maxSidebarChars = Math.Max(14, (int)((paneW - 140f) / 6.5f));
        var stacks = GetCachedFilteredStacks(snap.LockerCoffins, 32, maxSidebarChars);
        ui.BeginChild("necro_locker_scroll", 0f, scrollH, OverlayChildFlags.None);
        if (stacks.Count == 0)
        {
            ui.TextWrapped(snap.LockerCoffins.Count == 0
                ? "Locker is empty. Collect coffins from inventory."
                : "No coffins match the current filters.", OverlayColors.Muted);
        }
        else
        {
            var (scrollAvailW, _) = ui.GetContentRegionAvail();
            float availRowW = scrollAvailW >= 120f ? scrollAvailW : MathF.Max(140f, paneW - 18f);
            for (int i = 0; i < stacks.Count; i++)
            {
                var stack = stacks[i];
                var c = stack.Representative;
                bool isMulti = stack.Count > 1;
                bool isExpanded = isMulti && _expandedStackKeys.Contains(stack.StackId);

                int selInStack = 0;
                if (isMulti)
                {
                    foreach (var item in stack.Items)
                    {
                        if (_selectedLockerIds.Contains(item.Id))
                            selInStack++;
                    }
                }
                else if (_selectedLockerIds.Contains(c.Id) || c.Id == _selectedLockerId)
                {
                    selInStack = 1;
                }
                bool allSelected = selInStack == stack.Count;
                bool selected = selInStack > 0;

                bool isDraggedSingle = !isMulti && _draggingLockerItem?.Id == c.Id;
                if (isDraggedSingle)
                {
                    ui.BeginCanvas($"lk_ph_{c.Id}", availRowW, 20f, OverlayColors.Rgba(16, 15, 20, 170));
                    ui.CanvasRect(0f, 0f, availRowW, 20f, OverlayColors.Rgba(92, 74, 52, 165), filled: false, thickness: 1f);
                    ui.EndCanvas();
                    continue;
                }

                bool stackContainsDragged = isMulti && _draggingLockerItem is { } dragIt && StackContainsId(stack.Items, dragIt.Id);
                int displayCount = stackContainsDragged ? stack.Count - 1 : stack.Count;

                if (isMulti)
                {
                    var arrowCv = ui.BeginCanvas($"sb_exp_{stack.StackId}", 12f, 20f, 0u);
                    uint arrowCol = arrowCv.IsHovered ? PoeGoldText : OverlayColors.Text;
                    if (isExpanded)
                        ui.CanvasTriangle(2f, 5f, 9f, 10f, 2f, 15f, arrowCol, filled: true);
                    else
                        ui.CanvasTriangle(1.5f, 7f, 10f, 7f, 5.75f, 14f, arrowCol, filled: true);
                    ui.EndCanvas();
                    if (arrowCv.LeftClicked)
                    {
                        if (!_expandedStackKeys.Add(stack.StackId))
                            _expandedStackKeys.Remove(stack.StackId);
                    }
                    ui.SameLine(0f, 1f);
                }

                float rowW = isMulti ? MathF.Max(80f, availRowW - 13f) : availRowW;
                var rowCv = ui.BeginCanvas(stack.SidebarCanvasId, rowW, 20f, 0u);
                if (selected)
                {
                    ui.CanvasRect(0f, 0f, rowW, 20f, OverlayColors.Rgba(58, 46, 26, 235), filled: true);
                    ui.CanvasRect(0f, 0f, 2.5f, 20f, PoeGoldText, filled: true);
                }
                else if (rowCv.IsHovered)
                {
                    ui.CanvasRect(0f, 0f, rowW, 20f, OverlayColors.Rgba(44, 38, 48, 210), filled: true);
                }

                DrawCorpseIconOnActiveCanvas(ui, 1f, 3f, stack.CorpseKind, stack.TypeColor);
                float curX = 17f;
                if (isMulti)
                {
                    string countTxt = (!stackContainsDragged && (selInStack == 0 || selInStack == displayCount))
                        ? stack.SidebarCountText
                        : ((selInStack > 0 && selInStack < displayCount)
                            ? $"×{displayCount} ({selInStack}/{displayCount})"
                            : $"×{displayCount}");
                    ui.CanvasText(curX, 3.5f, PoeGoldText, countTxt);
                    curX += ui.CalcTextSize(countTxt).X + 5f;
                }

                ui.CanvasText(curX, 3.5f, LevelMutedGray, stack.SidebarLevelText);
                curX += ui.CalcTextSize(stack.SidebarLevelText).X;
                ui.CanvasText(curX, 3.5f, stack.TypeColor, stack.SidebarTypeText);
                curX += ui.CalcTextSize(stack.SidebarTypeText).X;
                ui.CanvasText(curX, 3.5f, LevelMutedGray, " - ");
                curX += ui.CalcTextSize(" - ").X;
                ui.CanvasText(curX, 3.5f, stack.PastelTagColor, stack.SidebarModText);
                ui.EndCanvas();

                if (rowCv.LeftClicked)
                {
                    if (allSelected && _selectedLockerIds.Count == stack.Count)
                    {
                        _selectedLockerIds.Clear();
                        _selectedLockerId = 0;
                        _selectedStackKey = null;
                    }
                    else
                    {
                        _selectedLockerIds.Clear();
                        foreach (var item in stack.Items)
                            _selectedLockerIds.Add(item.Id);
                        _selectedLockerId = c.Id;
                        _selectedStackKey = stack.Key;
                    }
                }

                bool sbLmbDown = !_suppressDragDropUntilLmbUp && (_isLmbDown || (_ctx?.Game.Input.IsMouseButtonDown(MouseButton.Left) == true));
                if (sbLmbDown && _draggingLockerItem is null && (ui.IsItemActive() || ui.IsItemHovered()))
                    _draggingLockerItem = c;

                ui.BeginDragDropSource(OverlayDragDropFlags.None);
                ui.SetDragDropPayload("NECRO_COFFIN", BitConverter.GetBytes(c.Id));
                DrawDragPreviewTooltip(ui, c, _hoveredSlotId, _cachedBuriedMap, snap.AdjacencyEffectMultiplier, _dragBonusSourcesScratch);
                ui.EndDragDropSource();

                if (_draggingLockerItem is null)
                {
                    ui.BeginItemTooltip();
                    if (isMulti)
                    {
                        ui.TextColored(stack.TypeColor, $"×{stack.Count} Stack | Lv.{c.CorpseLevel} {c.CorpseType} (Selected: {selInStack}/{stack.Count})");
                        DrawTagBadgeAndLabel(ui, $"lk_tt_{c.Id}", $"{c.ModId} {c.ModText}", c.ModText, stack.PastelTagColor);
                        ui.TextDisabled("Click to select/deselect entire stack (hold LMB over graves to paint), or drag onto a grave.");
                    }
                    else
                    {
                        ui.TextColored(stack.TypeColor, $"#{c.Id} | Lv.{c.CorpseLevel} {c.CorpseType} ({c.MonsterName})");
                        DrawTagBadgeAndLabel(ui, $"lk_tt_{c.Id}", $"{c.ModId} {c.ModText}", c.ModText, stack.PastelTagColor);
                        ui.TextDisabled("Click to select, or drag onto an empty grave slot to bury.");
                    }
                    ui.EndTooltip();
                }

                if (isExpanded)
                {
                    ui.Indent(13f);
                    float subRowW = MathF.Max(60f, availRowW - 13f);
                    for (int k = 0; k < stack.Items.Count; k++)
                    {
                        var item = stack.Items[k];
                        if (_draggingLockerItem?.Id == item.Id)
                        {
                            ui.BeginCanvas($"lk_sub_ph_{item.Id}", subRowW, 19f, OverlayColors.Rgba(16, 15, 20, 170));
                            ui.CanvasRect(0f, 0f, subRowW, 19f, OverlayColors.Rgba(92, 74, 52, 165), filled: false, thickness: 1f);
                            ui.EndCanvas();
                            continue;
                        }

                        bool itemSel = _selectedLockerIds.Contains(item.Id) || item.Id == _selectedLockerId;
                        var subCv = ui.BeginCanvas($"lk_sub_row_{item.Id}", subRowW, 19f, 0u);
                        if (itemSel)
                        {
                            ui.CanvasRect(0f, 0f, subRowW, 19f, OverlayColors.Rgba(52, 42, 24, 230), filled: true);
                            ui.CanvasRect(0f, 0f, 2f, 19f, PoeGoldText, filled: true);
                        }
                        else if (subCv.IsHovered)
                        {
                            ui.CanvasRect(0f, 0f, subRowW, 19f, OverlayColors.Rgba(40, 36, 46, 200), filled: true);
                        }

                        DrawCorpseIconOnActiveCanvas(ui, 4f, 2.5f, stack.CorpseKind, stack.TypeColor);
                        float subX = 22f;
                        string idTxt = $"#{item.Id} ";
                        ui.CanvasText(subX, 3f, LevelMutedGray, idTxt);
                        subX += ui.CalcTextSize(idTxt).X;
                        ui.CanvasText(subX, 3f, LevelMutedGray, stack.SidebarLevelText);
                        subX += ui.CalcTextSize(stack.SidebarLevelText).X;
                        ui.CanvasText(subX, 3f, stack.TypeColor, stack.SidebarTypeText);
                        subX += ui.CalcTextSize(stack.SidebarTypeText).X;
                        ui.CanvasText(subX, 3f, itemSel ? PoeGoldText : OverlayColors.Muted, $" ({item.MonsterName})");
                        ui.EndCanvas();

                        if (subCv.LeftClicked)
                        {
                            if (_selectedLockerIds.Count == 1 && _selectedLockerIds.Contains(item.Id))
                            {
                                _selectedLockerIds.Clear();
                                _selectedLockerId = 0;
                                _selectedStackKey = null;
                            }
                            else
                            {
                                _selectedLockerIds.Clear();
                                _selectedLockerIds.Add(item.Id);
                                _selectedLockerId = item.Id;
                                _selectedStackKey = stack.Key;
                            }
                        }

                        if (!_suppressDragDropUntilLmbUp && sbLmbDown && _draggingLockerItem is null && (ui.IsItemActive() || ui.IsItemHovered()))
                            _draggingLockerItem = item;

                        ui.BeginDragDropSource(OverlayDragDropFlags.None);
                        ui.SetDragDropPayload("NECRO_COFFIN", BitConverter.GetBytes(item.Id));
                        DrawDragPreviewTooltip(ui, item, _hoveredSlotId, _cachedBuriedMap, snap.AdjacencyEffectMultiplier, _dragBonusSourcesScratch);
                        ui.EndDragDropSource();

                        if (_draggingLockerItem is null)
                        {
                            ui.BeginItemTooltip();
                            ui.TextColored(stack.TypeColor, $"#{item.Id} | Lv.{item.CorpseLevel} {item.CorpseType} ({item.MonsterName})");
                            DrawTagBadgeAndLabel(ui, $"lk_sub_tt_{item.Id}", $"{item.ModId} {item.ModText}", item.ModText, stack.PastelTagColor);
                            ui.EndTooltip();
                        }
                    }
                    ui.Unindent(13f);
                }
            }
        }
        ui.EndChild();
    }

    void DrawLockerFilters(IOverlayDraw ui, float availW)
    {
        float wrapW = MathF.Max(200f, availW);

        // 1. Search bar
        ui.SetNextItemWidth(wrapW);
        ui.InputText("##necro_search", ref _searchQuery, hint: "Search mod or monster...", maxLength: 96);

        bool hasMoreActive = _moreFilterTag != "All";
        string moreText = _moreFiltersExpanded
            ? "Less Tags"
            : (hasMoreActive ? $"More Tags ({_moreFilterTag})" : "More Tags");
        float moreW = MathF.Max(78f, ui.CalcTextSize(moreText).X + 22f);
        float chipH = MathF.Max(18f, ui.CalcTextSize(moreText).Y + 4f);

        // 2. Row 1: Monster Category (with Monster Type chip colors)
        DrawFilterButtonRow(ui, "cf", CorpseFilters, ref _corpseFilterIndex, wrapW,
            tag => tag == "All" ? null : CorpseColor(tag));

        // 3. Row 2: Base Affix Tags (chip style: dark tinted bg + colored border + white text)
        DrawFilterButtonRow(ui, "bt", BaseTagFilters, ref _baseTagFilterIndex, wrapW,
            tag => tag == "All" ? null : ResolveTagStyle(TagFilterProbe(tag)).Color);

        // 4. Row 3: Modifier Type (independent of Affix Tag!)
        float modRowX = DrawToggleChipRow(ui, "mt", ModTypeFilters, wrapW, ResolveModTypeChipColor,
            i => _modTypeFilterIndex == i,
            (i, _, active) => _modTypeFilterIndex = (active && i != 0) ? 0 : i);

        // Bottom-right More Tags (when collapsed)
        if (!_moreFiltersExpanded)
        {
            if (modRowX + moreW <= wrapW)
                ui.SameLine(0f, 0f);
            ui.SetCursorPosX(8f + wrapW - moreW);
            DrawMoreTagsButton(ui, moreText, moreW, chipH, hasMoreActive);
        }
        else
        {
            // 5. Expandable More panel (fixed width & height so toggling tags never oscillates scrollbars)
            float innerW = MathF.Max(180f, wrapW - 24f);
            ui.BeginChild("necro_more_filters", wrapW, 112f, OverlayChildFlags.Borders);

            DrawToggleChipRow(ui, "ex", ExtraTagFilters, innerW, tag => ResolveTagStyle(TagFilterProbe(tag)).Color,
                i => _moreFilterTag.Equals(ExtraTagFilters[i], StringComparison.OrdinalIgnoreCase),
                (_, tag, active) => _moreFilterTag = active ? "All" : tag);

            DrawToggleChipRow(ui, "gl", GlobalCraftFilters, innerW, _ => PoeGoldText,
                i => _moreFilterTag.Equals(GlobalCraftFilters[i], StringComparison.OrdinalIgnoreCase),
                (_, g, active) => _moreFilterTag = active ? "All" : g);
            ui.EndChild();

            // Bottom row when expanded: Reset Filters (bottom-left) and Less Tags (bottom-right)
            DrawResetFiltersButton(ui, chipH);
            ui.SameLine(0f, 0f);
            ui.SetCursorPosX(8f + wrapW - moreW);
            DrawMoreTagsButton(ui, moreText, moreW, chipH, hasMoreActive);
        }

        // 4b. Always-visible Sort bar (Default / Stack / Lvl + direction)
        ui.TextDisabled("Sort:");
        ui.SameLine(0f, 6f);
        DrawSortButton(ui, "Default", LockerSortMode.Default);
        ui.SameLine(0f, 4f);
        DrawSortButton(ui, "Stack", LockerSortMode.Stack);
        ui.SameLine(0f, 4f);
        DrawSortButton(ui, "Lvl", LockerSortMode.Level);
        if (_sortMode != LockerSortMode.Default)
        {
            ui.SameLine(0f, 6f);
            if (ui.SmallButton($"{(_sortDescending ? "Desc" : "Asc")}##necro_sort_dir"))
                _sortDescending = !_sortDescending;
        }
    }

    void DrawSortButton(IOverlayDraw ui, string label, LockerSortMode mode)
    {
        bool active = _sortMode == mode;
        if (active) ui.PushStyleColor(OverlayStyleColor.Button, PoeHeaderActive);
        if (ui.SmallButton($"{label}##necro_sort_{mode}"))
        {
            if (active && mode != LockerSortMode.Default)
                _sortDescending = !_sortDescending;
            else
                _sortMode = mode;
        }
        if (active) ui.PopStyleColor();
    }

    static (uint Bg, uint HoverBg, uint Border) ComputeChipColors(uint baseAbgr, bool active)
    {
        byte r = (byte)(baseAbgr & 0xFF);
        byte g = (byte)((baseAbgr >> 8) & 0xFF);
        byte b = (byte)((baseAbgr >> 16) & 0xFF);

        // Cap background brightness so white text (0xFFF2F4F8) always stays high-contrast even on light/gray tags.
        float bgScale = active ? 0.54f : 0.18f;
        float hoverScale = active ? 0.64f : 0.28f;
        byte maxChan = active ? (byte)128 : (byte)46;
        byte maxHover = active ? (byte)152 : (byte)68;

        byte br = Math.Min(maxChan, (byte)(r * bgScale));
        byte bg = Math.Min(maxChan, (byte)(g * bgScale));
        byte bb = Math.Min(maxChan, (byte)(b * bgScale));

        byte hr = Math.Min(maxHover, (byte)(r * hoverScale));
        byte hg = Math.Min(maxHover, (byte)(g * hoverScale));
        byte hb = Math.Min(maxHover, (byte)(b * hoverScale));

        uint bgCol = OverlayColors.Rgba(br, bg, bb, active ? (byte)252 : (byte)216);
        uint hoverCol = OverlayColors.Rgba(hr, hg, hb, (byte)250);
        uint borderCol = active
            ? OverlayColors.Rgba(
                (byte)Math.Min(255, r + 35),
                (byte)Math.Min(255, g + 35),
                (byte)Math.Min(255, b + 35),
                (byte)255)
            : OverlayColors.Rgba((byte)(r * 0.72f), (byte)(g * 0.72f), (byte)(b * 0.72f), (byte)175);
        return (bgCol, hoverCol, borderCol);
    }

    void DrawMoreTagsButton(IOverlayDraw ui, string moreText, float moreW, float chipH, bool hasMoreActive)
    {
        var (moreBg, moreHover, moreBorder) = ComputeChipColors(
            hasMoreActive ? ResolveTagStyle(TagFilterProbe(_moreFilterTag)).Color : PoeBorder,
            _moreFiltersExpanded || hasMoreActive);
        var moreCv = ui.BeginCanvas("necro_more_btn", moreW, chipH, moreBg);
        if (moreCv.IsHovered)
            ui.CanvasRect(0f, 0f, moreW, chipH, moreHover, filled: true);
        ui.CanvasRect(0f, 0f, moreW, chipH, moreBorder, filled: false, thickness: (_moreFiltersExpanded || hasMoreActive) ? 1.8f : 1.0f);
        float cy = chipH * 0.5f;
        if (_moreFiltersExpanded)
            ui.CanvasTriangle(5f, cy - 3f, 11f, cy, 5f, cy + 3f, ChipTextWhite, filled: true);
        else
            ui.CanvasTriangle(4f, cy - 2.5f, 10f, cy - 2.5f, 7f, cy + 3f, ChipTextWhite, filled: true);
        ui.CanvasText(15f, (chipH - 13f) * 0.5f, ChipTextWhite, moreText);
        ui.EndCanvas();
        if (moreCv.LeftClicked)
            _moreFiltersExpanded = !_moreFiltersExpanded;
    }

    void DrawResetFiltersButton(IOverlayDraw ui, float chipH)
    {
        const string label = "Reset Filters";
        float w = ui.CalcTextSize(label).X + 16f;
        uint bg = OverlayColors.Rgba(44, 46, 54, 255);
        uint hover = OverlayColors.Rgba(64, 67, 78, 255);
        uint border = OverlayColors.Rgba(128, 134, 148, 220);

        var cv = ui.BeginCanvas("necro_reset_btn", w, chipH, bg);
        if (cv.IsHovered)
            ui.CanvasRect(0f, 0f, w, chipH, hover, filled: true);
        ui.CanvasRect(0f, 0f, w, chipH, border, filled: false, thickness: 1.0f);
        ui.CanvasText(8f, (chipH - 13f) * 0.5f, ChipTextWhite, label);
        ui.EndCanvas();

        if (cv.LeftClicked)
        {
            _searchQuery = string.Empty;
            _corpseFilterIndex = 0;
            _baseTagFilterIndex = 0;
            _modTypeFilterIndex = 0;
            _moreFilterTag = "All";
        }
    }

    static float CalcChipWidth(IOverlayDraw ui, string label, bool active) =>
        ui.CalcTextSize(label).X + (active ? 24f : 12f);

    static bool DrawChipButton(IOverlayDraw ui, string id, string label, uint? chipColor, bool active)
    {
        float w = CalcChipWidth(ui, label, active);
        float h = MathF.Max(18f, ui.CalcTextSize(label).Y + 4f);
        uint bg, hover, border;
        if (chipColor is uint cc)
        {
            (bg, hover, border) = ComputeChipColors(cc, active);
        }
        else
        {
            bg = active ? PoeButtonActive : PoeFrameBg;
            hover = active ? PoeButtonActive : PoeFrameHover;
            border = active ? PoeGoldText : PoeSeparator;
        }

        var cv = ui.BeginCanvas(id, w, h, bg);
        if (cv.IsHovered)
            ui.CanvasRect(0f, 0f, w, h, hover, filled: true);
        ui.CanvasRect(0f, 0f, w, h, border, filled: false, thickness: active ? 2.0f : 1.0f);

        float textX = 6f;
        if (active)
        {
            float cy = h * 0.5f;
            ui.CanvasLine(5f, cy, 7.5f, cy + 2.5f, ChipTextWhite, 1.6f);
            ui.CanvasLine(7.5f, cy + 2.5f, 12f, cy - 3f, ChipTextWhite, 1.6f);
            textX = 16f;
        }

        ui.CanvasText(textX, (h - 13f) * 0.5f, ChipTextWhite, label);
        ui.EndCanvas();
        return cv.LeftClicked;
    }

    static void DrawTagChipOnActiveCanvas(
        IOverlayDraw ui,
        float x0,
        float y0,
        float w,
        float h,
        uint bg,
        uint border,
        uint textColor,
        string label)
    {
        ui.CanvasRect(x0, y0, x0 + w, y0 + h, bg, filled: true);
        ui.CanvasRect(x0, y0, x0 + w, y0 + h, border, filled: false, thickness: 1.0f);
        float textW = ui.CalcTextSize(label).X;
        float textX = x0 + MathF.Max(4f, (w - textW) * 0.5f);
        ui.CanvasText(textX, y0 + 1f, textColor, label);
    }

    static float DrawToggleChipRow(
        IOverlayDraw ui,
        string prefix,
        string[] labels,
        float wrapW,
        Func<string, uint?>? colorResolver,
        Func<int, bool> isActive,
        Action<int, string, bool> onToggle)
    {
        float rowX = 0f;
        for (int i = 0; i < labels.Length; i++)
        {
            string label = labels[i];
            bool active = isActive(i);
            float estW = CalcChipWidth(ui, label, active);
            if (i > 0 && rowX + estW <= wrapW)
                ui.SameLine(0f, 4f);
            else if (i > 0)
                rowX = 0f;
            rowX += estW + 4f;

            uint? col = colorResolver?.Invoke(label);
            if (DrawChipButton(ui, $"{prefix}_{i}", label, col, active))
                onToggle(i, label, active);
        }
        return rowX;
    }

    static void DrawFilterButtonRow(
        IOverlayDraw ui,
        string prefix,
        string[] labels,
        ref int selectedIndex,
        float wrapW,
        Func<string, uint?>? colorResolver)
    {
        int nextIndex = selectedIndex;
        DrawToggleChipRow(ui, prefix, labels, wrapW, colorResolver,
            i => nextIndex == i,
            (i, _, active) => nextIndex = (active && i != 0) ? 0 : i);
        selectedIndex = nextIndex;
    }

    List<MorgueLockerItemDto> FilterLockerCoffins(List<MorgueLockerItemDto> coffins)
    {
        string activeCat = CorpseFilters[_corpseFilterIndex];
        string activeBaseTag = BaseTagFilters[_baseTagFilterIndex];
        string activeModType = ModTypeFilters[_modTypeFilterIndex];
        string activeMore = _moreFilterTag;

        var filtered = new List<MorgueLockerItemDto>(coffins.Count);
        foreach (var c in coffins)
        {
            if (activeCat != "All" && !c.CorpseType.Equals(activeCat, StringComparison.OrdinalIgnoreCase))
                continue;
            if (activeBaseTag != "All" && !MatchesTagFilter(c, activeBaseTag))
                continue;
            if (activeModType != "All" && !MatchesModTypeFilter(c, activeModType))
                continue;
            if (activeMore != "All" && !MatchesMoreFilter(c, activeMore))
                continue;
            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                bool match = c.ModText.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
                    || c.ModId.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
                    || c.MonsterName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase);
                if (!match)
                    continue;
            }
            filtered.Add(c);
        }
        return filtered;
    }

    static string TagFilterProbe(string tagName) => tagName switch
    {
        "Defence" or "Def" => "defences",
        "Resistance" or "Res" => "resistance",
        "Attribute" or "Attr" => "attribute",
        _ => tagName,
    };

    static bool MatchesTagFilter(MorgueLockerItemDto c, string tagFilter)
    {
        string text = $"{c.ModId} {c.ModText}";
        var (kind, _) = ResolveTagStyle(text);
        return tagFilter switch
        {
            "Life" => kind == TagKind.Life,
            "Mana" => kind == TagKind.Mana,
            "Speed" => kind == TagKind.Speed,
            "Crit" => kind == TagKind.Critical,
            "Fire" => kind == TagKind.Fire,
            "Cold" => kind == TagKind.Cold,
            "Lightning" => kind == TagKind.Lightning,
            "Chaos" => kind == TagKind.Chaos,
            "Physical" => kind == TagKind.Physical,
            "Defence" or "Def" => kind == TagKind.Defences,
            "Resistance" or "Res" => kind == TagKind.Resistance,
            "Attribute" or "Attr" => kind == TagKind.Attribute,
            "Gem" => kind == TagKind.Gem,
            "Caster" => kind == TagKind.Caster,
            "Attack" => kind == TagKind.Attack,
            "Minion" => kind == TagKind.Minion,
            "Elemental" => kind == TagKind.Elemental,
            _ => true,
        };
    }

    static uint? ResolveModTypeChipColor(string label) => label switch
    {
        "More" => OverlayColors.Rgba(164, 227, 176),
        "Tier Rating" => OverlayColors.Rgba(234, 209, 143),
        "Scarcer" => OverlayColors.Rgba(232, 155, 155),
        _ => null,
    };

    static bool MatchesModTypeFilter(MorgueLockerItemDto c, string modType)
    {
        string text = $"{c.ModId} {c.ModText}";
        return modType switch
        {
            "More" => ContainsAny(text, "More", "ModWeighting") && !ContainsAny(text, "Rarer", "Scarcer", "Tier Rating"),
            "Tier Rating" => ContainsAny(text, "Rarer", "Tier Rating", "TierRating", "ModTier") ||
                             c.ModId.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase),
            "Scarcer" => ContainsAny(text, "Scarcer") ||
                         (ContainsAny(c.ModId, "ModCondensing") && !c.ModId.Equals("ModCondensing", StringComparison.OrdinalIgnoreCase)),
            _ => true,
        };
    }

    static bool MatchesMoreFilter(MorgueLockerItemDto c, string filter)
    {
        if (filter is "Resistance" or "Attribute" or "Gem" or "Caster" or "Attack" or "Minion" or "Elemental")
            return MatchesTagFilter(c, filter);

        string text = $"{c.ModId} {c.ModText}";
        return filter switch
        {
            "Mirror" => ContainsAny(text, "Mirror"),
            "Fracture" => ContainsAny(text, "Fracture"),
            "Split" => ContainsAny(text, "Split"),
            "Copy" => ContainsAny(text, "Copy", "AdditionalItem"),
            "Unique" => ContainsAny(text, "Unique", "Perandus", "Phrecia", "Veruso", "Nevalius", "Grattus"),
            "Quality" => ContainsAny(text, "Quality"),
            "Explicit" => ContainsAny(text, "Explicit", "AdditionalExplicit"),
            "Adjacent" => c.IsAdjacencyBuffer || ContainsAny(text, "Adjacent", "RowEffect", "ColumnEffect", "CorpseEffect"),
            "Base" => ContainsAny(text, "Base", "RequiresStr", "RequiresDex", "RequiresInt", "Socket", "Link", "Influence"),
            _ => true,
        };
    }

    void DrawGraveyardPanel(IOverlayDraw ui, MorgueStateSyncMsg snap)
    {
        ui.TextColored(PoeGoldText, $"Graveyard Map (14x7, {snap.BuriedGraves.Count}/64)");
        ui.Separator();

        if (ui.Button("Smart Auto-Layout##necro_autobury", 150f, 25f))
            SendAction(new MorgueAutoBuryMsg(64), NecropolisProtocol.MsgAutoBury);
        ui.SameLine();
        ui.BeginDisabled(snap.BuriedGraves.Count == 0);
        if (ui.Button("Clear All##necro_clear", 90f, 25f))
            SendAction(new MorgueUnburyMsg(-1), NecropolisProtocol.MsgUnburyCoffin);
        ui.EndDisabled();
        ui.SameLine();
        if (_selectedLockerIds.Count > 1)
        {
            ui.TextColored(PoeGoldText, $"Selected: {_selectedLockerIds.Count} coffins (hold LMB to paint)");
        }
        else if (_selectedLockerId > 0)
        {
            var sel = FindLockerCoffinById(snap.LockerCoffins, _selectedLockerId);
            ui.TextColored(PoeGoldText, sel is not null ? $"Selected: #{sel.Id} Lv.{sel.CorpseLevel}" : "Selected: Auto");
        }
        else
        {
            ui.TextDisabled("LMB: Bury | RMB: Unbury");
        }

        var buriedMap = _cachedBuriedMap;
        var bufferSet = _cachedBufferSet;

        var mapWinPos = ui.GetWindowPos();
        var mapWinSize = ui.GetWindowSize();
        var (availW, availH) = ui.GetContentRegionAvail();
        float canvasW = MathF.Max(260f, availW);
        float canvasH = MathF.Max(160f, availH - 2f);
        float canvasOriginX = mapWinPos.X + mapWinSize.X - 8f - availW;
        float canvasOriginY = mapWinPos.Y + mapWinSize.Y - 8f - availH;
        float localMouseX = _mouseX - canvasOriginX;
        float localMouseY = _mouseY - canvasOriginY;
        bool hasTrackMouse = _mouseX != 0 || _mouseY != 0;
        bool pointerInCanvas = hasTrackMouse && localMouseX >= 0f && localMouseX <= canvasW && localMouseY >= 0f && localMouseY <= canvasH;

        var canvas = ui.BeginCanvas("necro_graveyard_canvas", canvasW, canvasH, OverlayColors.Rgba(10, 10, 14));

        bool lmbDown = !_suppressDragDropUntilLmbUp && (_isLmbDown || canvas.IsDragging || (_ctx?.Game.Input.IsMouseButtonDown(MouseButton.Left) == true));
        if (!lmbDown)
        {
            _isPaintingGraves = false;
            _paintedSlotsThisDrag.Clear();
            _paintedLockerIdsThisDrag.Clear();
        }

        float pad = 8f;
        float cellW = (canvasW - pad * 2f) / GridWidth;
        float cellH = (canvasH - pad * 2f) / GridHeight;
        float boxW = MathF.Max(14f, cellW - 5f);
        float boxH = MathF.Max(14f, cellH - 5f);

        bool isDragging = _draggingLockerItem is not null;
        bool useCanvasCoords = canvas.IsHovered || canvas.IsDragging;
        float hitX = useCanvasCoords ? canvas.MouseX : localMouseX;
        float hitY = useCanvasCoords ? canvas.MouseY : localMouseY;
        bool canHitTest = useCanvasCoords || pointerInCanvas;

        _hoveredSlotId = canHitTest
            ? FindHoveredGraveSlot(hitX, hitY, pad, cellW, cellH, boxW, boxH, insetX: 0f, insetY: 0f)
            : -1;
        int paintSlotId = (_isPaintingGraves && !isDragging && canHitTest)
            ? FindHoveredGraveSlot(hitX, hitY, pad, cellW, cellH, boxW, boxH, boxW * 0.20f, boxH * 0.20f)
            : _hoveredSlotId;

        _dragHighlightSlots.Clear();
        if (_hoveredSlotId >= 0)
        {
            var hovNode = Slots[_hoveredSlotId];
            foreach (int adj in hovNode.AdjacentSlotIds)
                _dragHighlightSlots.Add(adj);

            if (isDragging && _draggingLockerItem is { } dragItem)
            {
                bool dragRow = dragItem.ModId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase);
                bool dragCol = dragItem.ModId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase);
                bool rowHasBuff = dragRow || HasRowBuffAtY(buriedMap, hovNode.Y);
                bool colHasBuff = dragCol || HasColBuffAtX(buriedMap, hovNode.X);

                if (rowHasBuff)
                {
                    for (int i = 0; i < Slots.Length; i++)
                    {
                        if (Slots[i].Y == hovNode.Y && i != _hoveredSlotId)
                            _dragHighlightSlots.Add(i);
                    }
                }
                if (colHasBuff)
                {
                    for (int i = 0; i < Slots.Length; i++)
                    {
                        if (Slots[i].X == hovNode.X && i != _hoveredSlotId)
                            _dragHighlightSlots.Add(i);
                    }
                }
            }
        }

        // Draw adjacency paths
        foreach (var (a, b) in Edges)
        {
            var sa = Slots[a];
            var sb = Slots[b];
            float ax = pad + sa.X * cellW + cellW * 0.5f;
            float ay = pad + sa.Y * cellH + cellH * 0.5f;
            float bx = pad + sb.X * cellW + cellW * 0.5f;
            float by = pad + sb.Y * cellH + cellH * 0.5f;

            bool isHighlighted = _hoveredSlotId == a || _hoveredSlotId == b;
            bool bothOccupied = buriedMap.ContainsKey(a) && buriedMap.ContainsKey(b);
            uint lineCol = isHighlighted
                ? (isDragging ? OverlayColors.Ok : PoeGoldText)
                : (bothOccupied ? OverlayColors.Rgba(148, 118, 68, 220) : OverlayColors.Rgba(52, 48, 44, 170));
            ui.CanvasLine(ax, ay, bx, by, lineCol, isHighlighted ? 2.4f : 1.3f);
        }

        // Draw 64 grave slots
        for (int i = 0; i < Slots.Length; i++)
        {
            var s = Slots[i];
            float x0 = pad + s.X * cellW + (cellW - boxW) * 0.5f;
            float y0 = pad + s.Y * cellH + (cellH - boxH) * 0.5f;
            float x1 = x0 + boxW;
            float y1 = y0 + boxH;

            bool occupied = buriedMap.TryGetValue(s.SlotId, out var grave);
            bool isBuf = occupied && bufferSet.Contains(s.SlotId);
            bool isHov = s.SlotId == _hoveredSlotId;
            bool isRelated = _dragHighlightSlots.Contains(s.SlotId);

            uint fillCol = occupied
                ? CorpseFillColor(grave!.CorpseType)
                : OverlayColors.Rgba(22, 22, 28, 240);
            uint borderCol = isHov
                ? (isDragging && !occupied ? OverlayColors.Ok : PoeGoldText)
                : (isRelated
                    ? (isDragging ? OverlayColors.Rgba(90, 235, 130, 245) : OverlayColors.Accent)
                    : (isBuf ? OverlayColors.Ok : (occupied ? CorpseColor(grave!.CorpseType) : OverlayColors.Rgba(74, 64, 52, 200))));

            ui.CanvasRect(x0, y0, x1, y1, fillCol, filled: true);
            ui.CanvasRect(x0, y0, x1, y1, borderCol, filled: false, thickness: isHov || isRelated || isBuf ? 2.2f : 1.1f);

            if (isBuf)
                ui.CanvasCircle(x1 - 4f, y0 + 4f, 2.5f, OverlayColors.Ok, filled: true);

            string shortTxt = occupied ? $"{grave!.CorpseLevel}" : $"{s.SlotId}";
            uint txtCol = occupied ? OverlayColors.Text : OverlayColors.Muted;
            ui.CanvasText(x0 + 3f, y0 + (boxH - 14f) * 0.5f, txtCol, shortTxt);

            if (isHov && !isDragging)
            {
                if (canvas.RightClicked && occupied)
                    SendAction(new MorgueUnburyMsg(s.SlotId), NecropolisProtocol.MsgUnburyCoffin);
            }
        }

        // Start Paint / Quick Deposit on LMB press or canvas drag anywhere inside the graveyard canvas, and keep active until LMB release
        bool inGraveyard = pointerInCanvas || canvas.IsHovered || canvas.IsDragging;
        bool hasSelection = _selectedLockerIds.Count > 0 || _selectedLockerId > 0 || _selectedStackKey is not null;
        if (!isDragging && hasSelection && inGraveyard && ((lmbDown && !_wasLmbDown) || canvas.IsDragging))
            _isPaintingGraves = true;

        // Unified single-click and Paint / Quick Deposit for empty graves (uses 20%-inset hit-box during active Paint)
        int targetPaintSlot = _isPaintingGraves ? paintSlotId : _hoveredSlotId;
        if (!isDragging && inGraveyard && targetPaintSlot >= 0 &&
            !buriedMap.ContainsKey(targetPaintSlot) && !_paintedSlotsThisDrag.Contains(targetPaintSlot))
        {
            if (hasSelection && (canvas.LeftClicked || (_isPaintingGraves && lmbDown)))
            {
                TryBuryNextSelectedInSlot(targetPaintSlot, snap.LockerCoffins);
            }
            else if (!hasSelection && canvas.LeftClicked)
            {
                _paintedSlotsThisDrag.Add(targetPaintSlot);
                SendAction(new MorgueBuryMsg(targetPaintSlot, 0), NecropolisProtocol.MsgBuryCoffin);
                _lockerCacheDirty = true;
            }
        }

        ui.EndCanvas();

        ui.BeginDragDropTarget();
        if (ui.AcceptDragDropPayload("NECRO_COFFIN", out byte[]? payload, OverlayDragDropFlags.AcceptNoDrawDefaultRect)
            && !_suppressDragDropUntilLmbUp
            && payload is { Length: >= 8 }
            && _hoveredSlotId >= 0
            && !buriedMap.ContainsKey(_hoveredSlotId))
        {
            long droppedId = BitConverter.ToInt64(payload, 0);
            _selectedLockerIds.Remove(droppedId);
            if (_selectedLockerId == droppedId)
            {
                _selectedLockerId = 0;
                _selectedStackKey = null;
            }
            SendAction(new MorgueBuryMsg(_hoveredSlotId, droppedId), NecropolisProtocol.MsgBuryCoffin);
            _lockerCacheDirty = true;
            _draggingLockerItem = null;
        }
        ui.EndDragDropTarget();
        if (_draggingLockerItem is not null && !lmbDown)
            _draggingLockerItem = null;
        _wasLmbDown = lmbDown;

        if (_hoveredSlotId >= 0 && !isDragging && canvas.IsHovered)
        {
            ui.BeginTooltip();
            var node = Slots[_hoveredSlotId];
            if (buriedMap.TryGetValue(_hoveredSlotId, out var g))
            {
                ui.TextColored(CorpseColor(g.CorpseType), $"Grave #{g.SlotId} ({node.X},{node.Y}) - Lv.{g.CorpseLevel} {g.CorpseType}");
                ui.TextDisabled($"Monster: {g.MonsterName}");
                var (tagKind, _) = ResolveTagStyle($"{g.ModId} {g.ModText}");
                uint ttPastel = ResolvePastelTagColor(tagKind);
                DrawTagIcon(ui, $"gr_tt_{g.SlotId}", tagKind, ttPastel);
                ui.SameLine(0f, 6f);
                double dispMult = IsEffectScalableByNeighborBonus(g.ModId) ? g.EffectMultiplier : 1.0;
                DrawModTextWithGreenBonus(ui, g.ModText, dispMult, ttPastel);
                bool isPureMeta = !IsEffectScalableByNeighborBonus(g.ModId) || IsCorpseEffectMetaLine(g.ModText);
                double shownMult = isPureMeta ? 1.0 : g.EffectMultiplier;
                uint multCol = shownMult > 1.001 ? OverlayColors.Rgba(90, 245, 115) : OverlayColors.Muted;
                ui.TextColored(multCol, isPureMeta ? "Neighbor Effect Multiplier: N/A (Meta)" : $"Neighbor Effect Multiplier: x{shownMult:0.00}");
                ui.TextDisabled("Right-click to unbury back to Locker.");
            }
            else
            {
                ui.TextColored(PoeGoldText, $"Empty Grave #{node.SlotId} ({node.X},{node.Y})");
                ui.TextDisabled($"Adjacent graves: {node.AdjacentSlotIds.Count}");
                ui.TextDisabled("Left-click to bury selected (or first) coffin.");
            }
            ui.EndTooltip();
        }
    }

    void DrawPreviewPanel(IOverlayDraw ui, MorgueStateSyncMsg snap)
    {
        ui.TextColored(PoeGoldText, "Live Preview & Craft");
        ui.Separator();

        if (snap.AvailableArchetypes.Count > 0)
        {
            ui.SetNextItemWidth(-1f);
            int idx = Math.Clamp(_selectedArchetypeIndex, 0, snap.AvailableArchetypes.Count - 1);
            if (ui.Combo("##necro_arch", ref idx, snap.AvailableArchetypes))
            {
                _selectedArchetypeIndex = idx;
                RequestState(snap.AvailableArchetypes[idx]);
            }
        }

        bool canCraft = snap.BuriedGraves.Count > 0 && snap.RewardTray.Count == 0;
        ui.BeginDisabled(!canCraft);
        ui.PushStyleColor(OverlayStyleColor.Button, PoeCraftBtn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, PoeCraftBtnHover);
        if (ui.Button("CRAFT ITEM##necro_craft_btn", -1f, 34f))
        {
            string? arch = snap.AvailableArchetypes.ElementAtOrDefault(_selectedArchetypeIndex);
            SendAction(new MorgueCraftMsg(arch), NecropolisProtocol.MsgExecuteCraft);
        }
        ui.PopStyleColor(2);
        ui.EndDisabled();

        if (_simInFlight && (Stopwatch.GetTimestamp() - _simInFlightSinceTicks) > (long)(5.0 * Stopwatch.Frequency))
            _simInFlight = false;

        bool canEstimate = snap.BuriedGraves.Count > 0
            && snap.RewardTray.Count == 0
            && snap.Preview is { TopBases.Count: > 0 }
            && !_simInFlight;
        ui.BeginDisabled(!canEstimate);
        ui.PushStyleColor(OverlayStyleColor.Button, PoeEstimateBtn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, PoeEstimateBtnHover);
        if (ui.Button("Estimate Result##necro_estimate_btn", -1f, 24f))
        {
            _simInFlight = true;
            _simInFlightSinceTicks = Stopwatch.GetTimestamp();
            _simStale = false;
            string? arch = snap.AvailableArchetypes.ElementAtOrDefault(_selectedArchetypeIndex);
            SendAction(new MorgueEstimateCraftResultMsg(arch), NecropolisProtocol.MsgEstimateCraftResult);
        }
        ui.PopStyleColor(2);
        ui.EndDisabled();

        if (snap.RewardTray.Count > 0)
            ui.TextWrapped("Claim items from Reward Tray first!", OverlayColors.Warn);
        else if (snap.BuriedGraves.Count == 0)
            ui.TextWrapped("Bury at least 1 coffin to preview & craft.", OverlayColors.Muted);

        ui.Separator();

        var p = snap.Preview;
        if (p is null)
            return;

        ui.BeginChild("necro_preview_scroll", 0f, 0f, OverlayChildFlags.None);

        ui.TextWrapped($"Target: {p.TargetCraftItemTypeName}", PoeGoldText);
        ui.TextWrapped($"Final iLvl: {p.FinalItemLevel} (Avg Corpse Lv.{p.AverageCorpseLevel})", OverlayColors.Text);

        ui.TextWrapped(_cachedGlobalTierHintText, p.GlobalTierRating > 0 ? OverlayColors.Ok : OverlayColors.Muted);

        ui.SeparatorText("Top-5 Probable Bases");
        if (p.TopBases.Count == 0)
        {
            ui.TextDisabled("No matching base types.");
        }
        else
        {
            ui.PushStyleColor(OverlayStyleColor.PlotHistogram, OverlayColors.Rgba(176, 132, 54, 230));
            foreach (var b in p.TopBases)
            {
                float frac = Math.Clamp((float)(b.ProbabilityPct / 100.0), 0f, 1f);
                ui.ProgressBar(frac, -1f, 18f, $"{b.Name} ({b.ProbabilityPct:0.#}%)");
            }
            ui.PopStyleColor();
        }

        // Active Craft Modifiers (only non-zero effects)
        if (_cachedActiveMods.Count > 0)
        {
            ui.SeparatorText("Active Craft Modifiers");
            foreach (var line in _cachedActiveMods)
            {
                if (line.TagWord is null)
                {
                    if (line.MutedSuffix is null)
                    {
                        ui.TextWrapped(line.Prefix, line.BaseColor);
                    }
                    else
                    {
                        ui.TextColored(line.BaseColor, line.Prefix);
                        ui.SameLine(0f, 0f);
                        ui.TextWrapped(line.MutedSuffix, LevelMutedGray);
                    }
                }
                else
                {
                    ui.TextColored(line.BaseColor, line.Prefix);
                    ui.SameLine(0f, 0f);
                    ui.TextColored(line.TagColor, line.TagWord);
                    ui.SameLine(0f, 0f);
                    if (line.MutedSuffix is null)
                    {
                        ui.TextWrapped(line.Suffix, line.BaseColor);
                    }
                    else
                    {
                        ui.TextColored(line.BaseColor, line.Suffix);
                        ui.SameLine(0f, 0f);
                        ui.TextWrapped(line.MutedSuffix, LevelMutedGray);
                    }
                }
            }
        }

        if (_cachedActiveTagWeights.Count > 0)
        {
            ui.SeparatorText("Tag Multipliers");
            foreach (var item in _cachedActiveTagWeights)
            {
                DrawTagIcon(ui, $"pv_tag_{item.Tag}", item.Kind, item.TagPastelColor);
                ui.SameLine(0f, 6f);
                ui.TextColored(item.TagPastelColor, item.TagTitle);
                ui.SameLine(0f, 0f);
                ui.TextWrapped(item.RestLabel, item.BaseColor);
            }
        }

        ui.EndChild();
    }

    void RebuildStateCaches(MorgueStateSyncMsg msg)
    {
        _cachedBuriedMap.Clear();
        _cachedBufferSet.Clear();
        foreach (var g in msg.BuriedGraves)
        {
            _cachedBuriedMap[g.SlotId] = g;
            if (g.ModId.Contains("Adjacent", StringComparison.OrdinalIgnoreCase) ||
                g.ModId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase) ||
                g.ModId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase) ||
                g.ModId.Equals("ReplaceWithRandomModAOE", StringComparison.OrdinalIgnoreCase) ||
                g.ModText.Contains("Adjacent", StringComparison.OrdinalIgnoreCase))
            {
                _cachedBufferSet.Add(g.SlotId);
            }
        }

        _cachedActiveMods.Clear();
        _cachedActiveTagWeights.Clear();
        _cachedGlobalTierHintText = "Tier Rating: +0 (all tiers possible)";
        if (msg.Preview is { } p)
        {
            _cachedGlobalTierHintText = p.GlobalTierRating > 0
                ? $"Tier Rating: +{p.GlobalTierRating:0.#} ({p.GlobalTierCutHint ?? "removes low-tier mods"})"
                : "Tier Rating: +0 (all tiers possible)";
            if (p.GlobalTierRating > 0)
                _cachedActiveMods.Add(new ActiveModLine(
                    $"+{p.GlobalTierRating:0.#} Global Tier Rating",
                    null,
                    string.Empty,
                    string.IsNullOrEmpty(p.GlobalTierCutHint) ? null : $" ({p.GlobalTierCutHint})",
                    OverlayColors.Ok,
                    OverlayColors.Ok));
            foreach (var t in p.TagEffects.Where(t => t.TierRating > 0.01))
            {
                uint tagCol = ResolvePastelTagColor(ResolveTagStyle(t.Tag).Kind);
                _cachedActiveMods.Add(new ActiveModLine(
                    $"+{t.TierRating:0.#} ",
                    TitleCase(t.Tag),
                    " Tier Rating",
                    string.IsNullOrEmpty(t.TierCutHint) ? null : $" ({t.TierCutHint})",
                    OverlayColors.Ok,
                    tagCol));
            }
            if (p.ExplicitModDelta != 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.ExplicitModDelta:+#;-#;0} Explicit Modifiers", null, string.Empty, null, p.ExplicitModDelta > 0 ? OverlayColors.Ok : OverlayColors.Warn, OverlayColors.Ok));
            if (p.QualityBonus > 0)
                _cachedActiveMods.Add(new ActiveModLine($"+{p.QualityBonus}% Quality", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.FractureChancePct > 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.FractureChancePct:0.#}% Chance to Fracture", null, string.Empty, null, PoeGoldText, PoeGoldText));
            if (p.SplitChancePct > 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.SplitChancePct:0.#}% Chance to Split", null, string.Empty, null, OverlayColors.Accent, OverlayColors.Accent));
            if (p.MirrorChancePct > 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.MirrorChancePct:0.#}% Chance to Mirror", null, string.Empty, null, OverlayColors.Accent, OverlayColors.Accent));
            if (p.AdditionalCopyChancePct > 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.AdditionalCopyChancePct:0.#}% Additional Copy", null, string.Empty, null, OverlayColors.Accent, OverlayColors.Accent));
            if (p.UniqueCraftChancePct > 0)
                _cachedActiveMods.Add(new ActiveModLine($"{p.UniqueCraftChancePct:0.#}% Unique Chance{(p.UniqueFamily is not null ? $" ({p.UniqueFamily})" : "")}", null, string.Empty, null, PoeGoldText, PoeGoldText));
            if (p.AddShaperOrElderInfluence)
                _cachedActiveMods.Add(new ActiveModLine("Adds Shaper or Elder Influence", null, string.Empty, null, OverlayColors.Warn, OverlayColors.Warn));
            if (p.AddConquerorInfluence)
                _cachedActiveMods.Add(new ActiveModLine("Adds Conqueror Influence", null, string.Empty, null, OverlayColors.Warn, OverlayColors.Warn));
            if (p.CorruptItem)
                _cachedActiveMods.Add(new ActiveModLine($"Corrupts Item ({p.CorruptedImplicitChancePct:0.#}% Implicit)", null, string.Empty, null, OverlayColors.Bad, OverlayColors.Bad));
            if (Math.Abs(p.PrefixWeightBonusPct) > 0.01)
                _cachedActiveMods.Add(new ActiveModLine($"{p.PrefixWeightBonusPct:+#;-#;0}% Prefix Weighting", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (Math.Abs(p.SuffixWeightBonusPct) > 0.01)
                _cachedActiveMods.Add(new ActiveModLine($"{p.SuffixWeightBonusPct:+#;-#;0}% Suffix Weighting", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.ExplicitValueRerolls > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Reroll Explicit Values {p.ExplicitValueRerolls} Times (Keep Best)", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.BaseDefenceRerolls > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Reroll Base Defences {p.BaseDefenceRerolls} Times", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.ImplicitRerolls > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Reroll Implicits {p.ImplicitRerolls} Times", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.SocketRerolls > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Reroll Sockets {p.SocketRerolls} Times", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.LinkRerolls > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Reroll Links {p.LinkRerolls} Times", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.MinLinkedSockets > 0)
            {
                string linkLabel = p.MaxPossibleBaseSockets > 0 && p.MinLinkedSockets >= p.MaxPossibleBaseSockets
                    ? $"Minimum {p.MinLinkedSockets} Linked Sockets (Base Cap: {p.MaxPossibleBaseSockets})"
                    : $"Minimum {p.MinLinkedSockets} Linked Sockets";
                _cachedActiveMods.Add(new ActiveModLine(linkLabel, null, string.Empty, null, OverlayColors.Accent, OverlayColors.Accent));
            }
            if (p.RollBaseHigherLevelCount > 0)
                _cachedActiveMods.Add(new ActiveModLine($"Roll Base {p.RollBaseHigherLevelCount} Times for Highest Level", null, string.Empty, null, OverlayColors.Ok, OverlayColors.Ok));
            if (p.SpecialEffects is { Count: > 0 })
            {
                foreach (string eff in p.SpecialEffects)
                    _cachedActiveMods.Add(new ActiveModLine(eff, null, string.Empty, null, OverlayColors.Accent, OverlayColors.Accent));
            }

            foreach (var t in p.TagEffects
                .Where(t => Math.Abs(t.WeightBonusPct) > 0.01 || Math.Abs(t.CondensingPct) > 0.01)
                .OrderByDescending(t => t.WeightBonusPct))
            {
                uint col = (t.WeightBonusPct < -0.01 || (t.CondensingPct > 0.01 && t.WeightBonusPct <= 0.01))
                    ? OverlayColors.Bad
                    : OverlayColors.Ok;
                var parts = new List<string>();
                if (Math.Abs(t.WeightBonusPct) > 0.01)
                    parts.Add(t.WeightBonusPct >= 0 ? $"+{t.WeightBonusPct:0.#}% More" : $"{t.WeightBonusPct:0.#}% Scarcer");
                if (t.CondensingPct > 0.01)
                    parts.Add($"{t.CondensingPct:0.#}% Scarcer Modifiers");
                var kind = ResolveTagStyle(t.Tag).Kind;
                _cachedActiveTagWeights.Add(new ActiveTagWeightLine(
                    t.Tag,
                    kind,
                    TitleCase(t.Tag),
                    $": {string.Join(" | ", parts)}",
                    col,
                    ResolvePastelTagColor(kind)));
            }
        }

        _lockerCacheDirty = true;
        _deleteMatchCountDirty = true;

        long simSig = ComputeCraftConfigSignature(msg);
        if (msg.Simulation is { } sim)
        {
            _simInFlight = false;
            _simStale = false;
            _lastSimSignature = simSig;
            _cachedSimulation = sim;
            _cachedSimMoreLikely.Clear();
            _cachedSimLessLikely.Clear();
            _cachedSimMetaSummary = string.Empty;

            if (msg.Preview is { } pv &&
                (pv.ExplicitModDelta != 0 || pv.FractureChancePct > 0 || pv.SplitChancePct > 0 ||
                 pv.AdditionalCopyChancePct > 0 || pv.MirrorChancePct > 0))
            {
                var metaParts = new List<string>(5) { $"Avg mods: ~{sim.AvgExplicitMods:0.0}" };
                if (pv.FractureChancePct > 0) metaParts.Add($"Fracture: {pv.FractureChancePct:0.#}%");
                if (pv.SplitChancePct > 0) metaParts.Add($"Split: {pv.SplitChancePct:0.#}%");
                if (pv.AdditionalCopyChancePct > 0) metaParts.Add($"Additional Item: {pv.AdditionalCopyChancePct:0.#}%");
                if (pv.MirrorChancePct > 0) metaParts.Add($"Mirror: {pv.MirrorChancePct:0.#}%");
                _cachedSimMetaSummary = string.Join("  |  ", metaParts);
            }

            for (int i = 0; i < sim.TagOdds.Count; i++)
            {
                var t = sim.TagOdds[i];
                string tagTitle = TitleCase(t.Tag);
                uint tagCol = ResolvePastelTagColor(ResolveTagStyle(t.Tag).Kind);
                double delta = t.Chance1PlusPct - t.BaselineChance1PlusPct;
                bool isMoreLikely = delta >= 0.05 || (Math.Abs(delta) < 0.05 && t.Chance1PlusPct >= 20.0);
                uint pctCol = isMoreLikely ? SimMoreLikelyColor : SimLessLikelyColor;

                static string FormatSimPct(double pct) =>
                    pct >= 0.5 ? $"~{pct:0}%" : (pct > 0 ? "<1%" : "~0%");

                string pct1 = FormatSimPct(t.Chance1PlusPct);
                string basePct1 = FormatSimPct(t.BaselineChance1PlusPct);
                var line = new SimOddsLine(
                    CanvasId: $"sim_row_{i}_{t.Tag}",
                    PctText: pct1,
                    MidText: " chance for 1+ ",
                    TagWord: tagTitle,
                    TailText: " modifier",
                    PctColor: pctCol,
                    TagColor: tagCol,
                    Tooltip1Plus: $"1+ modifier: {pct1} (Base: {basePct1})",
                    Tooltip2Plus: $"2+ modifiers: {FormatSimPct(t.Chance2PlusPct)}",
                    Tooltip3Plus: $"3+ modifiers: {FormatSimPct(t.Chance3PlusPct)}");

                if (isMoreLikely)
                    _cachedSimMoreLikely.Add(line);
                else
                    _cachedSimLessLikely.Add(line);
            }
        }
        else if (msg.BuriedGraves.Count == 0 || msg.RewardTray.Count > 0)
        {
            _simInFlight = false;
            _simStale = false;
            _lastSimSignature = 0;
            _cachedSimulation = null;
            _cachedSimMetaSummary = string.Empty;
            _cachedSimMoreLikely.Clear();
            _cachedSimLessLikely.Clear();
        }
        else if (_cachedSimulation is not null && simSig != _lastSimSignature)
        {
            _simStale = true;
            _simInFlight = false;
        }
    }

    static long ComputeCraftConfigSignature(MorgueStateSyncMsg msg)
    {
        if (msg.BuriedGraves.Count == 0)
            return 0;

        var hc = new HashCode();
        hc.Add(msg.SelectedArchetype, StringComparer.OrdinalIgnoreCase);
        hc.Add(msg.Preview?.TargetCraftItemTypeName ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        hc.Add(msg.Preview?.FinalItemLevel ?? 0);
        hc.Add(msg.BuriedGraves.Count);
        foreach (var g in msg.BuriedGraves)
        {
            hc.Add(g.SlotId);
            hc.Add(g.CorpseLevel);
            hc.Add(g.CorpseType, StringComparer.Ordinal);
            hc.Add(g.ModId, StringComparer.Ordinal);
            hc.Add(g.EffectMultiplier);
        }
        return hc.ToHashCode();
    }

    List<CachedCoffinStack> GetCachedFilteredStacks(List<MorgueLockerItemDto> coffins, int maxModChars, int maxSidebarChars = 64)
    {
        if (!_lockerCacheDirty &&
            ReferenceEquals(coffins, _cachedCoffinsRef) &&
            _cachedCorpseFilter == _corpseFilterIndex &&
            _cachedBaseTagFilter == _baseTagFilterIndex &&
            _cachedModTypeFilter == _modTypeFilterIndex &&
            _cachedMoreFilter == _moreFilterTag &&
            _cachedSearch == _searchQuery &&
            _cachedMaxModChars == maxModChars &&
            _cachedMaxSidebarChars == maxSidebarChars &&
            _cachedSortMode == _sortMode &&
            _cachedSortDescending == _sortDescending)
        {
            return _cachedStacks;
        }

        _cachedCoffinsRef = coffins;
        _cachedStacks.Clear();
        var byKey = new Dictionary<CoffinStackKey, CachedCoffinStack>();
        var filtered = FilterLockerCoffins(coffins);
        foreach (var c in filtered)
        {
            var key = new CoffinStackKey(c.CorpseLevel, c.CorpseType, c.ModId, c.ModText);
            if (byKey.TryGetValue(key, out var existing))
            {
                existing.Items.Add(c);
                continue;
            }

            var (tagKind, tagColor) = ResolveTagStyle($"{c.ModId} {c.ModText}");
            uint pastelTagColor = ResolvePastelTagColor(tagKind);
            var (tagChipBg, _, tagChipBorder) = ComputeChipColors(tagColor, active: true);
            uint typeCol = CorpseColor(c.CorpseType);
            CorpseKind corpseKind = ResolveCorpseKind(c.CorpseType);
            string typeText = c.IsAdjacencyBuffer ? $"{c.CorpseType} [BUF]" : c.CorpseType;
            string stackId = $"{c.CorpseLevel}|{c.CorpseType}|{c.ModId}|{c.ModText}";
            string cleanMod = c.ModText.Replace('—', '-').Replace('–', '-');
            var stack = new CachedCoffinStack
            {
                Key = key,
                StackId = stackId,
                Items = [c],
                CorpseKind = corpseKind,
                TagKind = tagKind,
                TagColor = tagColor,
                PastelTagColor = pastelTagColor,
                TypeColor = typeCol,
                SidebarCanvasId = $"sb_row_{stackId}",
                SidebarLevelText = $"Lv.{c.CorpseLevel} ",
                SidebarTypeText = typeText,
                SidebarModText = TruncateCellText(cleanMod, maxSidebarChars),
                GridHeaderLeft = $"Lv.{c.CorpseLevel}",
                GridCatText = typeText,
                GridCellId = $"grid_stk_{stackId}",
                GridTooltipId = $"grid_tt_{stackId}",
                GridTruncatedSummary = TruncateCellText(cleanMod, maxModChars),
                GridTagLabel = ResolveShortCardTag(c.ModId, c.ModText, tagKind),
                GridTagChipBg = tagChipBg,
                GridTagChipBorder = tagChipBorder,
            };
            byKey[key] = stack;
            _cachedStacks.Add(stack);
        }

        for (int i = 0; i < _cachedStacks.Count; i++)
            _cachedStacks[i].SidebarCountText = $"×{_cachedStacks[i].Count}";

        if (_sortMode == LockerSortMode.Stack)
        {
            _cachedStacks.Sort((a, b) =>
            {
                int cmp = _sortDescending ? b.Count.CompareTo(a.Count) : a.Count.CompareTo(b.Count);
                return cmp != 0 ? cmp : b.Representative.CorpseLevel.CompareTo(a.Representative.CorpseLevel);
            });
        }
        else if (_sortMode == LockerSortMode.Level)
        {
            _cachedStacks.Sort((a, b) =>
            {
                int cmp = _sortDescending
                    ? b.Representative.CorpseLevel.CompareTo(a.Representative.CorpseLevel)
                    : a.Representative.CorpseLevel.CompareTo(b.Representative.CorpseLevel);
                return cmp != 0 ? cmp : b.Count.CompareTo(a.Count);
            });
        }

        _lockerCacheDirty = false;
        _cachedCorpseFilter = _corpseFilterIndex;
        _cachedBaseTagFilter = _baseTagFilterIndex;
        _cachedModTypeFilter = _modTypeFilterIndex;
        _cachedMoreFilter = _moreFilterTag;
        _cachedSearch = _searchQuery;
        _cachedMaxModChars = maxModChars;
        _cachedMaxSidebarChars = maxSidebarChars;
        _cachedSortMode = _sortMode;
        _cachedSortDescending = _sortDescending;
        return _cachedStacks;
    }

    static int FindHoveredGraveSlot(
        float hitX,
        float hitY,
        float pad,
        float cellW,
        float cellH,
        float boxW,
        float boxH,
        float insetX,
        float insetY)
    {
        for (int i = 0; i < Slots.Length; i++)
        {
            var s = Slots[i];
            float x0 = pad + s.X * cellW + (cellW - boxW) * 0.5f + insetX;
            float y0 = pad + s.Y * cellH + (cellH - boxH) * 0.5f + insetY;
            float x1 = x0 + boxW - insetX * 2f;
            float y1 = y0 + boxH - insetY * 2f;
            if (hitX >= x0 && hitX <= x1 && hitY >= y0 && hitY <= y1)
                return s.SlotId;
        }
        return -1;
    }

    long FindNextPaintLockerId(List<MorgueLockerItemDto> locker)
    {
        if (_selectedLockerIds.Count > 0)
        {
            foreach (var c in locker)
            {
                if (_selectedLockerIds.Contains(c.Id) && !_paintedLockerIdsThisDrag.Contains(c.Id))
                    return c.Id;
            }
        }

        if (_selectedLockerId > 0)
        {
            if (!_paintedLockerIdsThisDrag.Contains(_selectedLockerId) &&
                locker.Any(c => c.Id == _selectedLockerId))
            {
                return _selectedLockerId;
            }
        }

        if (_selectedStackKey is { } sk)
        {
            foreach (var c in locker)
            {
                if (!_paintedLockerIdsThisDrag.Contains(c.Id) &&
                    c.CorpseLevel == sk.CorpseLevel &&
                    string.Equals(c.CorpseType, sk.CorpseType, StringComparison.Ordinal) &&
                    string.Equals(c.ModId, sk.ModId, StringComparison.Ordinal) &&
                    string.Equals(c.ModText, sk.ModText, StringComparison.Ordinal))
                {
                    return c.Id;
                }
            }
        }
        return 0;
    }

    static bool StackContainsId(List<MorgueLockerItemDto> items, long id)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Id == id)
                return true;
        }
        return false;
    }

    static bool HasRowBuffAtY(Dictionary<int, MorgueGraveDto> buriedMap, int y)
    {
        foreach (var g in buriedMap.Values)
        {
            if (Slots[g.SlotId].Y == y && g.ModId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool HasColBuffAtX(Dictionary<int, MorgueGraveDto> buriedMap, int x)
    {
        foreach (var g in buriedMap.Values)
        {
            if (Slots[g.SlotId].X == x && g.ModId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool IsEffectScalableByNeighborBonus(string modId) =>
        !modId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase) &&
        !modId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase) &&
        !modId.Contains("CorpseEffect", StringComparison.OrdinalIgnoreCase) &&
        !modId.Contains("Corrupt", StringComparison.OrdinalIgnoreCase) &&
        !modId.Contains("Influence", StringComparison.OrdinalIgnoreCase);

    static bool IsCorpseEffectMetaLine(string line) =>
        line.Contains("Corpse Effect", StringComparison.OrdinalIgnoreCase) ||
        (line.Contains("Effect of", StringComparison.OrdinalIgnoreCase) &&
         (line.Contains("Corpse", StringComparison.OrdinalIgnoreCase) ||
          line.Contains("Row", StringComparison.OrdinalIgnoreCase) ||
          line.Contains("Column", StringComparison.OrdinalIgnoreCase) ||
          line.Contains("Adjacent", StringComparison.OrdinalIgnoreCase)));

    static void DrawDragPreviewTooltip(
        IOverlayDraw ui,
        MorgueLockerItemDto item,
        int targetSlotId,
        Dictionary<int, MorgueGraveDto> buriedMap,
        double adjacencyEffectMultiplier,
        List<string> sourcesScratch)
    {
        var (tagKind, tagColor) = ResolveTagStyle($"{item.ModId} {item.ModText}");
        var (chipBg, _, chipBorder) = ComputeChipColors(tagColor, active: true);
        string tagLabel = tagKind.ToString();
        float tagChipW = MathF.Max(34f, ui.CalcTextSize(tagLabel).X + 12f);

        ui.BeginCanvas("drag_tt_chip", tagChipW, 17f, chipBg);
        ui.CanvasRect(0f, 0f, tagChipW, 17f, chipBorder, filled: false, thickness: 1.0f);
        ui.CanvasText(6f, 2f, ChipTextWhite, tagLabel);
        ui.EndCanvas();
        ui.SameLine(0f, 6f);

        uint typeCol = CorpseColor(item.CorpseType);
        uint pastelTagCol = ResolvePastelTagColor(tagKind);
        uint brightGreen = OverlayColors.Rgba(90, 245, 115);
        ui.TextColored(typeCol, $"Lv.{item.CorpseLevel} {item.CorpseType} ({item.MonsterName})");

        if (targetSlotId < 0)
        {
            ui.TextDisabled("Drag onto an empty Grave #0..63 to bury");
            ui.TextColored(pastelTagCol, item.ModText);
            return;
        }

        if (buriedMap.ContainsKey(targetSlotId))
        {
            ui.TextColored(OverlayColors.Bad, $"Grave #{targetSlotId} (Occupied)");
            ui.TextColored(pastelTagCol, item.ModText);
            return;
        }

        var (mult, bonusPct) = ComputeLiveDropMultiplier(item, targetSlotId, buriedMap, adjacencyEffectMultiplier, sourcesScratch);
        bool isPureMeta = !IsEffectScalableByNeighborBonus(item.ModId) || IsCorpseEffectMetaLine(item.ModText);
        double effectiveMult = isPureMeta ? 1.0 : mult;
        ui.TextColored(PoeGoldText, $"Target: Grave #{targetSlotId}");
        if (!isPureMeta && bonusPct > 0.01 && effectiveMult > 1.001)
        {
            ui.SameLine(0f, 8f);
            ui.TextColored(brightGreen, $"x{effectiveMult:0.##} (+{bonusPct:0.#}%)");
        }

        DrawModTextWithGreenBonus(ui, item.ModText, effectiveMult, pastelTagCol);

        if (!isPureMeta && sourcesScratch.Count > 0 && effectiveMult > 1.001)
            ui.TextColored(OverlayColors.Rgba(125, 220, 140), $"Bonuses: {string.Join(", ", sourcesScratch)}");
    }

    static (double Multiplier, double BonusPct) ComputeLiveDropMultiplier(
        MorgueLockerItemDto item,
        int targetSlotId,
        Dictionary<int, MorgueGraveDto> buriedMap,
        double adjacencyEffectMultiplier,
        List<string> sources)
    {
        sources.Clear();
        double bonusPct = 0.0;
        double adjMult = double.IsFinite(adjacencyEffectMultiplier)
            ? Math.Clamp(adjacencyEffectMultiplier, 0.5, 2.0)
            : 1.0;
        var targetNode = Slots[targetSlotId];

        foreach (var g in buriedMap.Values)
        {
            var gNode = Slots[g.SlotId];
            if (gNode.Y == targetNode.Y && g.ModId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase) &&
                TryExtractFirstNumber(g.ModText, out double rowPct, out _))
            {
                double scaled = rowPct * adjMult;
                bonusPct += scaled;
                sources.Add($"+{scaled:0.#}% Row (#{g.SlotId})");
            }
            else if (gNode.X == targetNode.X && g.ModId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase) &&
                     TryExtractFirstNumber(g.ModText, out double colPct, out _))
            {
                double scaled = colPct * adjMult;
                bonusPct += scaled;
                sources.Add($"+{scaled:0.#}% Col (#{g.SlotId})");
            }
            else if (targetNode.AdjacentSlotIds.Contains(g.SlotId) &&
                     TryMatchAdjacentCorpseType(g.ModId, g.ModText, out string? adjType) &&
                     string.Equals(item.CorpseType, adjType, StringComparison.OrdinalIgnoreCase) &&
                     TryExtractFirstNumber(g.ModText, out double adjPct, out _))
            {
                double scaled = adjPct * adjMult;
                bonusPct += scaled;
                sources.Add($"+{scaled:0.#}% Adj {adjType} (#{g.SlotId})");
            }
        }

        double mult = Math.Max(0.0, 1.0 + bonusPct / 100.0);
        return (mult, bonusPct);
    }

    void TryBuryNextSelectedInSlot(int slotId, List<MorgueLockerItemDto> locker)
    {
        long nextId = FindNextPaintLockerId(locker);
        if (nextId <= 0)
            return;

        _paintedSlotsThisDrag.Add(slotId);
        _paintedLockerIdsThisDrag.Add(nextId);
        _selectedLockerIds.Remove(nextId);
        if (_selectedLockerId == nextId)
        {
            long replacement = FindNextPaintLockerId(locker);
            _selectedLockerId = replacement;
            if (replacement == 0)
                _selectedStackKey = null;
        }
        SendAction(new MorgueBuryMsg(slotId, nextId), NecropolisProtocol.MsgBuryCoffin);
        _lockerCacheDirty = true;
    }

    void ResetDragAndPaintState()
    {
        _draggingLockerItem = null;
        _isPaintingGraves = false;
        _isLmbDown = false;
        _wasLmbDown = false;
        _hoveredSlotId = -1;
        _paintedSlotsThisDrag.Clear();
        _paintedLockerIdsThisDrag.Clear();
        _dragHighlightSlots.Clear();
    }

    static void DrawModTextWithGreenBonus(IOverlayDraw ui, string modText, double mult, uint? baseTextColor = null)
    {
        if (string.IsNullOrEmpty(modText))
            return;

        if (modText.Contains("; ", StringComparison.Ordinal))
        {
            string[] segments = modText.Split("; ");
            for (int i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                {
                    ui.SameLine(0f, 0f);
                    if (baseTextColor is { } sepCol) ui.TextColored(sepCol, "; ");
                    else ui.Text("; ");
                    ui.SameLine(0f, 0f);
                }
                DrawModSegmentWithGreenBonus(ui, segments[i], IsCorpseEffectMetaLine(segments[i]) ? 1.0 : mult, baseTextColor);
            }
            return;
        }

        DrawModSegmentWithGreenBonus(ui, modText, IsCorpseEffectMetaLine(modText) ? 1.0 : mult, baseTextColor);
    }

    static void DrawModSegmentWithGreenBonus(IOverlayDraw ui, string modText, double mult, uint? baseTextColor = null)
    {
        double bonusFraction = mult - 1.0;
        if (bonusFraction <= 0.001 || string.IsNullOrEmpty(modText) ||
            !TryExtractFirstNumberSpan(modText, out double baseVal, out bool hasPct, out int splitIdx))
        {
            if (baseTextColor is { } col)
                ui.TextColored(col, modText);
            else
                ui.Text(modText);
            return;
        }

        double delta = baseVal * bonusFraction;
        if (Math.Abs(delta) < 0.05)
        {
            if (baseTextColor is { } col)
                ui.TextColored(col, modText);
            else
                ui.Text(modText);
            return;
        }

        string deltaStr = Math.Abs(delta - Math.Round(delta)) < 0.05
            ? Math.Round(delta).ToString("0", CultureInfo.InvariantCulture)
            : delta.ToString("0.#", CultureInfo.InvariantCulture);
        string sign = delta >= 0 ? "+" : "";
        string pct = hasPct ? "%" : "";
        string prefixAndNum = modText[..splitIdx];
        string tail = modText[splitIdx..];

        if (baseTextColor is { } c1)
            ui.TextColored(c1, prefixAndNum);
        else
            ui.Text(prefixAndNum);

        ui.SameLine(0f, 4f);
        ui.TextColored(OverlayColors.Rgba(90, 245, 115), $"({sign}{deltaStr}{pct})");

        if (!string.IsNullOrEmpty(tail))
        {
            ui.SameLine(0f, 0f);
            if (baseTextColor is { } c2)
                ui.TextColored(c2, tail);
            else
                ui.Text(tail);
        }
    }

    static uint ScaleAlpha(uint abgr, float alphaMul)
    {
        if (alphaMul >= 0.999f)
            return abgr;
        byte a = (byte)Math.Clamp((int)(((abgr >> 24) & 0xFF) * alphaMul), 0, 255);
        return (abgr & 0x00FFFFFFu) | ((uint)a << 24);
    }

    static string ResolveShortCardTag(string modId, string modText, TagKind kind)
    {
        if (kind != TagKind.Special)
            return kind == TagKind.Resistance ? "Resist" : kind.ToString();
        if (modId.Contains("Condensing", StringComparison.OrdinalIgnoreCase) || modText.Contains("Tier Rating", StringComparison.OrdinalIgnoreCase))
            return modText.Contains("Scarcer", StringComparison.OrdinalIgnoreCase) ? "Scarcer" : "Tier Rating";
        if (modId.Contains("Adjacent", StringComparison.OrdinalIgnoreCase) || modId.Contains("RowEffect", StringComparison.OrdinalIgnoreCase) || modId.Contains("ColumnEffect", StringComparison.OrdinalIgnoreCase))
            return "Adj";
        if (modId.Contains("Fracture", StringComparison.OrdinalIgnoreCase)) return "Fracture";
        if (modId.Contains("Split", StringComparison.OrdinalIgnoreCase)) return "Split";
        if (modId.Contains("Mirror", StringComparison.OrdinalIgnoreCase)) return "Mirror";
        if (modId.Contains("AdditionalItem", StringComparison.OrdinalIgnoreCase)) return "Copy";
        if (modId.Contains("Quality", StringComparison.OrdinalIgnoreCase)) return "Quality";
        if (modId.Contains("Explicit", StringComparison.OrdinalIgnoreCase)) return "Explicit";
        if (modId.Contains("Corrupt", StringComparison.OrdinalIgnoreCase)) return "Corrupt";
        return "Special";
    }

    static bool TryExtractFirstNumberSpan(string text, out double value, out bool isPercent, out int splitIndex)
    {
        value = 0;
        isPercent = false;
        splitIndex = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsDigit(text[i]))
            {
                int start = (i > 0 && (text[i - 1] == '+' || text[i - 1] == '-')) ? i - 1 : i;
                int end = i + 1;
                bool dot = false;
                while (end < text.Length && (char.IsDigit(text[end]) || (text[end] == '.' && !dot)))
                {
                    if (text[end] == '.') dot = true;
                    end++;
                }
                isPercent = end < text.Length && text[end] == '%';
                splitIndex = isPercent ? end + 1 : end;
                return double.TryParse(text.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }
        }
        return false;
    }

    static bool TryExtractFirstNumber(string text, out double value, out bool isPercent) =>
        TryExtractFirstNumberSpan(text, out value, out isPercent, out _);

    static bool TryMatchAdjacentCorpseType(string modId, string modText, out string? corpseType)
    {
        corpseType = null;
        if (!modId.Contains("Adjacent", StringComparison.OrdinalIgnoreCase) &&
            !modId.Contains("CorpseEffect", StringComparison.OrdinalIgnoreCase) &&
            !modText.Contains("Adjacent", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] types = ["Beast", "Undead", "Humanoid", "Construct", "Demon", "Eldritch"];
        foreach (string t in types)
        {
            if (modId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                modText.Contains(t, StringComparison.OrdinalIgnoreCase))
            {
                corpseType = t;
                return true;
            }
        }
        return false;
    }

    void DrawEstimatedCraftPanel(IOverlayDraw ui, MorgueStateSyncMsg snap)
    {
        ui.TextColored(SimHeaderColor, "ESTIMATED CRAFT RESULT (SIMULATION)");
        ui.TextWrapped("This is just a simulation of which modifier are likely to roll on craft.", LevelMutedGray);
        bool hasResults = !_simInFlight && !_simStale && _cachedSimulation is not null;
        if (hasResults)
            ui.TextWrapped("You can hover over the values to see all the chances of the tag.", LevelMutedGray);
        ui.Separator();

        if (_simInFlight)
        {
            ui.TextColored(OverlayColors.Accent, "Calculating odds...");
            return;
        }

        if (_simStale)
        {
            ui.TextWrapped("Grid changed - click \"Estimate Result\" to recalculate.", OverlayColors.Warn);
            return;
        }

        if (_cachedSimulation is null)
        {
            ui.TextWrapped("Click \"Estimate Result\" below Craft Item to simulate modifier odds.", OverlayColors.Muted);
            return;
        }

        ui.BeginChild("necro_sim_scroll", 0f, 0f, OverlayChildFlags.None);
        if (!string.IsNullOrEmpty(_cachedSimMetaSummary))
        {
            ui.TextWrapped(_cachedSimMetaSummary, PoeGoldText);
            ui.Separator();
        }

        if (_cachedSimMoreLikely.Count == 0 && _cachedSimLessLikely.Count == 0)
        {
            ui.TextWrapped("No boosted modifier tags on the grid.", OverlayColors.Muted);
        }
        else
        {
            var (availW, _) = ui.GetContentRegionAvail();
            float rowW = MathF.Max(200f, availW);
            float rowH = ui.CalcTextSize("A").Y + 4f;

            if (_cachedSimMoreLikely.Count > 0)
            {
                ui.TextColored(SimMoreLikelyColor, "More Likely");
                DrawSimOddsSection(ui, _cachedSimMoreLikely, rowW, rowH);
            }

            if (_cachedSimLessLikely.Count > 0)
            {
                if (_cachedSimMoreLikely.Count > 0)
                    ui.Separator();
                ui.TextColored(SimLessLikelyColor, "Less Likely");
                DrawSimOddsSection(ui, _cachedSimLessLikely, rowW, rowH);
            }
        }
        ui.EndChild();
    }

    static void DrawSimOddsSection(IOverlayDraw ui, List<SimOddsLine> lines, float rowW, float rowH)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var cell = ui.BeginCanvas(line.CanvasId, rowW, rowH, 0u);
            if (cell.IsHovered)
                ui.CanvasRect(0f, 0f, rowW, rowH, OverlayColors.Rgba(255, 255, 255, 16), filled: true);

            float x = 2f;
            float y = 2f;
            ui.CanvasText(x, y, line.PctColor, line.PctText);
            x += ui.CalcTextSize(line.PctText).X;

            ui.CanvasText(x, y, SimBaseTextColor, line.MidText);
            x += ui.CalcTextSize(line.MidText).X;

            ui.CanvasText(x, y, line.TagColor, line.TagWord);
            x += ui.CalcTextSize(line.TagWord).X;

            ui.CanvasText(x, y, SimBaseTextColor, line.TailText);
            ui.EndCanvas();

            if (cell.IsHovered)
            {
                ui.PushStyleColor(OverlayStyleColor.PopupBg, SimTooltipBg);
                ui.PushStyleColor(OverlayStyleColor.Border, PoeBorder);
                ui.BeginTooltip();
                ui.TextColored(line.TagColor, line.TagWord);
                ui.Separator();
                ui.TextColored(OverlayColors.Text, line.Tooltip1Plus);
                ui.TextColored(OverlayColors.Text, line.Tooltip2Plus);
                ui.TextColored(OverlayColors.Text, line.Tooltip3Plus);
                ui.EndTooltip();
                ui.PopStyleColor(2);
            }
        }
    }

    void DrawRewardTrayPanel(IOverlayDraw ui, MorgueStateSyncMsg snap)
    {
        ui.TextColored(PoeGoldText, $"Reward Tray ({snap.RewardTray.Count})");
        ui.SameLine();
        ui.BeginDisabled(snap.RewardTray.Count == 0);
        if (ui.SmallButton("Claim All##necro_claim_all"))
            SendAction(new MorgueClaimMsg(0), NecropolisProtocol.MsgClaimReward);
        ui.EndDisabled();
        ui.Separator();

        if (snap.RewardTray.Count == 0)
        {
            ui.TextWrapped("Crafted items (including Split / Mirrored / Additional Copies) appear here.", OverlayColors.Muted);
            return;
        }

        ui.BeginChild("necro_tray_scroll", 0f, 0f, OverlayChildFlags.None);
        foreach (var item in snap.RewardTray)
        {
            uint rCol = RarityColor(item.Rarity);
            string namePart = item.Name.Equals(item.BaseName, StringComparison.OrdinalIgnoreCase)
                ? item.BaseName
                : $"{item.Name} ({item.BaseName})";
            string classPart = string.IsNullOrWhiteSpace(item.ItemClass) ? item.Rarity : $"{item.Rarity} {item.ItemClass}";
            string flags = $"{(item.FracturedCount > 0 ? $" [Frac:{item.FracturedCount}]" : "")}{(item.Split ? " [Split]" : "")}{(item.Mirrored ? " [Mirrored]" : "")}{(item.Corrupted ? " [Corrupted]" : "")}";

            if (ui.SmallButton($"Claim##claim_{item.Id}"))
                SendAction(new MorgueClaimMsg(item.Id), NecropolisProtocol.MsgClaimReward);
            ui.SameLine();
            ui.TextWrapped($"{namePart} - {classPart} | iLvl {item.ItemLevel} | Quality {item.Quality}%{flags}", rCol);

            if (item.Mods.Count > 0)
            {
                ui.Indent(14f);
                foreach (var mod in item.Mods)
                {
                    uint modCol = mod.Contains("[Fractured]", StringComparison.Ordinal)
                        ? PoeGoldText
                        : (mod.StartsWith("[I]", StringComparison.Ordinal) ? OverlayColors.Accent : OverlayColors.Text);
                    ui.TextWrapped(mod, modCol);
                }
                ui.Unindent(14f);
            }
            ui.Separator();
        }
        ui.EndChild();
    }

    enum TagKind
    {
        Cold, Fire, Lightning, Chaos, Life, Mana, Speed, Critical,
        Defences, Physical, Resistance, Attribute, Gem, Caster, Attack, Minion, Elemental, Special
    }

    static (TagKind Kind, uint Color) ResolveTagStyle(string text)
    {
        if (ContainsAny(text, "cold", "freeze", "chill"))
            return (TagKind.Cold, OverlayColors.Rgba(120, 215, 255));
        if (ContainsAny(text, "fire", "ignite", "burn"))
            return (TagKind.Fire, OverlayColors.Rgba(255, 120, 55));
        if (ContainsAny(text, "lightning", "shock"))
            return (TagKind.Lightning, OverlayColors.Rgba(255, 230, 75));
        if (ContainsAny(text, "chaos", "poison"))
            return (TagKind.Chaos, OverlayColors.Rgba(205, 105, 245));
        if (ContainsAny(text, "life", "regen"))
            return (TagKind.Life, OverlayColors.Rgba(235, 70, 75));
        if (ContainsAny(text, "mana"))
            return (TagKind.Mana, OverlayColors.Rgba(85, 150, 255));
        if (ContainsAny(text, "speed"))
            return (TagKind.Speed, OverlayColors.Rgba(80, 225, 205));
        if (ContainsAny(text, "crit"))
            return (TagKind.Critical, OverlayColors.Rgba(255, 205, 65));
        if (ContainsAny(text, "defenc", "defens", "armour", "evasion", "energy_shield"))
            return (TagKind.Defences, OverlayColors.Rgba(175, 195, 215));
        if (ContainsAny(text, "physical", "phys"))
            return (TagKind.Physical, OverlayColors.Rgba(210, 165, 115));
        if (ContainsAny(text, "resistance", "resist"))
            return (TagKind.Resistance, OverlayColors.Rgba(140, 210, 130));
        if (ContainsAny(text, "attribute", "attr"))
            return (TagKind.Attribute, OverlayColors.Rgba(225, 175, 95));
        if (ContainsAny(text, "gem"))
            return (TagKind.Gem, OverlayColors.Rgba(95, 215, 180));
        if (ContainsAny(text, "caster", "spell"))
            return (TagKind.Caster, OverlayColors.Rgba(145, 135, 250));
        if (ContainsAny(text, "attack"))
            return (TagKind.Attack, OverlayColors.Rgba(235, 115, 90));
        if (ContainsAny(text, "minion"))
            return (TagKind.Minion, OverlayColors.Rgba(155, 215, 145));
        if (ContainsAny(text, "elemental", "ele"))
            return (TagKind.Elemental, OverlayColors.Rgba(130, 220, 240));
        return (TagKind.Special, PoeGoldText);
    }

    static uint ResolvePastelTagColor(TagKind kind) => kind switch
    {
        TagKind.Cold => OverlayColors.Rgba(154, 208, 236),       // #9AD0EC
        TagKind.Fire => OverlayColors.Rgba(240, 168, 140),       // #F0A88C
        TagKind.Lightning => OverlayColors.Rgba(236, 224, 152),  // #ECE098
        TagKind.Chaos => OverlayColors.Rgba(201, 164, 235),      // #C9A4EB
        TagKind.Life => OverlayColors.Rgba(232, 155, 155),       // #E89B9B
        TagKind.Mana => OverlayColors.Rgba(152, 189, 240),       // #98BDF0
        TagKind.Speed => OverlayColors.Rgba(164, 227, 176),      // #A4E3B0
        TagKind.Critical => OverlayColors.Rgba(240, 208, 142),   // #F0D08E
        TagKind.Defences => OverlayColors.Rgba(176, 202, 232),   // #B0CAE8
        TagKind.Physical => OverlayColors.Rgba(230, 195, 156),   // #E6C39C
        TagKind.Resistance => OverlayColors.Rgba(180, 230, 165), // #B4E6A5
        TagKind.Attribute => OverlayColors.Rgba(232, 196, 150),  // #E8C496
        TagKind.Gem => OverlayColors.Rgba(155, 227, 216),        // #9BE3D8
        TagKind.Caster => OverlayColors.Rgba(168, 184, 240),     // #A8B8F0
        TagKind.Attack => OverlayColors.Rgba(235, 158, 148),     // #EB9E94
        TagKind.Minion => OverlayColors.Rgba(182, 232, 164),     // #B6E8A4
        TagKind.Elemental => OverlayColors.Rgba(156, 220, 232),  // #9CDCE8
        _ => OverlayColors.Rgba(234, 209, 143),                  // #EAD18F (Special/Meta)
    };

    enum CorpseKind
    {
        Unknown,
        Beast,
        Undead,
        Demon,
        Humanoid,
        Construct,
        Eldritch,
    }

    static MorgueLockerItemDto? FindLockerCoffinById(List<MorgueLockerItemDto> coffins, long id)
    {
        for (int i = 0; i < coffins.Count; i++)
        {
            if (coffins[i].Id == id)
                return coffins[i];
        }
        return null;
    }

    static CorpseKind ResolveCorpseKind(string type)
    {
        if (type.Equals("beast", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Beast;
        if (type.Equals("undead", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Undead;
        if (type.Equals("demon", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Demon;
        if (type.Equals("humanoid", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Humanoid;
        if (type.Equals("construct", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Construct;
        if (type.Equals("eldritch", StringComparison.OrdinalIgnoreCase)) return CorpseKind.Eldritch;
        return CorpseKind.Unknown;
    }

    static void DrawCorpseIconOnActiveCanvas(IOverlayDraw ui, float ox, float oy, CorpseKind kind, uint color)
    {
        switch (kind)
        {
            case CorpseKind.Beast:
                // Paw print: central pad + 3 toes
                ui.CanvasCircle(ox + 7f, oy + 9f, 3.1f, color, filled: true);
                ui.CanvasCircle(ox + 3.2f, oy + 4.5f, 1.5f, color, filled: true);
                ui.CanvasCircle(ox + 7f, oy + 3f, 1.5f, color, filled: true);
                ui.CanvasCircle(ox + 10.8f, oy + 4.5f, 1.5f, color, filled: true);
                break;
            case CorpseKind.Undead:
                // Skull: cranium + eye sockets + jaw
                ui.CanvasCircle(ox + 7f, oy + 5.5f, 4.1f, color, filled: false, thickness: 1.5f);
                ui.CanvasCircle(ox + 5.4f, oy + 5.3f, 1.0f, color, filled: true);
                ui.CanvasCircle(ox + 8.6f, oy + 5.3f, 1.0f, color, filled: true);
                ui.CanvasRect(ox + 5f, oy + 9.2f, ox + 9f, oy + 12.4f, color, filled: true);
                break;
            case CorpseKind.Demon:
                // Horned head
                ui.CanvasLine(ox + 2.5f, oy + 1.8f, ox + 4.8f, oy + 5.8f, color, 1.6f);
                ui.CanvasLine(ox + 11.5f, oy + 1.8f, ox + 9.2f, oy + 5.8f, color, 1.6f);
                ui.CanvasTriangle(ox + 3.8f, oy + 5.5f, ox + 10.2f, oy + 5.5f, ox + 7f, oy + 12.4f, color, filled: true);
                break;
            case CorpseKind.Humanoid:
                // Bust silhouette: head + shoulders
                ui.CanvasCircle(ox + 7f, oy + 4f, 2.5f, color, filled: true);
                ui.CanvasTriangle(ox + 2.5f, oy + 12.5f, ox + 11.5f, oy + 12.5f, ox + 7f, oy + 6.5f, color, filled: true);
                break;
            case CorpseKind.Construct:
                // Mechanical gear: square frame + core + cardinal teeth
                ui.CanvasRect(ox + 3.5f, oy + 3.5f, ox + 10.5f, oy + 10.5f, color, filled: false, thickness: 1.5f);
                ui.CanvasCircle(ox + 7f, oy + 7f, 1.7f, color, filled: true);
                ui.CanvasLine(ox + 7f, oy + 1.3f, ox + 7f, oy + 3.5f, color, 1.6f);
                ui.CanvasLine(ox + 7f, oy + 10.5f, ox + 7f, oy + 12.7f, color, 1.6f);
                ui.CanvasLine(ox + 1.3f, oy + 7f, ox + 3.5f, oy + 7f, color, 1.6f);
                ui.CanvasLine(ox + 10.5f, oy + 7f, ox + 12.7f, oy + 7f, color, 1.6f);
                break;
            case CorpseKind.Eldritch:
                // Cosmic eye diamond
                ui.CanvasLine(ox + 1.4f, oy + 7f, ox + 7f, oy + 2.8f, color, 1.4f);
                ui.CanvasLine(ox + 7f, oy + 2.8f, ox + 12.6f, oy + 7f, color, 1.4f);
                ui.CanvasLine(ox + 12.6f, oy + 7f, ox + 7f, oy + 11.2f, color, 1.4f);
                ui.CanvasLine(ox + 7f, oy + 11.2f, ox + 1.4f, oy + 7f, color, 1.4f);
                ui.CanvasCircle(ox + 7f, oy + 7f, 2.1f, color, filled: true);
                break;
            default:
                ui.CanvasCircle(ox + 7f, oy + 7f, 4f, color, filled: false, thickness: 1.4f);
                break;
        }
    }

    static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string n in needles)
        {
            if (haystack.Contains(n, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static void DrawTagBadgeAndLabel(IOverlayDraw ui, string id, string tagOrText, string label, uint? textColorOverride = null)
    {
        var (kind, color) = ResolveTagStyle(tagOrText);
        DrawTagIcon(ui, id, kind, color);
        ui.SameLine(0f, 6f);
        ui.TextWrapped(label, textColorOverride ?? color);
    }

    static void DrawTagIcon(IOverlayDraw ui, string id, TagKind kind, uint color)
    {
        ui.BeginCanvas(id, 14f, 14f, 0u);
        DrawTagIconOnActiveCanvas(ui, 0f, 0f, kind, color);
        ui.EndCanvas();
    }

    static void DrawTagIconOnActiveCanvas(IOverlayDraw ui, float ox, float oy, TagKind kind, uint color)
    {
        switch (kind)
        {
            case TagKind.Cold:
                ui.CanvasLine(ox + 7f, oy + 1f, ox + 7f, oy + 13f, color, 1.4f);
                ui.CanvasLine(ox + 1f, oy + 7f, ox + 13f, oy + 7f, color, 1.4f);
                ui.CanvasLine(ox + 2.5f, oy + 2.5f, ox + 11.5f, oy + 11.5f, color, 1.2f);
                ui.CanvasLine(ox + 11.5f, oy + 2.5f, ox + 2.5f, oy + 11.5f, color, 1.2f);
                break;
            case TagKind.Fire:
                ui.CanvasTriangle(ox + 7f, oy + 1f, ox + 2f, oy + 12f, ox + 12f, oy + 12f, color, filled: true);
                ui.CanvasCircle(ox + 7f, oy + 10f, 2.4f, OverlayColors.Rgba(255, 220, 120), filled: true);
                break;
            case TagKind.Lightning:
                ui.CanvasLine(ox + 9f, oy + 1f, ox + 4f, oy + 7f, color, 1.8f);
                ui.CanvasLine(ox + 4f, oy + 7f, ox + 9f, oy + 7f, color, 1.8f);
                ui.CanvasLine(ox + 9f, oy + 7f, ox + 5f, oy + 13f, color, 1.8f);
                break;
            case TagKind.Chaos:
                ui.CanvasCircle(ox + 7f, oy + 7f, 4.5f, color, filled: false, thickness: 1.5f);
                ui.CanvasLine(ox + 3f, oy + 3f, ox + 11f, oy + 11f, color, 1.3f);
                ui.CanvasLine(ox + 11f, oy + 3f, ox + 3f, oy + 11f, color, 1.3f);
                break;
            case TagKind.Life:
                ui.CanvasRect(ox + 5.5f, oy + 2f, ox + 8.5f, oy + 12f, color, filled: true);
                ui.CanvasRect(ox + 2f, oy + 5.5f, ox + 12f, oy + 8.5f, color, filled: true);
                break;
            case TagKind.Mana:
                ui.CanvasCircle(ox + 7f, oy + 7f, 5f, color, filled: true);
                ui.CanvasCircle(ox + 5.5f, oy + 5.5f, 1.6f, OverlayColors.Rgba(210, 235, 255), filled: true);
                break;
            case TagKind.Speed:
                ui.CanvasLine(ox + 2f, oy + 3f, ox + 7f, oy + 7f, color, 1.6f);
                ui.CanvasLine(ox + 7f, oy + 7f, ox + 2f, oy + 11f, color, 1.6f);
                ui.CanvasLine(ox + 7f, oy + 3f, ox + 12f, oy + 7f, color, 1.6f);
                ui.CanvasLine(ox + 12f, oy + 7f, ox + 7f, oy + 11f, color, 1.6f);
                break;
            case TagKind.Critical:
                ui.CanvasLine(ox + 7f, oy + 1f, ox + 7f, oy + 13f, color, 1.5f);
                ui.CanvasLine(ox + 1f, oy + 7f, ox + 13f, oy + 7f, color, 1.5f);
                ui.CanvasCircle(ox + 7f, oy + 7f, 2.5f, color, filled: true);
                break;
            case TagKind.Defences:
                ui.CanvasRect(ox + 3f, oy + 2f, ox + 11f, oy + 8f, color, filled: true);
                ui.CanvasTriangle(ox + 3f, oy + 8f, ox + 11f, oy + 8f, ox + 7f, oy + 13f, color, filled: true);
                break;
            case TagKind.Physical:
                ui.CanvasLine(ox + 3f, oy + 11f, ox + 11f, oy + 3f, color, 2.0f);
                ui.CanvasLine(ox + 3f, oy + 8f, ox + 6f, oy + 11f, color, 1.6f);
                break;
            case TagKind.Resistance:
                ui.CanvasTriangle(ox + 7f, oy + 1f, ox + 2f, oy + 7f, ox + 12f, oy + 7f, color, filled: true);
                ui.CanvasTriangle(ox + 2f, oy + 7f, ox + 12f, oy + 7f, ox + 7f, oy + 13f, color, filled: true);
                break;
            case TagKind.Attribute:
                ui.CanvasCircle(ox + 7f, oy + 3.5f, 2.1f, OverlayColors.Rgba(235, 90, 90), filled: true);
                ui.CanvasCircle(ox + 3.5f, oy + 10f, 2.1f, OverlayColors.Rgba(100, 220, 110), filled: true);
                ui.CanvasCircle(ox + 10.5f, oy + 10f, 2.1f, OverlayColors.Rgba(95, 165, 255), filled: true);
                break;
            case TagKind.Gem:
                ui.CanvasTriangle(ox + 7f, oy + 1.5f, ox + 2.5f, oy + 7f, ox + 11.5f, oy + 7f, color, filled: false);
                ui.CanvasTriangle(ox + 2.5f, oy + 7f, ox + 11.5f, oy + 7f, ox + 7f, oy + 12.5f, color, filled: false);
                break;
            case TagKind.Caster:
                ui.CanvasCircle(ox + 9.5f, oy + 4.5f, 2.8f, color, filled: true);
                ui.CanvasLine(ox + 2.5f, oy + 11.5f, ox + 8f, oy + 6f, color, 1.6f);
                break;
            case TagKind.Attack:
                ui.CanvasLine(ox + 2.5f, oy + 11.5f, ox + 11.5f, oy + 2.5f, color, 1.6f);
                ui.CanvasLine(ox + 2.5f, oy + 2.5f, ox + 11.5f, oy + 11.5f, color, 1.6f);
                break;
            case TagKind.Minion:
                ui.CanvasCircle(ox + 7f, oy + 6f, 4f, color, filled: false, thickness: 1.5f);
                ui.CanvasCircle(ox + 5.5f, oy + 5.5f, 1f, color, filled: true);
                ui.CanvasCircle(ox + 8.5f, oy + 5.5f, 1f, color, filled: true);
                ui.CanvasRect(ox + 5f, oy + 10f, ox + 9f, oy + 12.5f, color, filled: true);
                break;
            case TagKind.Elemental:
                ui.CanvasCircle(ox + 7f, oy + 4f, 2.2f, OverlayColors.Rgba(255, 120, 55), filled: true);
                ui.CanvasCircle(ox + 4f, oy + 9.5f, 2.2f, OverlayColors.Rgba(120, 215, 255), filled: true);
                ui.CanvasCircle(ox + 10f, oy + 9.5f, 2.2f, OverlayColors.Rgba(255, 230, 75), filled: true);
                break;
            default:
                ui.CanvasTriangle(ox + 7f, oy + 2f, ox + 2f, oy + 7f, ox + 12f, oy + 7f, color, filled: true);
                ui.CanvasTriangle(ox + 2f, oy + 7f, ox + 12f, oy + 7f, ox + 7f, oy + 12f, color, filled: true);
                break;
        }
    }

    static string TitleCase(string s) =>
        string.IsNullOrWhiteSpace(s) ? s : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s);

    static uint CorpseColor(string type)
    {
        if (type.Equals("undead", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(110, 220, 170);
        if (type.Equals("demon", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(240, 105, 95);
        if (type.Equals("beast", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(235, 175, 85);
        if (type.Equals("construct", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(125, 185, 235);
        if (type.Equals("humanoid", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(235, 215, 130);
        if (type.Equals("eldritch", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(195, 125, 240);
        return OverlayColors.Text;
    }

    static uint CorpseFillColor(string type)
    {
        if (type.Equals("undead", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(24, 62, 48, 240);
        if (type.Equals("demon", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(68, 26, 26, 240);
        if (type.Equals("beast", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(66, 48, 22, 240);
        if (type.Equals("construct", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(28, 48, 68, 240);
        if (type.Equals("humanoid", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(64, 58, 30, 240);
        if (type.Equals("eldritch", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(54, 30, 72, 240);
        return OverlayColors.Rgba(40, 44, 52, 240);
    }

    static uint RarityColor(string rarity)
    {
        if (rarity.Equals("unique", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(235, 130, 55);
        if (rarity.Equals("rare", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(255, 225, 110);
        if (rarity.Equals("magic", StringComparison.OrdinalIgnoreCase)) return OverlayColors.Rgba(130, 165, 255);
        return OverlayColors.Text;
    }

    void DrawAutoDeleteFilterWindow(IOverlayDraw ui)
    {
        if (_hasPendingAutoDeleteSync && (!_showAutoDeleteFilterWindow || Stopwatch.GetTimestamp() >= _autoDeleteSyncDueTicks))
            FlushPendingAutoDeleteSync();

        if (_unloading || !_showAutoDeleteFilterWindow || _ctx is null || !_ctx.Game.Screens.IsInGame)
        {
            _autoDeleteFilterRect = default;
            return;
        }

        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1280f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 720f;
        ui.SetNextWindowSize(520f, MathF.Min(560f, dispH - 40f), OverlayCond.FirstUseEver);
        ui.SetNextWindowPos(dispW * 0.5f, dispH * 0.5f, OverlayCond.Appearing, pivotX: 0.5f, pivotY: 0.5f);
        ui.SetNextWindowBgAlpha(0.98f);

        int pushed = PushPoeTheme(ui);
        try
        {
            bool open = _showAutoDeleteFilterWindow;
            if (!ui.BeginWindow("Coffin Auto-Delete Filter###necropolis_autodel_win", ref open))
            {
                ui.EndWindow();
                _showAutoDeleteFilterWindow = open;
                _autoDeleteFilterRect = default;
                if (!open) FlushPendingAutoDeleteSync();
                return;
            }
            _showAutoDeleteFilterWindow = open;
            if (!open) FlushPendingAutoDeleteSync();
            var pos = ui.GetWindowPos();
            var size = ui.GetWindowSize();
            _autoDeleteFilterRect = new WindowRect(pos.X, pos.Y, size.X, size.Y);

            ui.TextWrapped("Selected tags or sub-tags (and coffins below the min iLvl) are automatically destroyed on pickup / Auto-Collect (with a crimson × toast).", OverlayColors.Muted);
            ui.Separator();

            // Minimum iLvl threshold (above all tag chips)
            bool ilvlActive = _autoDeleteMinLevelDraft > 1;
            ui.TextColored(ilvlActive ? OverlayColors.Rgba(244, 152, 128) : OverlayColors.Muted, _cachedAutoDeleteMinLevelLabel);
            int minLvl = _autoDeleteMinLevelDraft;
            ui.SetNextItemWidth(270f);
            bool sliderChanged = ui.SliderInt("##autodel_min_ilvl_slider", ref minLvl, 0, 100, minLvl > 1 ? "%d" : "Off");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(110f);
            bool inputChanged = ui.InputInt("##autodel_min_ilvl_input", ref minLvl, 1);
            if (sliderChanged || inputChanged)
            {
                int clamped = Math.Clamp(minLvl, 0, 100);
                if (clamped != _autoDeleteMinLevelDraft)
                {
                    UpdateAutoDeleteMinLevelDraft(clamped);
                    ScheduleAutoDeleteSync(0.28);
                }
            }
            ui.Separator();

            bool changed = DrawTagSubTagSelector(ui, "autodel", _autoDeleteRulesDraft, ref _autoDeleteSearch, out bool cleared);
            if (changed || cleared)
                ScheduleAutoDeleteSync(0.15);

            ui.Separator();
            ui.Text($"Active rules: {_autoDeleteRulesDraft.Count}");
            ui.SameLine();
            if (ui.Button("Done##autodel_done", 90f, 28f))
            {
                _showAutoDeleteFilterWindow = false;
                FlushPendingAutoDeleteSync();
            }

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleVar(6);
            ui.PopStyleColor(pushed);
        }
    }

    void UpdateAutoDeleteMinLevelDraft(int minLevel)
    {
        int clamped = Math.Clamp(minLevel, 0, 100);
        if (clamped == _autoDeleteMinLevelDraft && !string.IsNullOrEmpty(_cachedAutoDeleteMinLevelLabel))
            return;
        _autoDeleteMinLevelDraft = clamped;
        _cachedAutoDeleteMinLevelLabel = clamped > 1
            ? $"Auto-delete below iLvl: {clamped} (keeps Lv.{clamped}+)"
            : "Auto-delete below iLvl: Off (all levels kept)";
    }

    void ScheduleAutoDeleteSync(double delaySec = 0.28)
    {
        _hasPendingAutoDeleteSync = true;
        _autoDeleteSyncDueTicks = Stopwatch.GetTimestamp() + (long)(delaySec * Stopwatch.Frequency);
    }

    void FlushPendingAutoDeleteSync()
    {
        if (!_hasPendingAutoDeleteSync)
            return;
        _hasPendingAutoDeleteSync = false;
        _autoDeleteSyncDueTicks = 0;
        bool enabled;
        lock (_stateLock) enabled = _state.AutoDeleteEnabled;
        SendAction(new MorgueSetAutoDeleteFilterMsg(enabled, [.. _autoDeleteRulesDraft], _autoDeleteMinLevelDraft), NecropolisProtocol.MsgSetAutoDeleteFilter);
    }

    void DrawDeleteCoffinsWindow(IOverlayDraw ui)
    {
        if (_unloading || !_showDeleteCoffinsWindow || _ctx is null || !_ctx.Game.Screens.IsInGame)
        {
            _deleteWindowRect = default;
            return;
        }

        MorgueStateSyncMsg snap;
        lock (_stateLock) snap = _state;

        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1280f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 720f;
        ui.SetNextWindowSize(560f, MathF.Min(640f, dispH - 40f), OverlayCond.FirstUseEver);
        ui.SetNextWindowPos(dispW * 0.5f, dispH * 0.5f, OverlayCond.Appearing, pivotX: 0.5f, pivotY: 0.5f);
        ui.SetNextWindowBgAlpha(0.98f);

        int pushed = PushPoeTheme(ui);
        try
        {
            bool open = _showDeleteCoffinsWindow;
            if (!ui.BeginWindow("Delete Coffins from Locker###necropolis_delete_win", ref open))
            {
                ui.EndWindow();
                _showDeleteCoffinsWindow = open;
                _deleteWindowRect = default;
                return;
            }
            _showDeleteCoffinsWindow = open;
            var pos = ui.GetWindowPos();
            var size = ui.GetWindowSize();
            _deleteWindowRect = new WindowRect(pos.X, pos.Y, size.X, size.Y);

            ui.TextColored(OverlayColors.Rgba(242, 118, 128), "Permanent Deletion from Coffin Locker");
            ui.SameLine();
            ui.Checkbox("Confirm before deleting##del_confirm", ref _confirmBeforeDelete);
            ui.Separator();

            // Mode 1: Delete Selected
            int selCount = _selectedLockerIds.Count;
            ui.BeginDisabled(selCount == 0);
            ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(122, 32, 38, 245));
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(158, 42, 48, 255));
            if (ui.Button($"Delete Selected ({selCount} coffins)##del_sel_btn", 230f, 30f))
            {
                SendAction(new MorgueDeleteCoffinsMsg(LockerIds: [.. _selectedLockerIds]), NecropolisProtocol.MsgDeleteCoffins);
                _selectedLockerIds.Clear();
                _showDeleteCoffinsWindow = false;
            }
            ui.PopStyleColor(2);
            ui.EndDisabled();

            ui.SameLine();
            ui.TextDisabled(selCount == 0 ? "Select coffins in Locker first, or use Tags below." : "Deletes only checked/selected coffins.");
            ui.Separator();

            // Mode 2: Delete by Tags / Sub-tags
            ui.TextColored(PoeGoldText, "Delete by Tags / Sub-tags");
            if (DrawTagSubTagSelector(ui, "deltag", _deleteFilterRules, ref _deleteSearch, out _))
                _deleteMatchCountDirty = true;

            if (_deleteMatchCountDirty)
            {
                int count = 0;
                if (_deleteFilterRules.Count > 0)
                {
                    foreach (var c in snap.LockerCoffins)
                    {
                        if (NecropolisCoffinFilter.MatchesAnyRule(c.ModId, c.ModText, _deleteFilterRules))
                            count++;
                    }
                }
                _cachedDeleteMatchCount = count;
                _deleteMatchCountDirty = false;
            }
            int matchCount = _cachedDeleteMatchCount;

            ui.Separator();
            ui.TextColored(matchCount > 0 ? OverlayColors.Warn : OverlayColors.Muted,
                $"Matches {matchCount} coffin(s) in locker");
            ui.SameLine();
            ui.BeginDisabled(matchCount == 0);
            ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(122, 32, 38, 245));
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(158, 42, 48, 255));
            if (ui.Button($"Delete Matching ({matchCount})##del_match_btn", 190f, 30f))
            {
                SendAction(new MorgueDeleteCoffinsMsg(FilterRules: [.. _deleteFilterRules]), NecropolisProtocol.MsgDeleteCoffins);
                _showDeleteCoffinsWindow = false;
            }
            ui.PopStyleColor(2);
            ui.EndDisabled();
            ui.SameLine();
            if (ui.Button("Cancel##del_cancel", 85f, 30f))
                _showDeleteCoffinsWindow = false;

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleVar(6);
            ui.PopStyleColor(pushed);
        }
    }

    void DrawDeleteCoffinsButton(IOverlayDraw ui, float width)
    {
        ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(104, 28, 34, 245));
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(142, 38, 46, 255));
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, OverlayColors.Rgba(168, 46, 54, 255));
        if (ui.Button("Delete Coffins##tab_delete_coffins", width, 28f))
        {
            if (!_confirmBeforeDelete && _selectedLockerIds.Count > 0)
            {
                SendAction(new MorgueDeleteCoffinsMsg(LockerIds: [.. _selectedLockerIds]), NecropolisProtocol.MsgDeleteCoffins);
                _selectedLockerIds.Clear();
            }
            else
            {
                _showDeleteCoffinsWindow = true;
            }
        }
        ui.PopStyleColor(3);
    }

    bool DrawTagSubTagSelector(
        IOverlayDraw ui,
        string prefix,
        HashSet<string> selectedRules,
        ref string searchQuery,
        out bool cleared)
    {
        bool changed = false;
        cleared = false;

        ui.SetNextItemWidth(260f);
        ui.InputText($"##{prefix}_search", ref searchQuery, hint: "Filter tags / sub-tags...", maxLength: 64);
        ui.SameLine();
        if (ui.Button($"Clear All ({selectedRules.Count})##{prefix}_clear", 130f, 26f))
        {
            if (selectedRules.Count > 0)
            {
                selectedRules.Clear();
                cleared = true;
            }
        }

        var (_, availH) = ui.GetContentRegionAvail();
        float listH = Math.Clamp(availH - 42f, 180f, 360f);
        ui.BeginChild($"{prefix}_scroll", 0f, listH, OverlayChildFlags.Borders);

        string q = searchQuery.Trim();
        foreach (var group in NecropolisCoffinFilter.Groups)
        {
            bool groupMatches = string.IsNullOrEmpty(q)
                || group.GroupName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || group.Options.Any(o => o.Label.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (!groupMatches)
                continue;

            int activeInGroup = (group.WholeTagKey is not null && selectedRules.Contains(group.WholeTagKey) ? 1 : 0)
                + group.Options.Count(o => selectedRules.Contains(o.RuleKey));

            string groupKey = $"{prefix}_{group.GroupName}";
            bool isExpanded = !string.IsNullOrEmpty(q) || _expandedFilterGroups.Contains(groupKey);
            string arrow = isExpanded ? "v" : ">";
            string header = activeInGroup > 0
                ? $"[{arrow}] {group.GroupName} ({activeInGroup} active)###{prefix}_hdr_{group.GroupName}"
                : $"[{arrow}] {group.GroupName}###{prefix}_hdr_{group.GroupName}";

            ui.PushStyleColor(OverlayStyleColor.Button, isExpanded ? OverlayColors.Rgba(52, 42, 28, 240) : OverlayColors.Rgba(32, 28, 36, 230));
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(70, 56, 36, 245));
            ui.PushStyleColor(OverlayStyleColor.Text, activeInGroup > 0 ? PoeGoldText : OverlayColors.Text);
            if (ui.Button(header, -1f, 24f))
            {
                if (_expandedFilterGroups.Contains(groupKey))
                    _expandedFilterGroups.Remove(groupKey);
                else
                    _expandedFilterGroups.Add(groupKey);
            }
            ui.PopStyleColor(3);

            if (isExpanded)
            {
                ui.Indent(16f);
                if (group.WholeTagKey is not null)
                {
                    bool whole = selectedRules.Contains(group.WholeTagKey);
                    if (ui.Checkbox($"All {group.GroupName} (Weight + Tier + Scarcer)##{prefix}_{group.WholeTagKey}", ref whole))
                    {
                        if (whole) selectedRules.Add(group.WholeTagKey);
                        else selectedRules.Remove(group.WholeTagKey);
                        changed = true;
                    }
                }

                foreach (var opt in group.Options)
                {
                    bool on = selectedRules.Contains(opt.RuleKey);
                    if (ui.Checkbox($"{opt.Label}##{prefix}_{opt.RuleKey}", ref on))
                    {
                        if (on) selectedRules.Add(opt.RuleKey);
                        else selectedRules.Remove(opt.RuleKey);
                        changed = true;
                    }
                }
                ui.Unindent(16f);
            }
        }

        ui.EndChild();
        return changed;
    }
}
