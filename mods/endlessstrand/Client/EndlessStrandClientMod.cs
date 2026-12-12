using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.EndlessStrand.Client;

// Server -> client (camelCase JSON from the endlessstrand script mod).
public sealed record StrandState(int Depth, int Best, string Next, int Portals, bool CanReroll, int Lilly, bool Cleared = false, PickLine[]? Picks = null, string[]? Prestige = null, TreeState? Tree = null, ForgeState? Forge = null, EndlessLine? Endless = null, int PickWait = 0);
public sealed record EndlessLine(int Mode = 0, int Best = 0, int Zone = 0, RecordLine[]? Records = null, int Pick = 0);   // Pick (v22): rewards to take before the next zone
//
public sealed record RecordLine(string N, int Z, int L = 0, string C = "");   // v17.4: Endless records board row (name, best zone, level, ascendancy)   // v17: 1 = Start Endless button (hideout), 2 = in an Endless run
public sealed record ForgeState(int Fuel, ForgeRowLine[]? Rows = null, ForgeBoostLine[]? Boosts = null, long Gold = 0, int Melt = 0, int BuyA = 10, int BuyB = 50, int Price = 500, ForgePactLine[]? Pacts = null);
// v29: the Pact tab: name, tier, what it adds, its danger, icon, bonus lines, upgrades. Button: label, cost line, action, buyable, hover, done.
public sealed record ForgePactLine(string N, string T = "", string F = "", string D = "", string I = "", ForgePactRow[]? R = null, ForgePactButton[]? O = null);
public sealed record ForgePactRow(string T, ForgePactButton[]? O = null);
public sealed record ForgePactButton(string L, string S = "", string A = "", bool On = false, string H = "", bool X = false);
// v28: one Forge boost (id, name, description, icon, size bought, rolled value, unit, active text) and its sizes (range, cost, held, currency, icon).
public sealed record ForgeBoostLine(string Id, string N, string D = "", string I = "", int T = 0, int V = 0, string U = "", string S = "", ForgeBoostSize[]? O = null, string W = "");
public sealed record ForgeBoostSize(string R, int C, int H, string M = "", string A = "", bool On = false, bool Done = false, string W = "");
public sealed record ForgeRowLine(string T, string C = "p", string H = "", string B = "", string A = "", bool On = false, string B2 = "", string A2 = "", bool On2 = false);
public sealed record TreeState(int Points, TreeNodeLine[]? Nodes = null, int Earned = 0, int Rank = 0, int Needs = 10);
public sealed record TreeNodeLine(string Id, string T, bool Buy, bool Owned, int Cost, string E = "", int B = 0,
    string N = "", int R = 0, int M = 1, string Now = "", string Next = "", string Why = "");   // v15: N name, B branch (-1 root, 3 capstone), R/M rank, Now/Next effect, Why blocker
public sealed record PickLine(string T, string C);   // C: b boon, c curse, s stolen, m Strand mods
public sealed record StrandToast(string Title, string Message, string Severity);
public sealed record StrandCleared(int Depth, bool Home = false);   // Home: boss was at the end of the map (character 10+)
// Client -> server.
public sealed record RerollRequest();
public sealed record PortalNextRequest();
public sealed record PortalHomeRequest();
public sealed record EndlessStartRequest();   // v17
public sealed record EndlessBanner(string Text, double Seconds = 5);   // v17.2: a big centred notice (Endless loot)
public sealed record TreeBuyRequest(string Id);
public sealed record ForgeRequest(string A);
public sealed record ClientReady();
// v31: picks and Pacts card window (server Cards.cs). K pick|pact; card: id, name, size 1-3, tag, upgrade, currency, boon lines, curse name + line, notes.
public sealed record PickOffer(string K, string Title, string Sub = "", string Where = "", bool Endless = false, PickCard[]? Cards = null, PickSlot[]? Slots = null, PickReroll? Reroll = null);
public sealed record PickReroll(bool On, int Cost, string Why = "");   // v31.4: reroll all Pacts, once per offer
public sealed record PickCard(int Id, string N, int Size = 0, string Tag = "", bool Up = false, bool Cur = false, string[]? B = null, string Cn = "", string C = "", string[]? Notes = null, string Icon = "");
public sealed record PickSlot(string T, bool On = false);
public sealed record PickClose();
public sealed record PickRequest(int Id, bool Later = false, bool Reroll = false);
public sealed record PickOpenRequest();   // v31.2: the pick square

/// <summary>Endless Strand HUD, v19 (bottom centre: icon row in the hideout, a one-line panel above it that opens upward: Prestige, Forge, Endless and Strand menus; Collect Haul on the Haul stash tab): LECE overlay windows (drawn over the game, fixed spots).
/// No HudTopRight slot, so game panels (inventory, stash, skill tree) never relayout, resize or move it, and nothing here
/// touches game UI controls. Clickable: fold button, Re-roll / Next Strand, cleared buttons. No hotkeys.</summary>
public sealed class EndlessStrandClientMod : IClientMod
{
    // Spots in HUD units (the HUD is 1600 high); scaled to pixels by the display height.
    const float Margin = 16f, Gap = 8f, MinimapW = 420f, TopY = 170f, PanelW = 440f, HudW = 490f,
        CentreX = -150f, BottomY = 60f;   // v19: the bottom spot: from the screen's centre, from its bottom edge
    // v23: a focused LECE window takes the whole keyboard (ImGui keyboard navigation), so the game's hotkeys died until Escape
    // or a click on the game. Every window of ours carries these: mouse only.
    const OverlayWindowFlags NoKeys = OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus | OverlayWindowFlags.NoFocusOnAppearing;
    const double ConfirmSeconds = 5, SettleSeconds = 2, MessageSeconds = 8;
    static readonly uint Gold = OverlayColors.Rgba(244, 192, 118), Parch = OverlayColors.Rgba(224, 188, 146),
        Green = OverlayColors.Rgba(130, 230, 140), Boon = OverlayColors.Rgba(136, 136, 255), Curse = OverlayColors.Rgba(232, 100, 60),
        Bg = OverlayColors.Rgba(18, 10, 6, 215), Rim = OverlayColors.Rgba(168, 108, 48), Btn = OverlayColors.Rgba(70, 24, 18, 235),
        BtnHover = OverlayColors.Rgba(110, 40, 26, 245), BtnGreen = OverlayColors.Rgba(30, 64, 38, 235), Dim = OverlayColors.Rgba(140, 120, 100), BadgeText = OverlayColors.Rgba(28, 15, 10);

    // v26: the panel's groups: a bright heading, its lines in a lighter tint of it.
    static readonly uint White = OverlayColors.Rgba(240, 232, 220),
        BuffHead = OverlayColors.Rgba(110, 160, 255), BuffLine = OverlayColors.Rgba(190, 212, 255),
        DangerHead = OverlayColors.Rgba(255, 96, 70), DangerLine = OverlayColors.Rgba(255, 186, 168),
        LootHead = OverlayColors.Rgba(255, 200, 80), LootLine = OverlayColors.Rgba(250, 226, 172),
        NextHead = OverlayColors.Rgba(110, 215, 120), NextLine = OverlayColors.Rgba(196, 236, 196);

    IClientContext? _ctx;
    float _panelX, _panelY, _panelW, _panelH;   // v32: the info panel's rect, for its frame next frame
    StrandState? _state;
    int _clearedDepth;
    bool _clearedHome;
    float _pickWait;   // v22: a Pick Reward click in flight
    float _clearedAge;
    bool _collapsed = true;   // v19: starts as one line
    bool _treeOpen;       // the Prestige window (opened by the P square)
    const float ColW = 470f;   // Prestige window column, HUD units
    static readonly string[] BranchTitles = ["Current  (life, XP, Depth)", "Fate  (picks)", "Hoard  (boss loot)"];
    bool _forgeOpen;
    bool _helpOpen;       // v34: the help window (? square), opens by itself the first time on this PC
    int _helpTab;
    bool _helpChecked;
    bool _recordsOpen;    // v17.4: the Endless records board (hideout)      // the Strand Forge window (v16, tracker Forge button)
    double _forgeWait;    // one craft in flight: buttons wait for the next state (or 1.5 s)
    double _buyWait;      // one buy in flight: buttons wait for the next state (or 2 s)
    string _message = "";
    string _banner = "";
    double _bannerLeft;
    // v18: the icon column (design option B), left of the panel
    enum Menu { None, Endless }
    const float StrandW = 250f;   // v25
    const float Square = 72f, SquareGap = 10f;   // HUD units
    const string HaulTab = "Endless Haul";       // the server's haul tab name (prefix)
    Menu _menu;
    bool _iconsTried, _haulShown;
    string _stashTab = "";
    readonly Dictionary<string, (OverlayTextureHandle Tex, float U)> _icons = new();
    static readonly (string Key, string[] Paths)[] IconArt =
    [
        ("P", ["Art/2DItems/Currency/ProphecyOrbRed.dds", "Art/2DItems/Currency/RegretOrb.dds"]),
        ("F", ["Art/2DItems/Currency/Heist/HeistCoinCurrency.dds", "Art/2DItems/Hideout/SarnAnvil.dds"]),
        ("E", ["Art/2DItems/Currency/CurrencyImprintOrb.dds", "Art/2DItems/Currency/ChargedCompass.dds"]),
        ("K", ["Art/2DItems/Divination/InventoryIcon.dds", "Art/2DItems/Currency/CurrencyRerollRare.dds"]),   // v31.2: a pick waiting
        ("S", ["Art/2DItems/Maps/Map32.dds", "Art/2DItems/Maps/AtlasMaps/Strand2.dds"]),
        ("H", ["Art/2DItems/Currency/CurrencyPortal.dds"]),   // v20: Portal Home (a Portal Scroll)
        ("?", ["Art/2DItems/Currency/CurrencyIdentify.dds"]),   // v34: help (a Scroll of Wisdom)
    ];
    double _messageLeft, _confirmLeft, _liveIn = -1;
    bool _live;

    public void Load(IClientContext context)
    {
        _ctx = context;
        var game = context.Game;
        context.TrackDisposable(context.Net.On<StrandState>(s => OnGame(() =>
        {
            foreach (var b in s.Forge?.Boosts ?? [])   // v28: flash the row whose roll just went up
                if (_state?.Forge?.Boosts?.FirstOrDefault(o => o.Id == b.Id) is { } was && b.V > was.V) { _flashId = b.Id; _flashLeft = 1.4f; }
            _state = s;
            _buyWait = 0;
            _forgeWait = 0;
            if (!s.CanReroll) _confirmLeft = 0;
            Log($"state depth={s.Depth} best={s.Best} portals={s.Portals} reroll={s.CanReroll} cleared={s.Cleared} lilly={s.Lilly} prestige={s.Prestige?.Length ?? 0} tree={s.Tree?.Nodes?.Length ?? -1}/{s.Tree?.Points ?? 0} forge={s.Forge?.Boosts?.Length ?? -1}/{s.Forge?.Fuel ?? 0}");
        })));
        context.TrackDisposable(context.Net.On<StrandToast>(t => OnGame(() => Message(t.Message))));
        context.TrackDisposable(context.Net.On<EndlessBanner>(b => OnGame(() => { _banner = b.Text; _bannerLeft = Math.Clamp(b.Seconds, 1, 15); Log($"banner {b.Text}"); })));
        context.TrackDisposable(context.Net.On<StrandCleared>(c => OnGame(() => { if (_clearedDepth != c.Depth) _clearedAge = 0f; _clearedDepth = c.Depth; _clearedHome = c.Home; Log($"cleared depth={c.Depth}"); })));
        context.TrackDisposable(context.Net.On<PickOffer>(o => OnGame(() => { _offer = o; _offerAge = 0f; _pactAsk = -1; _pickSend = 0f; _treeOpen = _forgeOpen = _recordsOpen = _helpOpen = false; _menu = Menu.None; Log($"pick offer {o.K} {o.Cards?.Length ?? 0} cards"); })));
        context.TrackDisposable(context.Net.On<PickClose>(_ => OnGame(() => { _offer = null; _pactAsk = -1; _pickSend = 0f; Log("pick window closed"); })));
        context.TrackDisposable(game.Overlay.RegisterRenderer("endlessstrand.hud", Draw, priority: 20, drawWhenHidden: true));
        game.Lifecycle.Frame += OnFrame;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;
        if (game.Lifecycle.CurrentArea is not null) _liveIn = SettleSeconds;
        Log("loaded v34 (help window)");
    }

    public void Unload()
    {
        if (_ctx is { } ctx)
        {
            ctx.Game.Lifecycle.Frame -= OnFrame;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        _ctx = null;
    }

    void OnDisconnected(string? _) { _live = false; _state = null; }
    void OnAreaEntered(AreaEventArgs _) { _live = false; _liveIn = SettleSeconds; }
    void OnAreaLeft(string _) { _panelW = 0f; _live = false; _liveIn = -1; _state = null; _confirmLeft = 0; _clearedDepth = 0; _menu = Menu.None; _haulShown = false; _offer = null; _pactAsk = -1; }

    void OnFrame(float dt)
    {
        if (_bannerLeft > 0 && (_bannerLeft -= dt) <= 0) { _bannerLeft = 0; _banner = ""; }
        if (_liveIn > 0 && (_liveIn -= dt) <= 0)
        {
            _liveIn = -1;
            _live = true;
            Log("area settled");
            _ctx?.Net.Send(new ClientReady());   // the server holds every plugin message until this
        }
        if (_clearedDepth > 0) _clearedAge += dt;
        if (_pickWait > 0) _pickWait -= dt;
        if (_forgeOpen && !_forgeHeld) _forgeAge += dt;
        if (_meltConfirm > 0) _meltConfirm -= dt;
        if (_flashLeft > 0) _flashLeft -= dt;
        if (_offer is not null) _offerAge += dt;
        if (_removeLeft > 0 && (_removeLeft -= dt) <= 0) _removeAsk = "";
        if (_pactAskLeft > 0 && (_pactAskLeft -= dt) <= 0) _pactAsk = -1;
        if (_pickSend > 0) _pickSend -= dt;
        if (_confirmLeft > 0 && (_confirmLeft -= dt) <= 0) _confirmLeft = 0;
        if (_buyWait > 0 && (_buyWait -= dt) <= 0) _buyWait = 0;
        if (_forgeWait > 0 && (_forgeWait -= dt) <= 0) _forgeWait = 0;
        if (_messageLeft > 0 && (_messageLeft -= dt) <= 0) { _messageLeft = 0; _message = ""; }
    }

    void Draw(IOverlayDraw ui)
    {
        DrawBanner(ui);   // v17.2: its own window, shown even before the HUD settles
        if (!_live || _state is not { } s || _ctx is null) return;
        var st = ui.State;
        if (st.DisplayWidth == 0 || st.DisplayHeight == 0) return;
        float k = st.DisplayHeight / 1600f;
        // v19: bottom centre (design spot, between the flasks and the skills): clear of the inventory and the stash.
        float cx = st.DisplayWidth / 2f + CentreX * k, bottom = st.DisplayHeight - BottomY * k;
        bool hideout = s.Endless is { Mode: 1 };   // the squares are hideout only: in a map a click to walk down must not open a window
        if (!hideout) { _treeOpen = _forgeOpen = _recordsOpen = _helpOpen = false; _menu = Menu.None; }
        else if (!_helpChecked) FirstHelp();
        else if (DrawRow(ui, s, k, cx, bottom, st.DisplayHeight)) bottom -= (Square + Gap) * k;
        DrawCollect(ui, k, st.DisplayHeight);
        if (_clearedDepth > 0) DrawCleared(ui, s, k, st.DisplayWidth, st.DisplayHeight);
        if (_offer is { } offer) DrawPicks(ui, offer, k, st.DisplayWidth, st.DisplayHeight);
        // v32: the panel in the newer windows' style (Forge, Prestige, cards): frame and fill drawn behind it, from last frame's rect.
        if (_panelW > 0f)
        {
            float px = _panelX, py = _panelY, pw = _panelW, ph = _panelH;
            ui.BeginScreenDraw(OverlayDrawLayer.Background);
            try
            {
                ui.DrawRect(px - 4f * k, py - 4f * k, px + pw + 4f * k, py + ph + 4f * k, Fade(0xFF000000u, 0.5f), true, 1f, 9f * k);
                ui.DrawRect(px, py, px + pw, py + ph, OverlayColors.Rgba(16, 10, 8, 240), true, 1f, 6f * k);
                for (int b = 0; b < 5; b++)   // a soft glow down from the top edge
                    ui.DrawRect(px + 3f * k, py + (3f + b * 7f) * k, px + pw - 3f * k, py + (10f + b * 7f) * k, Fade(OverlayColors.Rgba(122, 62, 24), 0.34f * (1f - b / 5f)), true, 1f, 0f);
                ui.DrawRect(px, py, px + pw, py + ph, Rim, false, MathF.Max(1.5f, 2.5f * k), 6f * k);
                ui.DrawRect(px + 5f * k, py + 5f * k, px + pw - 5f * k, py + ph - 5f * k, Fade(Rim, 0.35f), false, 1f, 4f * k);
            }
            finally { ui.EndScreenDraw(); }
        }
        ui.SetNextWindowPos(cx - (HudW * k + 16f) / 2f, bottom, OverlayCond.Always, 0f, 1f);   // v27: same left edge as the row
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 14f * k, 11f * k);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.PushStyleColor(OverlayStyleColor.Separator, Fade(Rim, 0.6f));
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        float fixedW = HudW * k + 16f;   // v17.1: the panel keeps one width (long lines wrap) instead of growing past its buttons
        ui.SetNextWindowSizeConstraints(fixedW, 0f, fixedW, 100000f);
        ui.BeginWindow("Endless Strand###endlessstrand_hud",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings | OverlayWindowFlags.NoBackground);
        try
        {
            ui.SetWindowFontScale(Math.Clamp(st.DisplayHeight / 1080f, 1f, 2.5f) * 1.15f);   // v32: a step larger
            float w = HudW * k;
            // The panel grows upward, so the title line with the fold button comes last and stays put.
            bool folded = _collapsed || _ctx?.Game.Screens.ActiveStashTab is not null;   // v32: folded while the stash is open (it covered the tab list)
            if (!folded) DrawGroups(ui, s);
            if (_message.Length > 0) ui.TextWrapped(_message, Gold);   // shown folded too: these replace the chat lines
            if (!folded || _message.Length > 0) ui.Separator();
            bool run = s.Endless is { Mode: 2 };
            ui.TextColored(Gold, run ? "Endless" : "Strand");
            ui.SameLine(0f, 16f * k);
            ui.TextColored(White, run ? $"Zone {s.Endless!.Zone}" : $"Depth {s.Depth}");
            ui.SameLine(0f, 16f * k);
            ui.TextColored(Dim, $"Best {(run ? s.Endless!.Best : s.Best)}");
            ui.SameLine(w - 24f * k);
            if (ui.SmallButton((_collapsed ? "+" : "-") + "###es_fold")) { _collapsed = !_collapsed; Log(_collapsed ? "tracker folded" : "tracker opened"); }
            var wp = ui.GetWindowPos(); var ws = ui.GetWindowSize();
            _panelX = wp.X; _panelY = wp.Y; _panelW = ws.X; _panelH = ws.Y;
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
            ui.PopStyleVar(3);
        }
        if (_treeOpen && s.Tree is { } tree) DrawTree(ui, tree, k, st.DisplayWidth, st.DisplayHeight);
        if (_forgeOpen && s.Forge is { } forge) DrawForge(ui, forge, s, k);
        if (_helpOpen) DrawHelp(ui, st.DisplayHeight);
        if (_recordsOpen) { if (s.Endless is { Mode: 1, Records: { } recs }) DrawRecords(ui, recs, k, st.DisplayHeight); else _recordsOpen = false; }
    }

    // v20: the zone-cleared card, top centre: title, the bank, what the next zone adds, two big buttons.
    // The window itself takes the clicks (one between the buttons must not walk you off); art and text are drawn on top.
    void DrawCleared(IOverlayDraw ui, StrandState s, float k, float dw, float dh)
    {
        LoadIcons();
        float e = Math.Clamp(_clearedAge / 0.3f, 0f, 1f);
        e = 1f - (1f - e) * (1f - e);   // ease out
        string bank = "", danger = "";
        foreach (var pl in s.Picks ?? [])
            if (pl.T.StartsWith("Bank: ", StringComparison.Ordinal)) { int p = pl.T.IndexOf(" (", StringComparison.Ordinal); bank = "Bank: " + (p > 0 ? pl.T[6..p] : pl.T[6..]); }
            else if (pl.T.StartsWith("Danger: ", StringComparison.Ordinal)) danger = "Next: " + pl.T[8..].Replace("monsters ", "");

        // v21: compact: one title line, the danger over Next and the bank over Home; the buttons keep their size.
        const float Pad = 10f, BtnGap = 10f, BtnW = 330f, BtnH = 88f, CardW = Pad * 2f + BtnW * 2f + BtnGap, CardTop = 90f;
        bool info = bank.Length > 0 || danger.Length > 0;
        float btnTop = info ? 66f : 44f, cardH = btnTop + BtnH + Pad;
        float x = dw / 2f - CardW * k / 2f, y = (CardTop - 14f * (1f - e)) * k, w = CardW * k, h = cardH * k;
        bool pick = s.Endless is { Mode: 2, Pick: > 0 };   // v22: the reward first; the server's next state turns this into Next Zone
        bool next, home;

        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.SetNextWindowBgAlpha(0.92f * e);
        ui.PushStyleVar(OverlayStyleVar.Alpha, MathF.Max(e, 0.05f));
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowRounding, 6f * k);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.BeginWindow("Cleared###endlessstrand_cleared",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoSavedSettings | OverlayWindowFlags.NoFocusOnAppearing);
        try
        {
            next = CardButton(ui, "###es_next", Pad * k, btnTop * k, BtnW * k, BtnH * k, pick ? OverlayColors.Rgba(84, 58, 18, 235) : BtnGreen, pick ? OverlayColors.Rgba(120, 84, 28, 245) : OverlayColors.Rgba(46, 98, 56, 245));
            home = CardButton(ui, "###es_second", (Pad + BtnW + BtnGap) * k, btnTop * k, BtnW * k, BtnH * k, Btn, BtnHover);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(2);
            ui.PopStyleVar(6);
        }

        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            float mid = x + w / 2f;
            ui.DrawRect(x, y, x + w, y + h, Fade(Rim, e), false, 1.5f, 6f * k);
            CardText(ui, mid, y + 7f * k, 30f * k, w - 40f * k, Fade(Gold, e), $"ZONE {_clearedDepth} CLEARED", 0.5f);
            float half = (BtnW + BtnGap) * k / 2f;
            if (danger.Length > 0) CardText(ui, mid - half, y + 41f * k, 20f * k, BtnW * k, Fade(Curse, e), danger, 0.5f);
            if (bank.Length > 0) CardText(ui, mid + half, y + 41f * k, 20f * k, BtnW * k, Fade(Parch, e), bank, 0.5f);

            float bx = x + Pad * k, by = y + btnTop * k;
            float pulse = 0.35f + 0.35f * MathF.Sin(_clearedAge * 3.2f);   // a slow glow on the way forward
            ui.DrawRect(bx - 3f * k, by - 3f * k, bx + (BtnW + 3f) * k, by + (BtnH + 3f) * k, Fade(pick ? Gold : Green, e * pulse), false, 2f, 6f * k);
            CardLabel(ui, pick ? "E" : "S", bx, by, BtnW * k, BtnH * k, k, e, pick ? "Pick Reward" : "Next Zone", pick ? "Opens the next zone" : $"On to zone {_clearedDepth + 1}", pick ? Gold : Green);
            CardLabel(ui, "H", bx + (BtnW + BtnGap) * k, by, BtnW * k, BtnH * k, k, e, _clearedHome ? "Portal Home" : "Keep Going", _clearedHome ? "Cash out the bank" : "Stay in this area", Gold);
        }
        finally { ui.EndScreenDraw(); }

        if (e < 0.6f) return;   // a click already on its way when the card pops up doesn't count
        if (next && pick) PickReward();
        else if (next) PortalNext();
        else if (home) SecondButton();
    }

    // v26: what you have, what the monsters have, what it pays, what's waiting.
    static void DrawGroups(IOverlayDraw ui, StrandState s)
    {
        List<string> buffs = [], danger = [], loot = [], next = [];
        foreach (var pl in s.Picks ?? [])
        {
            string t = pl.T;
            int cut = t.IndexOf(" Pact", StringComparison.Ordinal);
            if (t.StartsWith("Bank: ", StringComparison.Ordinal)) { int p = t.IndexOf(" (", StringComparison.Ordinal); loot.Add(p > 0 ? t[..p] : t); }
            else if (t.StartsWith("Danger: ", StringComparison.Ordinal)) danger.Add(Cap(t[8..]) + (t.Contains("none yet", StringComparison.Ordinal) ? "" : "  (depth)"));
            else if (cut > 0 && pl.C == "c")   // "Breach Pact: monsters have 10% more life"
            {
                int colon = t.IndexOf(": ", StringComparison.Ordinal);
                danger.Add(colon > 0 ? $"{Cap(t[(colon + 2)..])}  ({t[..cut]})" : t);
            }
            else if (pl.C == "c") danger.Add(t);
            else if (cut > 0 || pl.C == "m") loot.Add(t.Replace("% qty", "% quantity"));
            else buffs.Add(t);   // boons and stolen mods
        }
        if (s.Lilly > 0) next.Add($"Lilly has {s.Lilly} reward{(s.Lilly > 1 ? "s" : "")} in your hideout");
        next.Add($"Milestone: {s.Next.Replace("Lv ", "level ")}");
        if (s.Portals >= 0) next.Add($"{s.Portals} portal{(s.Portals == 1 ? "" : "s")} left");
        Group(ui, "YOUR BONUSES", BuffHead, BuffLine, buffs);
        Group(ui, "DANGER", DangerHead, DangerLine, danger);
        Group(ui, "LOOT", LootHead, LootLine, loot);
        Group(ui, "UP NEXT", NextHead, NextLine, next);
    }

    static string Cap(string t) => t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;

    static void Group(IOverlayDraw ui, string title, uint head, uint line, List<string> lines)
    {
        if (lines.Count == 0) return;
        ui.PushStyleColor(OverlayStyleColor.Text, head);
        ui.PushStyleColor(OverlayStyleColor.Separator, Fade(head, 0.35f));
        ui.SeparatorText(title);
        ui.PopStyleColor(2);
        ui.Indent(8f);
        foreach (var t in lines) ui.TextWrapped(t, line);
        ui.Unindent(8f);
    }

    static bool CardButton(IOverlayDraw ui, string id, float x, float y, float w, float h, uint colour, uint hover)
    {
        ui.SetCursorPosX(x);
        ui.SetCursorPosY(y);
        ui.PushStyleColor(OverlayStyleColor.Button, colour);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, hover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, hover);
        bool hit = ui.Button(id, w, h);
        ui.PopStyleColor(3);
        return hit;
    }

    void CardLabel(IOverlayDraw ui, string icon, float x, float y, float w, float h, float k, float a, string title, string sub, uint colour)
    {
        float side = 60f * k, ix = x + 14f * k, iy = y + (h - side) / 2f, tx = x + 22f * k;
        if (_icons.TryGetValue(icon, out var art))
        {
            ui.DrawImage(art.Tex, ix, iy, ix + side, iy + side, Fade(0xFFFFFFFFu, a), 0f, 0f, art.U, 1f);
            tx = ix + side + 14f * k;
        }
        float max = x + w - 12f * k - tx;
        CardText(ui, tx, y + 14f * k, 34f * k, max, Fade(colour, a), title, 0f);
        CardText(ui, tx, y + 52f * k, 23f * k, max, Fade(Parch, a * 0.85f), sub, 0f);
    }

    // Text of a given pixel height, shrunk to fit maxW; align 0 = from x, 0.5 = centred on x.
    static void CardText(IOverlayDraw ui, float x, float y, float height, float maxW, uint colour, string text, float align)
    {
        var size = ui.CalcTextSize(text);
        if (size.X <= 0 || size.Y <= 0) return;
        float scale = Math.Clamp(Math.Min(height / size.Y, maxW / size.X), 0.25f, 4f);
        float tx = MathF.Round(x - size.X * scale * align), ty = MathF.Round(y + (height - size.Y * scale) / 2f);
        ui.DrawText(tx + 1f, ty + 2f, Fade(0xFF000000u, (colour >> 24) / 255f * 0.8f), text, scale);   // shadow
        ui.DrawText(tx, ty, colour, text, scale);
    }

    static uint Fade(uint abgr, float a) => (abgr & 0x00FFFFFFu) | ((uint)((abgr >> 24) * Math.Clamp(a, 0f, 1f)) << 24);

    void LoadIcons()
    {
        if (_iconsTried || _ctx is not { } ctx) return;
        _iconsTried = true;
        foreach (var (key, paths) in IconArt)
        {
            string how = "letter";
            foreach (var path in paths)
                try
                {
                    var tex = ctx.Game.Overlay.LoadGameTexture(path);
                    if (!tex.IsValid) continue;
                    float u = 1f;   // a strip of several icons: show the first
                    string size = "?";
                    if (ctx.Game.Overlay.TryGetTextureSize(tex, out uint tw, out uint th) && tw > 0 && th > 0) { size = $"{tw}x{th}"; if (tw > th * 1.4f) u = (float)th / tw; }
                    _icons[key] = (tex, u);
                    how = $"{path} {size}";
                    break;
                }
                catch (Exception e) { how = "letter (" + e.Message + ")"; }
            Log($"icon {key}: {how}");
        }
    }

    // v18: the square buttons, in a row in their own window at a fixed spot (bottom centre), under the panel.
    // Returns whether any square is shown.
    bool DrawRow(IOverlayDraw ui, StrandState s, float k, float cx, float bottom, float dh)
    {
        LoadIcons();
        var squares = new List<(string Key, string Tip, bool Open)>();
        int points = s.Tree?.Points ?? 0;
        bool prestige = s.Tree is { } t && (t.Rank > 0 || t.Points > 0 || t.Earned > 0);   // hidden at rank 0 with no points
        if (prestige) squares.Add(("P", points > 0 ? $"Prestige ({points} to spend)" : "Prestige", _treeOpen)); else _treeOpen = false;
        if (s.Forge is { } f) squares.Add(("F", $"Strand Forge ({f.Fuel} Fuel)", _forgeOpen));
        if (s.Endless is { Mode: 1 }) squares.Add(("E", "Endless", _menu == Menu.Endless));
        else if (_menu == Menu.Endless) _menu = Menu.None;
        squares.Add(("?", "How Endless Strand works", _helpOpen));
        if (s.PickWait > 0 && _offer is null) squares.Add(("K", s.PickWait > 1 ? $"Choose your pick ({s.PickWait} waiting)" : "Choose your pick", false));
        float side = Square * k, gap = SquareGap * k, font = Math.Clamp(dh / 1080f, 1f, 2.5f);
        float left = cx - (HudW * k + 16f) / 2f, top = bottom - side;
        float strandX = left + squares.Count * (side + gap);   // v25: the Strand button, in the map square's old spot
        bool strand;
        // Cleared, or none open: the next Strand, free, one click. An open one: a re-roll, two clicks.
        bool free = s.Cleared || !s.CanReroll;
        string? clicked = null;
        ui.SetNextWindowPos(left - 4f, top - 4f, OverlayCond.Always, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 4f, 4f);
        ui.PushStyleVar(OverlayStyleVar.FramePadding, 4f, 4f);
        ui.PushStyleVar(OverlayStyleVar.ItemSpacing, gap, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.Text, Gold);
        ui.BeginWindow("Endless Strand buttons###endlessstrand_row",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(font * 1.5f);
            bool first = true;
            foreach (var (key, tip, open) in squares)
            {
                if (!first) ui.SameLine();
                first = false;
                ui.PushStyleColor(OverlayStyleColor.Border, open ? Gold : Rim);
                ui.PushStyleColor(OverlayStyleColor.Button, open ? BtnHover : Btn);
                bool hit = _icons.TryGetValue(key, out var icon)
                    ? ui.ImageButton("###es_sq_" + key, icon.Tex, side - 8f, side - 8f, uv1X: icon.U)
                    : ui.Button(key + "###es_sq_" + key, side, side);
                ui.PopStyleColor(2);
                ui.PushStyleVar(OverlayStyleVar.WindowPadding, 10f, 8f);
                ui.BeginItemTooltip();
                ui.Text(tip);
                ui.EndTooltip();
                ui.PopStyleVar(1);
                if (hit) clicked = key;
            }
            if (!first) ui.SameLine();
            ui.PushStyleColor(OverlayStyleColor.Border, free || _confirmLeft > 0 ? Gold : Rim);
            ui.PushStyleColor(OverlayStyleColor.Button, free ? BtnGreen : Btn);
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, free ? OverlayColors.Rgba(46, 98, 56, 245) : BtnHover);
            ui.PushStyleColor(OverlayStyleColor.ButtonActive, free ? OverlayColors.Rgba(46, 98, 56, 245) : BtnHover);
            strand = ui.Button("###es_strand", StrandW * k, side);
            ui.PopStyleColor(4);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(4);
            ui.PopStyleVar(4);
        }

        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            float ix = strandX + 10f * k, iside = 54f * k, iy = top + (side - iside) / 2f, tx = strandX + 16f * k;
            if (_icons.TryGetValue("S", out var map))
            {
                ui.DrawImage(map.Tex, ix, iy, ix + iside, iy + iside, 0xFFFFFFFFu, 0f, 0f, map.U, 1f);
                tx = ix + iside + 10f * k;
            }
            float max = strandX + (StrandW - 10f) * k - tx;
            CardText(ui, tx, top + 10f * k, 29f * k, max, free ? Green : Gold, free ? "Next Strand" : _confirmLeft > 0 ? "Click again" : "Re-roll Strand", 0f);
            CardText(ui, tx, top + 42f * k, 21f * k, max, Parch, free ? $"Depth {s.Depth}" : "Costs 1 Depth", 0f);
        }
        finally { ui.EndScreenDraw(); }
        if (strand) { _menu = Menu.None; OnReroll(); }

        if (prestige && points > 0)   // the badge: unspent points, on the P square's outer corner
        {
            string n = points > 99 ? "99" : points.ToString();
            float r = 15f * k, bx = left + 4f * k, cy = top + 4f * k;
            var size = ui.CalcTextSize(n);
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try
            {
                ui.DrawCircle(bx, cy, r, Gold, true);
                ui.DrawText(bx - size.X * font / 2f, cy - size.Y * font / 2f, BadgeText, n, font);
            }
            finally { ui.EndScreenDraw(); }
        }

        int pickAt = squares.FindIndex(q => q.Key == "K");
        if (pickAt >= 0)   // v31.2: picks waiting, on the K square's outer corner
        {
            string n = s.PickWait > 9 ? "9+" : s.PickWait.ToString();
            float r = 15f * k, bx = left + pickAt * (side + gap) + 4f * k, cy = top + 4f * k;
            var size = ui.CalcTextSize(n);
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try { ui.DrawCircle(bx, cy, r, Green, true); ui.DrawText(bx - size.X * font / 2f, cy - size.Y * font / 2f, BadgeText, n, font); }
            finally { ui.EndScreenDraw(); }
        }
        switch (clicked)
        {
            case "K": if (_pickSend <= 0 && _ctx is { } pc) { _pickSend = 2f; OpenOnly(); pc.Net.Send(new PickOpenRequest()); } break;
            case "P": OpenOnly(tree: !_treeOpen); break;
            case "?": OpenOnly(help: !_helpOpen); break;
            case "F": OpenOnly(forge: !_forgeOpen); if (_forgeOpen) { _forgeHeld = false; ForgeRefresh(); } break;
            case "E": _menu = _menu == Menu.Endless ? Menu.None : Menu.Endless; _confirmLeft = 0; break;
        }
        if (clicked is not null) Log($"square {clicked}: prestige={_treeOpen} forge={_forgeOpen} menu={_menu}");
        if (_menu != Menu.None) DrawMenu(ui, s, k, cx + (HudW * k + 16f) / 2f + Gap * k, bottom, font);   // right of the panel
        return true;
    }

    // One window at a time: opening one closes the others and any menu.
    void OpenOnly(bool tree = false, bool forge = false, bool records = false, bool help = false)
    {
        _treeOpen = tree; _forgeOpen = forge; _recordsOpen = records; _helpOpen = help; _menu = Menu.None; _confirmLeft = 0;
    }

    void DrawMenu(IOverlayDraw ui, StrandState s, float k, float left, float bottom, float font)
    {
        ui.SetNextWindowPos(left, bottom, OverlayCond.Always, 0f, 1f);
        ui.SetNextWindowBgAlpha(0.92f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Gold);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Endless Strand menu###endlessstrand_menu",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(font);
            float w = 300f * k;
            if (_menu == Menu.Endless)
            {
                ui.TextColored(Gold, "Endless");
                if (ui.Button("Start Endless run###es_m_start", w, 0f)) { _menu = Menu.None; StartEndless(); }
                if (s.Endless is { Records.Length: > 0 } && ui.Button("Records###es_m_records", w, 0f)) { OpenOnly(records: !_recordsOpen); Log(_recordsOpen ? "records opened" : "records closed"); }
                ui.TextColored(Parch, s.Endless is { Best: > 0 } e ? $"Best run: {e.Best} zones" : "No run yet");
            }
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
        }
    }

    // v18: Collect Haul, beside the stash panel, only while an Endless Haul tab is the one showing (the client knows the tab).
    void DrawCollect(IOverlayDraw ui, float k, float dh)
    {
        if (_ctx is not { } ctx) return;
        var tab = ctx.Game.Screens.ActiveStashTab;
        string name = tab?.Name ?? "";
        if (name != _stashTab) { _stashTab = name; Log(tab is null ? "stash closed" : $"stash tab {tab.Index} \"{name}\""); }
        bool show = tab is { IsGuild: false } && name.StartsWith(HaulTab, StringComparison.Ordinal);
        if (show != _haulShown) { _haulShown = show; Log(show ? "collect haul shown" : "collect haul hidden"); }
        if (!show) return;
        // v24: a big gold-framed button with a slow glow, the zone-cleared card's look.
        LoadIcons();
        const float Pad = 10f, BtnW = 330f, BtnH = 88f;
        float x = 1000f * k, y = 1080f * k, w = (BtnW + Pad * 2f) * k, h = (BtnH + Pad * 2f) * k;
        bool hit, busy = _forgeWait > 0;
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.SetNextWindowBgAlpha(0.95f);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowRounding, 6f * k);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Gold);
        ui.BeginWindow("Collect Haul###endlessstrand_collect",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoSavedSettings);
        try { hit = CardButton(ui, "###es_collect", Pad * k, Pad * k, BtnW * k, BtnH * k, BtnGreen, OverlayColors.Rgba(46, 98, 56, 245)); }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(2);
            ui.PopStyleVar(5);
        }
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            float pulse = busy ? 0.4f : 0.6f + 0.4f * MathF.Sin(Environment.TickCount64 % 100000 / 1000f * 3.2f);
            ui.DrawRect(x, y, x + w, y + h, Fade(Gold, pulse), false, MathF.Max(2f, 3f * k), 6f * k);
            CardLabel(ui, "E", x + Pad * k, y + Pad * k, BtnW * k, BtnH * k, k, 1f, busy ? "Collecting..." : "Collect Haul", "Send to your stash tabs", Gold);
        }
        finally { ui.EndScreenDraw(); }
        if (!hit || busy) return;
        _forgeWait = 1.5;
        ctx.Net.Send(new ForgeRequest("collecthaul"));
        Log("forge collecthaul sent (stash button)");
    }

    // The Prestige window: fixed spot (top centre), its own space, closed by its x or the P square.
    // Root on top, three branch columns (a node needs the one above it), capstone and the rules at the bottom.
    void DrawTree(IOverlayDraw ui, TreeState tree, float k, float dw, float dh)
    {
        var nodes = tree.Nodes ?? [];
        ui.SetNextWindowPos(dw - (Margin + MinimapW + PanelW + Square + Gap * 4f) * k - 16f, 150f * k, OverlayCond.Always, 1f, 0f);   // v18.2: ends left of the inventory panel
        ui.SetNextWindowBgAlpha(0.92f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Prestige###endlessstrand_tree",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(Math.Clamp(dh / 1080f, 1f, 2.5f));
            float col = ColW * k;
            ui.TextColored(Gold, $"Prestige  -  rank {tree.Rank}");
            ui.SameLine(col * 3f - CloseSize * k);
            if (CloseButton(ui, "es_tree_close", k)) { _treeOpen = false; Log("prestige window closed"); }
            ui.TextColored(tree.Points > 0 ? Green : Parch, $"Points to spend: {tree.Points}   (earned {tree.Earned}: 2 per prestige rank, +1 at ranks 5 and 10)");
            foreach (var n in nodes.Where(n => n.B < 0)) TreeNode(ui, n, inline: true);
            ui.Separator();
            for (int b = 0; b < 3; b++)
            {
                if (b > 0) ui.SameLine(col * b);
                ui.BeginGroup();
                ui.TextColored(Gold, BranchTitles[b]);
                foreach (var n in nodes.Where(n => n.B == b)) TreeNode(ui, n, inline: false);
                ui.EndGroup();
            }
            ui.Separator();
            foreach (var n in nodes.Where(n => n.B == 3)) TreeNode(ui, n, inline: true);
            ui.TextColored(Parch, "Each node needs the one above it.  Respec (Orb of Regret) and Retire (Prophecy): talk to Navali.");
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
        }
    }

    // The Strand Forge window (v16): same spot and look as the Prestige window; one of the two is open at a time.
    // The server sends every row (text, colour, cost hint, up to two buttons); a greyed [button] cannot be paid yet.
    // v17.4: Endless records, left edge like the Forge window. Columns by SameLine offsets.
    // v34: how the league works, one tab per system. Plain text for now (art later). Opens by itself the first time
    // the hideout HUD shows on this PC (help-seen.txt beside the DLL), then from the ? square.
    static readonly (string Tab, string Title, string[] Lines)[] HelpPages =
    [
        ("Start", "Welcome to the Endless Strand", [
            "No campaign. One map, over and over, from level 1 to 100. Every boss you kill takes you one Depth deeper, and deeper Strands hit harder and drop more.",
            "Your hideout is home. Kill the Strand's boss, take the portal home, then open the next Strand with the green Next Strand button at the bottom of your screen.",
            "Your first Strand has a starting chest.",
            "Quests, passive points and Labyrinth points come by themselves as you level. The ascendancy picker opens in your hideout.",
            "The squares beside Next Strand only show in your hideout. This window is always on the ? square.",
        ]),
        ("Depth", "Depth", [
            "Every Strand matches your level, so you can't outlevel it. Kill its boss: Depth +1 and a portal home opens.",
            "Strand Tier = 1 + Depth / 5 (Tier 1 to 16). Higher tiers make curses, boons and boss loot bigger.",
            "Every 5th Depth adds a Strand mod for good (tougher monsters, rare packs...) with extra quantity and rarity on top.",
            "Champion Strands: big rares with their own packs along the way. Kill one and you steal one of its mods for your next Strand.",
            "Re-roll: a new layout for the open Strand, costs 1 Depth (click twice).",
            "Dying too many times in one Strand loses the run and 3 Depth.",
        ]),
        ("Picks", "Picks: boons and curses", [
            "Every clear earns a pick. Back home, take 1 of 3 cards: a boon for you and a curse for the monsters, both bigger on bigger cards.",
            "They stack, they grow with Strand Tier, and they stay until you die. Death wipes them all.",
            "Closed the window? The cards square at the bottom reopens it.",
            "Don't sit on it: a pick you haven't taken is gone once you enter the next Strand.",
            "Sometimes there's a currency card instead. Take it and the stack drops at your feet in the next Strand.",
        ]),
        ("Pacts", "Pacts: league mechanics", [
            "Every 5th clear the pick is a Pact: Breach, Abyss, Ritual, Essence, Strongbox, Beyond, Domination, Torment, Harbinger, Legion or Delirium in every Strand.",
            "Tier I to III from picks (IV through the Forge), up to 4 Pacts. Each one also makes monsters tougher.",
            "Death drops every Pact one tier, never below I. Removing one in the Forge costs a lot of Fuel.",
            "Pacts feed the boss's chase roll: Exalted, Divine, Annulment, Stacked Decks and higher-level uniques.",
        ]),
        ("Forge", "The Strand Forge (coin square)", [
            "Boosts: spend normal currency from your stash on quantity, rarity, currency, uniques, pack size, rare packs or a better chase roll.",
            "A boost only lasts your next Strand, and every boost also buffs the monsters.",
            "Pacts tab: Fuel (Rogue's Markers) buys Empower, Reroll or Vaal a bonus, Ascend to IV and Seal (skip one death's tier drop).",
            "Fuel drops from Strand bosses, Strongboxes and Beyond demons. Melt turns scarabs, vessels and leftover splinters into Fuel.",
        ]),
        ("Endless", "Endless runs (orb square)", [
            "A separate run that never touches your Depth: zone after zone of Endless Ledge and maps, from zone 1 every time.",
            "Each zone: kill the boss, take the pick (required), keep going. Monsters gain life and damage every zone; every 10 zones adds more rare packs.",
            "Each clear adds loot to your bank. Portal home and it goes into an Endless Haul stash tab. Die and the bank is lost.",
            "Zones 10, 20, 30, 40 and 50 give Prestige points. Endless-only uniques unlock at 15, 25, 35 and 50. Records shows the best runs.",
        ]),
        ("Prestige", "Prestige (Navali)", [
            "At level 80 (+2 for each prestige after) talk to Navali in your hideout and take the Prophecy to retire: your gear goes to a stash tab and you start again at level 1.",
            "Every prestige gives points for the Prestige tree: experience, life, loot, chase rolls, extra pick cards and more. Spend them on the Prestige square.",
            "Navali's Orb of Regret resets the tree for free.",
            "Retiring wipes Pacts and the Forge. Your tree, stash and records stay.",
        ]),
    ];

    void FirstHelp()
    {
        _helpChecked = true;
        try
        {
            string dir = Path.GetDirectoryName(typeof(EndlessStrandClientMod).Assembly.Location) ?? "";
            if (dir.Length == 0) dir = Path.Combine(Environment.CurrentDirectory, "Mods", "endlessstrand");
            string seen = Path.Combine(dir, "help-seen.txt");
            if (File.Exists(seen)) return;
            OpenOnly(help: true);
            _helpTab = 0;
            File.WriteAllText(seen, "Endless Strand help shown once. Delete this file to see it again on the next start.");
            Log($"help shown first time ({seen})");
        }
        catch (Exception e) { Log("help first-time check failed: " + e.Message); }
    }

    // Wraps one help line at maxW pixels (at the window's font scale fs); later lines get a hanging indent.
    static List<string> HelpWrap(IOverlayDraw ui, string text, float maxW, float fs)
    {
        var lines = new List<string>();
        string line = "";
        foreach (var word in text.Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && ui.CalcTextSize(next).X * fs > maxW) { lines.Add(line); line = word; }
            else line = next;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    void DrawHelp(IOverlayDraw ui, float dh)
    {
        float fs = Math.Clamp(dh / 1080f, 1f, 2.5f);
        float k = dh / 1600f;
        float bodyW = 640f * fs;
        int tab = Math.Clamp(_helpTab, 0, HelpPages.Length - 1);
        var page = HelpPages[tab];
        // Wrapped before the window: outside it the text size is the base font's (as the badges measure it).
        var body = page.Lines.Select(t => HelpWrap(ui, t, bodyW - 24f * fs, fs)).ToList();
        ui.SetNextWindowPos(Margin * k, 150f * k, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowBgAlpha(0.94f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Endless Strand help###endlessstrand_help",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(fs);
            ui.TextColored(Gold, "Endless Strand: how it works");
            ui.SameLine(bodyW - 20f * fs);
            if (CloseButton(ui, "es_help_close", k)) { _helpOpen = false; Log("help closed"); }
            for (int j = 0; j < HelpPages.Length; j++)
            {
                if (j > 0) ui.SameLine();
                ui.PushStyleColor(OverlayStyleColor.Button, j == tab ? BtnHover : Btn);
                ui.PushStyleColor(OverlayStyleColor.Text, j == tab ? Gold : Parch);
                if (ui.Button(HelpPages[j].Tab + "###es_help_tab" + j, 0f, 0f) && j != _helpTab) { _helpTab = j; Log($"help tab {HelpPages[j].Tab}"); }
                ui.PopStyleColor(2);
            }
            ui.Separator();
            ui.TextColored(Gold, page.Title);
            foreach (var wrapped in body)
            {
                for (int i = 0; i < wrapped.Count; i++) ui.TextColored(Parch, (i == 0 ? "- " : "  ") + wrapped[i]);
            }
            ui.Separator();
            ui.TextColored(Dim, "More questions or a bug? Post in the Endless Strand forum thread.");
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
        }
    }

    void DrawRecords(IOverlayDraw ui, RecordLine[] recs, float k, float dh)
    {
        ui.SetNextWindowPos(Margin * k, 150f * k, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowBgAlpha(0.92f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Endless Records###endlessstrand_records",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            float fs = Math.Clamp(dh / 1080f, 1f, 2.5f);
            ui.SetWindowFontScale(fs);
            float cz = 230f * fs, cl = 330f * fs, ca = 410f * fs;
            ui.TextColored(Gold, "Endless Records");
            ui.SameLine(ca + 120f * fs);
            if (CloseButton(ui, "es_records_close", k)) { _recordsOpen = false; Log("records closed"); }
            ui.TextColored(Dim, "#   Name"); ui.SameLine(cz); ui.TextColored(Dim, "Best"); ui.SameLine(cl); ui.TextColored(Dim, "Level"); ui.SameLine(ca); ui.TextColored(Dim, "Ascendancy");
            ui.Separator();
            int i = 0;
            foreach (var r in recs)
            {
                i++;
                uint c = i == 1 ? Gold : Parch;
                ui.TextColored(c, $"{i,-3} {r.N}"); ui.SameLine(cz); ui.TextColored(c, $"Zone {r.Z}"); ui.SameLine(cl);
                ui.TextColored(c, r.L > 0 ? r.L.ToString() : "-"); ui.SameLine(ca); ui.TextColored(c, r.C);
            }
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
        }
    }

    // v28: the Strand Forge: boosts for the next Strand. One card per boost, three sizes (buttons) each.
    // Layers: panel and cards on the background list, real buttons in a see-through window, art and text on the foreground list.
    const float ForgeW = 1076f, ForgeHead = 118f, ForgeRowH = 96f, ForgeRowGap = 8f, ForgePad = 16f, ForgeFoot = 112f,
        ForgeColX = 432f, ForgeBtnW = 204f, ForgeBtnGap = 8f, ForgeBtnH = 80f;
    static readonly string[] ForgeSizes = ["SMALL", "MEDIUM", "LARGE"];
    float _forgeAge, _meltConfirm, _flashLeft;
    string _flashId = "";
    bool _forgeHeld;
    int _forgeTab;   // 0 Boosts, 1 Pacts
    static readonly string[] ForgeTabs = ["Boosts", "Pacts"];
    const float TabY = 70f, TabW = 160f, TabH = 42f, PactStep = 182f, PactH = 174f, PactLineX = 504f, PactSmallX = 944f, PactSmallW = 86f, PactUpX = 1132f, PactUpW = 222f, PactUpH = 46f;
    static float PactLineY(int j) => 34f + j * 66f;
    static float PactUpY(int j) => 10f + j * 54f;
    readonly Dictionary<string, (OverlayTextureHandle Tex, float U, bool Ok)> _art = new(StringComparer.Ordinal);

    static uint BoostColour(string id) => id switch
    {
        "plenty" => OverlayColors.Rgba(255, 200, 80), "riches" => OverlayColors.Rgba(255, 244, 130), "coin" => OverlayColors.Rgba(214, 190, 140),
        "relics" => OverlayColors.Rgba(230, 128, 56), "horde" => OverlayColors.Rgba(140, 160, 255), "elites" => OverlayColors.Rgba(255, 100, 74),
        "jackpot" => OverlayColors.Rgba(120, 222, 130), _ => Gold,
    };

    bool Art(IOverlayDraw ui, string path, float x, float y, float side, float a)
    {
        if (path.Length == 0) return false;
        if (!_art.TryGetValue(path, out var t))
        {
            try
            {
                var tex = _ctx!.Game.Overlay.LoadGameTexture(path);
                float u = 1f;
                if (tex.IsValid && _ctx.Game.Overlay.TryGetTextureSize(tex, out uint tw, out uint th) && th > 0 && tw > th * 1.4f) u = (float)th / tw;
                t = (tex, u, tex.IsValid);
            }
            catch { t = default; }
            _art[path] = t;
            if (!t.Ok) Log($"forge art missing: {path}");
        }
        if (!t.Ok) return false;
        ui.DrawImage(t.Tex, x, y, x + side, y + side, Fade(0xFFFFFFFFu, a), 0f, 0f, t.U, 1f);
        return true;
    }

    // v31: picks and Pacts as cards (server EndlessStrand.Cards.cs). Take (a Pact: click twice); Later keeps the pick waiting.
    PickOffer? _offer;
    float _offerAge, _pactAskLeft, _pickSend;
    int _pactAsk = -1;
    const float PickCardMax = 450f, PickGap = 14f, PickPad = 22f, PickHead = 92f, PickBody = 470f, PickFoot = 128f,
        PickIn = 14f, PickBoonTop = 86f, PickLineH = 26f, PickNoteH = 23f, PickBtnH = 52f, PickSlotW = 150f, PickLaterW = 200f;
    static readonly uint PickBoonFill = OverlayColors.Rgba(20, 29, 43, 240), PickBoonRim = OverlayColors.Rgba(60, 92, 140),
        PickBoonText = OverlayColors.Rgba(170, 196, 255), PickCurseFill = OverlayColors.Rgba(42, 22, 20, 240), PickCurseRim = OverlayColors.Rgba(120, 56, 44),
        PickCurseText = OverlayColors.Rgba(255, 150, 120), PactHue = OverlayColors.Rgba(199, 155, 255), PickDead = OverlayColors.Rgba(62, 50, 42);
    static readonly string[] NoText = [];

    const float PactExtraW = 300f, RemoveY = 132f, RemoveW = 200f, RemoveH = 32f;
    string _removeAsk = "";
    float _removeLeft;
    // v33: matches the server's PactRemoveFuel (Cards.cs) by tier I..IV.
    static int RemoveCost(string tier) => tier switch { "I" => 500, "II" => 1000, "III" => 1800, "IV" => 3000, _ => 0 };
    float _pfF, _pfD, _pfB;
    // The largest text height (up to 'height') at which every text fits in maxW.
    static float FitHeight(IOverlayDraw ui, IEnumerable<string> texts, float height, float maxW)
    {
        float probe = ui.CalcTextSize("Ag").Y, fit = 1f;
        if (probe <= 0) return height;
        foreach (var t in texts)
        {
            float tw = ui.CalcTextSize(t).X * (height / probe);
            if (tw > 0) fit = Math.Min(fit, maxW / tw);
        }
        return height * Math.Clamp(fit, 0.5f, 1f);
    }

    static List<string> Wrap(IOverlayDraw ui, string text, float height, float maxW)
    {
        var lines = new List<string>();
        var probe = ui.CalcTextSize("Ag");
        if (probe.Y <= 0 || text.Length == 0) { if (text.Length > 0) lines.Add(text); return lines; }
        float scale = height / probe.Y;
        string cur = "";
        foreach (var word in text.Split(' '))
        {
            string next = cur.Length == 0 ? word : cur + " " + word;
            if (cur.Length > 0 && ui.CalcTextSize(next).X * scale > maxW) { lines.Add(cur); cur = word; }
            else cur = next;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    void DrawPicks(IOverlayDraw ui, PickOffer of, float k, float dw, float dh)
    {
        var cards = of.Cards ?? [];
        if (cards.Length == 0 || _ctx is not { } ctx) return;
        bool pact = of.K == "pact";
        float PickCardW = Math.Clamp((dw * 0.96f / k - 2f * PickPad - (cards.Length - 1) * PickGap) / cards.Length, 300f, PickCardMax);   // v31.3: wide enough for one line per bonus
        var slots = pact ? of.Slots ?? [] : [];
        float slotW = PickSlotW;   // v31.4: narrower when the reroll button needs the room
        float e = Math.Clamp(_offerAge / 0.2f, 0f, 1f);
        e = 1f - (1f - e) * (1f - e);
        float W = PickPad * 2f + cards.Length * PickCardW + (cards.Length - 1) * PickGap, H = PickHead + PickBody + PickFoot;
        float w = W * k, h = H * k, x = MathF.Round((dw - w) / 2f), y = MathF.Round(Math.Max(8f, (dh - h) / 2f - 40f * k));
        float CardX(int i) => PickPad + i * (PickCardW + PickGap);
        const float CardTop = PickHead + 14f, CardH = PickBody - 28f;
        float TextW = PickCardW - 2f * PickIn - 16f;
        if (pact && of.Reroll is not null) slotW = Math.Clamp((W - 2f * PickPad - PickLaterW - 12f - 270f - 12f - 3f * 8f) / 4f, 80f, PickSlotW);
        float btnY = CardTop + CardH - PickIn - PickBtnH, footY = PickHead + PickBody + PickFoot - PickBtnH - 14f, hintY = PickHead + PickBody + 12f;

        // Layout: wrapped lines per card (pixel sizes).
        var boons = new List<string>[cards.Length];
        var curses = new List<string>[cards.Length];
        var notes = new List<string>[cards.Length];
        for (int i = 0; i < cards.Length; i++)
        {
            boons[i] = (cards[i].B ?? NoText).ToList();   // one line each, shrunk to fit if needed
            curses[i] = cards[i].C.Length > 0 ? [cards[i].C] : [];
            notes[i] = (cards[i].Notes ?? NoText).SelectMany(t => Wrap(ui, t, 19f * k, (PickCardW - 2f * PickIn) * k)).ToList();
        }
        // v31.4: one text size for every bonus and curse line in the window (the longest line sets it), so sizes never jump.
        float fit = 1f;
        var probeY = ui.CalcTextSize("Ag").Y;
        if (probeY > 0)
            for (int i = 0; i < cards.Length; i++)
                foreach (var t in boons[i].Concat(curses[i]))
                {
                    float tw = ui.CalcTextSize(t).X * (21f * k / probeY);
                    if (tw > 0) fit = Math.Min(fit, TextW * k / tw);
                }
        if (fit < 0.85f)   // v31.6: too long for one line at a readable size: wrap every line at full size instead
        {
            fit = 1f;
            for (int i = 0; i < cards.Length; i++)
            {
                boons[i] = boons[i].SelectMany(t => Wrap(ui, t, 21f * k, TextW * k)).ToList();
                curses[i] = curses[i].SelectMany(t => Wrap(ui, t, 21f * k, TextW * k)).ToList();
            }
        }
        float LineSize = 21f * fit, LineStep = PickLineH * fit;
        float BoonH(int i) => 16f + boons[i].Count * LineStep;
        float CurseTop(int i) => PickBoonTop + BoonH(i) + 12f;
        float CurseH(int i) => 16f + 24f + curses[i].Count * LineStep;
        uint Accent(PickCard c) => c.Cur ? Gold : pact ? PactHue : PickBoonText;

        // Panel and cards.
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * k, y - 5f * k, x + w + 5f * k, y + h + 5f * k, Fade(0xFF000000u, 0.55f * e), true, 1f, 10f * k);
            ui.DrawRect(x, y, x + w, y + h, Fade(OverlayColors.Rgba(16, 10, 8, 246), e), true, 1f, 6f * k);
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * k, y + (3f + b * 9f) * k, x + w - 3f * k, y + (12f + b * 9f) * k, Fade(pact ? OverlayColors.Rgba(80, 50, 120) : OverlayColors.Rgba(122, 62, 24), e * 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x + 3f * k, y + (PickHead + PickBody) * k, x + w - 3f * k, y + h - 3f * k, Fade(OverlayColors.Rgba(28, 20, 16), e * 0.9f), true, 1f, 0f);
            for (int i = 0; i < cards.Length; i++)
            {
                var c = cards[i];
                bool ask = pact && _pactAsk == i;
                float cx = x + CardX(i) * k, cy = y + CardTop * k, cr = cx + PickCardW * k;
                ui.DrawRect(cx, cy, cr, cy + CardH * k, Fade(c.Cur ? OverlayColors.Rgba(38, 30, 18) : OverlayColors.Rgba(30, 22, 18), e * 0.97f), true, 1f, 5f * k);
                ui.DrawRect(cx, cy, cx + 6f * k, cy + CardH * k, Fade(ask ? Gold : Accent(c), e * 0.85f), true, 1f, 3f * k);
                if (boons[i].Count > 0)
                {
                    float by = cy + PickBoonTop * k;
                    ui.DrawRect(cx + PickIn * k, by, cr - PickIn * k, by + BoonH(i) * k, Fade(PickBoonFill, e), true, 1f, 4f * k);
                    ui.DrawRect(cx + PickIn * k, by, cr - PickIn * k, by + BoonH(i) * k, Fade(PickBoonRim, e), false, 1f, 4f * k);
                }
                if (curses[i].Count > 0)
                {
                    float ty = cy + CurseTop(i) * k;
                    ui.DrawRect(cx + PickIn * k, ty, cr - PickIn * k, ty + CurseH(i) * k, Fade(PickCurseFill, e), true, 1f, 4f * k);
                    ui.DrawRect(cx + PickIn * k, ty, cr - PickIn * k, ty + CurseH(i) * k, Fade(PickCurseRim, e), false, 1f, 4f * k);
                }
            }
            for (int j = 0; j < slots.Length && j < 4; j++)
            {
                float sx = x + (PickPad + j * (slotW + 8f)) * k, sy = y + footY * k;
                ui.DrawRect(sx, sy, sx + slotW * k, sy + PickBtnH * k, Fade(OverlayColors.Rgba(14, 10, 9), e), true, 1f, 4f * k);
                ui.DrawRect(sx, sy, sx + slotW * k, sy + PickBtnH * k, Fade(slots[j].On ? PactHue : PickDead, e * (slots[j].On ? 0.7f : 1f)), false, 1f, 4f * k);
            }
        }
        finally { ui.EndScreenDraw(); }

        // Buttons.
        int take = -1;
        bool later = false, reroll = false;
        var rr = pact ? of.Reroll : null;
        const float RerollW = 270f;
        string hint = "";
        bool busy = _pickSend > 0;
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.Alpha, MathF.Max(e, 0.05f));
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.BeginWindow("Strand Pick###endlessstrand_picks",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            for (int i = 0; i < cards.Length; i++)
            {
                var c = cards[i];
                bool ask = pact && _pactAsk == i;
                ui.PushStyleColor(OverlayStyleColor.Border, ask ? Gold : Green);
                bool hit = CardButton(ui, $"###es_pk_{i}", (CardX(i) + PickIn) * k, btnY * k, (PickCardW - 2f * PickIn) * k, PickBtnH * k,
                    ask ? OverlayColors.Rgba(122, 90, 22, 245) : BtnGreen, ask ? OverlayColors.Rgba(150, 112, 30, 250) : OverlayColors.Rgba(46, 96, 56, 245));
                ui.PopStyleColor(1);
                if (ui.IsItemHovered())
                    hint = c.Cur ? $"Take {c.N} instead of a pick" : pact ? (ask ? $"Click again to take {c.N}. You keep it until you prestige." : $"Take {c.N}: click twice") : $"Take {c.N} with its curse, {c.Cn}";
                if (hit && !busy) take = i;
            }
            if (rr is not null)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, rr.On ? PactHue : PickDead);
                bool hit = CardButton(ui, "###es_pk_reroll", (W - PickPad - PickLaterW - 12f - RerollW) * k, footY * k, RerollW * k, PickBtnH * k,
                    rr.On ? OverlayColors.Rgba(56, 36, 84, 240) : OverlayColors.Rgba(24, 19, 17, 235), rr.On ? OverlayColors.Rgba(84, 54, 124, 250) : OverlayColors.Rgba(24, 19, 17, 235));
                ui.PopStyleColor(1);
                if (ui.IsItemHovered()) hint = rr.Why;
                if (hit && rr.On && !busy) reroll = true;
            }
            ui.PushStyleColor(OverlayStyleColor.Border, Rim);
            if (CardButton(ui, "###es_pk_later", (W - PickPad - PickLaterW) * k, footY * k, PickLaterW * k, PickBtnH * k, OverlayColors.Rgba(40, 30, 24, 240), BtnHover) && !busy) later = true;
            ui.PopStyleColor(1);
            if (ui.IsItemHovered()) hint = of.Endless ? "Hide it. Next Zone opens it again." : "Keep the pick for later: talk to Lilly. It is lost once you enter the next Strand.";
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleVar(5);
        }
        if (take >= 0)
        {
            var c = cards[take];
            if (pact && _pactAsk != take) { _pactAsk = take; _pactAskLeft = (float)ConfirmSeconds; Log($"pick ask {c.Id} {c.N}"); }
            else { _pickSend = 2f; _pactAsk = -1; ctx.Net.Send(new PickRequest(c.Id)); Log($"pick take {c.Id} {c.N}"); }
        }
        else if (reroll) { _pickSend = 2f; _pactAsk = -1; ctx.Net.Send(new PickRequest(0, false, true)); Log("pact reroll sent"); }
        else if (later) { _pickSend = 2f; _pactAsk = -1; ctx.Net.Send(new PickRequest(0, true)); Log("pick later"); }

        // Frame and text.
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            float mid = x + w / 2f;
            uint head = pact ? PactHue : Gold;
            ui.DrawRect(x, y, x + w, y + h, Fade(pact ? OverlayColors.Rgba(130, 96, 170) : Rim, e), false, MathF.Max(1.5f, 2.5f * k), 6f * k);
            ui.DrawRect(x + 5f * k, y + 5f * k, x + w - 5f * k, y + h - 5f * k, Fade(Rim, e * 0.35f), false, 1f, 4f * k);
            CardText(ui, mid, y + 10f * k, 36f * k, 480f * k, Fade(head, e), of.Title.ToUpperInvariant(), 0.5f);
            CardText(ui, mid, y + 56f * k, 21f * k, w - 60f * k, Fade(Parch, e * 0.9f), of.Sub, 0.5f);
            CardText(ui, x + PickPad * k, y + 18f * k, 20f * k, (W / 2f - 200f) * k, Fade(Parch, e * 0.8f), of.Where, 0f);
            for (int i = 0; i < cards.Length; i++)
            {
                var c = cards[i];
                float cx = x + CardX(i) * k, cy = y + CardTop * k, tx = cx + PickIn * k;
                CardText(ui, tx, cy + 12f * k, 27f * k, (PickCardW - 2f * PickIn) * k, Fade(White, e), c.N, 0f);
                float px = tx;
                if (!c.Cur)
                    for (int p = 1; p <= 3; p++, px += 27f * k)
                        ui.DrawRect(px, cy + 54f * k, px + 22f * k, cy + 63f * k, Fade(p <= c.Size ? Accent(c) : OverlayColors.Rgba(14, 10, 9), e), true, 1f, 2f * k);
                CardText(ui, px + (c.Cur ? 0f : 6f * k), cy + 48f * k, 19f * k, (PickCardW - 2f * PickIn - 90f) * k, Fade(c.Up ? Green : Parch, e * 0.9f), c.Tag, 0f);
                for (int j = 0; j < boons[i].Count; j++)
                    CardText(ui, tx + 8f * k, cy + (PickBoonTop + 8f + j * LineStep) * k, LineSize * k, TextW * k, Fade(PickBoonText, e), boons[i][j], 0f);
                if (curses[i].Count > 0)
                {
                    float ty = CurseTop(i);
                    CardText(ui, tx + 8f * k, cy + (ty + 8f) * k, 19f * k, TextW * k, Fade(DangerHead, e), c.Cn, 0f);
                    for (int j = 0; j < curses[i].Count; j++)
                        CardText(ui, tx + 8f * k, cy + (ty + 32f + j * LineStep) * k, LineSize * k, TextW * k, Fade(PickCurseText, e), curses[i][j], 0f);
                }
                float ny = btnY - CardTop - 10f - notes[i].Count * PickNoteH;
                for (int j = 0; j < notes[i].Count; j++)
                    CardText(ui, tx, cy + (ny + j * PickNoteH) * k, 19f * k, (PickCardW - 2f * PickIn) * k, Fade(Parch, e * 0.85f), notes[i][j], 0f);
                if (c.Icon.Length > 0)   // v31.7: the currency choice shows its orb, centred under its text
                {
                    float side = 96f * k, top = cy + (PickBoonTop + (boons[i].Count > 0 ? BoonH(i) : 0f) + 26f) * k;
                    float ix = cx + PickCardW / 2f * k - side / 2f;
                    ui.DrawRect(ix - 8f * k, top - 8f * k, ix + side + 8f * k, top + side + 8f * k, Fade(0xFF000000u, e * 0.45f), true, 1f, 6f * k);
                    ui.DrawRect(ix - 8f * k, top - 8f * k, ix + side + 8f * k, top + side + 8f * k, Fade(Gold, e * 0.5f), false, 1.5f, 6f * k);
                    Art(ui, c.Icon, ix, top, side, e);
                }
                bool ask = pact && _pactAsk == i;
                string label = busy ? "..." : ask ? "Sure? Click again" : c.Up ? "Upgrade" : "Take";
                CardText(ui, cx + PickCardW / 2f * k, y + (btnY + 12f) * k, 27f * k, (PickCardW - 2f * PickIn - 20f) * k, Fade(White, e), label, 0.5f);
            }
            for (int j = 0; j < slots.Length && j < 4; j++)
                CardText(ui, x + (PickPad + j * (slotW + 8f) + slotW / 2f) * k, y + (footY + 15f) * k, 21f * k, (slotW - 16f) * k,
                    Fade(slots[j].On ? PactHue : Dim, e), slots[j].T, 0.5f);
            if (hint.Length == 0) hint = of.Endless ? "Pick one to go on to the next zone." : "Later keeps the pick until you enter the next Strand.";
            CardText(ui, mid, y + hintY * k, 21f * k, w - 60f * k, Fade(White, e * 0.9f), hint, 0.5f);
            if (rr is not null)
                CardText(ui, x + (W - PickPad - PickLaterW - 12f - RerollW / 2f) * k, y + (footY + 13f) * k, 25f * k, (RerollW - 20f) * k,
                    Fade(rr.On ? White : Dim, e), rr.On ? $"Reroll all: {rr.Cost} Fuel" : rr.Why.StartsWith("Already") ? "Rerolled" : $"Reroll: {rr.Cost} Fuel", 0.5f);
            CardText(ui, x + (W - PickPad - PickLaterW / 2f) * k, y + (footY + 12f) * k, 27f * k, (PickLaterW - 20f) * k, Fade(White, e), of.Endless ? "Hide" : "Later", 0.5f);
        }
        finally { ui.EndScreenDraw(); }
    }

    // Opening the window asks the server for fresh stash counts.
    void ForgeRefresh() { _forgeAge = 0f; _meltConfirm = 0f; _ctx?.Net.Send(new ForgeRequest("refresh")); }

    void ForgeSend(string action)
    {
        if (_forgeWait > 0 || _ctx is not { } ctx) return;
        _forgeWait = 1.5;
        ctx.Net.Send(new ForgeRequest(action));
        Log($"forge {action} sent");
    }

    void DrawForge(IOverlayDraw ui, ForgeState forge, StrandState s, float k)
    {
        // The stash sits in the same spot: wait behind it, then come back with fresh counts.
        bool stash = _ctx?.Game.Screens.ActiveStashTab is not null;
        if (stash) { _forgeHeld = true; return; }
        if (_forgeHeld) { _forgeHeld = false; ForgeRefresh(); }

        bool pactTab = _forgeTab == 1;
        var boosts = pactTab ? [] : forge.Boosts ?? [];
        var pacts = pactTab ? forge.Pacts ?? [] : [];
        float e = Math.Clamp(_forgeAge / 0.2f, 0f, 1f);
        e = 1f - (1f - e) * (1f - e);
        float bodyH = Math.Max((forge.Boosts?.Length ?? 0) * (ForgeRowH + ForgeRowGap), PactStep);   // one height for both tabs
        float FW = pactTab ? ForgeW + PactExtraW : ForgeW;   // v31.5: the Pact tab is wider, so bonus lines fit beside their buttons
        float x = Margin * k, y = 150f * k, w = FW * k, h = (ForgeHead + bodyH + ForgeFoot) * k;
        float RowY(int i) => ForgeHead + i * (ForgeRowH + ForgeRowGap);
        float PactY(int i) => ForgeHead + i * PactStep;
        float BtnX(int j) => ForgeColX + j * (ForgeBtnW + ForgeBtnGap);
        float footY = ForgeHead + bodyH + 34f;
        const float FootW = 246f, FootH = 62f, Foot1 = 290f;
        bool busy = _forgeWait > 0;
        bool buyA = forge.Gold >= (long)forge.BuyA * forge.Price, buyB = forge.Gold >= (long)forge.BuyB * forge.Price, melt = forge.Melt > 0;

        // Panel, header band, cards.
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * k, y - 5f * k, x + w + 5f * k, y + h + 5f * k, Fade(0xFF000000u, 0.55f * e), true, 1f, 10f * k);
            ui.DrawRect(x, y, x + w, y + h, Fade(OverlayColors.Rgba(16, 10, 8, 246), e), true, 1f, 6f * k);
            for (int b = 0; b < 8; b++)   // the header glows down into the panel
                ui.DrawRect(x + 3f * k, y + (3f + b * 9f) * k, x + w - 3f * k, y + (12f + b * 9f) * k, Fade(OverlayColors.Rgba(122, 62, 24), e * 0.42f * (1f - b / 8f)), true, 1f, 0f);
            for (int i = 0; i < boosts.Length; i++)
            {
                uint c = BoostColour(boosts[i].Id);
                bool on = boosts[i].T > 0;
                float ry = y + RowY(i) * k, rx = x + ForgePad * k, rr = x + w - ForgePad * k;
                ui.DrawRect(rx, ry, rr, ry + ForgeRowH * k, Fade(on ? OverlayColors.Rgba(44, 34, 22) : OverlayColors.Rgba(29, 20, 15), e * 0.95f), true, 1f, 5f * k);
                ui.DrawRect(rx, ry, rx + 6f * k, ry + ForgeRowH * k, Fade(c, e * (on ? 1f : 0.55f)), true, 1f, 3f * k);
                ui.DrawRect(rx + 18f * k, ry + 12f * k, rx + 90f * k, ry + 84f * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
            }
            for (int i = 0; i < pacts.Length; i++)
            {
                float ry = y + PactY(i) * k, rx = x + ForgePad * k, rr = x + w - ForgePad * k;
                ui.DrawRect(rx, ry, rr, ry + PactH * k, Fade(OverlayColors.Rgba(33, 22, 17), e * 0.95f), true, 1f, 5f * k);
                ui.DrawRect(rx, ry, rx + 6f * k, ry + PactH * k, Fade(Gold, e * 0.8f), true, 1f, 3f * k);
                ui.DrawRect(rx + 18f * k, ry + 48f * k, rx + 90f * k, ry + 120f * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
                ui.DrawLine(x + (PactLineX - 14f) * k, ry + 14f * k, x + (PactLineX - 14f) * k, ry + (PactH - 14f) * k, Fade(Rim, e * 0.4f), 1f);
            }
        }
        finally { ui.EndScreenDraw(); }

        // Buttons.
        string? act = null;
        int removeHit = -1;
        string hint = "";
        bool close = false, meltHit = false;
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.Alpha, MathF.Max(e, 0.05f));
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.BeginWindow("Strand Forge###endlessstrand_forge",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            uint dead = OverlayColors.Rgba(24, 19, 17, 235), live = OverlayColors.Rgba(58, 38, 22, 240), liveHover = OverlayColors.Rgba(104, 66, 30, 250),
                have = OverlayColors.Rgba(34, 58, 36, 240);
            bool Hit(string id, float bx, float by, float bw, float bh, bool on, uint colour, uint border, string tip)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, border);
                bool hit = CardButton(ui, id, bx * k, by * k, bw * k, bh * k, colour, on ? liveHover : colour);
                ui.PopStyleColor(1);
                if (ui.IsItemHovered()) hint = tip;
                return hit && on && !busy;
            }
            for (int i = 0; i < boosts.Length; i++)
            {
                var bo = boosts[i];
                var opts = bo.O ?? [];
                for (int j = 0; j < opts.Length && j < 3; j++)
                {
                    var o = opts[j];
                    bool mine = bo.T == j + 1;
                    string tip = o.On ? (bo.T > 0 ? $"Pay {o.C} {o.M}: roll {o.R}, replaces your {bo.V}{bo.U}, up or down" : $"Pay {o.C} {o.M}: roll {o.R}")
                        : $"Needs {o.C} {o.M}. Your stash has {o.H:N0}";
                    if (o.Done) tip = $"{bo.N}: your {bo.V}{bo.U} is already as good as this gets";
                    if (!o.Done && o.W.Length > 0) tip += $". {Cap(o.W)}";
                    if (Hit($"###es_fb_{bo.Id}_{j}", BtnX(j), RowY(i) + (ForgeRowH - ForgeBtnH) / 2f, ForgeBtnW, ForgeBtnH, o.On,
                            mine ? have : o.On ? live : dead, mine ? Green : o.On ? Rim : OverlayColors.Rgba(62, 50, 42), tip))
                        act = $"boost:{bo.Id}:{j + 1}";
                }
            }
            int tab = _forgeTab;
            for (int j = 0; j < ForgeTabs.Length; j++)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, _forgeTab == j ? Gold : OverlayColors.Rgba(92, 66, 40));
                if (CardButton(ui, $"###es_f_tab{j}", (ForgePad + j * (TabW + 8f)) * k, TabY * k, TabW * k, TabH * k, _forgeTab == j ? BtnHover : dead, BtnHover)) tab = j;
                ui.PopStyleColor(1);
            }
            if (tab != _forgeTab) { _forgeTab = tab; _meltConfirm = 0f; Log($"forge tab {ForgeTabs[tab]}"); }
            void Pact(string id, ForgePactButton b, float bx, float by, float bw, float bh)
            {
                if (Hit(id, bx, by, bw, bh, b.On, b.X ? have : b.On ? live : dead, b.X ? Green : b.On ? Rim : OverlayColors.Rgba(62, 50, 42), b.H)) act = b.A;
            }
            for (int i = 0; i < pacts.Length; i++)
            {
                var rows = pacts[i].R ?? [];
                for (int j = 0; j < rows.Length && j < 2; j++)
                {
                    var bs = rows[j].O ?? [];
                    for (int n = 0; n < bs.Length && n < 2; n++) Pact($"###es_fp_{i}_{j}_{n}", bs[n], PactSmallX + n * (PactSmallW + 6f), PactY(i) + PactLineY(j), PactSmallW, 54f);
                }
                var ups = pacts[i].O ?? [];
                for (int j = 0; j < ups.Length && j < 3; j++) Pact($"###es_fu_{i}_{j}", ups[j], PactUpX, PactY(i) + PactUpY(j), PactUpW, PactUpH);
                bool asking = _removeAsk == pacts[i].N;   // v33: Remove, two clicks
                if (Hit($"###es_fr_{i}", ForgePad + 104f, PactY(i) + RemoveY, RemoveW, RemoveH, true, asking ? Btn : dead, asking ? Gold : OverlayColors.Rgba(120, 56, 44),
                        asking ? $"Click again: remove {pacts[i].N} for {RemoveCost(pacts[i].T)} Fuel. It can't be undone."
                               : $"Remove {pacts[i].N} and free its slot. Its Empower, seal and upgrades are lost.")) removeHit = i;
            }
            if (Hit("###es_f_buya", Foot1, footY, FootW, FootH, buyA, buyA ? live : dead, buyA ? Rim : OverlayColors.Rgba(62, 50, 42), $"You have {forge.Gold:N0} gold")) act = $"buyfuel:{forge.BuyA}";
            if (Hit("###es_f_buyb", Foot1 + FootW + 8f, footY, FootW, FootH, buyB, buyB ? live : dead, buyB ? Rim : OverlayColors.Rgba(62, 50, 42), $"You have {forge.Gold:N0} gold")) act = $"buyfuel:{forge.BuyB}";
            if (Hit("###es_f_melt", Foot1 + (FootW + 8f) * 2f, footY, FootW, FootH, melt, _meltConfirm > 0 ? Btn : melt ? live : dead, _meltConfirm > 0 ? Gold : melt ? Rim : OverlayColors.Rgba(62, 50, 42),
                    "Takes every scarab, vessel, splinter, shard and scrap in your stash")) meltHit = true;
            if (CardButton(ui, "###es_forge_close", (FW - 64f) * k, 14f * k, 50f * k, 50f * k, Btn, BtnHover)) close = true;
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleVar(5);
        }

        // Frame, art, text.
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            float mid = x + w / 2f;
            ui.DrawRect(x, y, x + w, y + h, Fade(Rim, e), false, MathF.Max(1.5f, 2.5f * k), 6f * k);
            ui.DrawRect(x + 5f * k, y + 5f * k, x + w - 5f * k, y + h - 5f * k, Fade(Rim, e * 0.35f), false, 1f, 4f * k);
            CardText(ui, mid, y + 14f * k, 42f * k, 500f * k, Fade(Gold, e), "STRAND FORGE", 0.5f);
            for (int side = -1; side <= 1; side += 2)   // the rule under the title, fading outward from a diamond
                for (int n = 0; n < 10; n++)
                    ui.DrawLine(mid + side * (14f + n * 26f) * k, y + 66f * k, mid + side * (14f + (n + 1) * 26f) * k, y + 66f * k, Fade(Gold, e * 0.8f * (1f - n / 10f)), MathF.Max(1f, 2f * k));
            ui.DrawTriangle(mid - 8f * k, y + 66f * k, mid, y + 58f * k, mid + 8f * k, y + 66f * k, Fade(Gold, e), true);
            ui.DrawTriangle(mid - 8f * k, y + 66f * k, mid + 8f * k, y + 66f * k, mid, y + 74f * k, Fade(Gold, e), true);
            CardText(ui, x + (FW - 39f) * k, y + 22f * k, 34f * k, 40f * k, Fade(Gold, e), "X", 0.5f);
            for (int j = 0; j < ForgeTabs.Length; j++)
                CardText(ui, x + (ForgePad + j * (TabW + 8f) + TabW / 2f) * k, y + (TabY + 8f) * k, 26f * k, (TabW - 20f) * k, Fade(_forgeTab == j ? Gold : Dim, e), ForgeTabs[j], 0.5f);
            if (!pactTab) for (int j = 0; j < 3; j++) CardText(ui, x + (BtnX(j) + ForgeBtnW / 2f) * k, y + 90f * k, 18f * k, ForgeBtnW * k, Fade(Dim, e), ForgeSizes[j], 0.5f);
            if (pactTab && pacts.Length == 0)
                CardText(ui, mid, y + (ForgeHead + bodyH / 2f - 20f) * k, 30f * k, w - 200f * k, Fade(Parch, e), "No Pacts yet. You pick one at every 5th Depth.", 0.5f);
            for (int i = 0; i < pacts.Length; i++)
            {
                var p = pacts[i];
                float ry = y + PactY(i) * k, rx = x + ForgePad * k, tx = rx + 104f * k, tw = (PactLineX - 14f - ForgePad - 104f - 8f) * k;
                if (i == 0)   // v31.5: one text size per kind of line across the tab (the longest sets it)
                {
                    _pfF = FitHeight(ui, pacts.Select(q => q.F), 22f * k, tw);
                    _pfD = FitHeight(ui, pacts.Select(q => Cap(q.D)), 20f * k, tw);
                    _pfB = FitHeight(ui, pacts.SelectMany(q => (q.R ?? []).Take(2).Select(r => r.T)), 24f * k, (PactSmallX - PactLineX - 12f) * k);
                }
                Art(ui, p.I, rx + 22f * k, ry + 52f * k, 64f * k, e);
                ui.DrawRect(rx + 18f * k, ry + 48f * k, rx + 90f * k, ry + 120f * k, Fade(Gold, e * 0.6f), false, 1.5f, 5f * k);
                CardText(ui, tx, ry + 38f * k, 34f * k, tw, Fade(Gold, e), $"{p.N} {p.T}", 0f);
                CardText(ui, tx, ry + 80f * k, _pfF, tw, Fade(Parch, e), p.F, 0f);
                CardText(ui, tx, ry + 107f * k, _pfD, tw, Fade(Curse, e), Cap(p.D), 0f);
                bool askingT = _removeAsk == p.N;
                CardText(ui, x + (ForgePad + 104f + RemoveW / 2f) * k, ry + (RemoveY + 6f) * k, 20f * k, (RemoveW - 14f) * k,
                    Fade(askingT ? Gold : OverlayColors.Rgba(255, 150, 120), e), askingT ? "Sure? Click again" : $"Remove: {RemoveCost(p.T)} Fuel", 0.5f);
                var rows = p.R ?? [];
                CardText(ui, x + PactLineX * k, ry + 10f * k, 17f * k, 200f * k, Fade(Dim, e), "BONUSES", 0f);
                for (int j = 0; j < rows.Length && j < 2; j++)
                {
                    CardText(ui, x + PactLineX * k, ry + (PactLineY(j) + 15f) * k, _pfB, (PactSmallX - PactLineX - 12f) * k, Fade(Boon, e), rows[j].T, 0f);
                    var bs = rows[j].O ?? [];
                    for (int n = 0; n < bs.Length && n < 2; n++)
                    {
                        float bx = x + (PactSmallX + n * (PactSmallW + 6f) + PactSmallW / 2f) * k, by = ry + PactLineY(j) * k;
                        CardText(ui, bx, by + 6f * k, 23f * k, (PactSmallW - 12f) * k, Fade(bs[n].On ? White : Dim, e), bs[n].L, 0.5f);
                        CardText(ui, bx, by + 31f * k, 17f * k, (PactSmallW - 12f) * k, Fade(bs[n].On ? Gold : Curse, e * 0.9f), bs[n].S, 0.5f);
                    }
                }
                var ups = p.O ?? [];
                for (int j = 0; j < ups.Length && j < 3; j++)
                {
                    float bx = x + PactUpX * k, by = ry + PactUpY(j) * k;
                    CardText(ui, bx + 12f * k, by + 11f * k, 24f * k, 118f * k, Fade(ups[j].X ? Green : ups[j].On ? White : Dim, e), ups[j].L, 0f);
                    CardText(ui, bx + (PactUpW - 12f) * k, by + 13f * k, 19f * k, 76f * k, Fade(ups[j].X ? Green : ups[j].On ? Gold : Dim, e), ups[j].S, 1f);
                }
            }

            for (int i = 0; i < boosts.Length; i++)
            {
                var bo = boosts[i];
                uint c = BoostColour(bo.Id);
                bool on = bo.T > 0;
                float ry = y + RowY(i) * k, rx = x + ForgePad * k, tx = rx + 104f * k, tw = (ForgeColX - ForgePad - 104f - 10f) * k;
                Art(ui, bo.I, rx + 22f * k, ry + 16f * k, 64f * k, e * (on ? 1f : 0.85f));
                ui.DrawRect(rx + 18f * k, ry + 12f * k, rx + 90f * k, ry + 84f * k, Fade(c, e * (on ? 0.9f : 0.3f)), false, 1.5f, 5f * k);
                CardText(ui, tx, ry + 7f * k, 32f * k, tw, Fade(c, e), bo.N, 0f);
                CardText(ui, tx, ry + 41f * k, 21f * k, tw, Fade(on ? Green : Parch, e * (on ? 1f : 0.8f)), on ? bo.S : bo.D, 0f);
                CardText(ui, tx, ry + 66f * k, 20f * k, tw, Fade(Curse, e * (on ? 1f : 0.75f)), Cap(bo.W), 0f);   // what the monsters get

                var opts = bo.O ?? [];
                for (int j = 0; j < opts.Length && j < 3; j++)
                {
                    var o = opts[j];
                    bool mine = bo.T == j + 1;
                    float bx = x + BtnX(j) * k, by = ry + (ForgeRowH - ForgeBtnH) / 2f * k, bw = ForgeBtnW * k, dim = o.On || mine ? 1f : 0.5f;
                    CardText(ui, bx + bw / 2f, by + 9f * k, 28f * k, bw - 20f * k, Fade(mine ? Green : o.On ? White : Dim, e), mine ? $"+{bo.V}{bo.U}" : o.R, 0.5f);
                    if (o.Done) { CardText(ui, bx + bw / 2f, by + 47f * k, 20f * k, bw - 20f * k, Fade(mine ? Green : Dim, e), mine ? "Best roll" : "Beaten", 0.5f); continue; }
                    // icon, cost; what you have on the right.
                    Art(ui, o.A, bx + 14f * k, by + 41f * k, 34f * k, e * dim);
                    CardText(ui, bx + 53f * k, by + 46f * k, 24f * k, 60f * k, Fade(o.H >= o.C ? Parch : Curse, e), $"x{o.C}", 0f);
                    CardText(ui, bx + bw - 12f * k, by + 49f * k, 18f * k, 84f * k, Fade(o.H >= o.C ? Dim : Curse, e * 0.9f), $"{o.H:N0} held", 1f);
                }
                if (_flashId == bo.Id && _flashLeft > 0)   // just bought
                    ui.DrawRect(rx - 2f * k, ry - 2f * k, x + w - (ForgePad - 2f) * k, ry + (ForgeRowH + 2f) * k, Fade(Green, e * Math.Clamp(_flashLeft, 0f, 1f)), false, MathF.Max(2f, 4f * k), 6f * k);
            }

            // Footer: the hint line, Fuel, its three buttons.
            float hy = y + (ForgeHead + bodyH) * k;
            bool fresh = _message.Length > 0 && (hint.Length == 0 || _messageLeft > MessageSeconds - 3);   // a result shows over the hover text for 3 s
            string line = busy ? "Working..." : fresh ? _message : hint.Length > 0 ? hint
                : pactTab ? "Upgrades last until you retire. Each one costs more the next time." : "Boosts last one Strand, and so do the monster buffs. Buying again rerolls it, up or down.";
            CardText(ui, mid, hy + 2f * k, 22f * k, w - 40f * k, Fade(busy ? White : fresh ? Gold : hint.Length > 0 ? White : Dim, e), line, 0.5f);
            float fy = y + footY * k;
            Art(ui, "Art/2DItems/Currency/Heist/HeistCoinCurrency.dds", x + (ForgePad + 8f) * k, fy + 5f * k, 52f * k, e);
            CardText(ui, x + (ForgePad + 72f) * k, fy + 5f * k, 30f * k, 180f * k, Fade(Gold, e), $"{forge.Fuel:N0}", 0f);
            CardText(ui, x + (ForgePad + 72f) * k, fy + 37f * k, 18f * k, 180f * k, Fade(Dim, e), "Fuel in your stash", 0f);
            void Foot(int n, string top, string sub, bool on)
            {
                float bx = x + (Foot1 + n * (FootW + 8f) + FootW / 2f) * k;
                CardText(ui, bx, fy + 8f * k, 26f * k, (FootW - 20f) * k, Fade(on ? Gold : Dim, e), top, 0.5f);
                CardText(ui, bx, fy + 37f * k, 18f * k, (FootW - 20f) * k, Fade(on ? Parch : Dim, e), sub, 0.5f);
            }
            Foot(0, $"Buy {forge.BuyA} Fuel", $"{(long)forge.BuyA * forge.Price:N0} gold", buyA);
            Foot(1, $"Buy {forge.BuyB} Fuel", $"{(long)forge.BuyB * forge.Price:N0} gold", buyB);
            Foot(2, _meltConfirm > 0 ? "Click again" : "Melt junk", melt ? $"Gives {forge.Melt:N0} Fuel" : "Nothing to melt", melt);
        }
        finally { ui.EndScreenDraw(); }

        if (close) { _forgeOpen = false; Log("forge window closed"); }
        if (e < 0.9f) return;
        if (meltHit && _meltConfirm <= 0) _meltConfirm = 4f;
        else if (meltHit) { _meltConfirm = 0f; ForgeSend("melt"); }
        else if (removeHit >= 0)
        {
            string n = pacts[removeHit].N;
            if (_removeAsk == n) { _removeAsk = ""; ForgeSend($"remove:{n}"); }
            else { _removeAsk = n; _removeLeft = (float)ConfirmSeconds; Log($"pact remove ask {n}"); }
        }
        else if (act is not null) { _meltConfirm = 0f; ForgeSend(act); }
    }

    const float CloseSize = 56f;   // HUD units
    static bool CloseButton(IOverlayDraw ui, string id, float k) => ui.Button("X###" + id, CloseSize * k, CloseSize * k);

    void TreeNode(IOverlayDraw ui, TreeNodeLine n, bool inline)
    {
        bool locked = !n.Owned && !n.Buy;
        uint c = n.Owned ? Gold : n.Buy ? Parch : Dim;
        ui.TextColored(c, n.M > 1 ? $"{n.N}  {n.R}/{n.M}" : $"{n.N}{(n.Owned ? "  (owned)" : "")}");
        if (n.Buy)
        {
            ui.SameLine();
            if (ui.SmallButton((n.Cost > 1 ? $"Buy ({n.Cost} pts)" : "Buy") + $"###es_tbuy_{n.Id}") && _buyWait <= 0 && _ctx is { } ctx)
            {
                _buyWait = 2;
                ctx.Net.Send(new TreeBuyRequest(n.Id));
                Log($"tree buy {n.Id} sent");
            }
        }
        if (inline) ui.SameLine();
        string pad = inline ? "  " : "   ";
        if (n.Now.Length > 0) { ui.TextColored(Gold, pad + "now: " + n.Now); if (inline && (n.Next.Length > 0 || locked)) ui.SameLine(); }
        if (n.Next.Length > 0) ui.TextColored(locked ? Dim : Parch, pad + (n.R > 0 ? "next: " : "") + n.Next);
        if (n.Why.Length > 0 && (locked || !n.Buy) && n.R < n.M) { if (inline) ui.SameLine(); ui.TextColored(Dim, pad + "(" + n.Why + ")"); }
    }

    // v17.2: a 5 s notice in the upper middle of the screen, large gold text, its own window (no input, no saved settings).
    void DrawBanner(IOverlayDraw ui)
    {
        if (_bannerLeft <= 0 || _banner.Length == 0) return;
        var st = ui.State;
        if (st.DisplayWidth == 0 || st.DisplayHeight == 0) return;
        ui.SetNextWindowPos(st.DisplayWidth / 2f, TopY * (st.DisplayHeight / 1600f), OverlayCond.Always, 0.5f, 0f);   // top level with the HUD's top
        ui.SetNextWindowBgAlpha(0.85f);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, Bg);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.BeginWindow("Endless Loot###endlessstrand_banner",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(Math.Clamp(st.DisplayHeight / 1080f, 1f, 2.5f) * 2.0f);
            ui.TextColored(Gold, _banner.ToUpperInvariant());
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(2);
        }
    }

    void StartEndless()
    {
        if (_ctx is not { } ctx) return;
        ctx.Net.Send(new EndlessStartRequest());
        Log("endless start sent");
    }

    // The card stays up: a misclick or a lost window is one more click, and the pick turns the button into Next Zone.
    void PickReward()
    {
        if (_ctx is not { } ctx || _pickWait > 0) return;
        _pickWait = 1f;
        ctx.Net.Send(new PortalNextRequest());   // with a pick waiting the server opens its window instead
        Log("pick reward sent");
    }

    void PortalNext()
    {
        if (_ctx is not { } ctx || _clearedDepth == 0) return;
        _clearedDepth = 0;
        ctx.Net.Send(new PortalNextRequest());
        Log("portal to next sent");
    }

    void SecondButton()
    {
        if (_ctx is not { } ctx || _clearedDepth == 0) return;
        bool home = _clearedHome;
        _clearedDepth = 0;
        if (home) { ctx.Net.Send(new PortalHomeRequest()); Log("portal home sent"); }
    }

    void Message(string text)
    {
        if (text.StartsWith("Endless Strand: ", StringComparison.Ordinal)) text = text[16..];
        _message = text.Length > 88 ? text[..85] + "..." : text;
        _messageLeft = MessageSeconds;
        Log($"message: {text}");
    }

    void OnReroll()
    {
        if (_ctx is not { } ctx || _state is null) return;
        // After a clear the button is Next Strand: free, one click. Before: a re-roll (-1 Depth), confirmed by a second click.
        if (_state is { Cleared: true } or { CanReroll: false }) { _confirmLeft = 0; ctx.Net.Send(new RerollRequest()); Log("next strand sent"); }
        else if (_confirmLeft > 0) { _confirmLeft = 0; ctx.Net.Send(new RerollRequest()); Log("re-roll sent"); }
        else _confirmLeft = ConfirmSeconds;
    }

    void OnGame(Action action)
    {
        if (_ctx is not { } ctx) return;
        ctx.Scheduler.RunOnGameThread(() =>
        {
            if (_ctx is null) return;
            try { action(); } catch (Exception e) { Log($"error: {e.Message}"); }
        });
    }

    void Log(string text) => _ctx?.Logger.Info($"endlessstrand client: {text}");
}
