using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.DeathRecap.Client;

/// <summary>
/// LECE client plugin for <c>deathrecap</c>: a PoE2-style Death Summary window. It opens by itself when the server sends a
/// recap (on death); Alt+D toggles it, the X closes it. Built like headhunterqol's panel (attached into the HUD, text only:
/// mod UI cannot load custom icons).
/// </summary>
public sealed class DeathRecapClientMod : IClientMod
{
    const int PanelWidth = 900;
    const int Pad = 30; // clears the ornate border
    const int Inner = PanelWidth - (Pad * 2);
    const int ColumnGap = 16;
    const int LeftWidth = 400;
    const int RightWidth = Inner - LeftWidth - ColumnGap;
    const int TitleHeight = 36;
    const int SectionHeader = 32;
    const int TypeRow = 60;
    const int AttackerRow = 50;
    const int IconSize = 32; // MonsterResistanceIcon* sprites are 32x32
    const int AttackersHeight = SectionHeader + 6 + (DeathRecapProtocol.AttackerRows * AttackerRow) + 6;
    const int SlotSize = 66; // 1.66x larger debuff icon box
    const int SlotGap = 8;
    const int SlotsPerRow = 5; // 5 * 66 + 4 * 8 = 362 inside RightWidth (424) with room for scrollbar
    const int DebuffsHeight = SectionHeader + 12 + SlotSize + 12;
    const int DebuffScrollTrackHeight = DebuffsHeight - SectionHeader - 12;

    // Debuff icons: PoE1's Ultimatum modifier art (77x78, indexed in UIImages); raw BuffIcons cannot be loaded by mod UI.
    static readonly (string Kind, string Sprite)[] DebuffIcons =
    [
        // Elemental ailments
        ("Ignited", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/Flamethrower"),
        ("Chilled", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/FrostInfection"),
        ("Frozen", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/FrostInfection"),
        ("Shocked", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/StormcallerRunes"),
        // Alternate elemental ailments
        ("Scorched", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ElementalTotem"),
        ("Brittle", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/DeadlyMonsters"),
        ("Sapped", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/OccasionalImpotence"),
        // Damaging ailments & DoT debuffs
        ("Bleeding", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/CorruptedBlood"),
        ("Poisoned", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ChokingMiasma"),
        ("CorruptedBlood", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/BloodAltar"),
        ("Decay", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ChaoticTouch"),
        // Combat non-damaging debuffs
        ("Crushed", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/OverwhelmingMonsters"),
        ("Maimed", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/Sawblade"),
        ("Hindered", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/HinderingFlasks"),
        ("Blinded", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ScatteredProjectiles"),
        ("Intimidated", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/EscalatingDamageTaken"),
        ("Unnerved", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/LightningDamageFromMana"),
        ("Withered", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/MonsterAppliesRuin"),
        ("CoveredInAsh", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/Flamethrower"),
        ("CoveredInFrost", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/FrostInfection"),
        ("Debilitated", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ReducedRecovery"),
        // Exposures
        ("FireExposure", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/PlayerDebuffMinusMaxElementalResistancesModifier"),
        ("ColdExposure", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/PlayerDebuffMinusMaxElementalResistancesModifier"),
        ("LightningExposure", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/PlayerDebuffMinusMaxElementalResistancesModifier"),
        // Curses, Marks & Silence
        ("Vulnerability", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/CurseAilmentReflection"),
        ("TemporalChains", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/BuffsExpireFaster"),
        ("Enfeeble", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/LessenedReach"),
        ("ElementalWeakness", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/CurseAilmentReflection"),
        ("Flammability", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/Flamethrower"),
        ("Frostbite", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/FrostInfection"),
        ("Conductivity", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/StormcallerRunes"),
        ("Despair", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ChaoticTouch"),
        ("Punishment", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/EscalatingDamageTaken"),
        ("Silence", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/LimitedFlasks"),
        ("MarkedForDeath", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/LethalRareMonsters"),
        ("Curse", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/CurseAilmentReflection"),
        // Hostile grounds & hazards
        ("BurningGround", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/Flamethrower"),
        ("CausticGround", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/ChokingMiasma"),
        ("DesecratedGround", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/GraveyardDemonModifier"),
        ("ChilledGround", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/FrostInfection"),
        ("ShockedGround", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/StormcallerRunes"),
        ("Slowed", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/QuicksandDemonModifier"),
        ("Other", "Art/2DArt/UIImages/InGame/Ultimatum/Icons/EncounterDaemonEffect"),
    ];

    static readonly Dictionary<string, int> DebuffSlotByKind = BuildDebuffSlotMap();

    static Dictionary<string, int> BuildDebuffSlotMap()
    {
        var map = new Dictionary<string, int>(DebuffIcons.Length, StringComparer.Ordinal);
        for (int i = 0; i < DebuffIcons.Length; i++) map[DebuffIcons[i].Kind] = i;
        return map;
    }

    // Hover description box, as headhunterqol's: gold title, blue lines.
    const int TipWidth = 450, TipMaxLines = 6, TipPadX = 12, TipPadY = 10, TipTitleHeight = 28, TipTitleGap = 4, TipLineHeight = 24, TipBottomPad = 12;
    const int TipMaxChars = 38; // keeps every line on a single row at TipWidth so labels never wrap and overlap
    static int TipHeight(int lines) => TipPadY + TipTitleHeight + (lines > 0 ? TipTitleGap + (lines * TipLineHeight) : 0) + TipBottomPad;
    const float Parked = -100000f;
    const string FooterText = "Alt+D to toggle    /recap in chat    Alt+Shift+D: cursor check";
    const int BarHeight = 14;
    const string Gold = "rgb( 244, 192, 118 )";     // matches Resurrect button text gold
    const string Parchment = "rgb( 224, 188, 146 )";
    const string Rim = "rgb( 168, 108, 48 )";       // burnished antique bronze-orange rim
    const string RowRim = "rgb( 126, 72, 28 )";     // warm burnt-bronze inner border

    // PoE1's own monster-resistance glyphs (Physical: the armour one).
    static readonly string[] TypeIcons =
    [
        "Art/2DArt/UIImages/InGame/MonsterResistanceIconHighArmour",
        "Art/2DArt/UIImages/InGame/MonsterResistanceIconFire",
        "Art/2DArt/UIImages/InGame/MonsterResistanceIconCold",
        "Art/2DArt/UIImages/InGame/MonsterResistanceIconLightning",
        "Art/2DArt/UIImages/InGame/MonsterResistanceIconChaos",
    ];

    static readonly string[] TypeBarColours =
    [
        "argb( 255, 196, 186, 160 )", "argb( 255, 210, 96, 40 )", "argb( 255, 90, 150, 230 )",
        "argb( 255, 220, 196, 60 )", "argb( 255, 170, 80, 200 )",
    ];
    const int Rows = DeathRecapProtocol.AttackerRows;

    // Death screen geometry, as fractions of the screen height (measured at 3440x1440).
    const float PanelTopOfHeight = 0.36f;
    const float ButtonGapOfHeight = 0.165f;
    const float ButtonCentreOfHeight = 0.275f;

    static readonly string[] TypeColours =
        ["rgb( 210, 200, 190 )", "rgb( 255, 128, 64 )", "rgb( 110, 170, 255 )", "rgb( 255, 225, 90 )", "rgb( 215, 110, 235 )"];

    // Initialized after DebuffIcons, TypeIcons, TypeBarColours, and TypeColours so all arrays are populated first.
    static readonly string PanelMarkup = BuildMarkup();
    static readonly string ButtonMarkup = BuildButtonMarkup();

    IClientContext? _context;
    bool _unloading;
    DeathRecapNotification? _recap;

    IUiWindow? _window;
    IUiControl? _frame;
    IButton? _closeButton;
    ILabel? _subtitle, _killingBlow, _attackersHeader;
    readonly ILabel?[] _typeMain = new ILabel?[5], _typeDot = new ILabel?[5];
    readonly IUiControl?[] _typeRow = new IUiControl?[5], _typeTrack = new IUiControl?[5], _typeFill = new IUiControl?[5], _typeMit = new IUiControl?[5];
    readonly IUiControl?[] _debuffSlots = new IUiControl?[DebuffIcons.Length];
    readonly bool[] _slotShown = new bool[DebuffIcons.Length];
    ILabel? _debuffsHeader, _debuffsToggle, _debuffsNone;
    IUiControl? _debuffsBand, _debuffsBox, _debuffScrollTrack, _debuffScrollThumb;
    bool _debuffsOpen = true;
    int _debuffScroll;

    sealed record HoverCell(IUiControl Cell, string Id, Func<(string Title, IReadOnlyList<string> Lines)?> Tip, bool IsDebuff);
    readonly List<HoverCell> _hoverCells = new(32);
    readonly Dictionary<nint, HoverCell> _hoverByHandle = new(32);

    // Hover: the cursor is polled (plain moves never reach OnMouse); pixels -> UI units as headhunterqol calibrates them.
    IUiControl? _tipBox;
    ILabel? _tipTitle;
    readonly ILabel?[] _tipLines = new ILabel?[TipMaxLines];
    object? _hovered; // the row index (boxed int) or debuff under the cursor
    float _pollScaleX = 1f, _pollScaleY = 1f, _lastMouseX = float.NaN, _lastMouseY = float.NaN;
    float _clickDx, _clickDy; // measured by clicks: true UI position minus the converted poll
    float _eventX, _eventY;   // the latest mouse event's (true) UI position
    long _eventAt = long.MinValue / 2;
    nint _lastHandle;
    bool _gameHoverWorks;     // the game's hit test has reported one of our cells
    bool _debug;              // Alt+Shift+D: the footer shows where the cursor is and what it is over
    ILabel? _footer;
    readonly IUiControl?[] _typeZone = new IUiControl?[5];
    int _pollSamples;
    const int MaxPollSamples = 16;
    readonly ILabel?[] _attackerMain = new ILabel?[Rows], _attackerValue = new ILabel?[Rows], _attackerSub = new ILabel?[Rows];
    readonly IUiControl?[] _attackerRow = new IUiControl?[Rows]; // hover zones (label rects do not match the mouse)
    IUiControl? _attackerScrollTrack, _attackerScrollThumb;
    ILabel? _attackerScrollLabel;
    int _attackerScroll;
    IUiControl? _killingZone;

    // The statistics button beside "Resurrect at checkpoint", open while the player is dead.
    IUiWindow? _button;
    IUiControl? _buttonFrame;
    IButton? _recapButton;
    float _deadPoll;

    long _lastToggleAt;
    bool _pendingClose, _pendingToggle;

    bool IsOpen => _window is { IsOpen: true };

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        IGameServices game = context.Game;

        context.TrackDisposable(game.Files.RegisterVirtualTextFile(DeathRecapProtocol.PanelUiPath, PanelMarkup, priority: 60));
        context.TrackDisposable(game.Files.RegisterVirtualTextFile(DeathRecapProtocol.ButtonUiPath, ButtonMarkup, priority: 60));
        context.TrackDisposable(game.Input.Keybinds.Register(
            DeathRecapProtocol.ToggleKeybindId,
            "Toggle Death Recap",
            KeyChord.FromKey('D', KeyModifiers.Alt),
            () => OnGameThread(() => { if (IsOpen) Close(); else Open(); }),
            allowWhenTextInputFocused: false,
            suppressGameInput: true));
        context.TrackDisposable(game.Input.Keybinds.Register(
            DeathRecapProtocol.ToggleKeybindId + ".debug",
            "Death Recap: show cursor position",
            KeyChord.FromKey('D', KeyModifiers.Alt | KeyModifiers.Shift),
            () => OnGameThread(() =>
            {
                _debug = !_debug;
                _lastMouseX = float.NaN; // refresh the readout now
                if (!_debug) Set(_footer, FooterText);
            }),
            allowWhenTextInputFocused: false,
            suppressGameInput: true));
        context.TrackDisposable(game.Input.OnMouse(OnMouse, priority: 10, allowWhenTextInputFocused: false));
        context.TrackDisposable(context.Net.On<DeathRecapNotification>(recap => OnGameThread(() =>
        {
            _recap = recap;
            _attackerScroll = 0;
            _debuffScroll = 0;
            if (recap.OpenPanel && !IsOpen) Open(requestLatest: false);
            else Render();
        })));
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.Disconnected += OnDisconnected;
        game.Lifecycle.Frame += OnFrame;

        context.Logger.Info("DeathRecap client plugin loaded (Alt+D, /recap fallback).");
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is { } ctx)
        {
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
            ctx.Game.Lifecycle.Frame -= OnFrame;
        }
        Close();
        CloseButton();
        _context = null;
    }

    // The window belongs to the area's HUD: close it with the area (Alt+D reopens the kept recap).
    void OnAreaLeft(string _) { Close(); CloseButton(); }

    void OnDisconnected(string? _) { _recap = null; Close(); CloseButton(); }

    void Open(bool requestLatest = true)
    {
        if (_unloading || _context is not { } ctx || IsOpen) return;
        IUiControl? hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud);
        IUiWindow window = hud is not null
            ? ctx.Game.Ui.CreateWindowInto(hud, DeathRecapProtocol.PanelUiPath, DeathRecapProtocol.PanelWindowId)
            : ctx.Game.Ui.Load(DeathRecapProtocol.PanelUiPath, DeathRecapProtocol.PanelWindowId);
        // A failed build can still report IsOpen: require our own controls. The window may itself be the root frame, so
        // Find(its own id) can miss it.
        IUiControl? frame = window.IsOpen ? window.Find<IUiControl>(DeathRecapProtocol.PanelWindowId) ?? window as IUiControl : null;
        if (frame is null || window.Find<ILabel>("subtitle_label") is null)
        {
            ctx.Logger.Warn($"Death Recap window failed to build (open={window.IsOpen}, frame {(frame is null ? "missing" : "ok")}); closing it.");
            // Left attached to the HUD, a half-built window crashes the client on a later frame.
            Discard(window);
            return;
        }

        _window = window;
        window.Closed += Detach;
        _frame = frame;
        _closeButton = window.Find<IButton>("close_button");
        if (_closeButton is not null) _closeButton.Clicked += CloseFromX;
        _subtitle = window.Find<ILabel>("subtitle_label");
        _killingBlow = window.Find<ILabel>("killing_blow_label");
        _attackersHeader = window.Find<ILabel>("attackers_header");
        for (int i = 0; i < 5; i++)
        {
            _typeMain[i] = window.Find<ILabel>($"type_main_{i}");
            _typeDot[i] = window.Find<ILabel>($"type_dot_{i}");
            _typeRow[i] = window.Find<IUiControl>($"type_row_{i}");
            _typeTrack[i] = window.Find<IUiControl>($"type_track_{i}");
            _typeFill[i] = window.Find<IUiControl>($"type_fill_{i}");
            _typeMit[i] = window.Find<IUiControl>($"type_mit_{i}");
            _typeZone[i] = window.Find<IUiControl>($"type_zone_{i}");
        }
        for (int i = 0; i < DebuffIcons.Length; i++)
        {
            _debuffSlots[i] = window.Find<IUiControl>($"debuff_slot_{i}");
            if (_debuffSlots[i] is { } slot) slot.Visible = false;
            _slotShown[i] = false;
        }
        _debuffsHeader = window.Find<ILabel>("debuffs_header");
        _debuffsToggle = window.Find<ILabel>("debuffs_toggle");
        _debuffsNone = window.Find<ILabel>("debuffs_none");
        _debuffsBand = window.Find<IUiControl>("debuffs_header_band");
        _debuffsBox = window.Find<IUiControl>("debuffs_box");
        _debuffScrollTrack = window.Find<IUiControl>("debuff_scroll_track");
        _debuffScrollThumb = window.Find<IUiControl>("debuff_scroll_thumb");
        _debuffScroll = 0;
        _tipBox = window.Find<IUiControl>("tip_box");
        _tipTitle = window.Find<ILabel>("tip_title");
        for (int k = 0; k < TipMaxLines; k++) _tipLines[k] = window.Find<ILabel>($"tip_line_{k}");
        for (int i = 0; i < Rows; i++)
        {
            _attackerMain[i] = window.Find<ILabel>($"attacker_main_{i}");
            _attackerSub[i] = window.Find<ILabel>($"attacker_sub_{i}");
            _attackerValue[i] = window.Find<ILabel>($"attacker_value_{i}");
            _attackerRow[i] = window.Find<IUiControl>($"attacker_row_{i}");
        }
        _attackerScrollTrack = window.Find<IUiControl>("attacker_scroll_track");
        _attackerScrollThumb = window.Find<IUiControl>("attacker_scroll_thumb");
        _attackerScrollLabel = window.Find<ILabel>("attacker_scroll_label");
        _attackerScroll = 0;
        _killingZone = window.Find<IUiControl>("killing_blow_zone");
        _footer = window.Find<ILabel>("footer_label");
        // Centred, its top just under the death screen's Resurrect panel.
        frame.SetPosition(0f, 0f);
        UiRect r = frame.Rect;
        float screenH = (2f * r.Y) + r.Height;
        if (r.Height > 0f) frame.SetPosition(0f, (PanelTopOfHeight * screenH) - r.Y);
        SeedPollScale((2f * r.X) + r.Width, screenH);
        HideTip();
        Render();
        if (requestLatest && ctx.Game.Screens.IsInGame) ctx.Net.Send(new DeathRecapRequest());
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

    // ───────────────────────── death-screen button ─────────────────────────

    // Polled, not per frame: the button only has to appear soon after death.
    void OnFrame(float deltaSeconds)
    {
        if (_unloading || _context is not { } ctx) return;
        // Fallback clicks act a frame later, never while the native button is still handling its mouse-down.
        if (_pendingClose) { _pendingClose = false; CloseFromX(); }
        if (_pendingToggle) { _pendingToggle = false; ToggleFromClick(); }
        PollHover(ctx);
        _deadPoll += deltaSeconds;
        if (_deadPoll < 0.25f) return;
        _deadPoll = 0f;
        bool dead = ctx.Game.Screens.IsInGame && ctx.Game.World.GetLocalPlayer() is { IsAlive: false };
        if (dead && _button is not { IsOpen: true }) OpenButton();
        else if (!dead && _button is not null)
        {
            // Respawned (at a checkpoint: the same area, so AreaLeft does not fire): the death screen's window goes too.
            CloseButton();
            Close();
        }
    }

    void OpenButton()
    {
        if (_context is not { } ctx || ctx.Game.Screens.GetPanelControl(GamePanel.Hud) is not { } hud) return;
        IUiWindow window = ctx.Game.Ui.CreateWindowInto(hud, DeathRecapProtocol.ButtonUiPath, DeathRecapProtocol.ButtonWindowId);
        IUiControl? frame = window.IsOpen ? window.Find<IUiControl>(DeathRecapProtocol.ButtonWindowId) ?? window as IUiControl : null;
        if (frame is null || window.Find<IUiControl>("recap_button") is null)
        {
            ctx.Logger.Warn("Death Recap button failed to build; closing it.");
            Discard(window);
            return;
        }
        _button = window;
        _buttonFrame = frame;
        ctx.Net.Send(new DeathRecapRequest());
        // The native Button's Clicked when the SDK exposes it as IButton; otherwise the rect fallback in OnMouse toggles.
        _recapButton = window.Find<IButton>("recap_button");
        if (_recapButton is not null) _recapButton.Clicked += ToggleFromClick;
        else ctx.Logger.Info("Death Recap button is not an IButton; using the mouse fallback.");

        // Right of the Resurrect panel (measured at 3440x1440: its right edge is 0.154 H right of centre, its button
        // 0.275 H from the top). SetPosition is an offset from where the layout centres the frame.
        frame.SetPosition(0f, 0f);
        UiRect r = frame.Rect;
        if (r.Width <= 0f || r.Height <= 0f) return;
        float screenW = (2f * r.X) + r.Width, screenH = (2f * r.Y) + r.Height;
        float x = (screenW / 2f) + (ButtonGapOfHeight * screenH);
        float y = (ButtonCentreOfHeight * screenH) - (r.Height / 2f);
        frame.SetPosition(x - r.X, y - r.Y);
    }

    void CloseButton()
    {
        IUiWindow? window = _button;
        _button = null;
        _buttonFrame = null;
        _recapButton = null;
        if (window is not null) Discard(window);
    }

    void CloseFromX()
    {
        if (IsOpen) Close(); // the native Clicked and the fallback can both arrive
    }

    void Close()
    {
        IUiWindow? window = _window;
        Detach();
        if (window is null) return;
        window.Closed -= Detach;
        window.Visible = false;
        if (window.IsOpen) window.Close();
    }

    void Detach()
    {
        _window = null;
        _frame = null;
        _closeButton = null;
        _subtitle = _killingBlow = _attackersHeader = null;
        Array.Clear(_typeMain); Array.Clear(_typeDot); Array.Clear(_typeRow);
        Array.Clear(_typeTrack); Array.Clear(_typeFill); Array.Clear(_typeMit);
        Array.Clear(_debuffSlots);
        Array.Clear(_slotShown);
        _debuffsHeader = _debuffsToggle = _debuffsNone = null;
        _debuffsBand = _debuffsBox = _debuffScrollTrack = _debuffScrollThumb = null;
        _debuffScroll = 0;
        _hoverCells.Clear();
        _hoverByHandle.Clear();
        _tipBox = null;
        _tipTitle = null;
        Array.Clear(_tipLines);
        _hovered = null;
        Array.Clear(_attackerMain); Array.Clear(_attackerValue); Array.Clear(_attackerSub); Array.Clear(_attackerRow);
        _attackerScrollTrack = _attackerScrollThumb = null;
        _attackerScrollLabel = null;
        _attackerScroll = 0;
        Array.Clear(_typeZone);
        _killingZone = null;
        _footer = null;
        _lastHandle = 0;
    }

    void OnMouse(MouseEventArgs args)
    {
        if (_unloading) return;
        _eventX = args.X;
        _eventY = args.Y;
        _eventAt = Environment.TickCount64;
        bool leftDown = args.Button == MouseButton.Left && args.Kind == InputEventKind.Down;
        // Our buttons: left unhandled so the native button still raises Clicked (the main path); the rect test is a
        // fallback, and ToggleFromClick ignores the second of the two.
        if (_buttonFrame is not null && Inside(_buttonFrame.Rect, args.X, args.Y))
        {
            if (leftDown) _pendingToggle = true;
            return;
        }
        if (!IsOpen || _frame is null || !Inside(_frame.Rect, args.X, args.Y)) return;
        if (args.Kind is InputEventKind.Down or InputEventKind.Wheel && _context is { } ctx) CalibratePoll(ctx, args);
        if (HitButton(_closeButton, args))
        {
            if (leftDown) _pendingClose = true;
            return;
        }
        if (leftDown && _debuffsBand is { } band && Inside(band.Rect, args.X, args.Y))
        {
            _debuffsOpen = !_debuffsOpen;
            RenderDebuffs();
        }
        if (leftDown && _attackerScrollTrack is { } track && MaxAttackerScroll() > 0 && Inside(track.Rect, args.X, args.Y))
        {
            UiRect tr = track.Rect;
            float frac = tr.Height > 0f ? Math.Clamp((args.Y - tr.Y) / tr.Height, 0f, 1f) : 0f;
            int next = (int)Math.Round(frac * MaxAttackerScroll());
            if (next != _attackerScroll)
            {
                _attackerScroll = next;
                HideTip();
                RenderAttackers();
                RebuildHoverCells();
            }
            args.Handled = true;
            return;
        }
        if (leftDown && _debuffScrollTrack is { } dTrack && _debuffsOpen && MaxDebuffScroll() > 0 && Inside(dTrack.Rect, args.X, args.Y))
        {
            UiRect tr = dTrack.Rect;
            float frac = tr.Height > 0f ? Math.Clamp((args.Y - tr.Y) / tr.Height, 0f, 1f) : 0f;
            int next = (int)Math.Round(frac * MaxDebuffScroll());
            if (next != _debuffScroll)
            {
                _debuffScroll = next;
                HideTip();
                RenderDebuffs();
            }
            args.Handled = true;
            return;
        }
        if (args.Kind == InputEventKind.Wheel && args.WheelDelta != 0)
        {
            if (_debuffsOpen && MaxDebuffScroll() > 0 && _debuffsBox is { } dBox && Inside(dBox.Rect, args.X, args.Y))
            {
                int next = Math.Clamp(_debuffScroll + (args.WheelDelta > 0 ? -1 : 1), 0, MaxDebuffScroll());
                if (next != _debuffScroll)
                {
                    _debuffScroll = next;
                    HideTip();
                    RenderDebuffs();
                }
                args.Handled = true;
                return;
            }
            if (MaxAttackerScroll() > 0)
            {
                int next = Math.Clamp(_attackerScroll + (args.WheelDelta > 0 ? -1 : 1), 0, MaxAttackerScroll());
                if (next != _attackerScroll)
                {
                    _attackerScroll = next;
                    HideTip();
                    RenderAttackers();
                    RebuildHoverCells();
                }
                args.Handled = true;
                return;
            }
        }
        if (args.Kind == InputEventKind.Wheel || leftDown) args.Handled = true; // the window owns clicks on its body
    }

    void ToggleFromClick()
    {
        long now = Environment.TickCount64;
        if (now - _lastToggleAt < 250) return;
        _lastToggleAt = now;
        if (IsOpen) Close(); else Open();
    }

    static bool HitButton(IButton? button, MouseEventArgs args) =>
        button is { Visible: true } && Inside(button.Rect, args.X, args.Y);

    void Render()
    {
        if (!IsOpen) return;
        var c = CultureInfo.InvariantCulture;
        var r = _recap;
        Set(_subtitle, r is null ? "No death recorded yet"
            : r.TotalDamage == 0 ? "No damage recorded in your last 10 seconds"
            : string.Create(c, $"Taken {r.TotalDamage:N0} damage in {r.Seconds:0.0} seconds"));

        // As PoE2's bars: one scale for every type (the largest taken + mitigated), solid taken then dim mitigated.
        int scale = r?.Types.Max(t => t.Taken + t.Mitigated) ?? 0;
        for (int i = 0; i < 5; i++)
        {
            var t = r?.Types.ElementAtOrDefault(i);
            int taken = t?.Taken ?? 0, mitigated = t?.Mitigated ?? 0, overTime = t?.OverTime ?? 0;
            Set(_typeMain[i], string.Create(c, $"{taken:N0} {DeathRecapProtocol.Types[i]}"));
            Set(_typeDot[i], overTime > 0 ? string.Create(c, $"{overTime:N0} DoT") : "");
            SetBar(i, scale > 0 ? (float)taken / scale : 0f, scale > 0 ? (float)mitigated / scale : 0f);
        }

        RenderAttackers();
        RenderDebuffs();
        int more = Math.Max(0, (r?.Attackers.Count ?? 0) - Rows);
        Set(_killingBlow, (r?.KillingBlow ?? "") + (more > 0 ? $"   (scroll: {r!.Attackers.Count} attackers)" : ""));
    }

    int MaxAttackerScroll() => Math.Max(0, (_recap?.Attackers.Count ?? 0) - Rows);

    void RenderAttackers()
    {
        var c = CultureInfo.InvariantCulture;
        var r = _recap;
        int totalAttackers = r?.Attackers.Count ?? 0;
        _attackerScroll = Math.Clamp(_attackerScroll, 0, Math.Max(0, totalAttackers - Rows));
        Set(_attackersHeader, r is { Hits: > 0 }
            ? string.Create(c, $"Attackers ({totalAttackers})   Hits: {r.Hits}")
            : "Attackers");
        Set(_attackerScrollLabel, totalAttackers > Rows
            ? string.Create(c, $"{_attackerScroll + 1}-{Math.Min(_attackerScroll + Rows, totalAttackers)}/{totalAttackers}")
            : "");

        for (int i = 0; i < Rows; i++)
        {
            int idx = _attackerScroll + i;
            var a = r?.Attackers.ElementAtOrDefault(idx);
            Set(_attackerMain[i], a is null ? "" : string.Create(c, $"{idx + 1}. {Clip(a.Name, 21)}"));
            Set(_attackerValue[i], a is null ? "" : string.Create(c, $"{a.Damage:N0} ({Pct(a.Damage, r!.TotalDamage)}%)"));
            Set(_attackerSub[i], a is null ? "" : string.Create(c, $"{Split(a)}  ·  {a.Hits} hit{(a.Hits == 1 ? "" : "s")}"));
        }

        if (_attackerScrollThumb is { } thumb)
        {
            // Track stays visible as a recessed slot; the orange bar only fills in when there are > Rows attackers.
            if (totalAttackers <= Rows)
            {
                thumb.SetPosition(0f, Parked);
            }
            else
            {
                const int trackH = (Rows * AttackerRow) - 4;
                int maxScroll = totalAttackers - Rows;
                float thumbH = Math.Clamp(trackH * (float)Rows / totalAttackers, 24f, trackH);
                float top = (trackH - thumbH) * _attackerScroll / maxScroll;
                thumb.SetSize(8, thumbH);
                thumb.SetPosition(0f, top - ((trackH - thumbH) / 2f));
            }
        }
    }

    void RebuildHoverCells()
    {
        _hoverCells.Clear();
        _hoverByHandle.Clear();
        var debuffs = _recap?.Debuffs;
        if (_debuffsOpen && debuffs is { Count: > 0 })
        {
            for (int d = 0; d < debuffs.Count; d++)
            {
                var debuff = debuffs[d];
                if (DebuffSlotByKind.TryGetValue(debuff.Kind, out int k) && _slotShown[k] && _debuffSlots[k] is { } slot)
                    RegisterHoverCell(new HoverCell(slot, debuff.Kind, () => (debuff.Name, debuff.Lines), IsDebuff: true));
            }
        }
        PopulateStaticHoverCells();
    }

    int MaxDebuffScroll()
    {
        int count = _recap?.Debuffs.Count ?? 0;
        return count <= SlotsPerRow ? 0 : (count - 1) / SlotsPerRow;
    }

    /// <summary>One large icon box per active debuff (5 per row, scrollable by row with a PoE orange scrollbar when > 5);
    /// only touches slots whose visibility or position changed, then refreshes the cached hover table.</summary>
    void RenderDebuffs()
    {
        IReadOnlyList<DeathRecapDebuff> debuffs = _recap?.Debuffs ?? [];
        int maxScroll = MaxDebuffScroll();
        _debuffScroll = Math.Clamp(_debuffScroll, 0, maxScroll);
        Set(_debuffsHeader, debuffs.Count > 0 ? $"Debuffs ({debuffs.Count})" : "Debuffs");
        Set(_debuffsToggle, _debuffsOpen ? "[-]" : "[+]");
        Set(_debuffsNone, _debuffsOpen && debuffs.Count == 0 && _recap is { TotalDamage: > 0 } ? "None" : "");

        // Hide any previously shown slots before laying out the new active set.
        for (int k = 0; k < _slotShown.Length; k++)
        {
            if (_slotShown[k])
            {
                if (_debuffSlots[k] is { } oldSlot) { oldSlot.Visible = false; oldSlot.SetPosition(0f, Parked); }
                _slotShown[k] = false;
            }
        }

        _hoverCells.Clear();
        _hoverByHandle.Clear();

        UiRect box = _debuffsBox?.Rect ?? default;
        if (_debuffsOpen && debuffs.Count > 0 && box.Width > 0f)
        {
            float unit = 1f, x = 0f, y = 0f;
            int start = _debuffScroll * SlotsPerRow;
            int shown = 0;
            for (int d = start; d < debuffs.Count && shown < SlotsPerRow; d++)
            {
                var debuff = debuffs[d];
                if (!DebuffSlotByKind.TryGetValue(debuff.Kind, out int k) || _slotShown[k]) continue;
                if (_debuffSlots[k] is not { } slot) continue;
                slot.Visible = true;
                slot.SetPosition(0f, 0f); // measure where the layout centres it, then move it to its place
                UiRect at = slot.Rect;
                if (shown == 0)
                {
                    unit = at.Height > 0f ? at.Height / SlotSize : 1f;
                    x = box.X + (14f * unit);
                    y = box.Y + ((SectionHeader + 12f) * unit);
                }
                float sx = x + (shown * (SlotSize + SlotGap) * unit);
                slot.SetPosition(sx - at.X, y - at.Y);
                _slotShown[k] = true;
                RegisterHoverCell(new HoverCell(slot, debuff.Kind, () => (debuff.Name, debuff.Lines), IsDebuff: true));
                shown++;
            }
        }

        if (_debuffScrollThumb is { } thumb)
        {
            // Recessed track stays visible; the orange bar only fills in when there are more debuffs than 1 row holds.
            if (!_debuffsOpen || maxScroll == 0)
            {
                thumb.SetPosition(0f, Parked);
            }
            else
            {
                int totalRows = maxScroll + 1;
                float thumbH = Math.Clamp(DebuffScrollTrackHeight / (float)totalRows, 20f, DebuffScrollTrackHeight);
                float top = (DebuffScrollTrackHeight - thumbH) * _debuffScroll / maxScroll;
                thumb.SetSize(8, thumbH);
                thumb.SetPosition(0f, top - ((DebuffScrollTrackHeight - thumbH) / 2f));
            }
        }
        PopulateStaticHoverCells();
    }

    void RegisterHoverCell(HoverCell cell)
    {
        _hoverCells.Add(cell);
        nint handle = cell.Cell.NativeHandle;
        if (handle != 0) _hoverByHandle[handle] = cell;
    }

    /// <summary>A type's bar: the taken fill from the track's left edge, the mitigated fill right after it (shares of
    /// the common scale). SetPosition is an offset from where the layout centres a fill; an empty one is parked.</summary>
    void SetBar(int i, float taken, float mitigated)
    {
        if (_typeTrack[i] is not { } track) return;
        UiRect t = track.Rect;
        float full = Math.Max(0f, t.Width - 2f), unit = t.Height > 0f ? (BarHeight / t.Height) : 1f; // layout per rect
        float takenW = full * Math.Clamp(taken, 0f, 1f), mitW = Math.Min(full - takenW, full * Math.Clamp(mitigated, 0f, 1f));
        Place(_typeFill[i], 0f, takenW);
        Place(_typeMit[i], takenW, mitW);

        void Place(IUiControl? fill, float left, float width) // rect units
        {
            if (fill is null) return;
            if (width < 1f) { fill.Visible = false; fill.SetPosition(0f, Parked); return; }
            fill.Visible = true;
            fill.SetSize(width * unit, BarHeight - 2); // layout units
            fill.SetPosition(left - ((full - width) / 2f), 0f); // rect units (+1 SetPosition = +1 Rect)
        }
    }

    // ───────────────────────── hover ─────────────────────────

    /// <summary>Populates the non-debuff hover cells once per Render/toggle so PollHover does zero allocations.</summary>
    void PopulateStaticHoverCells()
    {
        var r = _recap;
        if (r is null) return;
        var c = CultureInfo.InvariantCulture;
        for (int i = 0; i < 5; i++)
        {
            if (_typeZone[i] is not { } cell) continue;
            int type = i;
            RegisterHoverCell(new HoverCell(cell, DeathRecapProtocol.Types[i], () =>
            {
                var t = r.Types.ElementAtOrDefault(type);
                int taken = t?.Taken ?? 0, mitigated = t?.Mitigated ?? 0, overTime = t?.OverTime ?? 0;
                int hitTaken = Math.Max(0, taken - overTime);
                var lines = new List<string>(5)
                {
                    string.Create(c, $"Taken: {taken:N0} ({Pct(taken, r.TotalDamage)}% of total)"),
                };
                if (overTime > 0)
                {
                    lines.Add(hitTaken > 0
                        ? string.Create(c, $"Hits: {hitTaken:N0}  ·  Over time: {overTime:N0}")
                        : string.Create(c, $"Over time: {overTime:N0} (100%)"));
                    if (!string.IsNullOrEmpty(t?.OverTimeSources))
                        lines.Add($"DoT: {t.OverTimeSources}");
                }
                if (hitTaken > 0 || mitigated > 0)
                {
                    lines.Add(string.Create(c, $"Mitigated (hits): {mitigated:N0} ({Pct(mitigated, hitTaken + mitigated)}%)"));
                    lines.Add(string.Create(c, $"Hits before mitigation: {hitTaken + mitigated:N0}"));
                }
                else if (overTime == 0)
                {
                    lines.Add("Mitigated: 0 (0%)");
                    lines.Add("Before mitigation: 0");
                }
                return ($"{DeathRecapProtocol.Types[type]} Damage", lines);
            }, IsDebuff: false));
        }
        for (int i = 0; i < Rows; i++)
        {
            int idx = _attackerScroll + i;
            if (_attackerRow[i] is not { } cell || r.Attackers.ElementAtOrDefault(idx) is not { } a) continue;
            RegisterHoverCell(new HoverCell(cell, $"attacker {idx + 1}", () => ($"{idx + 1}. {a.Name}", AttackerLines(a, r.TotalDamage)), IsDebuff: false));
        }
        if (_killingZone is { } zone && r.Attackers.Count > Rows)
            RegisterHoverCell(new HoverCell(zone, "other attackers", () => ("Other attackers", [.. r.Attackers.Skip(Rows).Take(TipMaxLines).Select(a =>
                string.Create(c, $"{a.Name}: {a.Damage:N0} ({Pct(a.Damage, r.TotalDamage)}%) in {a.Hits} hits"))]), IsDebuff: false));
    }

    /// <summary>Every frame while open: O(1) native hit-test lookup against cached hover cells (zero allocations).</summary>
    void PollHover(IClientContext ctx)
    {
        if (!IsOpen || _frame is null) return;
        IUiControl? native = ctx.Game.Hover.HoveredControl;
        nint handle = native?.NativeHandle ?? 0;

        // Fast path: once native hit-testing is confirmed and debug readout is off, skip Camera.GetState() completely.
        if (_gameHoverWorks && !_debug)
        {
            if (handle == _lastHandle) return;
            _lastHandle = handle;
            if (handle == 0 || !_hoverByHandle.TryGetValue(handle, out var fastHit)) { HideTip(); return; }
            if (Equals(fastHit.Id, _hovered)) return;
            if (fastHit.Tip() is not { } fastTip) { HideTip(); return; }
            _hovered = fastHit.Id;
            ShowTip(fastTip.Title, fastTip.Lines, fastHit.Cell.Rect, styleDamageTypes: fastHit.IsDebuff);
            return;
        }

        var (mx, my, source) = CursorUi(ctx);
        if (mx == _lastMouseX && my == _lastMouseY && handle == _lastHandle) return; // nothing moved
        _lastMouseX = mx;
        _lastMouseY = my;
        _lastHandle = handle;

        HoverCell? hit = null;
        string how = source;
        if (handle != 0 && _hoverByHandle.TryGetValue(handle, out hit))
        {
            how = "game";
            _gameHoverWorks = true;
        }
        else if (!_gameHoverWorks)
        {
            for (int i = 0; i < _hoverCells.Count; i++)
            {
                if (Inside(_hoverCells[i].Cell.Rect, mx, my)) { hit = _hoverCells[i]; break; }
            }
        }

        if (_debug)
            Set(_footer, string.Create(CultureInfo.InvariantCulture,
                $"cursor {mx:0}, {my:0} via {how}   game hover: {(native?.Id is { Length: > 0 } id ? id : handle == 0 ? "none" : "other")}   cell: {hit?.Id ?? "none"}"));

        if (hit is null) { HideTip(); return; }
        if (Equals(hit.Id, _hovered)) return;
        if (hit.Tip() is not { } tip) { HideTip(); return; }
        _hovered = hit.Id;
        ShowTip(tip.Title, tip.Lines, hit.Cell.Rect, styleDamageTypes: hit.IsDebuff);
    }

    static string[] AttackerLines(DeathRecapAttacker a, int total)
    {
        var c = CultureInfo.InvariantCulture;
        var lines = new List<string> { string.Create(c, $"{a.Damage:N0} damage ({Pct(a.Damage, total)}%) in {a.Hits} hit{(a.Hits == 1 ? "" : "s")}") };
        int[] v = [a.Physical, a.Fire, a.Cold, a.Lightning, a.Chaos];
        for (int i = 0; i < v.Length && lines.Count < TipMaxLines; i++)
            if (v[i] > 0) lines.Add(string.Create(c, $"{DeathRecapProtocol.Types[i]}: {v[i]:N0}"));
        return [.. lines];
    }

    static readonly Regex DamageTypeWords = new(@"\b(Physical|Fire|Cold|Lightning|Chaos)\b", RegexOptions.Compiled);

    static string StyleDamageTypes(string text) => DamageTypeWords.Replace(text, m => m.Value switch
    {
        "Physical" => "<rgb(210,200,190)>{Physical}",
        "Fire" => "<rgb(255,128,64)>{Fire}",
        "Cold" => "<rgb(110,170,255)>{Cold}",
        "Lightning" => "<rgb(255,225,90)>{Lightning}",
        "Chaos" => "<rgb(215,110,235)>{Chaos}",
        _ => m.Value,
    });

    /// <summary>The description box under the hovered thing (above it near the panel's bottom), inside the panel.</summary>
    void ShowTip(string title, IReadOnlyList<string> lines, UiRect anchor, bool styleDamageTypes = false)
    {
        if (_tipBox is not { } tip || _frame is null) return;
        var wrapped = WrapLines(lines, TipMaxChars, TipMaxLines);
        int count = wrapped.Count;
        string titleText = Clip(title, TipMaxChars);
        if (_tipTitle is not null) _tipTitle.Text = styleDamageTypes ? StyleDamageTypes(titleText) : titleText;
        for (int k = 0; k < TipMaxLines; k++)
        {
            string line = k < count ? wrapped[k] : "";
            Set(_tipLines[k], styleDamageTypes && line.Length > 0 ? StyleDamageTypes(line) : line);
        }
        tip.Visible = true;
        tip.SetSize(TipWidth, TipHeight(count));
        tip.SetPosition(0f, 0f);
        UiRect at = tip.Rect, panel = _frame.Rect;
        float x = Math.Clamp(anchor.X, panel.X + 8f, panel.X + panel.Width - at.Width - 8f);
        float y = anchor.Y + anchor.Height + 2f;
        if (y + at.Height > panel.Y + panel.Height - 8f) y = anchor.Y - at.Height - 2f;
        tip.SetPosition(x - at.X, y - at.Y);
    }

    /// <summary>Splits any long tooltip line at word boundaries into separate label slots so no fixed-height label ever
    /// wraps vertically onto its neighbours.</summary>
    static List<string> WrapLines(IReadOnlyList<string> lines, int maxChars, int maxLines)
    {
        var result = new List<string>(Math.Min(lines.Count + 2, maxLines));
        foreach (string raw in lines)
        {
            if (result.Count >= maxLines) break;
            string s = raw.Trim();
            while (s.Length > maxChars && result.Count < maxLines)
            {
                int cut = s.LastIndexOf(' ', maxChars);
                if (cut <= 0) cut = maxChars;
                result.Add(s[..cut].TrimEnd());
                s = s[cut..].TrimStart();
            }
            if (s.Length > 0 && result.Count < maxLines) result.Add(s);
        }
        return result;
    }

    static string Clip(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..(maxChars - 1)].TrimEnd() + "…";

    void HideTip()
    {
        _hovered = null;
        if (_tipBox is { } tip) { tip.Visible = false; tip.SetPosition(0f, Parked); }
    }

    /// <summary>Seeds the pixel→UI-unit ratio from the game window's client size (headhunterqol's).</summary>
    void SeedPollScale(float uiScreenW, float uiScreenH)
    {
        if (uiScreenW <= 0f || uiScreenH <= 0f) return; // the fallback when the camera conversion is unavailable
        IntPtr hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
        if (hwnd == IntPtr.Zero) hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out NativeRect cr)) return;
        int w = cr.Right - cr.Left, h = cr.Bottom - cr.Top;
        if (w < 320 || h < 240) return;
        SetPollScale(uiScreenW / w, uiScreenH / h);
    }

    /// <summary>The polled cursor in UI units (the space control rects use): the SDK's own pixel → 1600-high UI conversion,
    /// else the seeded ratio; plus the correction clicks have measured.</summary>
    (float X, float Y, string Source) CursorUi(IClientContext ctx)
    {
        // A mouse event carries the true UI position: use the latest while it is fresh.
        if (Environment.TickCount64 - _eventAt < 120) return (_eventX, _eventY, "mouse event");
        var (x, y) = RawCursorUi(ctx);
        return (x + _clickDx, y + _clickDy, _pollSamples > 0 ? "converted+click" : "converted");
    }

    (float X, float Y) RawCursorUi(IClientContext ctx)
    {
        var m = ctx.Game.Input.MousePosition;
        if (ctx.Game.Camera.GetState().TryScreenToUiPosition(m.X, m.Y, out float ux, out float uy)) return (ux, uy);
        return (m.X * _pollScaleX, m.Y * _pollScaleY);
    }

    /// <summary>A click/scroll reports the true UI position: average its difference from the converted poll into the
    /// correction, so any click in the panel lines hover up exactly.</summary>
    void CalibratePoll(IClientContext ctx, MouseEventArgs args)
    {
        var (rx, ry) = RawCursorUi(ctx);
        float dx = args.X - rx, dy = args.Y - ry;
        if (Math.Abs(dx) > 400f || Math.Abs(dy) > 400f) return; // a stale poll, not an offset
        int n = Math.Min(_pollSamples, MaxPollSamples - 1);
        _clickDx = ((_clickDx * n) + dx) / (n + 1);
        _clickDy = ((_clickDy * n) + dy) / (n + 1);
        _pollSamples++;
        _lastMouseX = float.NaN; // re-evaluate hover now
    }

    bool SetPollScale(float sx, float sy)
    {
        if (sx is < 0.25f or > 4f || sy is < 0.25f or > 4f) return false; // implausible
        _pollScaleX = sx;
        _pollScaleY = sy;
        _lastMouseX = float.NaN;
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetActiveWindow();

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    static string Split(DeathRecapAttacker a)
    {
        int[] v = [a.Physical, a.Fire, a.Cold, a.Lightning, a.Chaos];
        var parts = v.Select((n, i) => (n, i)).Where(x => x.n > 0).OrderByDescending(x => x.n).Take(2)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{DeathRecapProtocol.Types[x.i]} {x.n:N0}"));
        return string.Join("  ", parts);
    }

    static void Set(ILabel? label, string text)
    {
        if (label is null) return;
        label.Text = text;
        label.Visible = text.Length > 0;
    }

    static int Pct(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole);

    static bool Inside(UiRect r, float x, float y) =>
        r.Width > 0f && x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    void OnGameThread(Action action)
    {
        if (_unloading || _context is not { } ctx) return;
        if (ctx.Scheduler.IsOnGameThread) { action(); return; }
        ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) action(); });
    }

    // ───────────────────────── layout ─────────────────────────

    /// <summary>Laid out like PoE2's Death Summary, dressed in PoE1's own art: the escape menu's ornate border and tiled
    /// background, a title and "Taken N damage in S seconds", then Damage Taken (an icon box, "N Type", mitigated and a
    /// share bar per type) beside Attackers, the killing blow and a hint line.</summary>
    static string BuildMarkup()
    {
        int columnsHeight = Math.Max(SectionHeader + 6 + (5 * TypeRow) + 6, AttackersHeight + 10 + DebuffsHeight);
        int height = Pad + TitleHeight + 30 + 14 + columnsHeight + 12 + 26 + 20 + 18 + Pad - 8;

        var sb = new StringBuilder(24576);
        sb.AppendLine("// Death Recap window (3.29.3d)");
        sb.AppendLine("<DEFINITIONS>");
        sb.AppendLine("begin Frame");
        sb.AppendLine($"\tid = {DeathRecapProtocol.PanelWindowId};");
        sb.AppendLine("\taspect_mode = scaley;");
        sb.AppendLine($"\tsize = {PanelWidth}, {height};");
        sb.AppendLine("\tauto_size = false, false;");
        sb.AppendLine("\tvisible = true;");
        sb.AppendLine("\tmouse_enabled = true;");
        sb.AppendLine("\tpropagate_properties = false;");
        // As Metadata/UI/InGameState/EscapeMenu.ui draws its frame.
        sb.AppendLine("\tbackground = \"Art/2DArt/UIImages/Common/Background1\", tile;");
        sb.AppendLine("\tborder = normal,");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateTopLeft\", \"Art/2DArt/UIImages/Common/OrnateTop\", \"Art/2DArt/UIImages/Common/OrnateTopRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateLeft\", \"Art/2DArt/UIImages/Common/OrnateRight\",");
        sb.AppendLine("\t\t\"Art/2DArt/UIImages/Common/OrnateBottomLeft\", \"Art/2DArt/UIImages/Common/OrnateBottom\", \"Art/2DArt/UIImages/Common/OrnateBottomRight\";");
        sb.AppendLine("\tborder_position = inside;");

        // Lightweight Resurrect-button gradient backdrop (deep obsidian-mahogany top -> warm burnt-orange ember bottom)
        // with an ornamental burnished bronze-orange inner rim framing the panel inside the ornate outer border.
        int gx = 16, gy = 16, gw = PanelWidth - 32, gh = height - 32;
        string[] grad =
        [
            "argb( 215, 22, 9, 4 )",
            "argb( 215, 34, 14, 5 )",
            "argb( 215, 48, 20, 7 )",
            "argb( 215, 66, 28, 9 )",
            "argb( 220, 88, 38, 11 )",
        ];
        int bandH = gh / grad.Length;
        for (int g = 0; g < grad.Length; g++)
        {
            int by = gy + (g * bandH);
            int bh = g == grad.Length - 1 ? (gy + gh) - by : bandH;
            sb.AppendLine("\tbegin Frame");
            sb.AppendLine($"\t\tid = panel_grad_{g};");
            sb.AppendLine($"\t\tlocation = {gx}, {by};");
            sb.AppendLine($"\t\tsize = {gw}, {bh};");
            sb.AppendLine($"\t\tbackground_colour = {grad[g]};");
            sb.AppendLine("\t\tmouse_enabled = false;");
            sb.AppendLine("\tend");
        }
        Box(sb, "panel_inner_rim", gx, gy, gw, gh, "argb( 0, 0, 0, 0 )", Rim);

        int y = Pad - 6;
        Label(sb, "\t", "title_label", Pad + 50, y, Inner - 100, TitleHeight, "MiddleCentre", "Fonts.NormalSC", Gold, "Death Summary");
        sb.AppendLine("\tbegin BasicButton");
        sb.AppendLine("\t\tid = close_button;");
        sb.AppendLine($"\t\tlocation = {PanelWidth - Pad - TitleHeight}, {y};");
        sb.AppendLine($"\t\tsize = {TitleHeight}, {TitleHeight};");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\tbackground = \"Art/2DArt/UIImages/Common/ButtonCloseNormal\", stretch;");
        sb.AppendLine("\tend");
        y += TitleHeight;
        Label(sb, "\t", "subtitle_label", Pad, y, Inner, 30, "MiddleCentre", "Fonts.SmallNormalSC", Parchment);
        y += 30;
        Divider(sb, "title_divider", Pad + 40, y + 2, Inner - 80);
        y += 14;

        // Damage Taken: icon box | "N Type" over a bar (taken solid, mitigated dim); the numbers are on hover.
        int lx = Pad, rx = Pad + LeftWidth + ColumnGap;
        int typesTop = y + SectionHeader + 6, attackersTop = y + SectionHeader + 6;
        Box(sb, "types_box", lx, y, LeftWidth, columnsHeight, "argb( 170, 26, 11, 5 )", Rim);
        Header(sb, "types_header", lx, y, LeftWidth, "Damage Taken");
        for (int i = 0; i < 5; i++)
        {
            int ry = typesTop + (i * TypeRow);
            Box(sb, $"type_row_{i}", lx + 6, ry + 2, LeftWidth - 12, TypeRow - 4, "argb( 190, 42, 18, 7 )", RowRim);
            // Icon box: dark square with an ornamental orange rim and the type's monster-resistance glyph, centred.
            int box = TypeRow - 12, bx = lx + 12, by = ry + 6;
            Box(sb, $"type_icon_box_{i}", bx, by, box, box, "argb( 255, 22, 10, 5 )", Rim);
            Picture(sb, $"type_icon_{i}", bx + ((box - IconSize) / 2), by + ((box - IconSize) / 2), IconSize, IconSize, TypeIcons[i]);
            int tx = bx + box + 12, tw = lx + LeftWidth - 14 - tx;
            const int dotW = 115;
            Label(sb, "\t", $"type_main_{i}", tx, ry + 5, tw - dotW, 24, "MiddleLeft", "Fonts.SmallNormalSC", TypeColours[i]);
            Label(sb, "\t", $"type_dot_{i}", tx + tw - dotW, ry + 6, dotW, 22, "MiddleRight", "Fonts.Small", Parchment);
            // Bar: a track holding two fills (no location: code sizes them and places them from the centre).
            sb.AppendLine("\tbegin Frame");
            sb.AppendLine($"\t\tid = type_track_{i};");
            sb.AppendLine($"\t\tlocation = {tx}, {ry + 32};");
            sb.AppendLine($"\t\tsize = {tw}, {BarHeight};");
            sb.AppendLine("\t\tbackground_colour = argb( 255, 10, 9, 8 );");
            sb.AppendLine($"\t\tpixel_border_colour = {RowRim};");
            Fill(sb, $"type_fill_{i}", tw - 2, TypeBarColours[i]);
            Fill(sb, $"type_mit_{i}", tw - 2, "argb( 255, 64, 58, 50 )"); // mitigated: dim, as PoE2's hatched part
            sb.AppendLine("\tend");
        }

        // Attackers (numbered, wheel-scrollable with a thin PoE orange scrollbar when > 4 attackers).
        Box(sb, "attackers_box", rx, y, RightWidth, AttackersHeight, "argb( 170, 26, 11, 5 )", Rim);
        Header(sb, "attackers_header", rx, y, RightWidth, "Attackers");
        Label(sb, "\t", "attacker_scroll_label", rx + RightWidth - 78, y + 2, 68, SectionHeader, "MiddleRight", "Fonts.Small", Parchment);
        for (int i = 0; i < Rows; i++)
        {
            int ry = attackersTop + (i * AttackerRow);
            // Name left, damage right, then type split and hits: each a single line, nothing wraps.
            Label(sb, "\t", $"attacker_main_{i}", rx + 14, ry + 3, RightWidth - 172, 22, "MiddleLeft", "Fonts.Small", Gold);
            Label(sb, "\t", $"attacker_value_{i}", rx + RightWidth - 160, ry + 3, 130, 22, "MiddleRight", "Fonts.Small", Gold);
            Label(sb, "\t", $"attacker_sub_{i}", rx + 28, ry + 25, RightWidth - 56, 20, "MiddleLeft", "Fonts.Small", "rgb( 194, 168, 138 )");
        }
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = attacker_scroll_track;");
        sb.AppendLine($"\t\tlocation = {rx + RightWidth - 16}, {attackersTop + 2};");
        sb.AppendLine($"\t\tsize = 10, {(Rows * AttackerRow) - 4};");
        sb.AppendLine("\t\tbackground_colour = argb( 210, 18, 9, 4 );");
        sb.AppendLine($"\t\tpixel_border_colour = {RowRim};");
        sb.AppendLine("\t\tbegin Frame");
        sb.AppendLine("\t\t\tid = attacker_scroll_thumb;");
        sb.AppendLine("\t\t\tsize = 8, 40;");
        sb.AppendLine("\t\t\tbackground_colour = argb( 245, 204, 118, 38 );");
        sb.AppendLine($"\t\t\tpixel_border_colour = {Gold};");
        sb.AppendLine("\t\tend");
        sb.AppendLine("\tend");

        // Debuffs: a dropdown; its header ([-]/[+]) shows or hides the list, with a PoE orange scrollbar when > 5 debuffs.
        int dy = y + AttackersHeight + 10;
        int debuffsBoxH = columnsHeight - AttackersHeight - 10;
        Box(sb, "debuffs_box", rx, dy, RightWidth, debuffsBoxH, "argb( 170, 26, 11, 5 )", Rim);
        Header(sb, "debuffs_header", rx, dy, RightWidth, "Debuffs");
        Label(sb, "\t", "debuffs_toggle", rx + RightWidth - 60, dy + 1, 48, SectionHeader, "MiddleRight", "Fonts.NormalSC", Gold, "[-]");
        Label(sb, "\t", "debuffs_none", rx + 16, dy + SectionHeader + 12, RightWidth - 40, 24, "MiddleLeft", "Fonts.Small", "rgb( 194, 168, 138 )");
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = debuff_scroll_track;");
        sb.AppendLine($"\t\tlocation = {rx + RightWidth - 16}, {dy + SectionHeader + 6};");
        sb.AppendLine($"\t\tsize = 10, {DebuffScrollTrackHeight};");
        sb.AppendLine("\t\tbackground_colour = argb( 210, 18, 9, 4 );");
        sb.AppendLine($"\t\tpixel_border_colour = {RowRim};");
        sb.AppendLine("\t\tbegin Frame");
        sb.AppendLine("\t\t\tid = debuff_scroll_thumb;");
        sb.AppendLine("\t\t\tsize = 8, 30;");
        sb.AppendLine("\t\t\tbackground_colour = argb( 245, 204, 118, 38 );");
        sb.AppendLine($"\t\t\tpixel_border_colour = {Gold};");
        sb.AppendLine("\t\tend");
        sb.AppendLine("\tend");
        y += columnsHeight + 4;
        Divider(sb, "footer_divider", Pad + 40, y, Inner - 80);
        y += 8;

        int killingY = y;
        Label(sb, "\t", "killing_blow_label", Pad, y, Inner, 26, "MiddleCentre", "Fonts.SmallNormalSC", "rgb( 230, 90, 80 )");
        y += 26;
        Label(sb, "\t", "footer_label", Pad, y, Inner, 20, "MiddleCentre", "Fonts.Small", "rgb( 138, 124, 104 )", FooterText);
        y += 20;
        Label(sb, "\t", "credit_label", Pad, y, Inner, 18, "MiddleCentre", "Fonts.Small", "rgb( 186, 134, 78 )", "<smaller>{mod by shefskii}");

        // Hover cells: invisible and mouse-enabled, each exactly over its visible box, after everything they cover so the
        // game's hit test reports them (not the labels or bars inside).
        for (int i = 0; i < 5; i++)
            Zone(sb, $"type_zone_{i}", lx + 6, typesTop + (i * TypeRow) + 2, LeftWidth - 12, TypeRow - 4);
        for (int i = 0; i < Rows; i++)
            Zone(sb, $"attacker_row_{i}", rx + 6, attackersTop + (i * AttackerRow), RightWidth - 12, AttackerRow - 2);
        Zone(sb, "killing_blow_zone", Pad + 150, killingY, Inner - 300, 26);

        // Debuff icon boxes, one per kind (a sprite is fixed in the layout); no location: code places the active ones.
        for (int k = 0; k < DebuffIcons.Length; k++)
        {
            const int icon = SlotSize - 10;
            sb.AppendLine("\tbegin Frame");
            sb.AppendLine($"\t\tid = debuff_slot_{k};");
            sb.AppendLine($"\t\tsize = {SlotSize}, {SlotSize};");
            sb.AppendLine("\t\tvisible = false;");
            sb.AppendLine("\t\tbackground_colour = argb( 255, 14, 11, 9 );");
            sb.AppendLine($"\t\tpixel_border_colour = {Rim};");
            sb.AppendLine("\t\tmouse_enabled = true;"); // a hover cell itself
            sb.AppendLine("\t\tbegin Frame");
            sb.AppendLine($"\t\t\tid = debuff_icon_{k};");
            sb.AppendLine($"\t\t\tlocation = 5, 5;");
            sb.AppendLine($"\t\t\tsize = {icon}, {icon};");
            sb.AppendLine("\t\t\tmouse_enabled = false;");
            sb.AppendLine($"\t\t\tbackground = \"{DebuffIcons[k].Sprite}\", stretch;");
            sb.AppendLine("\t\tend");
            sb.AppendLine("\tend");
        }

        // Description box, last so it draws over everything (headhunterqol's look): parked until hovered.
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine("\t\tid = tip_box;");
        sb.AppendLine($"\t\tsize = {TipWidth}, {TipHeight(TipMaxLines)};");
        sb.AppendLine("\t\tvisible = false;");
        sb.AppendLine("\t\tbackground_colour = argb( 248, 12, 9, 8 );");
        sb.AppendLine($"\t\tpixel_border_colour = {Rim};");
        sb.AppendLine("\t\tmouse_enabled = false;"); // click-through: never hides the cell under it from the hit test
        Label(sb, "\t\t", "tip_title", TipPadX, TipPadY, TipWidth - (TipPadX * 2), TipTitleHeight, "MiddleLeft", "Fonts.SmallNormalSC", Gold);
        for (int k = 0; k < TipMaxLines; k++)
            Label(sb, "\t\t", $"tip_line_{k}", TipPadX, TipPadY + TipTitleHeight + TipTitleGap + (k * TipLineHeight), TipWidth - (TipPadX * 2), TipLineHeight, "MiddleLeft", "Fonts.Small", "rgb( 136, 136, 255 )");
        sb.AppendLine("\tend");
        sb.AppendLine("end");
        return sb.ToString();
    }

    static void Fill(StringBuilder sb, string id, int w, string colour)
    {
        sb.AppendLine("\t\tbegin Frame");
        sb.AppendLine($"\t\t\tid = {id};");
        sb.AppendLine($"\t\t\tsize = {w}, {BarHeight - 2};");
        sb.AppendLine($"\t\t\tbackground_colour = {colour};");
        sb.AppendLine("\t\tend");
    }

    /// <summary>An invisible hover cell: mouse-enabled so the game's hit test reports it.</summary>
    static void Zone(StringBuilder sb, string id, int x, int y, int w, int h)
    {
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine($"\t\tid = {id};");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {w}, {h};");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\tend");
    }

    /// <summary>A section's title strip, as PoE2's: a darker ember band, small caps, the game's divider under it.</summary>
    static void Header(StringBuilder sb, string id, int x, int y, int w, string text)
    {
        Box(sb, id + "_band", x + 1, y + 1, w - 2, SectionHeader, "argb( 235, 68, 29, 10 )", RowRim);
        Label(sb, "\t", id, x + 12, y + 1, w - 24, SectionHeader, "MiddleLeft", "Fonts.NormalSC", Gold, text);
        Divider(sb, id + "_divider", x + 6, y + SectionHeader - 2, w - 12);
    }

    static void Divider(StringBuilder sb, string id, int x, int y, int w)
    {
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine($"\t\tid = {id};");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {w}, 8;");
        sb.AppendLine("\t\tbackground = \"Art/2DArt/UIImages/InGame/Divider\", stretch;");
        sb.AppendLine("\tend");
    }

    static void Picture(StringBuilder sb, string id, int x, int y, int w, int h, string sprite)
    {
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine($"\t\tid = {id};");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {w}, {h};");
        sb.AppendLine("\t\tmouse_enabled = false;");
        sb.AppendLine($"\t\tbackground = \"{sprite}\", stretch;");
        sb.AppendLine("\tend");
    }

    /// <summary>The death-screen toggle: the game's own text Button (as EscapeMenu.ui uses; the Resurrect buttons' orange
    /// art with its own hover, pressed and click) made square, with the HUD's gold kill-tracker skull
    /// (TrackerSkullIconRare, 25x28) scaled to fill it, centred.</summary>
    static string BuildButtonMarkup()
    {
        const int w = 61, h = 57; // the orange button's end caps are 31 + 30 wide, 57 tall
        const int skullH = 37, skullW = (25 * skullH + 14) / 28; // 33: the sprite's 25:28 kept, ~10 units inside the rim
        var sb = new StringBuilder(2048);
        sb.AppendLine("// Death Recap toggle button (3.29.3d)");
        sb.AppendLine("<DEFINITIONS>");
        sb.AppendLine("begin Frame");
        sb.AppendLine($"\tid = {DeathRecapProtocol.ButtonWindowId};");
        sb.AppendLine("\taspect_mode = scaley;");
        sb.AppendLine($"\tsize = {w}, {h};");
        sb.AppendLine("\tauto_size = false, false;");
        sb.AppendLine("\tvisible = true;");
        sb.AppendLine("\tmouse_enabled = true;");
        sb.AppendLine("\tpropagate_properties = false;");
        sb.AppendLine("\tbegin Button");
        sb.AppendLine("\t\tid = recap_button;");
        sb.AppendLine($"\t\tsize = {w}, {h};");
        sb.AppendLine("\t\tmouse_enabled = true;");
        sb.AppendLine("\t\ttext = \"\";");
        Sprite(sb, "recap_skull", (w - skullW) / 2, (h - skullH) / 2, skullW, skullH, "Art/2DArt/UIImages/InGame/TrackerSkullIconRare");
        sb.AppendLine("\tend");
        sb.AppendLine("end");
        return sb.ToString();
    }

    static void Sprite(StringBuilder sb, string id, int x, int y, int w, int h, string sprite)
    {
        sb.AppendLine("\t\tbegin Frame");
        sb.AppendLine($"\t\t\tid = {id};");
        sb.AppendLine($"\t\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\t\tsize = {w}, {h};");
        sb.AppendLine("\t\t\tmouse_enabled = false;");
        sb.AppendLine($"\t\t\tbackground = \"{sprite}\", stretch;");
        sb.AppendLine("\t\tend");
    }

    static void Box(StringBuilder sb, string id, int x, int y, int w, int h, string fill, string border)
    {
        sb.AppendLine("\tbegin Frame");
        sb.AppendLine($"\t\tid = {id};");
        sb.AppendLine($"\t\tlocation = {x}, {y};");
        sb.AppendLine($"\t\tsize = {w}, {h};");
        sb.AppendLine($"\t\tbackground_colour = {fill};");
        sb.AppendLine($"\t\tpixel_border_colour = {border};");
        sb.AppendLine("\tend");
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
