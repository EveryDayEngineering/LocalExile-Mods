using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.EndlessStrand.Client;

// Server -> client (camelCase JSON from the endlessstrand script mod).
public sealed record StrandState(int Depth, int Best, string Next, int Portals, bool CanReroll, int Lilly, bool Cleared = false, PickLine[]? Picks = null, string[]? Prestige = null, TreeState? Tree = null, ForgeState? Forge = null, EndlessLine? Endless = null, int PickWait = 0, MapPickState? Maps = null, FocusHud? Focus = null, int Mon = 0, string Lang = "en");   // v42: Lang = en | zh | ru   // v41: Monastery square (0 none, 1 hideout, 2 in the Monastery, 3 locked)
public sealed record FocusHud(string M = "", int L = 0, bool Rep = false, bool Here = false, int Pct = 50, ForgeFocusCard[]? C = null, int N = 5);   // v36.2; C: v37.2; N: v37.3
public sealed record MapPickState(string Cur, MapCardLine[]? List = null);   // v35: favorite map (null = locked)
public sealed record MapCardLine(string Id, string N, string I = "", string H = "");   // id, name, map icon, hideout picture
public sealed record EndlessLine(int Mode = 0, int Best = 0, int Zone = 0, RecordLine[]? Records = null, int Pick = 0, string Me = "", string[]? Cl = null);   // Cl (v40.1): Endless uniques already claimed   // Me (v40): your character, lit on the Records tab   // Pick (v22): rewards to take before the next zone
//
public sealed record RecordLine(string N, int Z, int L = 0, string C = "");   // v17.4: Endless records board row (name, best zone, level, ascendancy)   // v17: 1 = Start Endless button (hideout), 2 = in an Endless run
public sealed record ForgeState(int Fuel, ForgeRowLine[]? Rows = null, ForgeBoostLine[]? Boosts = null, long Gold = 0, int Melt = 0, int BuyA = 10, int BuyB = 50, int Price = 500, ForgePactLine[]? Pacts = null, ForgeFocus? Focus = null, ForgeCraft? Craft = null);
// v36: the Focus tab (server Focus.cs FocusJson).
// v43: the Crafting tab (server EndlessStrand.Crafting.cs).
public sealed record ForgeCraft(int S = -1, int[]? T = null, int U = 0, string[]? Slots = null, string[]? Tags = null, int[]? Lk = null, ForgeCraftNode[]? N = null, int Rs = 0, int Rt = 0, int Rh = 0, int Inf = -1, string[]? Infs = null, bool Iu = false, int Ri = 0, int Iml = 68);   // v43.2: retarget cost in Chaos, Chaos held
public sealed record ForgeCraftNode(string Id = "", string Nm = "", string D = "", string I = "", int R = 0, int Max = 0, string Now = "", string Next = "", bool Live = false, ForgeCraftCost[]? C = null, bool On = false);
public sealed record ForgeCraftCost(string M = "", string A = "", int C = 0, int H = 0);
public sealed record ForgeFocus(string M = "", int L = 0, bool Rep = false, bool Here = false, string A = "", string B = "", string K = "", int Cost = 40, int Rc = 5, int Pct = 50, int N = 5, int Tier = 1, bool Roll = false, ForgeFocusOffer[]? O = null, ForgeFocusCard[]? C = null, string Rev = "");
public sealed record ForgeFocusOffer(string M, string A = "", string B = "", string K = "", bool On = false, ForgeFocusCard[]? C = null);
public sealed record ForgeFocusCard(string N, int S = 1, string R = "", string K = "", int X = 1, string A = "", string F = "", string E = "", int T = 0, bool Lock = false, string Rc = "");   // v37; Rc = the art's rectangle in its sheet A (v37.1)
// v29: the Pact tab: name, tier, what it adds, its danger, icon, bonus lines, upgrades. Button: label, cost line, action, buyable, hover, done.
public sealed record ForgePactLine(string N, string T = "", string F = "", string D = "", string I = "", ForgePactRow[]? R = null, ForgePactButton[]? O = null);
public sealed record ForgePactRow(string T, ForgePactButton[]? O = null);
public sealed record ForgePactButton(string L, string S = "", string A = "", bool On = false, string H = "", bool X = false);
// v28: one Forge boost (id, name, description, icon, size bought, rolled value, unit, active text) and its sizes (range, cost, held, currency, icon).
public sealed record ForgeBoostLine(string Id, string N, string D = "", string I = "", int T = 0, int V = 0, string U = "", string S = "", ForgeBoostSize[]? O = null, string W = "");
public sealed record ForgeBoostSize(string R, int C, int H, string M = "", string A = "", bool On = false, bool Done = false, string W = "");
public sealed record ForgeRowLine(string T, string C = "p", string H = "", string B = "", string A = "", bool On = false, string B2 = "", string A2 = "", bool On2 = false);
public sealed record TreeState(int Points, TreeNodeLine[]? Nodes = null, int Earned = 0, int Rank = 0, int Needs = 10,
    int Spent = 0, int Lvl = 0, int Need = 0, string Elig = "", PrestigeLifeLine[]? Hist = null);   // v38: header, Retire tab, History tab
public sealed record PrestigeLifeLine(int R, int D, long[]? S = null);   // one past prestige: rank, best Depth, seconds to 70/90/100
public sealed record TreeNodeLine(string Id, string T, bool Buy, bool Owned, int Cost, string E = "", int B = 0,
    string N = "", int R = 0, int M = 1, string Now = "", string Next = "", string Why = "");   // v15: N name, B branch (-1 root, 3 capstone), R/M rank, Now/Next effect, Why blocker
public sealed record PickLine(string T, string C);   // C: b boon, c curse, s stolen, m Strand mods
public sealed record StrandToast(string Title, string Message, string Severity);
public sealed record StrandCleared(int Depth, bool Home = false, bool Strand = false);   // v40.5: Strand = a normal Strand's card   // Home: boss was at the end of the map (character 10+)
// Client -> server.
public sealed record RerollRequest();
public sealed record PortalNextRequest();
public sealed record PortalHomeRequest();
public sealed record EndlessStartRequest();   // v17
public sealed record EndlessClaimRequest(string N);   // v40.1: claim an unlocked Endless unique (Rewards tab)
public sealed record EndlessBanner(string Text, double Seconds = 5);   // v17.2: a big centred notice (Endless loot)
public sealed record TreeBuyRequest(string Id);
public sealed record PrestigeRequest(string A);   // v38: "respec" | "retire" from the Prestige window
public sealed record ForgeRequest(string A);
public sealed record ClientReady();
// v31: picks and Pacts card window (server Cards.cs). K pick|pact; card: id, name, size 1-3, tag, upgrade, currency, boon lines, curse name + line, notes.
public sealed record PickOffer(string K, string Title, string Sub = "", string Where = "", bool Endless = false, PickCard[]? Cards = null, PickSlot[]? Slots = null, PickReroll? Reroll = null);
public sealed record PickReroll(bool On, int Cost, string Why = "");   // v31.4: reroll all Pacts, once per offer
public sealed record PickCard(int Id, string N, int Size = 0, string Tag = "", bool Up = false, bool Cur = false, string[]? B = null, string Cn = "", string C = "", string[]? Notes = null, string Icon = "");
public sealed record PickSlot(string T, bool On = false);
public sealed record PickClose();
public sealed record PickRequest(int Id, bool Later = false, bool Reroll = false);
public sealed record PickOpenRequest();
public sealed record MonasteryRequest();   // v41: hideout <-> Monastery of the Keepers (Genesis Tree)
public sealed record MapPickRequest(string Id);   // v35   // v31.2: the pick square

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
    bool _clearedHome, _clearedStrand;
    float _pickWait;   // v22: a Pick Reward click in flight
    float _clearedAge;
    bool _collapsed = true;   // v19: starts as one line
    bool _treeOpen;       // the Prestige window (opened by the P square)
    bool _forgeOpen;
    bool _helpOpen;       // v34: the help window (? square), opens by itself the first time on this PC
    int _helpTab;
    bool _helpChecked;
    bool _mapsOpen;       // v35: the favorite map window (M square)
    float _mapSend;
    double _forgeWait;    // one craft in flight: buttons wait for the next state (or 1.5 s)
    double _buyWait;      // one buy in flight: buttons wait for the next state (or 2 s)
    string _message = "";
    string _banner = "";
    double _bannerLeft;
    // v18: the icon column (design option B), left of the panel
    const float StrandW = 250f;   // v25
    const float Square = 72f, SquareGap = 10f;   // HUD units
    const string HaulTab = "Endless Haul";       // the server's haul tab name (prefix)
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
        ("?", ["Art/2DItems/Currency/CurrencyIdentify.dds"]),
        ("G", ["Art/2DItems/Currency/Chayula/BreachFruit5.dds", "Art/2DItems/Maps/BossKeyBrequel.dds"]),   // v41: Monastery (a Wombgift)
        ("M", ["Art/2DItems/Maps/Atlas2Maps/New/Strand.dds", "Art/2DItems/Maps/Map32.dds"]),   // v35: favorite map   // v34: help (a Scroll of Wisdom)
    ];
    double _messageLeft, _confirmLeft, _liveIn = -1;
    bool _live;

    public void Load(IClientContext context)
    {
        _ctx = context;
        Lang.Log = Log;   // v42
        // v38.4: the game's own Fontin Small Caps for the Prestige window: ImGui 1.92 renders a pushed font at the asked size,
        // so text stays sharp at any resolution (the default font scaled up looked soft at 4K).
        try
        {
            _prFont = context.Game.Overlay.LoadFontFromFile(PrFontPath, 32f);
            Log($"prestige font {PrFontPath}: {(_prFont.IsValid ? "loaded" : "not loaded, default font")}");
            _nameFont = context.Game.Overlay.LoadFontFromFile(NameFontPath, 32f);   // v39.3: card names (narrower, clearer small)
            Log($"name font {NameFontPath}: {(_nameFont.IsValid ? "loaded" : "not loaded")}");
        }
        catch (Exception e) { Log($"prestige font failed: {e.Message}"); }
        var game = context.Game;
        context.TrackDisposable(context.Net.On<StrandState>(s => OnGame(() =>
        {
            foreach (var b in s.Forge?.Boosts ?? [])   // v28: flash the row whose roll just went up
                if (_state?.Forge?.Boosts?.FirstOrDefault(o => o.Id == b.Id) is { } was && b.V > was.V) { _flashId = b.Id; _flashLeft = 1.4f; }
            if (_state?.Forge?.Focus?.Rev != s.Forge?.Focus?.Rev) _focusAsk = -1;
            if (!s.Cleared) _clearedDepth = 0;
            _state = s;
            SetLanguage(s.Lang);   // v42
            _buyWait = 0;
            _forgeWait = 0;
            if (!s.CanReroll) _confirmLeft = 0;
            Log($"state depth={s.Depth} best={s.Best} portals={s.Portals} reroll={s.CanReroll} cleared={s.Cleared} lilly={s.Lilly} prestige={s.Prestige?.Length ?? 0} tree={s.Tree?.Nodes?.Length ?? -1}/{s.Tree?.Points ?? 0} forge={s.Forge?.Boosts?.Length ?? -1}/{s.Forge?.Fuel ?? 0}");
        })));
        context.TrackDisposable(context.Net.On<StrandToast>(t => OnGame(() => Message(t.Message))));
        context.TrackDisposable(context.Net.On<EndlessBanner>(b => OnGame(() => { _banner = b.Text; _bannerLeft = Math.Clamp(b.Seconds, 1, 15); Log($"banner {b.Text}"); })));
        context.TrackDisposable(context.Net.On<StrandCleared>(c => OnGame(() => { if (_clearedDepth != c.Depth) _clearedAge = 0f; _clearedDepth = c.Depth; _clearedHome = c.Home; _clearedStrand = c.Strand; Log($"cleared depth={c.Depth}"); })));
        context.TrackDisposable(context.Net.On<PickOffer>(o => OnGame(() => { _offer = o; _offerAge = 0f; _pactAsk = -1; _pickSend = 0f; OpenOnly(); Log($"pick offer {o.K} {o.Cards?.Length ?? 0} cards"); })));
        context.TrackDisposable(context.Net.On<PickClose>(_ => OnGame(() => { _offer = null; _pactAsk = -1; _pickSend = 0f; Log("pick window closed"); })));
        context.TrackDisposable(game.Overlay.RegisterRenderer("endlessstrand.hud", Draw, priority: 20, drawWhenHidden: true));
        game.Lifecycle.Frame += OnFrame;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;
        try { context.TrackDisposable(game.Input.OnKey(OnKeyEsc, -10)); Log("escape hook on"); }   // v40.4
        catch (Exception e) { Log($"escape hook failed: {e.Message}"); }
        if (game.Lifecycle.CurrentArea is not null) _liveIn = SettleSeconds;
        Log("loaded v48 (languages: en, zh, ru; Crafting tab, drawn icons)");
    }

    public void Unload()
    {
        if (_ctx is { } ctx)
        {
            ctx.Game.Lifecycle.Frame -= OnFrame;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
            try
            {
                var ov = ctx.Game.Overlay;
                foreach (var f in new[] { _prLang, _nameLang, _langFont }) if (f.IsValid) ov.DestroyFont(f);
            }
            catch { }
        }
        _ctx = null;
        Lang.Set("en");
        Lang.Log = null;
        OnAreaLeft("");
        _icons.Clear();
        _art.Clear();
        _mapArt.Clear();
        _cardArt.Clear();
        _nameFit.Clear();
        _measured.Clear();
        _iconsTried = _helpChecked = false;
        _prFont = _nameFont = default;
        _prLang = _nameLang = _langFont = default; _fontLang = "en";   // v42
        _glyphWarm = _helpWarm = 0;
        _helpWrap = null;
    }

    void OnDisconnected(string? _) => OnAreaLeft("");
    void OnAreaEntered(AreaEventArgs _) { _live = false; _liveIn = SettleSeconds; }
    int _areaGeneration;
    void OnAreaLeft(string _)
    {
        Interlocked.Increment(ref _areaGeneration);
        OpenOnly();
        _panelW = _clearedAge = _pickWait = _pickSend = _monSend = _mapSend = _claimWait = _prSend = 0;
        _live = _haulShown = _forgeHeld = _clearedHome = _clearedStrand = false;
        _escAt = _liveIn = -1;
        _escCheck = _clearedDepth = 0;
        _state = null;
        _offer = null;
        _pactAsk = _esHover = -1;
        _messageLeft = _bannerLeft = _forgeWait = _buyWait = 0;
        _message = _banner = _flashId = _stashTab = _hudHoverKey = _cardHoverKey = "";
        _hudHover = _cardHover = null;
    }

    // v40.4: Escape closes our big windows, like the game's own panels. e.Handled may not stop the game seeing Escape (3.29.3c trap):
    // with no stock panel open it would then open its Escape menu, so one that opens within 0.6 s of our close is closed again.
    double _escAt = -1;
    bool _escStock;
    int _escCheck;
    static double NowS => Environment.TickCount64 / 1000.0;
    void OnKeyEsc(KeyEventArgs e)
    {
        if (e.VirtualKey != 0x1B || !e.IsDown || e.IsRepeat || e.IsTextInputFocused) return;
        if (!_live || _state is null) return;
        if (_offer is not null && _ctx is { } pickContext)
        {
            if (_pickSend <= 0) { _pickSend = 2f; pickContext.Net.Send(new PickRequest(0, true)); }
            e.Handled = true;
            return;
        }
        if (!(_treeOpen || _forgeOpen || _helpOpen || _mapsOpen || _endlessOpen) || _ctx is not { } ctx) return;
        var scr = ctx.Game.Screens;
        _escStock = new[] { GamePanel.Inventory, GamePanel.Stash, GamePanel.PassiveTree, GamePanel.AtlasPassiveTree, GamePanel.CharacterSheet,
            GamePanel.NpcDialogue, GamePanel.Vendor, GamePanel.MapDevice, GamePanel.CraftingBench }.Any(scr.IsPanelOpen);
        OpenOnly();
        _escAt = NowS;
        e.Handled = true;
        Log($"escape closed the window (game panel open: {_escStock})");
    }

    void EscWatch()
    {
        if (_ctx is not { } ctx) return;
        if (_escAt >= 0)
        {
            double ago = NowS - _escAt;
            if (ago > 0.6) _escAt = -1;
            else if (ctx.Game.Screens.IsPanelOpen(GamePanel.EscapeMenu))
            {
                _escAt = -1;
                if (_escStock) Log("escape menu opened after our close (a game panel was open): left");
                else
                {
                    try { ctx.Game.Screens.CloseAllPanels(); } catch (Exception ex) { Log($"escape menu close failed: {ex.Message}"); }
                    _escCheck = 10;
                    Log($"escape menu opened {ago * 1000:0} ms after our close: CloseAllPanels sent");
                }
            }
        }
        if (_escCheck > 0 && --_escCheck == 0)
            Log($"escape menu 10 frames after the close: {(ctx.Game.Screens.IsPanelOpen(GamePanel.EscapeMenu) ? "STILL OPEN" : "closed")}");
    }

    void OnFrame(float dt)
    {
        EscWatch();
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
        if (_monSend > 0) _monSend -= dt;
        if (_mapSend > 0) _mapSend -= dt;
        if (_respecLeft > 0) _respecLeft -= dt;
        if (_prSend > 0) _prSend -= dt;
        if (_retireAsk > 0 && (_retireAsk += dt) > 15f) _retireAsk = 0;
        if (_confirmLeft > 0 && (_confirmLeft -= dt) <= 0) _confirmLeft = 0;
        if (_esStartAsk > 0 && (_esStartAsk -= dt) <= 0) _esStartAsk = 0;
        if (_claimWait > 0 && (_claimWait -= dt) <= 0) _claimWait = 0;
        if (_buyWait > 0 && (_buyWait -= dt) <= 0) _buyWait = 0;
        if (_forgeWait > 0 && (_forgeWait -= dt) <= 0) _forgeWait = 0;
        if (_messageLeft > 0 && (_messageLeft -= dt) <= 0) { _messageLeft = 0; _message = ""; }
    }

    // v40.7: every window wraps text by CalcTextSize at the fonts' base size; a glyph not built yet measures wrong on its first
    // frames, so text wrapped and jumped once per font (help pages, Focus card names). Build every glyph of the three fonts once
    // after the plugin loads, drawn almost transparent, before any window opens.
    const string GlyphSet = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~\u00b7";
    const int GlyphWarmFrames = 8;
    int _glyphWarm;
    void WarmGlyphs(IOverlayDraw ui)
    {
        if (_glyphWarm >= GlyphWarmFrames) return;
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            WarmSizes(ui);
            WarmLang(ui);
            foreach (var f in new[] { PrF, NameF })
            {
                if (!f.IsValid) continue;
                ui.PushFont(f, 32f);
                try { WarmSizes(ui); WarmLang(ui); }
                finally { ui.PopFont(); }
            }
        }
        finally { ui.EndScreenDraw(); }
        if (++_glyphWarm == GlyphWarmFrames) Log("glyphs warmed (default, Fontin Small Caps, Fontin Regular)");
    }

    // v42: the language's own characters (every one the UI translations use) at the font's base size, where text is measured.
    static void WarmLang(IOverlayDraw ui)
    {
        string c = Lang.Chars;
        for (int i = 0; i < c.Length; i += 120) ui.DrawText(0f, 0f, 0x01FFFFFFu, c.Substring(i, Math.Min(120, c.Length - i)), 1f);
    }

    // v40.11: the base size, then every whole-pixel line height CardText can draw at (9-64 px).
    static void WarmSizes(IOverlayDraw ui)
    {
        float hy = ui.CalcTextSize(GlyphSet).Y;
        ui.DrawText(0f, 0f, 0x01FFFFFFu, GlyphSet, 1f);
        if (hy <= 0) return;
        for (int px = 9; px <= 64; px++) ui.DrawText(0f, 0f, 0x01FFFFFFu, GlyphSet, px / hy);
    }

    // v42: in Chinese or Russian every default-font line draws in the game's own font for that language (Fontin has neither).
    void Draw(IOverlayDraw ui)
    {
        bool lf = Lang.On && _langFont.IsValid;
        if (lf) ui.PushFont(_langFont, 13f);
        try { DrawAll(ui); }
        finally { if (lf) ui.PopFont(); }
    }

    void DrawAll(IOverlayDraw ui)
    {
        if (_ctx is null) return;
        DrawBanner(ui);   // v17.2: its own window, shown even before the HUD settles
        if (!_live || _state is not { } s || _ctx is null) return;
        var st = ui.State;
        if (st.DisplayWidth == 0 || st.DisplayHeight == 0) return;
        WarmGlyphs(ui);
        float k = st.DisplayHeight / 1600f;
        // v19: bottom centre (between the flasks and the skills): clear of the inventory and the stash.
        float cx = st.DisplayWidth / 2f + CentreX * k, bottom = st.DisplayHeight - BottomY * k;
        bool hideout = s.Endless is { Mode: 1 };   // the squares are hideout only: in a map a click to walk down must not open a window
        if (!hideout) { _endlessOpen = _treeOpen = _forgeOpen = _helpOpen = _mapsOpen = false; }
        else if (!_helpChecked) FirstHelp();
        else if (DrawRow(ui, s, k, cx, bottom, st.DisplayHeight)) bottom -= (Square + Gap) * k;
        if (!hideout && s.Mon == 2) { DrawMonasteryHome(ui, k, cx, bottom, st.DisplayHeight); bottom -= (Square + Gap) * k; }   // v41
        DrawCollect(ui, k, st.DisplayHeight);
        if (s.Focus is { M.Length: > 0 } fh) DrawFocusHud(ui, fh, k, st.DisplayHeight);   // v36.2
        if (_clearedDepth > 0 && _offer is null) DrawCleared(ui, s, k, st.DisplayWidth, st.DisplayHeight);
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
            if (_message.Length > 0) ui.TextWrapped(Lang.T(_message), Gold);   // shown folded too: these replace the chat lines
            if (!folded || _message.Length > 0) ui.Separator();
            bool run = s.Endless is { Mode: 2 };
            ui.TextColored(Gold, Lang.T(run ? "Endless" : "Strand"));
            ui.SameLine(0f, 16f * k);
            ui.TextColored(White, Lang.T(run ? $"Zone {s.Endless!.Zone}" : $"Depth {s.Depth}"));
            ui.SameLine(0f, 16f * k);
            ui.TextColored(Dim, Lang.T($"Best {(run ? s.Endless!.Best : s.Best)}"));
            ui.SameLine(w - 24f * k);
            if (ui.SmallButton(Lang.T((_collapsed ? "+" : "-") + "###es_fold"))) { _collapsed = !_collapsed; Log(_collapsed ? "tracker folded" : "tracker opened"); }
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
        if (_helpOpen) DrawHelpBox(ui, k, st.DisplayWidth, st.DisplayHeight);   // v40.2 (old DrawHelp kept, unused)
        if (_mapsOpen && s.Maps is { } maps) DrawMapPick(ui, maps, k, st.DisplayWidth);
        if (_endlessOpen) { if (s.Endless is { Mode: 1 } en) DrawEndless(ui, en, s, k, st.DisplayWidth, st.DisplayHeight); else _endlessOpen = false; }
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
        bool pick = s.Endless is { Mode: 2, Pick: > 0 } || _clearedStrand && s.PickWait > 0;   // v40.5: a Strand's pick first too   // v22: the reward first; the server's next state turns this into Next Zone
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
            CardText(ui, mid, y + 7f * k, 30f * k, w - 40f * k, Fade(Gold, e), _clearedStrand ? $"STRAND {_clearedDepth} CLEARED" : $"ZONE {_clearedDepth} CLEARED", 0.5f);
            float half = (BtnW + BtnGap) * k / 2f;
            if (danger.Length > 0) CardText(ui, mid - half, y + 41f * k, 20f * k, BtnW * k, Fade(Curse, e), danger, 0.5f);
            if (bank.Length > 0) CardText(ui, mid + half, y + 41f * k, 20f * k, BtnW * k, Fade(Parch, e), bank, 0.5f);

            float bx = x + Pad * k, by = y + btnTop * k;
            float pulse = 0.35f + 0.35f * MathF.Sin(_clearedAge * 3.2f);   // a slow glow on the way forward
            ui.DrawRect(bx - 3f * k, by - 3f * k, bx + (BtnW + 3f) * k, by + (BtnH + 3f) * k, Fade(pick ? Gold : Green, e * pulse), false, 2f, 6f * k);
            CardLabel(ui, pick ? "E" : "S", bx, by, BtnW * k, BtnH * k, k, e, pick ? "Pick Reward" : _clearedStrand ? "Next Strand" : "Next Zone", pick ? (_clearedStrand ? "Then Next Strand" : "Opens the next zone") : _clearedStrand ? $"Straight into Strand {_clearedDepth + 1}" : $"On to zone {_clearedDepth + 1}", pick ? Gold : Green);
            CardLabel(ui, "H", bx + (BtnW + BtnGap) * k, by, BtnW * k, BtnH * k, k, e, _clearedStrand ? "Hideout" : _clearedHome ? "Portal Home" : "Keep Going", _clearedStrand ? "This Strand stays open" : _clearedHome ? "Cash out the bank" : "Stay in this area", Gold);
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
        if (s.Maps is { } mp) next.Add($"Map: {MapName(mp)}");   // v35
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
        ui.SeparatorText(Lang.T(title));
        ui.PopStyleColor(2);
        ui.Indent(8f);
        foreach (var t in lines) ui.TextWrapped(Lang.T(t), line);
        ui.Unindent(8f);
    }

    static bool CardButton(IOverlayDraw ui, string id, float x, float y, float w, float h, uint colour, uint hover)
    {
        ui.SetCursorPosX(x);
        ui.SetCursorPosY(y);
        ui.PushStyleColor(OverlayStyleColor.Button, colour);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, hover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, hover);
        bool hit = ui.Button(Lang.T(id), w, h);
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
    // v40.12: strings measured at least one frame ago. A new string is measured on its first frame and drawn from the second
    // (the first answer is wrong: drawn at it, a new hover line flashed ~2x too big for a frame).
    static readonly HashSet<string> _measured = new(StringComparer.Ordinal);

    static void CardText(IOverlayDraw ui, float x, float y, float height, float maxW, uint colour, string text, float align)
    {
        var size = ui.CalcTextSize(Lang.T(text));
        if (size.X <= 0 || size.Y <= 0) return;
        if (_measured.Add(text))   // first frame: drawn invisible only (whatever the overlay needs to measure it right)
        {
            if (_measured.Count > 6000) { _measured.Clear(); _measured.Add(text); }
            ui.DrawText(x, y, 0x01FFFFFFu, Lang.T(text), Math.Clamp(Math.Min(height / size.Y, maxW / size.X), 0.25f, 4f));
            return;
        }
        float scale = Math.Clamp(Math.Min(height / size.Y, maxW / size.X), 0.25f, 4f);
        scale = MathF.Max(1f, MathF.Floor(size.Y * scale)) / size.Y;   // v40.11: whole-pixel sizes only (all built at load: WarmGlyphs)
        float tx = MathF.Round(x - size.X * scale * align), ty = MathF.Round(y + (height - size.Y * scale) / 2f);
        ui.DrawText(tx + 1f, ty + 2f, Fade(0xFF000000u, (colour >> 24) / 255f * 0.8f), Lang.T(text), scale);   // shadow
        ui.DrawText(tx, ty, colour, Lang.T(text), scale);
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
        bool prestige = s.Tree is not null;   // v38: always shown (at rank 0 the window says how to earn points)
        if (prestige) squares.Add(("P", points > 0 ? $"Prestige ({points} to spend)" : "Prestige", _treeOpen)); else _treeOpen = false;
        if (s.Forge is { } f) squares.Add(("F", $"Strand Forge ({f.Fuel} Fuel)", _forgeOpen));
        if (s.Endless is { Mode: 1 }) squares.Add(("E", "Endless", _endlessOpen));
        if (s.Maps is { } mp) squares.Add(("M", $"Favorite map: {MapName(mp)}", _mapsOpen)); else _mapsOpen = false;
        if (s.Mon is 1 or 3) squares.Add(("G", s.Mon == 1 ? "Monastery of the Keepers (Genesis Tree)" : "Monastery of the Keepers: complete a Breach to unlock", false));   // v41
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
                    : ui.Button(Lang.T(key + "###es_sq_" + key), side, side);
                ui.PopStyleColor(2);
                ui.PushStyleVar(OverlayStyleVar.WindowPadding, 10f, 8f);
                ui.BeginItemTooltip();
                ui.Text(Lang.T(tip));
                ui.EndTooltip();
                ui.PopStyleVar(1);
                if (hit) clicked = key;
            }
            if (!first) ui.SameLine();
            ui.PushStyleColor(OverlayStyleColor.Border, free || _confirmLeft > 0 ? Gold : Rim);
            ui.PushStyleColor(OverlayStyleColor.Button, free ? BtnGreen : Btn);
            ui.PushStyleColor(OverlayStyleColor.ButtonHovered, free ? OverlayColors.Rgba(46, 98, 56, 245) : BtnHover);
            ui.PushStyleColor(OverlayStyleColor.ButtonActive, free ? OverlayColors.Rgba(46, 98, 56, 245) : BtnHover);
            strand = ui.Button(Lang.T("###es_strand"), StrandW * k, side);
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
        if (strand) { OnReroll(); }

        if (prestige && points > 0)   // the badge: unspent points, on the P square's outer corner
        {
            string n = points > 99 ? "99" : points.ToString();
            float r = 15f * k, bx = left + 4f * k, cy = top + 4f * k;
            var size = ui.CalcTextSize(Lang.T(n));
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try
            {
                ui.DrawCircle(bx, cy, r, Gold, true);
                ui.DrawText(bx - size.X * font / 2f, cy - size.Y * font / 2f, BadgeText, Lang.T(n), font);
            }
            finally { ui.EndScreenDraw(); }
        }

        int pickAt = squares.FindIndex(q => q.Key == "K");
        if (pickAt >= 0)   // v31.2: picks waiting, on the K square's outer corner
        {
            string n = s.PickWait > 9 ? "9+" : s.PickWait.ToString();
            float r = 15f * k, bx = left + pickAt * (side + gap) + 4f * k, cy = top + 4f * k;
            var size = ui.CalcTextSize(Lang.T(n));
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try { ui.DrawCircle(bx, cy, r, Green, true); ui.DrawText(bx - size.X * font / 2f, cy - size.Y * font / 2f, BadgeText, Lang.T(n), font); }
            finally { ui.EndScreenDraw(); }
        }
        switch (clicked)
        {
            case "K": if (_pickSend <= 0 && _ctx is { } pc) { _pickSend = 2f; OpenOnly(); pc.Net.Send(new PickOpenRequest()); } break;
            case "P": OpenOnly(tree: !_treeOpen); break;
            case "?": OpenOnly(help: !_helpOpen); break;
            case "G": MonasteryGo(); break;   // v41
            case "M": OpenOnly(maps: !_mapsOpen); Log(_mapsOpen ? "maps opened" : "maps closed"); break;
            case "F": OpenOnly(forge: !_forgeOpen); if (_forgeOpen) { _forgeHeld = false; ForgeRefresh(); } break;
            case "E": OpenOnly(endless: !_endlessOpen); Log(_endlessOpen ? "endless opened" : "endless closed"); break;
        }
        if (clicked is not null) Log($"square {clicked}: prestige={_treeOpen} forge={_forgeOpen} endless={_endlessOpen}");
        return true;
    }

    // One window at a time: opening one closes the others and any menu.
    // v41: one square in the Monastery of the Keepers, in the row's first spot: back to the hideout.
    void DrawMonasteryHome(IOverlayDraw ui, float k, float cx, float bottom, float dh)
    {
        LoadIcons();
        float side = Square * k, font = Math.Clamp(dh / 1080f, 1f, 2.5f);
        float left = cx - (HudW * k + 16f) / 2f, top = bottom - side;
        bool hit = false;
        ui.SetNextWindowPos(left - 4f, top - 4f, OverlayCond.Always, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 4f, 4f);
        ui.PushStyleVar(OverlayStyleVar.FramePadding, 4f, 4f);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.Text, Gold);
        ui.PushStyleColor(OverlayStyleColor.Border, Rim);
        ui.BeginWindow("Endless Strand monastery###endlessstrand_mon",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.AlwaysAutoResize | OverlayWindowFlags.NoSavedSettings);
        try
        {
            ui.SetWindowFontScale(font * 1.5f);
            hit = _icons.TryGetValue("H", out var icon)
                ? ui.ImageButton("###es_mon_home", icon.Tex, side - 8f, side - 8f, uv1X: icon.U)
                : ui.Button(Lang.T("H###es_mon_home"), side, side);
            ui.PushStyleVar(OverlayStyleVar.WindowPadding, 10f, 8f);
            ui.BeginItemTooltip();
            ui.Text(Lang.T("Back to your hideout"));
            ui.EndTooltip();
            ui.PopStyleVar(1);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(5);
            ui.PopStyleVar(3);
        }
        if (hit) MonasteryGo();
    }

    void MonasteryGo()
    {
        if (_monSend > 0 || _ctx is not { } ctx) return;
        _monSend = 2f;
        OpenOnly();
        ctx.Net.Send(new MonasteryRequest());
        Log("monastery sent");
    }

    void OpenOnly(bool tree = false, bool forge = false, bool help = false, bool maps = false, bool endless = false)
    {
        _focusAsk = -1;
        _removeAsk = "";
        _meltConfirm = _retireAsk = _respecLeft = 0;
        _treeOpen = tree; _forgeOpen = forge; _helpOpen = help; _mapsOpen = maps; _endlessOpen = endless; _confirmLeft = 0; _esStartAsk = 0;
    }

    // v36.2: the Focus counter, centred above the flask row (HUD units from the screen's left and bottom edges).
    const float FocusHudX = 618f, FocusHudBottom = 184f, FocusHudW = 380f, FocusHudH = 74f, FocusHudRepH = 24f;   // v36.3: wider, Repeat on its own line
    const float HudCardW = 42f, HudCardH = 64f, HudCardGap = 6f, HudStripH = 74f;   // v37.2
    ForgeFocusCard? _hudHover;
    string _hudHoverKey = "";
    long _hudHoverAt;
    float _hudHoverX;
    bool _focusFolded;   // v37.3: the counter folded to one line
    void DrawFocusHud(IOverlayDraw ui, FocusHud f, float k, float dh)
    {
        if (_ctx?.Game.Screens.ActiveStashTab is not null) { _hudHover = null; return; }
        var cards = _focusFolded ? [] : f.C ?? [];
        int n = Math.Min(cards.Length, 5);
        float textH = (_focusFolded ? 46f : f.Rep ? 74f : 50f) * k, stripH = n > 0 ? HudStripH * k : 0f;
        float w = (_focusFolded ? 250f : FocusHudW) * k, h = textH + stripH, x = FocusHudX * k - FocusHudW * k / 2f, y = dh - FocusHudBottom * k - h;
        // Fold button (its own tiny window, top-right corner).
        ui.SetNextWindowPos(x + w - 34f * k, y + 6f * k, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(28f * k, 28f * k, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * k);
        ui.BeginWindow("Focus fold###endlessstrand_focusfold",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            if (CardButton(ui, "###es_focusfold", 0f, 0f, 28f * k, 28f * k, Btn, BtnHover)) { _focusFolded = !_focusFolded; _hudHover = null; Log(_focusFolded ? "focus counter folded" : "focus counter opened"); }
        }
        finally { ui.EndWindow(); ui.PopStyleVar(3); }
        float sy = y + textH + 2f * k, sx0 = x + 12f * k, step = (HudCardW + HudCardGap) * k;
        // Hover spots: one small invisible window over the card strip only (the rest of the counter never takes a click).
        ForgeFocusCard? hov = null; string hkey = ""; float hx = 0f;
        if (n > 0)
        {
            ui.SetNextWindowPos(sx0, sy, OverlayCond.Always, 0f, 0f);
            ui.SetNextWindowSize(n * step, HudCardH * k, OverlayCond.Always);
            ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
            ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
            ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 0f);
            ui.BeginWindow("Focus cards###endlessstrand_focushud",
                NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
                | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
            try
            {
                for (int j = 0; j < n; j++)
                {
                    CardButton(ui, $"###es_hc_{j}", j * step, 0f, HudCardW * k, HudCardH * k, 0u, 0u);
                    if (ui.IsItemHovered()) { hov = cards[j]; hkey = $"{j}_{cards[j].N}"; hx = sx0 + j * step; }
                }
            }
            finally { ui.EndWindow(); ui.PopStyleVar(3); }
        }
        if (hov is null) { _hudHover = null; _hudHoverKey = ""; }
        else
        {
            if (hkey != _hudHoverKey) { _hudHoverKey = hkey; _hudHoverAt = Environment.TickCount64; }
            _hudHover = hov; _hudHoverX = hx;
        }
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 3f * k, y - 3f * k, x + w + 3f * k, y + h + 3f * k, Fade(0xFF000000u, 0.5f), true, 1f, 8f * k);
            ui.DrawRect(x, y, x + w, y + h, OverlayColors.Rgba(16, 10, 8, 235), true, 1f, 6f * k);
        }
        finally { ui.EndScreenDraw(); }
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            uint edge = f.Here ? Green : Rim;
            ui.DrawRect(x, y, x + w, y + h, edge, false, MathF.Max(1.5f, 2f * k), 6f * k);
            CardText(ui, x + w - 20f * k, y + 6f * k, 26f * k, 20f * k, White, _focusFolded ? "+" : "-", 0.5f);
            string count = $"{f.L + (f.Here ? 1 : 0)}/{f.N}";   // the Strand you're in counts
            if (_focusFolded)
            {
                Art(ui, "Art/2DItems/Divination/InventoryIcon.dds", x + 6f * k, y + 5f * k, 36f * k, 1f);
                CardText(ui, x + 48f * k, y + 9f * k, 26f * k, w - 48f * k - 116f * k, f.Here ? Green : Gold, f.M, 0f);
                CardText(ui, x + w - 42f * k, y + 7f * k, 30f * k, 70f * k, f.L > 0 ? Gold : Curse, count, 1f);
            }
            else
            {
                Art(ui, "Art/2DItems/Divination/InventoryIcon.dds", x + 8f * k, y + 6f * k, 38f * k, 1f);
                float tx = x + 54f * k, tw = w - 54f * k - 130f * k;
                CardText(ui, tx, y + 10f * k, 28f * k, tw, f.Here ? Green : Gold, f.M, 0f);   // v48: was "Focus: {map}", long names shrank to half size
                if (f.Rep) CardText(ui, tx, y + 44f * k, 21f * k, tw, Green, "Repeat on", 0f);
                CardText(ui, x + w - 42f * k, y + 6f * k, 40f * k, 84f * k, f.L > 0 ? Gold : Curse, count, 1f);
            }
            for (int j = 0; j < n; j++)
            {
                var cd = cards[j];
                float cx0 = sx0 + j * step, cw0 = HudCardW * k, chh = HudCardH * k;
                CardFace(ui, cd, cx0, sy, cw0, cd.Lock ? 0.4f : 1f);
                ui.DrawRect(cx0, sy, cx0 + cw0, sy + chh, ReferenceEquals(_hudHover, cd) ? White : Fade(KindColour(cd.K), cd.Lock ? 0.5f : 0.9f), false, ReferenceEquals(_hudHover, cd) ? MathF.Max(1.5f, 2.5f * k) : 1f, 3f * k);
                if (cd.Lock) CardText(ui, cx0 + cw0 / 2f, sy + chh - 22f * k, 16f * k, cw0, Curse, $"T{cd.T}", 0.5f);
            }
            if (_hudHover is { } hc)   // the big card opens above the counter
            {
                float bw = BigCardW * k, bh = bw * 670f / 439f;
                DrawCardAt(ui, hc, Math.Max(8f * k, _hudHoverX + HudCardW * k / 2f - bw / 2f), Math.Max(8f * k, y - bh - 14f * k), k, _hudHoverAt);
            }
        }
        finally { ui.EndScreenDraw(); }
    }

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

    // v17.4: Endless records, left edge like the Forge window. Columns by SameLine offsets.
    // v34: how the league works, one tab per system. Plain text for now (art later). Opens by itself the first time
    // the hideout HUD shows on this PC (help-seen.txt beside the DLL), then from the ? square.
    static readonly (string Tab, string Title, string[] Lines)[] HelpPages =
    [
        ("Start", "Welcome to the Endless Strand", [
            "No campaign. One map, over and over, from level 1 to 100. Every boss you kill takes you one Depth deeper, and deeper Strands hit harder and drop more.",
            "Your hideout is home. Kill the Strand's boss, then pick Next Strand or Hideout on the cleared card (or use your own portal). In the hideout, the green Next Strand button at the bottom opens the next one.",
            "Your first Strand has a starting chest. Divination cards drop in every Strand: turn them in at Lilly or Navali.",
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
            "Sometimes one card is Greed: no boon, but more item quantity and rarity (pack size too from Depth 68), paid with two curses.",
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
            "Focus tab: pick 1 of 3 maps (5 Fuel for 3 new ones). For 40 Fuel your next 5 Strands drop that map's divination cards, with a better card chance. A death there uses one up; Repeat renews it.",
        ]),
        ("Endless", "Endless runs (orb square)", [
            "A separate run that never touches your Depth: zone after zone of Endless Ledge and maps, from zone 1 every time.",
            "Each zone: kill the boss, take the pick (required), keep going. Monsters gain life and damage every zone; every 10 zones adds more rare packs.",
            "Each clear adds loot to your bank. Portal home and it goes into an Endless Haul stash tab. Die and the bank is lost.",
            "Zones 10, 20, 30, 40 and 50 each give a Prestige tree point, kept for good.",
            "Endless uniques unlock at zones 15, 25, 35 and 50: claim one free copy of each on the Endless window's Rewards tab. More can drop in runs, into the bank.",
            "The E square opens the Endless window: Run, Rewards and Records.",
        ]),
        ("Prestige", "Prestige (Navali)", [
            "At level 80 (+2 for each prestige after), retire on the Prestige square's Retire tab (or take Navali's Prophecy): your gear goes to a Prestige N stash tab and you start again at level 1. Take your jewels out of the passive tree first.",
            "Every prestige gives points for the Prestige tree: experience, life, loot, chase rolls, extra pick cards and more. Spend them on the Prestige square.",
            "Respec on the Tree tab (or Navali's Orb of Regret) resets the tree for free.",
            "Retiring wipes Pacts and the Forge. Your tree, stash and records stay.",
        ]),
        ("Maps", "Favorite map (map square)", [
            "Unlocks at Prestige 1: the map square in your hideout picks the map your normal Strands use.",
            "Strand, Jungle Valley, Toxic Sewer, Alleyways, Mesa, Port, Promenade, Beach or Atoll. Swaps are free, in the hideout.",
            "A swap applies to your next Strand: one already open keeps its map.",
            "Champion Strands always use the Strand, and Endless runs keep their own maps.",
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
        foreach (var (word, sp) in Lang.Words(Lang.T(text)))   // v42: translated first; Chinese wraps per character
        {
            string next = line.Length == 0 ? word : line + (sp ? " " : "") + word;
            if (line.Length > 0 && ui.CalcTextSize(next).X * fs > maxW) { lines.Add(line); line = word; }
            else line = next;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    // v40.2: the help window in the shared box (PrRect), Fontin, tabs like Prestige. One text size for every page (the longest sets it).
    const float HelpTabW = 132f, HelpTabGap = 9f, HelpLineW = 1040f, HelpTop = 74f, HelpRoom = 528f, HelpGap = 14f;
    float _helpFitSc = -1f, _helpPx = 26f;
    // v40.3: the first frame a page's text is drawn the font builds its glyphs and the measure is off (lines jumped, like the Focus card
    // names). For HelpWarm frames after a scale change every page is drawn hidden under the panel, the wrap with the most lines kept
    // per paragraph, then frozen: every tab shows right on its first click.
    const int HelpWarm = 6;
    int _helpWarm;
    List<string>[][]? _helpWrap;

    void DrawHelpBox(IOverlayDraw ui, float k, float dw, float dh)
    {
        if (_ctx?.Game.Screens.ActiveStashTab is not null) return;   // same spot as the stash: wait behind it
        var (x, y, w, h, sc) = PrRect(k, dw, dh);
        int tab = Math.Clamp(_helpTab, 0, HelpPages.Length - 1), pick = tab;
        var page = HelpPages[tab];
        float BX(float v) => x + v * sc;
        float BY(float v) => y + (PrBody + v) * sc;

        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            bool bgFont = PrF.IsValid;
            if (bgFont) ui.PushFont(PrF, 32f);
            try
            {
                if (MathF.Abs(sc - _helpFitSc) > 0.001f)   // one size for every page: the tallest page sets it (measured in the font it draws in)
                {
                    _helpFitSc = sc;
                    _helpWarm = 0;
                    _helpWrap = null;
                    _helpPx = 18f;
                    for (float px = 26f; px >= 18f; px -= 1f)
                    {
                        bool fits = true;
                        foreach (var p in HelpPages)
                        {
                            float tall = p.Lines.Sum(t => Wrap(ui, t, px * sc, HelpLineW * sc).Count * px * 1.3f) + HelpGap * (p.Lines.Length - 1);
                            if (tall > HelpRoom) { fits = false; break; }
                        }
                        if (fits) { _helpPx = px; break; }
                    }
                    Log($"help text size {_helpPx} (scale {sc:0.###})");
                }
                if (_helpWarm < HelpWarm)
                {
                    _helpWrap ??= HelpPages.Select(p => p.Lines.Select(_ => new List<string>()).ToArray()).ToArray();
                    for (int pi = 0; pi < HelpPages.Length; pi++)
                    {
                        var hp = HelpPages[pi];
                        CardText(ui, BX(40f), BY(14f), 34f * sc, HelpLineW * sc, Parch, hp.Title, 0f);
                        CardText(ui, BX(20f + pi * (HelpTabW + HelpTabGap) + HelpTabW / 2f), y + (PrTabY + 9f) * sc, 24f * sc, (HelpTabW - 14f) * sc, Parch, hp.Tab, 0.5f);
                        for (int li = 0; li < hp.Lines.Length; li++)
                        {
                            var lines = Wrap(ui, hp.Lines[li], _helpPx * sc, HelpLineW * sc);
                            if (lines.Count >= _helpWrap[pi][li].Count) _helpWrap[pi][li] = lines;
                            foreach (var l in lines) CardText(ui, BX(64f), BY(HelpTop), _helpPx * sc, HelpLineW * sc, Parch, l, 0f);
                        }
                    }
                    if (++_helpWarm == HelpWarm) Log("help pages built");
                }
            }
            finally { if (bgFont) ui.PopFont(); }
            ui.DrawRect(x - 5f * sc, y - 5f * sc, x + w + 5f * sc, y + h + 5f * sc, Fade(0xFF000000u, 0.55f), true, 1f, 10f * sc);
            ui.DrawRect(x, y, x + w, y + h, OverlayColors.Rgba(16, 10, 8, 255), true, 1f, 6f * sc);   // opaque: the warm-up text sits under it
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * sc, y + (3f + b * 9f) * sc, x + w - 3f * sc, y + (12f + b * 9f) * sc, Fade(OverlayColors.Rgba(122, 62, 24), 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x, y, x + w, y + h, Rim, false, MathF.Max(1.5f, 2.5f * sc), 6f * sc);
            ui.DrawLine(x + 16f * sc, y + (PrBody - 8f) * sc, x + w - 16f * sc, y + (PrBody - 8f) * sc, Fade(Rim, 0.6f), MathF.Max(1f, 1.5f * sc));
            ui.DrawRect(BX(20f), BY(62f), BX(PrW - 20f), BY(606f), OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * sc);
            ui.DrawRect(BX(20f), BY(62f), BX(PrW - 20f), BY(606f), Fade(Rim, 0.8f), false, MathF.Max(1.5f, 1.5f * sc), 5f * sc);
        }
        finally { ui.EndScreenDraw(); }

        bool close = false;
        uint dead = OverlayColors.Rgba(24, 19, 17, 235);
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * sc);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Endless Strand help###endlessstrand_help2",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            for (int j = 0; j < HelpPages.Length; j++)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, tab == j ? Gold : OverlayColors.Rgba(92, 66, 40));
                if (CardButton(ui, $"###es_h_tab{j}", (20f + j * (HelpTabW + HelpTabGap)) * sc, PrTabY * sc, HelpTabW * sc, PrTabH * sc, tab == j ? BtnHover : dead, BtnHover)) pick = j;
                ui.PopStyleColor(1);
            }
            ui.SetCursorPosX(w - (CloseSize + 16f) * sc);
            ui.SetCursorPosY(16f * sc);
            close = ui.Button(Lang.T("###es_help_close2"), CloseSize * sc, CloseSize * sc);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(3);
            ui.PopStyleVar(4);
        }

        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        bool font = PrF.IsValid;
        if (font) ui.PushFont(PrF, 32f);
        try
        {
            CardText(ui, x + w - (CloseSize / 2f + 16f) * sc, y + 26f * sc, 36f * sc, CloseSize * sc, White, "X", 0.5f);
            ui.DrawCircle(BX(62f), y + 52f * sc, 38f * sc, OverlayColors.Rgba(58, 38, 22, 240), true, 1f, 32);
            ui.DrawCircle(BX(62f), y + 52f * sc, 38f * sc, Gold, false, MathF.Max(1.5f, 2.5f * sc), 32);
            CardText(ui, BX(62f), y + 30f * sc, 46f * sc, 60f * sc, Gold, "?", 0.5f);
            CardText(ui, BX(118f), y + 14f * sc, 38f * sc, 600f * sc, Gold, "How Endless Strand works", 0f);
            CardText(ui, BX(118f), y + 58f * sc, 24f * sc, 600f * sc, Parch, "Always on the ? square", 0f);
            for (int j = 0; j < HelpPages.Length; j++)
                CardText(ui, BX(20f + j * (HelpTabW + HelpTabGap) + HelpTabW / 2f), y + (PrTabY + 9f) * sc, 24f * sc, (HelpTabW - 14f) * sc, tab == j ? Gold : Dim, HelpPages[j].Tab, 0.5f);
            CardText(ui, BX(40f), BY(14f), 34f * sc, HelpLineW * sc, Gold, page.Title, 0f);
            float px2 = _helpPx, ly = HelpTop;
            for (int li = 0; li < page.Lines.Length; li++)
            {
                ui.DrawCircle(BX(46f), BY(ly + px2 * 0.55f), 5f * sc, Gold, true, 1f, 12);
                var wrapped = _helpWarm >= HelpWarm && _helpWrap is { } hw ? hw[tab][li] : Wrap(ui, page.Lines[li], px2 * sc, HelpLineW * sc);
                foreach (var l in wrapped)
                {
                    CardText(ui, BX(64f), BY(ly), px2 * sc, HelpLineW * sc, Parch, l, 0f);
                    ly += px2 * 1.3f;
                }
                ly += HelpGap;
            }
            CardText(ui, BX(22f), y + (PrFootY + 14f) * sc, 22f * sc, (PrW - 44f) * sc, Dim, "More questions or a bug? Post in the Endless Strand forum thread.", 0f);
        }
        finally { if (font) ui.PopFont(); ui.EndScreenDraw(); }

        if (pick != tab) { _helpTab = pick; Log($"help tab {HelpPages[pick].Tab}"); }
        if (close) { _helpOpen = false; Log("help closed"); }
    }

    // v35: favorite map, the Hideout selection screen's look: a grid of cards (hideout picture, map icon, name), click to pick.
    const float MapCardW = 330f, MapCardH = 214f, MapNameH = 46f, MapGap = 14f, MapPad = 22f, MapHead = 104f, MapCols = 3f;
    readonly Dictionary<string, (OverlayTextureHandle Tex, float W, float H, bool Ok)> _mapArt = new(StringComparer.Ordinal);

    static string MapName(MapPickState m) => m.List?.FirstOrDefault(c => c.Id == m.Cur)?.N ?? "Strand";

    // A game texture by path, also tried with ".dds" (hideout pictures are listed without it). Logs the outcome once.
    (OverlayTextureHandle Tex, float W, float H, bool Ok) MapTex(string path)
    {
        if (path.Length == 0 || _ctx is not { } ctx) return default;
        if (_mapArt.TryGetValue(path, out var t)) return t;
        t = default;
        string how = "missing";
        foreach (var p in path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? new[] { path } : new[] { path + ".dds", path })
            try
            {
                var tex = ctx.Game.Overlay.LoadGameTexture(p);
                if (!tex.IsValid) continue;
                uint tw = 0, th = 0;
                ctx.Game.Overlay.TryGetTextureSize(tex, out tw, out th);
                t = (tex, tw, th, true);
                how = $"{p} {tw}x{th}";
                break;
            }
            catch (Exception e) { how = "error " + e.Message; }
        _mapArt[path] = t;
        Log($"map art {how}");
        return t;
    }

    void DrawMapPick(IOverlayDraw ui, MapPickState maps, float k, float dw)
    {
        var cards = maps.List ?? [];
        if (cards.Length == 0) { _mapsOpen = false; return; }
        int cols = (int)MapCols, rows = (cards.Length + cols - 1) / cols;
        float w = (MapPad * 2f + cols * MapCardW + (cols - 1) * MapGap) * k, h = (MapHead + rows * (MapCardH + MapGap) - MapGap + MapPad) * k;
        float x = LeftOfInventory(dw, w, k), y = 150f * k;
        float CardX(int i) => MapPad + (i % cols) * (MapCardW + MapGap);
        float CardY(int i) => MapHead + (i / cols) * (MapCardH + MapGap);
        float imgH = MapCardH - MapNameH;

        // Panel, pictures and frames behind the see-through buttons.
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * k, y - 5f * k, x + w + 5f * k, y + h + 5f * k, Fade(0xFF000000u, 0.55f), true, 1f, 10f * k);
            ui.DrawRect(x, y, x + w, y + h, OverlayColors.Rgba(16, 10, 8, 246), true, 1f, 6f * k);
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * k, y + (3f + b * 9f) * k, x + w - 3f * k, y + (12f + b * 9f) * k, Fade(OverlayColors.Rgba(122, 62, 24), 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x, y, x + w, y + h, Rim, false, MathF.Max(1.5f, 2.5f * k), 6f * k);
            for (int i = 0; i < cards.Length; i++)
            {
                var c = cards[i];
                bool cur = c.Id == maps.Cur;
                float cx = x + CardX(i) * k, cy = y + CardY(i) * k, cw = MapCardW * k, ih = imgH * k;
                ui.DrawRect(cx, cy, cx + cw, cy + MapCardH * k, OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * k);
                // v35.1: "sheet.dds|x0 y0 x1 y1" = a UIImages sprite (Art/UIImages1.txt): a rectangle of a sheet.
                var part = c.H.Split('|');
                var art = MapTex(part[0]);
                float rx0 = 0f, ry0 = 0f, rx1 = art.W, ry1 = art.H;
                if (part.Length == 2 && part[1].Split(' ') is [var a0, var a1, var a2, var a3]
                    && float.TryParse(a0, out var p0) && float.TryParse(a1, out var p1) && float.TryParse(a2, out var p2) && float.TryParse(a3, out var p3))
                { rx0 = p0; ry0 = p1; rx1 = p2; ry1 = p3; }
                if (art.Ok && art.W > 0 && art.H > 0 && rx1 > rx0 && ry1 > ry0)
                {
                    // Centre-crop the picture to the card's shape (in sheet pixels), then to uv.
                    float want = cw / ih, have = (rx1 - rx0) / (ry1 - ry0);
                    if (have > want) { float cut = ((rx1 - rx0) - (ry1 - ry0) * want) / 2f; rx0 += cut; rx1 -= cut; }
                    else { float cut = ((ry1 - ry0) - (rx1 - rx0) / want) / 2f; ry0 += cut; ry1 -= cut; }
                    float u0 = rx0 / art.W, u1 = rx1 / art.W, v0 = ry0 / art.H, v1 = ry1 / art.H;
                    ui.DrawImage(art.Tex, cx, cy, cx + cw, cy + ih, cur ? 0xFFFFFFFFu : 0xFFC8C8C8u, u0, v0, u1, v1);
                }
                var icon = MapTex(c.I);
                float side = 68f * k, ix = cx + 8f * k, iy = cy + 8f * k;
                if (icon.Ok)
                {
                    ui.DrawCircle(ix + side / 2f, iy + side / 2f, side * 0.52f, Fade(0xFF000000u, 0.55f), true);
                    ui.DrawImage(icon.Tex, ix, iy, ix + side, iy + side, 0xFFFFFFFFu, 0f, 0f, 1f, 1f);
                }
                ui.DrawRect(cx, cy + ih, cx + cw, cy + MapCardH * k, OverlayColors.Rgba(20, 12, 8, 250), true, 1f, 0f);
                ui.DrawRect(cx, cy, cx + cw, cy + MapCardH * k, cur ? Gold : Rim, false, cur ? MathF.Max(2f, 3f * k) : 1.5f, 5f * k);
            }
        }
        finally { ui.EndScreenDraw(); }

        // Buttons: one see-through button per card, the close X.
        string? pick = null;
        bool close = false;
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 5f * k);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 0f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Favorite map###endlessstrand_maps",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            for (int i = 0; i < cards.Length; i++)
            {
                bool cur = cards[i].Id == maps.Cur;
                if (CardButton(ui, $"###es_map_{i}", CardX(i) * k, CardY(i) * k, MapCardW * k, MapCardH * k, 0u, cur ? 0u : OverlayColors.Rgba(255, 220, 160, 40)) && !cur)
                    pick = cards[i].Id;
            }
            ui.SetCursorPosX(w - (CloseSize + 14f) * k);
            ui.SetCursorPosY(14f * k);
            close = CloseButton(ui, "es_maps_close", k);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(3);
            ui.PopStyleVar(4);
        }

        // Text on top.
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            CardText(ui, x + MapPad * k, y + 16f * k, 40f * k, w - (MapPad * 2f + CloseSize + 20f) * k, Gold, "Favorite Map", 0f);
            CardText(ui, x + MapPad * k, y + 62f * k, 24f * k, w - (MapPad * 2f + CloseSize + 20f) * k, Parch,
                "Your normal Strands open on this map. Champion Strands and Endless keep their own.", 0f);
            float nameH = FitHeight(ui, cards.Select(c => c.N + "   Current"), 30f * k, (MapCardW - 24f) * k);
            for (int i = 0; i < cards.Length; i++)
            {
                var c = cards[i];
                bool cur = c.Id == maps.Cur;
                float cx = x + CardX(i) * k, ny = y + (CardY(i) + imgH) * k + (MapNameH * k - nameH) / 2f;
                CardText(ui, cx + 12f * k, ny, nameH, (MapCardW - 24f) * k, cur ? Gold : Parch, c.N, 0f);
                if (cur) CardText(ui, cx + (MapCardW - 12f) * k, ny, nameH * 0.8f, 140f * k, Green, Lang.On ? Lang.T("Current map") : "Current", 1f);   // v42: "Current" alone is the Prestige branch
            }
        }
        finally { ui.EndScreenDraw(); }

        if (close) { _mapsOpen = false; Log("maps closed"); }
        else if (pick is not null && _mapSend <= 0 && _ctx is { } ctx)
        {
            _mapSend = 1.5f;
            ctx.Net.Send(new MapPickRequest(pick));
            Log($"map pick sent {pick}");
        }
    }

    // v28: the Strand Forge: boosts for the next Strand. One card per boost, three sizes (buttons) each.
    // Layers: panel and cards on the background list, real buttons in a see-through window, art and text on the foreground list.
    const float ForgeW = 1076f, ForgeHead = 150f, ForgeRowH = 96f, ForgeRowGap = 8f, ForgePad = 16f, ForgeFoot = 112f,
        ForgeColX = 432f, ForgeBtnW = 204f, ForgeBtnGap = 8f, ForgeBtnH = 80f;
    static readonly string[] ForgeSizes = ["SMALL", "MEDIUM", "LARGE"];
    float _forgeAge, _meltConfirm, _flashLeft;
    string _flashId = "";
    bool _forgeHeld;
    int _forgeTab;   // 0 Boosts, 1 Pacts, 2 Focus (v36)
    int _focusAsk = -1;   // v36.1: offer waiting for its second click (replaces a Focus with Strands left)
    long _focusAskAt;
    // v37: card thumbnails under each Focus map; hover = a bigger readable card that opens sideways.
    const float ThumbW = 50f, ThumbH = 76f, ThumbGap = 8f, ThumbY = 10f, ThumbX0 = ForgePad + 104f + 250f, BigCardW = 340f;   // v37.1
    // The game's card frame (Art/UIDivinationImages.txt): 439x670, art window 34,62-410,328, stack box centre 73,332, name band y 18-58.
    const string CardFrame = "Art/Textures/Interface/2D/DivinationCards/2DItems/Divination/Images/DivinationCard.dds",
        CardDivider = "Art/Textures/Interface/2D/DivinationCards/2DItems/Divination/Images/3.dds", CardDividerRc = "0,284,257,287";
    ForgeFocusCard? _cardHover;
    float _cardHoverX, _cardHoverY;
    string _cardHoverKey = "";
    long _cardHoverAt;
    readonly Dictionary<string, (OverlayTextureHandle Tex, float W, float H, bool Ok)> _cardArt = new(StringComparer.Ordinal);
    static uint KindColour(string kind) => kind switch
    {
        "unique" => OverlayColors.Rgba(175, 96, 37), "currency" => OverlayColors.Rgba(200, 186, 150), "gem" or "gem_pool" => OverlayColors.Rgba(27, 162, 155),
        "rare" => OverlayColors.Rgba(255, 255, 119), "magic" => OverlayColors.Rgba(136, 136, 255), "card" => OverlayColors.Rgba(14, 186, 255), _ => OverlayColors.Rgba(220, 220, 220),
    };
    static string RewardText(ForgeFocusCard c) => c.R.Length == 0 ? (c.K == "set_pool" ? "A random item" : "?") : c.X > 1 ? $"{c.X}x {c.R}" : c.R;
    (OverlayTextureHandle Tex, float W, float H, bool Ok) CardTex(string path)
    {
        if (path.Length == 0) return default;
        if (_cardArt.TryGetValue(path, out var t)) return t;
        try
        {
            var tex = _ctx!.Game.Overlay.LoadGameTexture(path);
            if (tex.IsValid && _ctx!.Game.Overlay.TryGetTextureSize(tex, out uint tw, out uint th) && tw > 0 && th > 0) t = (tex, (float)tw, (float)th, true);
            else t = (tex, 1f, 1f, tex.IsValid);
        }
        catch { t = default; }
        _cardArt[path] = t;
        if (!t.Ok) Log($"card art missing: {path}");
        return t;
    }
    // Part of a sheet (rc = "x0,y0,x1,y1" in sheet pixels; empty = the whole texture).
    void CardSub(IOverlayDraw ui, string path, string rc, float x0, float y0, float x1, float y1, uint col)
    {
        var t = CardTex(path);
        if (!t.Ok) return;
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        var q = rc.Split(',');
        if (q.Length == 4 && int.TryParse(q[0], out int a0) && int.TryParse(q[1], out int b0) && int.TryParse(q[2], out int a1) && int.TryParse(q[3], out int b1))
        { u0 = a0 / t.W; v0 = b0 / t.H; u1 = a1 / t.W; v1 = b1 / t.H; }
        ui.DrawImage(t.Tex, x0, y0, x1, y1, col, u0, v0, u1, v1);
    }
    // A card face w wide (art behind the frame, as the game draws it); h = w * 670/439.
    void CardFace(IOverlayDraw ui, ForgeFocusCard c, float x0, float y0, float w, float a)
    {
        float sc = w / 439f;
        uint col = Fade(0xFFFFFFFFu, a);
        CardSub(ui, c.A, c.Rc, x0 + 28f * sc, y0 + 58f * sc, x0 + 414f * sc, y0 + 332f * sc, col);
        var fr = CardTex(CardFrame);
        if (fr.Ok) ui.DrawImage(fr.Tex, x0, y0, x0 + w, y0 + 670f * sc, col, 0f, 0f, 439f / fr.W, 670f / fr.H);
    }
    void DrawBigCard(IOverlayDraw ui, ForgeFocusCard c, float ax, float ay, float k) => DrawCardAt(ui, c, ax + 14f * k, Math.Max(8f * k, ay - 120f * k), k, _cardHoverAt);
    void DrawCardAt(IOverlayDraw ui, ForgeFocusCard c, float bx, float by, float k, long at)
    {
        float t = Math.Clamp((Environment.TickCount64 - at) / 150f, 0f, 1f), open = 1f - (1f - t) * (1f - t);
        float cw = BigCardW * k, sc = cw / 439f, ch = 670f * sc;
        float mid = bx + cw / 2f, ow = cw * open;
        ui.DrawRect(mid - ow / 2f - 5f * k, by - 5f * k, mid + ow / 2f + 5f * k, by + ch + 5f * k, 0xB0000000u, true, 1f, 10f * k);
        CardFace(ui, c, mid - ow / 2f, by, ow, 1f);   // opens sideways
        if (t < 1f) return;   // text waits until the card is open
        CardText(ui, mid, by + 22f * sc, 32f * sc, 320f * sc, OverlayColors.Rgba(28, 20, 14), c.N, 0.5f);
        CardText(ui, bx + 73f * sc, by + 318f * sc, 28f * sc, 64f * sc, White, $"{c.S}", 0.5f);
        float yy = by + 368f * sc;
        CardText(ui, mid, yy, 32f * sc, 370f * sc, KindColour(c.K), RewardText(c), 0.5f);
        yy += 40f * sc;
        if (c.E.Length > 0) { CardText(ui, mid, yy, 24f * sc, 370f * sc, Parch, c.E, 0.5f); yy += 30f * sc; }
        if (c.Lock) { CardText(ui, mid, yy, 24f * sc, 370f * sc, Curse, $"Drops from Strand Tier {c.T}", 0.5f); yy += 30f * sc; }
        if (c.F.Length == 0) return;
        float dy = Math.Max(yy + 8f * sc, by + 470f * sc);
        CardSub(ui, CardDivider, CardDividerRc, mid - 128f * sc, dy, mid + 128f * sc, dy + 3f * sc, 0xFFFFFFFFu);
        float top = dy + 14f * sc, room = by + 645f * sc - top, fs = 24f * sc;
        var flav = HelpWrap(ui, c.F, 360f * sc, fs / Math.Max(1f, ui.CalcTextSize("Ag").Y));
        if (flav.Count * fs * 1.2f > room) { fs = Math.Max(14f * sc, room / (flav.Count * 1.2f)); flav = HelpWrap(ui, c.F, 360f * sc, fs / Math.Max(1f, ui.CalcTextSize("Ag").Y)); }
        foreach (var line in flav) { CardText(ui, mid, top, fs, 370f * sc, OverlayColors.Rgba(175, 96, 37), line, 0.5f); top += fs * 1.2f; }
    }
    static readonly string[] ForgeTabs = ["Boosts", "Pacts", "Focus", "Crafting"];
    const float TabY = 70f, TabW = 160f, TabH = 42f, PactStep = 182f, PactH = 174f, PactLineX = 596f, PactSmallX = 944f, PactSmallW = 86f, PactUpX = 1132f, PactUpW = 222f, PactUpH = 46f;
    static float PactLineY(int j) => 34f + j * 66f;
    static float PactUpY(int j) => 10f + j * 54f;
    readonly Dictionary<string, (OverlayTextureHandle Tex, float U, bool Ok)> _art = new(StringComparer.Ordinal);

    static uint BoostColour(string id) => id switch
    {
        "plenty" => OverlayColors.Rgba(255, 200, 80), "riches" => OverlayColors.Rgba(255, 244, 130), "coin" => OverlayColors.Rgba(214, 190, 140),
        "relics" => OverlayColors.Rgba(230, 128, 56), "horde" => OverlayColors.Rgba(140, 160, 255), "elites" => OverlayColors.Rgba(255, 100, 74),
        "jackpot" => OverlayColors.Rgba(120, 222, 130), _ => Gold,
    };

    // v47: Crafting icons drawn at runtime: a medallion and overlays from draw calls, the game's own item art and influence
    // symbols between them, read from the player's client (the mod ships no images). Coordinates are fractions of the box.
    const string InflSheet = "Art/Textures/Interface/2D/2DArt/UIImages/InGame/16.dds";   // Art/UIImages1.txt: *ItemSymbol
    void CraftIcon(IOverlayDraw ui, string key, float x, float y, float side, float a)
    {
        string id = key.StartsWith("es:craft_", StringComparison.Ordinal) ? key[9..] : "";
        if (id.Length == 0) { Art(ui, key, x, y, side, a); return; }
        float X(float f) => x + f * side;
        float Y(float f) => y + f * side;
        float S(float f) => f * side;
        uint white = Fade(0xFFFFFFFFu, a), gold = Fade(Gold, a), dark = Fade(0xFF000000u, a * 0.75f);
        uint acc = CraftColour(id);
        // the medallion: a dark disc lit from the centre in the node's colour, gold rims
        float cx = X(0.5f), cy = Y(0.5f);
        for (int i = 0; i < 6; i++)
        {
            float t = i / 5f;   // 0 = rim, 1 = centre
            uint c = Lerp(OverlayColors.Rgba(13, 8, 5), Lerp(OverlayColors.Rgba(26, 15, 10), acc, 0.42f), t);
            ui.DrawCircle(cx, cy - S(0.03f) * t, S(0.46f) * (1f - 0.62f * t), Fade(c, a), true, 1f, 48);
        }
        ui.DrawCircle(cx, cy, S(0.46f), Fade(Rim, a), false, MathF.Max(1.5f, S(0.035f)), 48);
        ui.DrawCircle(cx, cy, S(0.477f), gold, false, MathF.Max(1f, S(0.012f)), 48);
        ui.DrawCircle(cx, cy, S(0.42f), Fade(Gold, a * 0.5f), false, MathF.Max(1f, S(0.008f)), 48);
        void Stroke(float x0, float y0, float x1, float y1, float w)
        {
            ui.DrawLine(X(x0), Y(y0), X(x1), Y(y1), dark, MathF.Max(1.5f, S(w * 1.8f)));
            ui.DrawLine(X(x0), Y(y0), X(x1), Y(y1), gold, MathF.Max(1f, S(w)));
        }
        void Sheet(string rc, float x0, float y0, float x1, float y1) => CardSub(ui, InflSheet, rc, X(x0), Y(y0), X(x1), Y(y1), white);
        void Tooltip(float x0, float y0, float x1, float y1)   // an item tooltip: dark panel, gold frame, header band
        {
            ui.DrawRect(X(x0), Y(y0), X(x1), Y(y1), Fade(OverlayColors.Rgba(10, 8, 8), a * 0.95f), true, 1f, 0f);
            ui.DrawRect(X(x0), Y(y0), X(x1), Y(y1), Fade(Rim, a), false, MathF.Max(1f, S(0.016f)), 0f);
            ui.DrawRect(X(x0 + 0.016f), Y(y0 + 0.016f), X(x1 - 0.016f), Y(y0 + (y1 - y0) * 0.16f), Fade(Gold, a * 0.35f), true, 1f, 0f);
        }
        void Bar(float x0, float y, float w, uint c, float th) => ui.DrawLine(X(x0), Y(y), X(x0 + w), Y(y), c, MathF.Max(1f, S(th)));
        switch (id)
        {
            case "slot":   // a helmet in the cross hairs
                CardSub(ui, "Art/2DItems/Armours/Helmets/BoneHelm.dds", "", X(0.217f), Y(0.229f), X(0.783f), Y(0.795f), white);
                ui.DrawCircle(cx, cy, S(0.30f), dark, false, MathF.Max(1.5f, S(0.032f)), 48);
                ui.DrawCircle(cx, cy, S(0.30f), gold, false, MathF.Max(1f, S(0.018f)), 48);
                Stroke(0.5f, 0.11f, 0.5f, 0.28f, 0.018f); Stroke(0.5f, 0.72f, 0.5f, 0.89f, 0.018f);
                Stroke(0.11f, 0.5f, 0.28f, 0.5f, 0.018f); Stroke(0.72f, 0.5f, 0.89f, 0.5f, 0.018f);
                break;
            case "tag":    // a mod tooltip with one line picked out and tagged
            {
                Tooltip(0.20f, 0.24f, 0.70f, 0.76f);
                uint blue = Fade(OverlayColors.Rgba(136, 136, 255), a * 0.55f), hi = Fade(OverlayColors.Rgba(168, 190, 255), a);
                ui.DrawRect(X(0.22f), Y(0.405f), X(0.68f), Y(0.49f), Fade(OverlayColors.Rgba(136, 136, 255), a * 0.28f), true, 1f, 0f);
                Bar(0.26f, 0.365f, 0.36f, blue, 0.031f);
                Bar(0.26f, 0.447f, 0.30f, hi, 0.031f);
                Bar(0.26f, 0.535f, 0.38f, blue, 0.031f);
                Bar(0.26f, 0.623f, 0.26f, blue, 0.031f);
                // the tag, pinned to the picked line
                float[] tx = [X(0.62f), X(0.79f), X(0.85f), X(0.79f), X(0.62f)], ty = [Y(0.40f), Y(0.40f), Y(0.447f), Y(0.494f), Y(0.494f)];
                ui.DrawConvexPolyFilled(tx, ty, Fade(OverlayColors.Rgba(51, 61, 148), a));
                for (int i = 0; i < 5; i++) ui.DrawLine(tx[i], ty[i], tx[(i + 1) % 5], ty[(i + 1) % 5], gold, MathF.Max(1f, S(0.014f)));
                ui.DrawCircle(X(0.785f), Y(0.447f), S(0.018f), gold, true, 1f, 12);
                break;
            }
            case "tiers":  // an amulet with three rising tier bars
                CardSub(ui, "Art/2DItems/Amulets/OnyxAmuletAlt.dds", "", X(0.146f), Y(0.246f), X(0.654f), Y(0.754f), white);
                for (int i = 0; i < 3; i++)
                {
                    float x0 = 0.62f + i * 0.075f, h = 0.12f + i * 0.08f;
                    ui.DrawRect(X(x0), Y(0.70f - h), X(x0 + 0.05f), Y(0.70f), Fade(Gold, a * (0.55f + i * 0.2f)), true, 1f, 0f);
                    ui.DrawRect(X(x0), Y(0.70f - h), X(x0 + 0.05f), Y(0.70f), dark, false, MathF.Max(1f, S(0.01f)), 0f);
                }
                Stroke(0.60f, 0.27f, 0.69f, 0.19f, 0.02f); Stroke(0.69f, 0.19f, 0.78f, 0.27f, 0.02f);
                break;
            case "count":  // a mod tooltip gaining one more line, and a +1
            {
                Tooltip(0.18f, 0.22f, 0.64f, 0.80f);
                uint pale = Fade(OverlayColors.Rgba(255, 255, 120), a * 0.6f);
                for (int i = 0; i < 4; i++) Bar(0.24f, 0.394f + i * 0.0754f, i % 2 == 0 ? 0.34f : 0.28f, pale, 0.031f);
                ui.DrawRect(X(0.20f), Y(0.655f), X(0.62f), Y(0.735f), Fade(Gold, a * 0.30f), true, 1f, 0f);
                Bar(0.24f, 0.695f, 0.32f, gold, 0.031f);
                CardText(ui, X(0.80f), Y(0.17f), S(0.27f), S(0.40f), gold, "+1", 0.5f);
                break;
            }
            case "infl":   // Shaper | Elder halves, the conquerors' marks beneath
                Sheet("1126,1791,1147,1834", 0.207f, 0.147f, 0.5f, 0.733f);
                Sheet("1681,1789,1703,1832", 0.5f, 0.147f, 0.793f, 0.733f);
                Sheet("1872,1789,1915,1832", 0.272f, 0.692f, 0.448f, 0.868f);
                Sheet("283,1787,326,1830", 0.412f, 0.692f, 0.588f, 0.868f);
                Sheet("1226,1789,1269,1832", 0.552f, 0.692f, 0.728f, 0.868f);
                ui.DrawLine(cx, Y(0.18f), cx, Y(0.70f), Fade(Gold, a * 0.8f), MathF.Max(1f, S(0.01f)));
                break;
        }
    }
    static uint Lerp(uint c0, uint c1, float t)
    {
        uint Ch(int s) => (uint)Math.Clamp((int)MathF.Round(((c0 >> s) & 0xFF) * (1f - t) + ((c1 >> s) & 0xFF) * t), 0, 255) << s;
        return Ch(0) | Ch(8) | Ch(16) | Ch(24);
    }
    bool Art(IOverlayDraw ui, string path, float x, float y, float side, float a)
    {
        if (path.Length == 0) return false;
        if (!_art.TryGetValue(path, out var t))
        {
            try
            {
                var tex = _ctx!.Game.Overlay.LoadGameTexture(path);
                float u = 1f;
                if (tex.IsValid && _ctx!.Game.Overlay.TryGetTextureSize(tex, out uint tw, out uint th) && th > 0 && tw > th * 1.4f) u = (float)th / tw;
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
    float _offerAge, _pactAskLeft, _pickSend, _monSend;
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
            float tw = ui.CalcTextSize(Lang.T(t)).X * (height / probe);
            if (tw > 0) fit = Math.Min(fit, maxW / tw);
        }
        return height * Math.Clamp(fit, 0.5f, 1f);
    }

    // v40.8: a tab's standing note, right-aligned beside the tabs (up to 3 lines, shrunk to fit the tab row's height).
    static void TabNote(IOverlayDraw ui, float left, float right, float top, float rowH, float px, uint colour, string text)
    {
        float w = right - left;
        if (w <= 0 || text.Length == 0) return;
        var lines = Wrap(ui, text, px, w);
        while (lines.Count * px * 1.12f > rowH + 6f && px > 12f) { px -= 1f; lines = Wrap(ui, text, px, w); }
        float lh = px * 1.12f, y0 = top + (rowH - lh * lines.Count) / 2f;
        for (int i = 0; i < lines.Count; i++) CardText(ui, right, y0 + i * lh, px, w, colour, lines[i], 1f);
    }

    static List<string> Wrap(IOverlayDraw ui, string text, float height, float maxW)
    {
        var lines = new List<string>();
        var probe = ui.CalcTextSize("Ag");
        if (probe.Y <= 0 || text.Length == 0) { if (text.Length > 0) lines.Add(text); return lines; }
        float scale = height / probe.Y;
        string cur = "";
        foreach (var (word, sp) in Lang.Words(Lang.T(text)))   // v42
        {
            string next = cur.Length == 0 ? word : cur + (sp ? " " : "") + word;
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
        float PickCardW = Math.Clamp((dw / k - InvClear - 20f - 2f * PickPad - (cards.Length - 1) * PickGap) / cards.Length, 280f, PickCardMax);   // v31.3: wide enough for one line per bonus; v48: fits left of the inventory
        var slots = pact ? of.Slots ?? [] : [];
        float slotW = PickSlotW;   // v31.4: narrower when the reroll button needs the room
        float e = Math.Clamp(_offerAge / 0.2f, 0f, 1f);
        e = 1f - (1f - e) * (1f - e);
        float W = PickPad * 2f + cards.Length * PickCardW + (cards.Length - 1) * PickGap;
        float CardX(int i) => PickPad + i * (PickCardW + PickGap);
        const float CardTop = PickHead + 14f;
        float TextW = PickCardW - 2f * PickIn - 16f;
        if (pact && of.Reroll is not null) slotW = Math.Clamp((W - 2f * PickPad - PickLaterW - 12f - 270f - 12f - 3f * 8f) / 4f, 80f, PickSlotW);

        // Layout: wrapped lines per card (pixel sizes).
        var boons = new List<string>[cards.Length];
        var curses = new List<string>[cards.Length];
        var notes = new List<string>[cards.Length];
        for (int i = 0; i < cards.Length; i++)
        {
            boons[i] = (cards[i].B ?? NoText).ToList();   // one line each, shrunk to fit if needed
            curses[i] = cards[i].C.Length > 0 ? [.. cards[i].C.Split('\n')] : [];   // v37.4: Greed cards send two curse lines
            notes[i] = (cards[i].Notes ?? NoText).SelectMany(t => Wrap(ui, t, 19f * k, (PickCardW - 2f * PickIn) * k)).ToList();
        }
        // v31.4: one text size for every bonus and curse line in the window (the longest line sets it), so sizes never jump.
        float fit = 1f;
        var probeY = ui.CalcTextSize("Ag").Y;
        if (probeY > 0)
            for (int i = 0; i < cards.Length; i++)
                foreach (var t in boons[i].Concat(curses[i]))
                {
                    float tw = ui.CalcTextSize(Lang.T(t)).X * (21f * k / probeY);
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
        // v48: the window grows when a card's boxes and notes need more room (they ran into each other on long Greed and Pact cards).
        float body = PickBody;
        for (int i = 0; i < cards.Length; i++)
        {
            float end = curses[i].Count > 0 ? CurseTop(i) + CurseH(i) : PickBoonTop + (boons[i].Count > 0 ? BoonH(i) : 0f);
            if (cards[i].Icon.Length > 0) end = MathF.Max(end, PickBoonTop + (boons[i].Count > 0 ? BoonH(i) : 0f) + 26f + 96f + 8f);
            body = MathF.Max(body, 28f + end + 12f + notes[i].Count * PickNoteH + 10f + PickBtnH + PickIn);
        }
        float CardH = body - 28f, H = PickHead + body + PickFoot;
        float w = W * k, h = H * k, x = LeftOfInventory(dw, w, k), y = MathF.Round(Math.Max(8f, (dh - h) / 2f - 40f * k));
        float btnY = CardTop + CardH - PickIn - PickBtnH, footY = PickHead + body + PickFoot - PickBtnH - 14f, hintY = PickHead + body + 12f;
        uint Accent(PickCard c) => c.Cur ? Gold : pact ? PactHue : PickBoonText;

        // Panel and cards.
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * k, y - 5f * k, x + w + 5f * k, y + h + 5f * k, Fade(0xFF000000u, 0.55f * e), true, 1f, 10f * k);
            ui.DrawRect(x, y, x + w, y + h, Fade(OverlayColors.Rgba(16, 10, 8, 246), e), true, 1f, 6f * k);
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * k, y + (3f + b * 9f) * k, x + w - 3f * k, y + (12f + b * 9f) * k, Fade(pact ? OverlayColors.Rgba(80, 50, 120) : OverlayColors.Rgba(122, 62, 24), e * 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x + 3f * k, y + (PickHead + body) * k, x + w - 3f * k, y + h - 3f * k, Fade(OverlayColors.Rgba(28, 20, 16), e * 0.9f), true, 1f, 0f);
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
        bool focusTab = _forgeTab == 2;
        bool craftTab = _forgeTab == 3;   // v43
        var craft = craftTab ? forge.Craft : null;
        if (!craftTab) _craftPick = -1;
        if (!focusTab) _cardHover = null;
        var focus = focusTab ? forge.Focus : null;
        var boosts = pactTab || focusTab || craftTab ? [] : forge.Boosts ?? [];
        var pacts = pactTab ? forge.Pacts ?? [] : [];
        float e = Math.Clamp(_forgeAge / 0.2f, 0f, 1f);
        e = 1f - (1f - e) * (1f - e);
        // v39: the Prestige window's box (PrRect) for every tab: no resize between tabs. Designed at the Pact tab's width and
        // 7 boost rows; k becomes the scale that fits that design in the box, the spare height goes to the body.
        var (x, y, w, h, _) = PrRect(k, ui.State.DisplayWidth, ui.State.DisplayHeight);
        const float DesignW = ForgeW + PactExtraW, DesignBody = 7f * (ForgeRowH + ForgeRowGap);
        k = MathF.Min(w / DesignW, h / (ForgeHead + DesignBody + ForgeFoot));
        float FW = w / k, bodyH = h / k - ForgeHead - ForgeFoot;
        // v39.6: the Boosts tab's 7 rows share the whole body too (bigger text), buttons keep their size.
        float bRowH = (bodyH - 6f * ForgeRowGap) / 7f, bOff = (bRowH - ForgeRowH) / 2f;
        float RowY(int i) => ForgeHead + i * (bRowH + ForgeRowGap);
        float PactY(int i) => ForgeHead + i * PactStep;
        // v39.1: the Focus tab's 5 rows share the whole body; card thumbnails fill their row, buttons keep their size.
        float fRowH = (bodyH - 4f * ForgeRowGap) / 5f, fOff = (fRowH - ForgeRowH) / 2f;
        float FRowY(int i) => ForgeHead + i * (fRowH + ForgeRowGap);
        const float nameH = 42f;   // v39.2: each card has a slot with its name above it
        float tH = fRowH - 10f - nameH - 6f, tW = tH * ThumbW / ThumbH;
        float colX = FW - ForgePad - 16f - 3f * ForgeBtnW - 2f * ForgeBtnGap;   // boost buttons on the right edge
        float BtnX(int j) => colX + j * (ForgeBtnW + ForgeBtnGap);
        // v39.3: card slots split the free width 4 ways (5 if any map shows 5 cards).
        int maxCards = focus is null ? 4 : Math.Clamp(Math.Max(focus.C?.Length ?? 0, (focus.O ?? []).Select(o => o.C?.Length ?? 0).DefaultIfEmpty(0).Max()), 4, 5);
        float slotW = (BtnX(2) - 24f - ThumbX0) / maxCards;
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
                ui.DrawRect(rx, ry, rr, ry + bRowH * k, Fade(on ? OverlayColors.Rgba(44, 34, 22) : OverlayColors.Rgba(29, 20, 15), e * 0.95f), true, 1f, 5f * k);
                ui.DrawRect(rx, ry, rx + 6f * k, ry + bRowH * k, Fade(c, e * (on ? 1f : 0.55f)), true, 1f, 3f * k);
                ui.DrawRect(rx + 18f * k, ry + (12f + bOff) * k, rx + 90f * k, ry + (84f + bOff) * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
            }
            for (int i = 0; i < pacts.Length; i++)
            {
                float ry = y + PactY(i) * k, rx = x + ForgePad * k, rr = x + w - ForgePad * k;
                ui.DrawRect(rx, ry, rr, ry + PactH * k, Fade(OverlayColors.Rgba(33, 22, 17), e * 0.95f), true, 1f, 5f * k);
                ui.DrawRect(rx, ry, rx + 6f * k, ry + PactH * k, Fade(Gold, e * 0.8f), true, 1f, 3f * k);
                ui.DrawRect(rx + 18f * k, ry + 48f * k, rx + 90f * k, ry + 120f * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
                ui.DrawLine(x + (PactLineX - 14f) * k, ry + 14f * k, x + (PactLineX - 14f) * k, ry + (PactH - 14f) * k, Fade(Rim, e * 0.4f), 1f);
            }
            if (focus is not null)
                for (int i = 0; i < 5; i++)
                {
                    float ry = y + FRowY(i) * k, rx = x + ForgePad * k, rr = x + w - ForgePad * k;
                    bool cur = i == 0 && focus.M.Length > 0;
                    ui.DrawRect(rx, ry, rr, ry + fRowH * k, Fade(cur ? OverlayColors.Rgba(44, 34, 22) : OverlayColors.Rgba(29, 20, 15), e * 0.95f), true, 1f, 5f * k);
                    ui.DrawRect(rx, ry, rx + 6f * k, ry + fRowH * k, Fade(i == 0 ? Green : i < 4 ? Boon : Gold, e * (i == 0 && !cur ? 0.35f : 0.75f)), true, 1f, 3f * k);
                    if (i < 4) ui.DrawRect(rx + 18f * k, ry + (12f + fOff) * k, rx + 90f * k, ry + (84f + fOff) * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
                }
            if (craft is not null) CraftBg(ui, craft, x, y, k, e, FW, bodyH);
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
                    if (Hit($"###es_fb_{bo.Id}_{j}", BtnX(j), RowY(i) + (bRowH - ForgeBtnH) / 2f, ForgeBtnW, ForgeBtnH, o.On,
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
            if (tab != _forgeTab) { _forgeTab = tab; _focusAsk = -1; _removeAsk = ""; _meltConfirm = 0f; Log($"forge tab {ForgeTabs[tab]}"); }
            if (craft is not null) CraftButtons(ui, craft, k, FW, bodyH, busy, ref act, ref hint);
            if (focus is not null)
            {
                var fo = focus.O ?? [];
                if (_focusAsk >= 0 && Environment.TickCount64 - _focusAskAt > 4000) _focusAsk = -1;
                for (int i = 0; i < fo.Length && i < 3; i++)
                {
                    bool replaces = focus.M.Length > 0 && focus.L > 0 && focus.M != fo[i].M, asking = _focusAsk == i;
                    string tip = !fo[i].On ? $"Needs {focus.Cost} Fuel. Your stash has {forge.Fuel:N0}"
                        : asking ? $"Click again: {fo[i].M} replaces {focus.M} ({focus.L} Strand{(focus.L == 1 ? "" : "s")} left) for {focus.Cost} Fuel"
                        : replaces ? $"Pay {focus.Cost} Fuel: Focus {fo[i].M} for your next {focus.N} Strands. Replaces {focus.M} (click twice)."
                        : $"Pay {focus.Cost} Fuel: Focus {fo[i].M} for your next {focus.N} Strands.";
                    if (Hit($"###es_ff_{i}", BtnX(2), FRowY(i + 1) + (fRowH - ForgeBtnH) / 2f, ForgeBtnW, ForgeBtnH, fo[i].On, asking ? Btn : fo[i].On ? live : dead,
                            asking ? Gold : fo[i].On ? Rim : OverlayColors.Rgba(62, 50, 42), tip))
                    {
                        if (replaces && !asking) { _focusAsk = i; _focusAskAt = Environment.TickCount64; Log($"forge focus:{i} asks to confirm"); }
                        else { act = $"focus:{i}:{focus.Rev}"; _focusAsk = -1; }
                    }
                }
                if (Hit("###es_ff_roll", BtnX(2), FRowY(4) + (fRowH - ForgeBtnH) / 2f, ForgeBtnW, ForgeBtnH, focus.Roll, focus.Roll ? live : dead, focus.Roll ? Rim : OverlayColors.Rgba(62, 50, 42),
                        focus.Roll ? $"Pay {focus.Rc} Fuel: three new maps" : $"Needs {focus.Rc} Fuel. Your stash has {forge.Fuel:N0}"))
                    act = $"focusroll:{focus.Rev}";
                string repTip = $"Repeat: when your Focus runs out, it renews on the same map\nfor {focus.N} more Strands and takes {focus.Cost} Fuel from your stash.\nNo Fuel in the stash: the Focus just ends.";
                ui.PushStyleColor(OverlayStyleColor.Border, focus.Rep ? Green : Rim);
                bool repHit = CardButton(ui, "###es_ff_rep", (BtnX(2) + 14f) * k, (FRowY(0) + 26f + fOff) * k, 44f * k, 44f * k, focus.Rep ? have : live, liveHover);
                ui.PopStyleColor(1);
                if (ui.IsItemHovered())
                {
                    hint = "Repeat: renews the same Focus when it runs out, paid from your stash";
                    ui.PushStyleVar(OverlayStyleVar.WindowPadding, 10f, 8f);
                    ui.BeginItemTooltip();
                    ui.Text(Lang.T(repTip));
                    ui.EndTooltip();
                    ui.PopStyleVar(1);
                }
                if (repHit && !busy) act = $"focusrepeat:{(focus.Rep ? 0 : 1)}:{focus.Rev}";
                // v37: invisible hover spots over the card thumbnails.
                ForgeFocusCard? hov = null; string hkey = ""; float hx = 0f, hy = 0f;
                void Spots(ForgeFocusCard[]? cs, int row)
                {
                    cs ??= [];
                    for (int j = 0; j < cs.Length && j < 5; j++)
                    {
                        float sx = ThumbX0 + j * slotW + (slotW - tW) / 2f, sy = FRowY(row) + 10f + nameH;
                        ui.PushStyleColor(OverlayStyleColor.Border, 0u);
                        CardButton(ui, $"###es_fc_{row}_{j}", sx * k, sy * k, tW * k, tH * k, 0u, 0u);
                        ui.PopStyleColor(1);
                        if (ui.IsItemHovered()) { hov = cs[j]; hkey = $"{row}_{j}_{cs[j].N}"; hx = x + (sx + tW) * k; hy = y + sy * k; hint = $"{cs[j].N}: {RewardText(cs[j])}"; }
                    }
                }
                if (focus.M.Length > 0) Spots(focus.C, 0);
                for (int i = 0; i < fo.Length && i < 3; i++) Spots(fo[i].C, i + 1);
                if (hov is null) { _cardHover = null; _cardHoverKey = ""; }
                else
                {
                    if (hkey != _cardHoverKey) { _cardHoverKey = hkey; _cardHoverAt = Environment.TickCount64; }
                    _cardHover = hov; _cardHoverX = hx; _cardHoverY = hy;
                }
            }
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

        // Frame, art, text (Fontin when it loaded, like the Prestige window).
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        bool font = PrF.IsValid;
        if (font) ui.PushFont(PrF, 32f);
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
            if (!pactTab && !focusTab && !craftTab) for (int j = 0; j < 3; j++) CardText(ui, x + (BtnX(j) + ForgeBtnW / 2f) * k, y + 122f * k, 22f * k, ForgeBtnW * k, Fade(Dim, e), ForgeSizes[j], 0.5f);   // v40.9: under the tab row
            if (pactTab && pacts.Length == 0)
                CardText(ui, mid, y + (ForgeHead + bodyH / 2f - 20f) * k, 30f * k, w - 200f * k, Fade(Parch, e), "No Pacts yet. You pick one at every 5th Depth.", 0.5f);
            if (focusTab && focus is null)
                CardText(ui, mid, y + (ForgeHead + bodyH / 2f - 20f) * k, 30f * k, w - 200f * k, Fade(Parch, e), "Focus is off.", 0.5f);
            if (craftTab && craft is null)
                CardText(ui, mid, y + (ForgeHead + bodyH / 2f - 20f) * k, 30f * k, w - 200f * k, Fade(Parch, e), "Crafting is off.", 0.5f);
            if (craft is not null) CraftText(ui, craft, x, y, k, e, FW, bodyH);
            if (focus is not null)
            {
                const string CardArt = "Art/2DItems/Divination/InventoryIcon.dds";
                float rx = x + ForgePad * k, tx = rx + 104f * k, tw = (BtnX(2) - ForgePad - 104f - 14f) * k;
                float r0 = y + FRowY(0) * k;
                bool has = focus.M.Length > 0;
                float tn = (ThumbX0 - ForgePad - 104f - 12f) * k;   // title width beside the cards
                void Thumbs(ForgeFocusCard[]? cs, float rowY)
                {
                    cs ??= [];
                    for (int j = 0; j < cs.Length && j < 5; j++)
                    {
                        var cd = cs[j];
                        float x0 = x + (ThumbX0 + j * slotW + (slotW - tW) / 2f) * k, y0 = rowY + (10f + nameH) * k, tw0 = tW * k, th0 = tH * k;
                        bool hot = ReferenceEquals(_cardHover, cd);
                        ui.DrawRect(x0 - 1f, y0 - 1f, x0 + tw0 + 1f, y0 + th0 + 1f, Fade(0xFF000000u, e), true, 1f, 3f * k);
                        CardFace(ui, cd, x0, y0, tw0, e * (cd.Lock ? 0.4f : 1f));
                        // v39.2: the card's name above it: one line at 18, or two lines at 15 when it doesn't fit.
                        float ncx = x + (ThumbX0 + j * slotW + slotW / 2f) * k, nw = (slotW - 10f) * k;
                        uint nc = Fade(cd.Lock ? Dim : White, e);
                        // v39.4: the layout is measured for the first 6 frames, keeping the one with the most lines, then frozen:
                        // a name right at the edge measured a hair differently each frame and flipped between 1 and 2 lines.
                        float p1 = MathF.Round(22f * k), p2 = MathF.Round(19f * k);
                        string key = $"{cd.N}|{(int)nw}|{p1}";
                        _nameFit.TryGetValue(key, out var fit);
                        if (fit.N < 6)
                        {
                            List<(string T, float P, float W)> got;
                            string nt = Lang.T(cd.N);
                            float w1 = NameW(ui, p1, nt);
                            if (w1 <= nw * 0.97f) got = [(nt, p1, w1)];
                            else
                            {
                                var nl = NameWrap(ui, p2, nw * 0.97f, nt);
                                if (nl.Count > 2) nl = [nl[0], string.Join(Lang.Cjk ? "" : " ", nl.Skip(1))];
                                got = nl.Select(t => { float wt = NameW(ui, p2, t), pt = wt > nw ? MathF.Floor(p2 * nw / wt) : p2; return (t, pt, wt > nw ? wt * pt / p2 : wt); }).ToList();   // a single long word: shrink just that line
                            }
                            fit = (fit.L is null || got.Count >= fit.L.Count ? got : fit.L, fit.N + 1);
                            _nameFit[key] = fit;
                        }
                        if (fit.L!.Count == 1) NameLine(ui, ncx, rowY + (10f + (nameH - 22f) / 2f) * k, fit.L[0].P, nc, fit.L[0].T, fit.L[0].W);
                        else for (int l = 0; l < fit.L.Count; l++) NameLine(ui, ncx, rowY + (8f + l * 21f) * k, fit.L[l].P, nc, fit.L[l].T, fit.L[l].W);
                        ui.DrawRect(x0, y0, x0 + tw0, y0 + th0, Fade(hot ? White : KindColour(cd.K), e * (cd.Lock ? 0.5f : 0.9f)), false, hot ? MathF.Max(1.5f, 2.5f * k) : 1f, 3f * k);
                        if (cd.Lock) CardText(ui, x0 + tw0 / 2f, y0 + th0 - 24f * k, 18f * k, tw0, Fade(Curse, e), $"T{cd.T}", 0.5f);
                    }
                }
                Art(ui, CardArt, rx + 22f * k, r0 + (16f + fOff) * k, 64f * k, e * (has ? 1f : 0.5f));
                CardText(ui, tx, r0 + (7f + fOff) * k, 32f * k, has ? tn : tw, Fade(has ? Green : Dim, e), has ? $"Focus: {focus.M}" : "No Focus", 0f);
                if (has) Thumbs(focus.C, r0);
                else CardText(ui, tx, r0 + (41f + fOff) * k, 21f * k, tw, Fade(Parch, e), $"Pick a map below: your next {focus.N} Strands drop its divination cards, +{focus.Pct}% card chance.", 0f);
                string left = focus.L > 0 ? $"{focus.L} Strand{(focus.L == 1 ? "" : "s")} left{(focus.Here ? " after this one" : "")}"
                    : focus.Rep ? $"Used up: renews next Strand for {focus.Cost} Fuel" : "Used up: ends next Strand";
                if (has) { CardText(ui, tx, r0 + (44f + fOff) * k, 22f * k, tn, Fade(Parch, e * 0.95f), left, 0f); CardText(ui, tx, r0 + (70f + fOff) * k, 18f * k, tn, Fade(Dim, e), $"+{focus.Pct}% cards. Death costs 1.", 0f); }
                else CardText(ui, tx, r0 + (66f + fOff) * k, 20f * k, tw, Fade(Dim, e * 0.9f), "Death in a Focused Strand costs 1 of its Strands.", 0f);
                float bx = x + (BtnX(2) + 14f) * k, by = r0 + (26f + fOff) * k;
                if (focus.Rep)
                {
                    ui.DrawLine(bx + 10f * k, by + 23f * k, bx + 19f * k, by + 33f * k, Fade(Green, e), MathF.Max(2f, 4f * k));
                    ui.DrawLine(bx + 19f * k, by + 33f * k, bx + 35f * k, by + 11f * k, Fade(Green, e), MathF.Max(2f, 4f * k));
                }
                CardText(ui, bx + 58f * k, by + 8f * k, 28f * k, 130f * k, Fade(focus.Rep ? Green : White, e), "Repeat?", 0f);
                var fo = focus.O ?? [];
                for (int i = 0; i < fo.Length && i < 3; i++)
                {
                    var o = fo[i];
                    float ry = y + FRowY(i + 1) * k;
                    Art(ui, CardArt, rx + 22f * k, ry + (16f + fOff) * k, 64f * k, e);
                    CardText(ui, tx, ry + (27f + fOff) * k, 38f * k, tn, Fade(Gold, e), o.M, 0f);
                    Thumbs(o.C, ry);
                    float cx = x + (BtnX(2) + ForgeBtnW / 2f) * k, cy = ry + (fRowH - ForgeBtnH) / 2f * k;
                    CardText(ui, cx, cy + 9f * k, 28f * k, (ForgeBtnW - 20f) * k, Fade(_focusAsk == i ? Gold : o.On ? White : Dim, e), _focusAsk == i ? "Sure?" : "Focus", 0.5f);
                    CardText(ui, cx, cy + 46f * k, 22f * k, (ForgeBtnW - 20f) * k, Fade(o.On ? Parch : Curse, e), $"{focus.Cost} Fuel", 0.5f);
                }
                float r4 = y + FRowY(4) * k;
                CardText(ui, tx, r4 + (22f + fOff) * k, 22f * k, tw, Fade(Parch, e), $"Each map lists the cards your next Strand can drop (Tier {focus.Tier}).", 0f);
                CardText(ui, tx, r4 + (52f + fOff) * k, 20f * k, tw, Fade(Dim, e), "Higher Tiers unlock more of a map's cards.", 0f);
                float qx = x + (BtnX(2) + ForgeBtnW / 2f) * k, qy = r4 + (fRowH - ForgeBtnH) / 2f * k;
                CardText(ui, qx, qy + 9f * k, 28f * k, (ForgeBtnW - 20f) * k, Fade(focus.Roll ? White : Dim, e), "New maps", 0.5f);
                CardText(ui, qx, qy + 46f * k, 22f * k, (ForgeBtnW - 20f) * k, Fade(focus.Roll ? Parch : Curse, e), $"{focus.Rc} Fuel", 0.5f);
            }
            for (int i = 0; i < pacts.Length; i++)
            {
                var p = pacts[i];
                float ry = y + PactY(i) * k, rx = x + ForgePad * k, tx = rx + 104f * k, tw = (PactLineX - 14f - ForgePad - 104f - 8f) * k;
                if (i == 0)   // v31.5: one text size per kind of line across the tab (the longest sets it)
                {
                    _pfF = FitHeight(ui, pacts.Select(q => q.F), 25f * k, tw);
                    _pfD = FitHeight(ui, pacts.Select(q => Cap(q.D)), 23f * k, tw);
                    _pfB = FitHeight(ui, pacts.SelectMany(q => (q.R ?? []).Take(2).Select(r => r.T)), 24f * k, (PactSmallX - PactLineX - 12f) * k);
                }
                Art(ui, p.I, rx + 22f * k, ry + 52f * k, 64f * k, e);
                ui.DrawRect(rx + 18f * k, ry + 48f * k, rx + 90f * k, ry + 120f * k, Fade(Gold, e * 0.6f), false, 1.5f, 5f * k);
                CardText(ui, tx, ry + 38f * k, 34f * k, tw, Fade(Gold, e), $"{p.N} {p.T}", 0f);
                CardText(ui, tx, ry + 80f * k, _pfF, tw, Fade(Parch, e), p.F, 0f);
                CardText(ui, tx, ry + 107f * k, _pfD, tw, Fade(Curse, e), Cap(p.D), 0f);
                bool askingT = _removeAsk == p.N;
                CardText(ui, x + (ForgePad + 104f + RemoveW / 2f) * k, ry + (RemoveY + 5f) * k, 22f * k, (RemoveW - 14f) * k,
                    Fade(askingT ? Gold : OverlayColors.Rgba(255, 150, 120), e), askingT ? "Sure? Click again" : $"Remove: {RemoveCost(p.T)} Fuel", 0.5f);
                var rows = p.R ?? [];
                CardText(ui, x + PactLineX * k, ry + 8f * k, 20f * k, 200f * k, Fade(Dim, e), "BONUSES", 0f);
                for (int j = 0; j < rows.Length && j < 2; j++)
                {
                    CardText(ui, x + PactLineX * k, ry + (PactLineY(j) + 15f) * k, _pfB, (PactSmallX - PactLineX - 12f) * k, Fade(Boon, e), rows[j].T, 0f);
                    var bs = rows[j].O ?? [];
                    for (int n = 0; n < bs.Length && n < 2; n++)
                    {
                        float bx = x + (PactSmallX + n * (PactSmallW + 6f) + PactSmallW / 2f) * k, by = ry + PactLineY(j) * k;
                        CardText(ui, bx, by + 6f * k, 23f * k, (PactSmallW - 12f) * k, Fade(bs[n].On ? White : Dim, e), bs[n].L, 0.5f);
                        CardText(ui, bx, by + 30f * k, 19f * k, (PactSmallW - 10f) * k, Fade(bs[n].On ? Gold : Curse, e * 0.9f), bs[n].S, 0.5f);
                    }
                }
                var ups = p.O ?? [];
                for (int j = 0; j < ups.Length && j < 3; j++)
                {
                    float bx = x + PactUpX * k, by = ry + PactUpY(j) * k;
                    CardText(ui, bx + 12f * k, by + 11f * k, 24f * k, 118f * k, Fade(ups[j].X ? Green : ups[j].On ? White : Dim, e), ups[j].L, 0f);
                    CardText(ui, bx + (PactUpW - 10f) * k, by + 12f * k, 21f * k, 104f * k, Fade(ups[j].X ? Green : ups[j].On ? Gold : Dim, e), ups[j].S, 1f);
                }
            }

            for (int i = 0; i < boosts.Length; i++)
            {
                var bo = boosts[i];
                uint c = BoostColour(bo.Id);
                bool on = bo.T > 0;
                float ry = y + RowY(i) * k, rx = x + ForgePad * k, tx = rx + 104f * k, tw = (colX - ForgePad - 104f - 10f) * k;
                Art(ui, bo.I, rx + 22f * k, ry + (16f + bOff) * k, 64f * k, e * (on ? 1f : 0.85f));
                ui.DrawRect(rx + 18f * k, ry + (12f + bOff) * k, rx + 90f * k, ry + (84f + bOff) * k, Fade(c, e * (on ? 0.9f : 0.3f)), false, 1.5f, 5f * k);
                CardText(ui, tx, ry + 6f * k, 34f * k, tw, Fade(c, e), bo.N, 0f);
                CardText(ui, tx, ry + 44f * k, 24f * k, tw, Fade(on ? Green : Parch, e * (on ? 1f : 0.8f)), on ? bo.S : bo.D, 0f);
                CardText(ui, tx, ry + 73f * k, 22f * k, tw, Fade(Curse, e * (on ? 1f : 0.75f)), Cap(bo.W), 0f);   // what the monsters get

                var opts = bo.O ?? [];
                for (int j = 0; j < opts.Length && j < 3; j++)
                {
                    var o = opts[j];
                    bool mine = bo.T == j + 1;
                    float bx = x + BtnX(j) * k, by = ry + (bRowH - ForgeBtnH) / 2f * k, bw = ForgeBtnW * k, dim = o.On || mine ? 1f : 0.5f;
                    CardText(ui, bx + bw / 2f, by + 9f * k, 28f * k, bw - 20f * k, Fade(mine ? Green : o.On ? White : Dim, e), mine ? $"+{bo.V}{bo.U}" : o.R, 0.5f);
                    if (o.Done) { CardText(ui, bx + bw / 2f, by + 46f * k, 23f * k, bw - 20f * k, Fade(mine ? Green : Dim, e), mine ? "Best roll" : "Beaten", 0.5f); continue; }
                    // icon, cost; what you have on the right.
                    Art(ui, o.A, bx + 14f * k, by + 41f * k, 34f * k, e * dim);
                    CardText(ui, bx + 53f * k, by + 46f * k, 24f * k, 60f * k, Fade(o.H >= o.C ? Parch : Curse, e), $"x{o.C}", 0f);
                    CardText(ui, bx + bw - 12f * k, by + 48f * k, 20f * k, 92f * k, Fade(o.H >= o.C ? Dim : Curse, e * 0.9f), $"{o.H:N0} held", 1f);
                }
                if (_flashId == bo.Id && _flashLeft > 0)   // just bought
                    ui.DrawRect(rx - 2f * k, ry - 2f * k, x + w - (ForgePad - 2f) * k, ry + (bRowH + 2f) * k, Fade(Green, e * Math.Clamp(_flashLeft, 0f, 1f)), false, MathF.Max(2f, 4f * k), 6f * k);
            }

            // Footer: the hint line, Fuel, its three buttons.
            float hy = y + (ForgeHead + bodyH) * k;
            bool fresh = _message.Length > 0 && (hint.Length == 0 || _messageLeft > MessageSeconds - 3);   // a result shows over the hover text for 3 s
            string line = busy ? "Working..." : fresh ? _message : hint;   // v40.8: hover text and results only
            if (line.Length > 0) CardText(ui, mid, hy + 2f * k, 22f * k, w - 40f * k, Fade(busy ? White : fresh ? Gold : White, e), line, 0.5f);
            string note = craftTab ? "Shapes the Strand's non-unique gear drops. Kept through Prestige." : focusTab ? "A Focus swaps your Strands' divination cards for one map's. Buying again replaces it." : pactTab ? "Upgrades last until you retire. Each one costs more the next time." : "Boosts last one Strand, and so do the monster buffs. Buying again rerolls it, up or down.";   // v40.8: stays right of the tabs
            TabNote(ui, x + (ForgePad + ForgeTabs.Length * (TabW + 8f) + 16f) * k, x + (FW - ForgePad) * k, y + TabY * k, TabH * k, 22f * k, Fade(Dim, e), note);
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
            if (focusTab && _cardHover is { } hc) DrawBigCard(ui, hc, _cardHoverX, _cardHoverY, k);   // v37: on top of the window
        }
        finally { if (font) ui.PopFont(); ui.EndScreenDraw(); }

        if (close) { OpenOnly(); Log("forge window closed"); }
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


    // v43: the Crafting tab (server EndlessStrand.Crafting.cs): target filters on top, upgrade cards below. A filter box
    // opens its list in the cards' place (no popups: the foreground list would draw over them). Fixed boxes and text sizes.
    // v44: a 5th filter box (Influence) and a 5th node: cards are 2 x 3 and compact (button 60 tall).
    int _craftPick = -1;   // -1 the cards, 0 the slot list, 1-3 a tag list, 4 the influence list
    const float CraftLabelY = 10f, CraftBoxY = 40f, CraftBoxH = 62f, CraftTop = 122f, CraftGap = 12f, CraftOptH = 56f, CraftOptGap = 10f, CraftBtnH = 60f;
    const int CraftCols = 4, CraftBoxes = 5, CraftRows = 3;
    static uint CraftColour(string id) => id switch
    {
        "slot" => OverlayColors.Rgba(255, 200, 80), "tag" => OverlayColors.Rgba(140, 160, 255), "tiers" => OverlayColors.Rgba(230, 128, 56),
        "count" => OverlayColors.Rgba(255, 244, 130), "infl" => OverlayColors.Rgba(190, 120, 255), _ => Gold,
    };
    static (float X, float Y, float W, float H) CraftBox(int i, float FW)
    {
        float bw = (FW - 2f * ForgePad - (CraftBoxes - 1) * CraftGap) / CraftBoxes;
        return (ForgePad + i * (bw + CraftGap), ForgeHead + CraftBoxY, bw, CraftBoxH);
    }
    static (float X, float Y, float W, float H) CraftCard(int i, float FW, float bodyH)
    {
        float cw = (FW - 2f * ForgePad - CraftGap) / 2f, ch = (bodyH - CraftTop - (CraftRows - 1) * CraftGap) / CraftRows;
        return (ForgePad + (i % 2) * (cw + CraftGap), ForgeHead + CraftTop + (i / 2) * (ch + CraftGap), cw, ch);
    }
    static (float X, float Y, float W, float H) CraftOpt(int j, float FW)
    {
        float bw = (FW - 2f * ForgePad - (CraftCols - 1) * CraftOptGap) / CraftCols;
        return (ForgePad + (j % CraftCols) * (bw + CraftOptGap), ForgeHead + CraftTop + (j / CraftCols) * (CraftOptH + CraftOptGap), bw, CraftOptH);
    }
    // The list a filter box opens: "Any" first, then the names (value -1, 0, 1 ...).
    static string[] CraftOptions(ForgeCraft c, int pick) => ["Any", .. (pick == 0 ? c.Slots ?? [] : pick == 4 ? c.Infs ?? [] : c.Tags ?? [])];
    static int CraftLock(ForgeCraft c, int tagSlot) => c.Lk is { } lk && tagSlot < lk.Length ? lk[tagSlot] : tagSlot * 2 + 1;
    static bool CraftOpen(ForgeCraft c, int box) => box == 0 || (box == 4 ? c.Iu : box <= c.U);
    static int CraftValue(ForgeCraft c, int box) => box == 0 ? c.S : box == 4 ? c.Inf : box - 1 < (c.T ?? []).Length ? c.T![box - 1] : -1;
    static int CraftCost(ForgeCraft c, int box) => box == 0 ? c.Rs : box == 4 ? c.Ri : c.Rt;
    static bool CraftTaken(ForgeCraft c, int box, int v) => box is >= 1 and <= 3 && v >= 0 && (c.T ?? []).Where((tv, ti) => ti != box - 1).Contains(v);
    static string CraftAct(int box, int v) => box == 0 ? $"craftslot:{v}" : box == 4 ? $"crafttag:inf:{v}" : $"crafttag:{box - 1}:{v}";

    void CraftBg(IOverlayDraw ui, ForgeCraft c, float x, float y, float k, float e, float FW, float bodyH)
    {
        ui.DrawRect(x + ForgePad * k, y + ForgeHead * k, x + (FW - ForgePad) * k, y + (ForgeHead + CraftTop - CraftGap) * k, Fade(OverlayColors.Rgba(29, 20, 15), e * 0.95f), true, 1f, 5f * k);
        if (_craftPick >= 0) return;
        var nodes = c.N ?? [];
        for (int i = 0; i < nodes.Length && i < 2 * CraftRows; i++)
        {
            var (cx, cy, cw, ch) = CraftCard(i, FW, bodyH);
            var n = nodes[i];
            bool on = n.R > 0;
            float rx = x + cx * k, ry = y + cy * k;
            ui.DrawRect(rx, ry, rx + cw * k, ry + ch * k, Fade(on ? OverlayColors.Rgba(44, 34, 22) : OverlayColors.Rgba(29, 20, 15), e * 0.95f), true, 1f, 5f * k);
            ui.DrawRect(rx, ry, rx + 6f * k, ry + ch * k, Fade(CraftColour(n.Id), e * (on ? 1f : 0.55f)), true, 1f, 3f * k);
            ui.DrawRect(rx + 16f * k, ry + 12f * k, rx + 84f * k, ry + 80f * k, Fade(0xFF000000u, e * 0.5f), true, 1f, 5f * k);
        }
    }

    void CraftButtons(IOverlayDraw ui, ForgeCraft c, float k, float FW, float bodyH, bool busy, ref string? act, ref string hint)
    {
        uint dead = OverlayColors.Rgba(24, 19, 17, 235), live = OverlayColors.Rgba(58, 38, 22, 240), liveHover = OverlayColors.Rgba(104, 66, 30, 250),
            have = OverlayColors.Rgba(34, 58, 36, 240), off = OverlayColors.Rgba(62, 50, 42);
        for (int i = 0; i < CraftBoxes; i++)
        {
            var (bx, by, bw, bh) = CraftBox(i, FW);
            bool open = CraftOpen(c, i), picking = _craftPick == i;
            ui.PushStyleColor(OverlayStyleColor.Border, picking ? Gold : open ? Rim : off);
            bool hit = CardButton(ui, $"###es_fc_box{i}", bx * k, by * k, bw * k, bh * k, picking ? have : open ? live : dead, open ? liveHover : dead);
            ui.PopStyleColor(1);
            if (ui.IsItemHovered())
                hint = !open ? (i == 4 ? "Influence opens at Influenced Bases rank 1" : $"Tag {i} opens at Tag Focus rank {CraftLock(c, i - 1)}")
                    : picking ? "Click again to close the list"
                    : i == 0 ? "Pick the equipment slot Equip Slot Focus aims for"
                    : i == 4 ? $"Pick the influence Influenced Bases gives (Any: random), item level {c.Iml}+"
                    : $"Pick tag {i}: the kind of mod Tag Focus aims for";
            if (hit && open && !busy) { _craftPick = picking ? -1 : i; Log($"forge craft list {_craftPick}"); }
        }
        if (_craftPick >= 0)
        {
            var opts = CraftOptions(c, _craftPick);
            int cur = CraftValue(c, _craftPick), cost = CraftCost(c, _craftPick);
            for (int j = 0; j < opts.Length; j++)
            {
                int v = j - 1;
                bool taken = CraftTaken(c, _craftPick, v), mine = v == cur;
                bool broke = v >= 0 && !mine && c.Rh < cost;
                var (ox, oy, ow, oh) = CraftOpt(j, FW);
                ui.PushStyleColor(OverlayStyleColor.Border, mine ? Green : taken ? off : Rim);
                bool hit = CardButton(ui, $"###es_fc_opt{j}", ox * k, oy * k, ow * k, oh * k, mine ? have : taken ? dead : live, taken ? dead : liveHover);
                ui.PopStyleColor(1);
                if (ui.IsItemHovered()) hint = taken ? $"{opts[j]} is already one of your tags" : mine ? $"{opts[j]} is your pick" : v < 0 ? "Any: no target"
                    : broke ? $"Needs {cost} Chaos Orb to change a target" : $"Target {opts[j]}: {cost} Chaos Orb";
                if (hit && !taken && !mine && !broke && !busy)
                {
                    act = CraftAct(_craftPick, v);
                    _craftPick = -1;
                }
            }
            return;
        }
        var nodes = c.N ?? [];
        for (int i = 0; i < nodes.Length && i < 2 * CraftRows; i++)
        {
            var n = nodes[i];
            var (cx, cy, cw, ch) = CraftCard(i, FW, bodyH);
            bool maxed = n.R >= n.Max;
            float ux = cx + cw - 16f - ForgeBtnW, uy = cy + ch - 14f - CraftBtnH;
            ui.PushStyleColor(OverlayStyleColor.Border, maxed ? Green : n.On ? Rim : off);
            bool hit = CardButton(ui, $"###es_fc_up{i}", ux * k, uy * k, ForgeBtnW * k, CraftBtnH * k, maxed ? have : n.On ? live : dead, n.On ? liveHover : maxed ? have : dead);
            ui.PopStyleColor(1);
            if (ui.IsItemHovered()) hint = maxed ? $"{n.Nm} is maxed" : n.On ? $"Click to buy rank {n.R + 1}" : $"Not enough currency in your stash for rank {n.R + 1}";
            if (hit && n.On && !busy) act = $"craft:{n.Id}";
        }
    }

    void CraftText(IOverlayDraw ui, ForgeCraft c, float x, float y, float k, float e, float FW, float bodyH)
    {
        for (int i = 0; i < CraftBoxes; i++)
        {
            var (bx, by, bw, bh) = CraftBox(i, FW);
            bool open = CraftOpen(c, i), picking = _craftPick == i;
            string label = i == 0 ? "Equip slot" : i == 4 ? "Influence" : $"Tag {i}";
            CardText(ui, x + (bx + 6f) * k, y + (ForgeHead + CraftLabelY + 2f) * k, 20f * k, (bw - 12f) * k, Fade(i == 0 ? Gold : Dim, e), label, 0f);
            int v = CraftValue(c, i);
            string[] names = i == 0 ? c.Slots ?? [] : i == 4 ? c.Infs ?? [] : c.Tags ?? [];
            string val = !open ? "Locked" : v >= 0 && v < names.Length ? names[v] : i == 0 ? "Any slot" : "Any";
            uint col = !open ? Dim : picking ? Gold : v >= 0 ? Green : Parch;
            CardText(ui, x + (bx + 14f) * k, y + (by + (bh - 24f) / 2f) * k, 24f * k, (bw - (open ? 50f : 100f)) * k, Fade(col, e), val, 0f);
            if (!open) { CardText(ui, x + (bx + bw - 12f) * k, y + (by + (bh - 18f) / 2f) * k, 18f * k, 80f * k, Fade(Curse, e * 0.9f), $"Rank {(i == 4 ? 1 : CraftLock(c, i - 1))}", 1f); continue; }
            float ax = x + (bx + bw - 24f) * k, ay = y + (by + bh / 2f) * k;   // a little arrow: down when closed, up when open
            if (picking) ui.DrawTriangle(ax - 8f * k, ay + 5f * k, ax, ay - 5f * k, ax + 8f * k, ay + 5f * k, Fade(Gold, e), true);
            else ui.DrawTriangle(ax - 8f * k, ay - 5f * k, ax + 8f * k, ay - 5f * k, ax, ay + 5f * k, Fade(Parch, e), true);
        }
        if (_craftPick >= 0)
        {
            var opts = CraftOptions(c, _craftPick);
            int cur = CraftValue(c, _craftPick), cost = CraftCost(c, _craftPick);
            for (int j = 0; j < opts.Length; j++)
            {
                int v = j - 1;
                bool taken = CraftTaken(c, _craftPick, v);
                var (ox, oy, ow, oh) = CraftOpt(j, FW);
                bool paid = v >= 0 && v != cur && !taken && cost > 0;   // the price under every option you can switch to
                CardText(ui, x + (ox + ow / 2f) * k, y + (oy + (paid ? 6f : (oh - 24f) / 2f)) * k, 24f * k, (ow - 20f) * k, Fade(v == cur ? Green : taken ? Dim : White, e), opts[j], 0.5f);
                if (paid) CardText(ui, x + (ox + ow / 2f) * k, y + (oy + 33f) * k, 17f * k, (ow - 20f) * k, Fade(c.Rh >= cost ? Dim : Curse, e), $"{cost} Chaos Orb", 0.5f);
            }
            return;
        }
        var nodes = c.N ?? [];
        for (int i = 0; i < nodes.Length && i < 2 * CraftRows; i++)
        {
            var n = nodes[i];
            var (cx, cy, cw, ch) = CraftCard(i, FW, bodyH);
            float rx = x + cx * k, ry = y + cy * k, tx = rx + 98f * k, tw = (cw - 98f - 16f) * k;   // v45.2: bigger icon and text
            bool maxed = n.R >= n.Max;
            uint nc = CraftColour(n.Id);
            CraftIcon(ui, n.I, rx + 19f * k, ry + 15f * k, 62f * k, e * (n.R > 0 ? 1f : 0.7f));
            ui.DrawRect(rx + 16f * k, ry + 12f * k, rx + 84f * k, ry + 80f * k, Fade(nc, e * (n.R > 0 ? 0.9f : 0.3f)), false, 1.5f, 5f * k);
            CardText(ui, tx, ry + 8f * k, 34f * k, tw - 90f * k, Fade(nc, e), n.Nm, 0f);
            CardText(ui, rx + (cw - 18f) * k, ry + 10f * k, 30f * k, 80f * k, Fade(maxed ? Green : White, e), $"{n.R}/{n.Max}", 1f);
            CardText(ui, tx, ry + 48f * k, 22f * k, tw, Fade(Parch, e * 0.9f), n.D, 0f);
            float ly = ry + 78f * k, lw = 70f * k, vw = (cw - 36f - ForgeBtnW - 16f) * k - lw;   // left of the button
            CardText(ui, rx + 18f * k, ly, 24f * k, lw, Fade(Dim, e), "Now", 0f);
            CardText(ui, rx + 18f * k + lw, ly, 24f * k, vw, Fade(n.Live ? Green : Dim, e), n.Now, 0f);
            CardText(ui, rx + 18f * k, ly + 26f * k, 24f * k, lw, Fade(Dim, e), "Next", 0f);
            CardText(ui, rx + 18f * k + lw, ly + 26f * k, 24f * k, vw, Fade(maxed ? Green : White, e), n.Next, 0f);
            float ux = x + (cx + cw - 16f - ForgeBtnW) * k, uy = y + (cy + ch - 14f - CraftBtnH) * k;
            // the price, left of the button
            var costs = n.C ?? [];
            float px = rx + 18f * k, py = uy + 12f * k;   // under the Now/Next lines, left of the button
            foreach (var cc in costs.Take(2))
            {
                ui.DrawRect(px - 2f * k, py - 2f * k, px + 46f * k, py + 46f * k, Fade(0xFF000000u, e * 0.45f), true, 1f, 5f * k);
                Art(ui, cc.A, px, py, 44f * k, e);
                CardText(ui, px + 54f * k, py - 2f * k, 26f * k, 90f * k, Fade(cc.H >= cc.C ? Parch : Curse, e), $"x{cc.C}", 0f);
                CardText(ui, px + 54f * k, py + 26f * k, 17f * k, 120f * k, Fade(cc.H >= cc.C ? Dim : Curse, e * 0.9f), $"{cc.H:N0} held", 0f);
                px += 190f * k;
            }
            float bcx = ux + ForgeBtnW / 2f * k;
            CardText(ui, bcx, uy + (maxed ? 17f : 6f) * k, 26f * k, (ForgeBtnW - 20f) * k, Fade(maxed ? Green : n.On ? White : Dim, e), maxed ? "Maxed" : n.R == 0 ? "Unlock" : "Upgrade", 0.5f);
            if (!maxed) CardText(ui, bcx, uy + 34f * k, 19f * k, (ForgeBtnW - 20f) * k, Fade(n.On ? Parch : Curse, e), $"Rank {n.R + 1}", 0.5f);
        }
    }

    // v38: the Prestige window, redesigned (es-prestige-ui.md). Tabs Tree | History | Retire | Emblems.
    // Fixed design size, scaled by screen height and capped to the screen; placed left of the inventory panel and
    // clamped fully on screen. Every text line is fitted to its box. Layers like the map picker: panel and cards on the
    // background list, real (see-through) buttons in a NoBackground window, text and emblems on the foreground list.
    const float PrW = 1160f, PrH = 850f, PrTabY = 108f, PrTabW = 140f, PrTabH = 46f, PrBody = 170f, PrFootY = 786f,
        PrNodeW = 165f, PrNodeH = 166f, PrSlotY = 128f, PrSlotH = 32f, PrRowY = 200f, PrColX = 185f, PrRetY = 455f;   // v38.1
    static readonly string[] PrTabs = ["Tree", "History", "Retire", "Emblems"];
    static readonly string[] PrBranch = ["Current", "Fate", "Hoard"];
    static readonly uint[] PrBranchC = [OverlayColors.Rgba(64, 196, 190), OverlayColors.Rgba(168, 120, 236), OverlayColors.Rgba(240, 124, 96)];
    static readonly uint[] PrTierC = [OverlayColors.Rgba(205, 127, 50), OverlayColors.Rgba(64, 196, 190), OverlayColors.Rgba(168, 120, 236),
        OverlayColors.Rgba(240, 196, 90), OverlayColors.Rgba(232, 80, 70)];
    static readonly uint PrLocked = OverlayColors.Rgba(70, 58, 48), PrRed = OverlayColors.Rgba(120, 30, 24, 240), PrRedHover = OverlayColors.Rgba(170, 44, 32, 250);
    const string PrFontPath = "Art/2DArt/Fonts/Fontin-SmallCaps.ttf";
    const float PrZoom = 1.25f;
    OverlayFontHandle _prFont, _nameFont;
    // v42: the same fonts with the language's game font merged in (Chinese: DFPYuan GB, Russian: FrizQuadrata), and that font alone.
    OverlayFontHandle _prLang, _nameLang, _langFont;
    string _fontLang = "en";
    OverlayFontHandle PrF => Lang.On && _prLang.IsValid ? _prLang : _prFont;
    OverlayFontHandle NameF => Lang.On && _nameLang.IsValid ? _nameLang : _nameFont;

    // v42: a language change from the server: load its fonts once, then rebuild every measured or frozen layout.
    void SetLanguage(string? code)
    {
        string was = Lang.Code;
        Lang.Set(code);
        if (Lang.Code == was) return;
        if (Lang.On && _fontLang != Lang.Code && _ctx is { } ctx)
        {
            string path = Lang.Cjk ? "Art/2DArt/Fonts/hkyt.ttf" : "Art/2DArt/Fonts/FrizQuadrataITC.ttf";
            try
            {
                var ov = ctx.Game.Overlay;
                foreach (var f in new[] { _prLang, _nameLang, _langFont }) if (f.IsValid) ov.DestroyFont(f);
                _prLang = _nameLang = _langFont = default; _fontLang = "en";
                _langFont = ov.LoadFontFromFile(path, 13f);
                _prLang = ov.LoadFontFromFile(PrFontPath, 32f);
                ov.LoadFontFromFile(path, 32f, OverlayFontGlyphRange.Default, mergeIntoPrevious: true);
                _nameLang = ov.LoadFontFromFile(NameFontPath, 32f);
                ov.LoadFontFromFile(path, 32f, OverlayFontGlyphRange.Default, mergeIntoPrevious: true);
                _fontLang = Lang.Code;
                Log($"language font {path}: {(_langFont.IsValid ? "loaded" : "not loaded")}, merged {(_prLang.IsValid && _nameLang.IsValid ? "yes" : "no")}");
            }
            catch (Exception e) { Log($"language font failed: {e.Message}"); }
        }
        _nameFit.Clear();
        _measured.Clear();
        _helpFitSc = -1f; _helpWrap = null; _helpWarm = 0;
        _glyphWarm = 0;
    }
    readonly Dictionary<string, (List<(string T, float P, float W)>? L, int N)> _nameFit = new(StringComparer.Ordinal);
    const string NameFontPath = "Art/2DArt/Fonts/Fontin-Regular.ttf";

    // v39.3: text at its real pixel size (the font rasterised at that size: crisp), centred on cx, with CardText's shadow.
    // Callers pass text already translated by Lang.T so wrapped prefixes are never re-translated or memoised.
    float NameW(IOverlayDraw ui, float px, string t)
    {
        var font = NameF.IsValid ? NameF : PrF;
        if (!font.IsValid) return ui.CalcTextSize(t).X * px / Math.Max(1f, ui.CalcTextSize("Ag").Y);
        ui.PushFont(font, px);
        try { return ui.CalcTextSize(t).X; }
        finally { ui.PopFont(); }
    }
    void NameLine(IOverlayDraw ui, float cx, float y, float px, uint col, string t, float width)
    {
        var font = NameF.IsValid ? NameF : PrF;
        if (!font.IsValid)
        {
            var size = ui.CalcTextSize(t);
            if (size.X <= 0 || size.Y <= 0) return;
            float scale = Math.Clamp(Math.Min(px / size.Y, width / size.X), 0.25f, 4f);
            float tx0 = MathF.Round(cx - size.X * scale * 0.5f), ty0 = MathF.Round(y + (px - size.Y * scale) / 2f);
            ui.DrawText(tx0 + 1f, ty0 + 2f, Fade(0xFF000000u, (col >> 24) / 255f * 0.8f), t, scale);
            ui.DrawText(tx0, ty0, col, t, scale);
            return;
        }
        ui.PushFont(font, px);
        try
        {
            float tx = MathF.Round(cx - width / 2f), ty = MathF.Round(y);
            ui.DrawText(tx + 1f, ty + 1f, Fade(0xFF000000u, (col >> 24) / 255f * 0.85f), t, 1f);
            ui.DrawText(tx, ty, col, t, 1f);
        }
        finally { ui.PopFont(); }
    }
    List<string> NameWrap(IOverlayDraw ui, float px, float maxW, string t)
    {
        var lines = new List<string>();
        string cur = "";
        foreach (var (word, sp) in Lang.Words(t))   // v42
        {
            string next = cur.Length == 0 ? word : cur + (sp ? " " : "") + word;
            if (cur.Length > 0 && NameW(ui, px, next) > maxW) { lines.Add(cur); cur = word; }
            else cur = next;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }
    int _prTab;
    float _respecLeft, _retireAsk, _prSend;

    // Node box in design units (inside the body): root left, 3 rows of 4, capstone right.
    static (float X, float Y, float W) PrNodeBox(TreeNodeLine n, int col) =>
        n.B < 0 ? (16f, 32f + PrRowY, 142f) : n.B >= 3 ? (946f, 32f + PrRowY, 194f) : (190f + PrColX * col, 32f + PrRowY * n.B, PrNodeW);

    static string PrSpan(long s)
    {
        if (s <= 0) return "";
        long h = s / 3600, m = s % 3600 / 60;
        return h > 0 ? $"{h}h {m:00}m" : $"{m}m";
    }

    // v39: the one box every big Endless Strand window uses (Prestige, Forge): design size PrW x PrH, screen height/1600 x
    // PrZoom (Fontin reads small), capped to the screen; left of the inventory panel when there's room, fully on screen.
    static (float X, float Y, float W, float H, float Sc) PrRect(float k, float dw, float dh)
    {
        float sc = MathF.Min(k * PrZoom, MathF.Min((dw - 40f) / PrW, (dh - 40f) / PrH));
        float w = PrW * sc, h = PrH * sc;
        float x = (dw - w) / 2f;
        x = MathF.Min(x, dw - 1010f * k - w);
        x = MathF.Round(MathF.Min(MathF.Max(x, 20f), dw - 20f - w));
        float y = MathF.Round(Math.Clamp(110f * k, 20f, MathF.Max(20f, dh - 20f - h)));
        return (x, y, w, h, sc);
    }

    // v48: centred, but clear of the inventory panel when there's room (like PrRect), never off the left edge.
    const float InvClear = 1010f;   // the inventory panel's width plus a gap, HUD units
    static float LeftOfInventory(float dw, float w, float k) => MathF.Round(MathF.Max(MathF.Min((dw - w) / 2f, dw - InvClear * k - w), MathF.Min(20f * k, MathF.Max(0f, dw - w))));

    void PrSend(string a)
    {
        if (_prSend > 0 || _ctx is not { } ctx) return;
        _prSend = 2f;
        ctx.Net.Send(new PrestigeRequest(a));
        Log($"prestige {a} sent");
    }

    void DrawTree(IOverlayDraw ui, TreeState tree, float k, float dw, float dh)
    {
        if (_ctx?.Game.Screens.ActiveStashTab is not null) return;   // same spot as the stash: wait behind it
        var nodes = tree.Nodes ?? [];
        var (x, y, w, h, sc) = PrRect(k, dw, dh);
        int rank = tree.Rank, next = rank + 1;
        int need = tree.Need > 0 ? tree.Need : 0;
        bool ready = tree.Elig.Length == 0 && need > 0;

        // Column of each node inside its branch (tree order from the server).
        var col = new int[nodes.Length];
        var seen = new int[4];
        for (int i = 0; i < nodes.Length; i++) if (nodes[i].B is >= 0 and < 3) col[i] = seen[nodes[i].B]++;
        float BX(float v) => x + v * sc;
        float BY(float v) => y + (PrBody + v) * sc;

        // ---- background: panel, tabs, cards, lines
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * sc, y - 5f * sc, x + w + 5f * sc, y + h + 5f * sc, Fade(0xFF000000u, 0.55f), true, 1f, 10f * sc);
            ui.DrawRect(x, y, x + w, y + h, OverlayColors.Rgba(16, 10, 8, 246), true, 1f, 6f * sc);
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * sc, y + (3f + b * 9f) * sc, x + w - 3f * sc, y + (12f + b * 9f) * sc, Fade(OverlayColors.Rgba(122, 62, 24), 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x, y, x + w, y + h, Rim, false, MathF.Max(1.5f, 2.5f * sc), 6f * sc);
            ui.DrawLine(x + 16f * sc, y + (PrBody - 8f) * sc, x + w - 16f * sc, y + (PrBody - 8f) * sc, Fade(Rim, 0.6f), MathF.Max(1f, 1.5f * sc));
            // level bar
            float lx = x + (PrW - 470f) * sc, ly = y + 52f * sc, lw = 380f * sc, lh = 14f * sc;
            float fill = need > 0 ? Math.Clamp(tree.Lvl / (float)need, 0f, 1f) : 0f;
            ui.DrawRect(lx, ly, lx + lw, ly + lh, OverlayColors.Rgba(34, 24, 18, 240), true, 1f, 4f * sc);
            if (fill > 0) ui.DrawRect(lx, ly, lx + lw * fill, ly + lh, ready ? Green : Gold, true, 1f, 4f * sc);
            ui.DrawRect(lx, ly, lx + lw, ly + lh, Fade(Rim, 0.8f), false, 1f, 4f * sc);

            if (_prTab == 0)
            {
                var root = Array.FindIndex(nodes, n => n.B < 0);
                var cap = Array.FindIndex(nodes, n => n.B >= 3);
                uint LineC(TreeNodeLine t) => t.Owned ? Gold : t.Buy ? Green : PrLocked;
                float lt = MathF.Max(1.5f, 3f * sc);
                for (int b = 0; b < 3; b++)
                {
                    var row = Enumerable.Range(0, nodes.Length).Where(i => nodes[i].B == b).ToArray();
                    if (row.Length == 0) continue;
                    float my = 32f + PrRowY * b + PrNodeH / 2f, rootMid = 32f + PrRowY + PrNodeH / 2f;
                    if (root >= 0) ui.DrawLine(BX(158f), BY(rootMid), BX(190f), BY(my), LineC(nodes[row[0]]), lt);
                    for (int j = 0; j + 1 < row.Length; j++)
                        ui.DrawLine(BX(190f + PrColX * j + PrNodeW), BY(my), BX(190f + PrColX * (j + 1)), BY(my), LineC(nodes[row[j + 1]]), lt);
                    if (cap >= 0)
                        ui.DrawLine(BX(190f + PrColX * (row.Length - 1) + PrNodeW), BY(my), BX(946f), BY(rootMid), LineC(nodes[cap]), lt);
                }
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = nodes[i];
                    var (nx, ny, nw) = PrNodeBox(n, col[i]);
                    float x0 = BX(nx), y0 = BY(ny), x1 = BX(nx + nw), y1 = BY(ny + PrNodeH);
                    bool maxed = n.R >= n.M && n.R > 0;
                    ui.DrawRect(x0, y0, x1, y1, OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * sc);
                    uint strip = n.B is >= 0 and < 3 ? PrBranchC[n.B] : Gold;
                    ui.DrawRect(x0, y0, x1, y0 + 5f * sc, Fade(strip, n.Owned || n.Buy ? 1f : 0.4f), true, 1f, 0f);
                    uint rim = n.Owned ? Gold : n.Buy ? Green : PrLocked;
                    ui.DrawRect(x0, y0, x1, y1, rim, false, maxed ? MathF.Max(2f, 3f * sc) : MathF.Max(1.5f, 2f * sc), 5f * sc);
                    // rank pips
                    if (n.M > 1)
                        for (int p = 0; p < n.M; p++)
                        {
                            float px = BX(nx + 14f + p * 13f), py = BY(ny + 116f), pr = 4.5f * sc;
                            ui.DrawCircle(px, py, pr, p < n.R ? Gold : PrLocked, p < n.R, MathF.Max(1f, 1.5f * sc), 12);
                        }
                }
            }
            else if (_prTab == 1)
            {
                var hist = (tree.Hist ?? []).Reverse().Take(9).ToArray();
                for (int i = 0; i < hist.Length; i++)
                {
                    float ry = BY(20f + i * 58f);
                    ui.DrawRect(BX(20f), ry, BX(PrW - 20f), ry + 52f * sc, OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * sc);
                    ui.DrawRect(BX(20f), ry, BX(PrW - 20f), ry + 52f * sc, Fade(Rim, 0.7f), false, 1f, 5f * sc);
                }
            }
            else if (_prTab == 2)
            {
                uint[] heads = [Green, Gold, Curse];
                for (int c = 0; c < 3; c++)
                {
                    float cx0 = BX(20f + c * 380f), cy0 = BY(20f), cx1 = BX(20f + c * 380f + 360f), cy1 = BY(330f);
                    ui.DrawRect(cx0, cy0, cx1, cy1, OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * sc);
                    ui.DrawRect(cx0, cy0, cx1, cy0 + 5f * sc, heads[c], true, 1f, 0f);
                    ui.DrawRect(cx0, cy0, cx1, cy1, Fade(heads[c], 0.6f), false, MathF.Max(1.5f, 2f * sc), 5f * sc);
                }
            }
            else
            {
                for (int e = 1; e <= 15; e++)
                {
                    int c = (e - 1) % 5, r = (e - 1) / 5;
                    float cx0 = BX(20f + c * 226f), cy0 = BY(14f + r * 170f), cx1 = cx0 + 216f * sc, cy1 = cy0 + 160f * sc;
                    bool cur = e == Math.Min(rank, 15) && rank > 0;
                    ui.DrawRect(cx0, cy0, cx1, cy1, OverlayColors.Rgba(29, 20, 15, 245), true, 1f, 5f * sc);
                    ui.DrawRect(cx0, cy0, cx1, cy1, cur ? Gold : e <= rank ? Fade(Rim, 0.8f) : PrLocked, false, cur ? MathF.Max(2f, 3f * sc) : 1.5f, 5f * sc);
                }
            }
        }
        finally { ui.EndScreenDraw(); }

        // ---- buttons
        string hint = "", note = "";   // v40.8: note = the tab's standing line, right of the tabs
        string? buy = null;
        int tab = _prTab;
        bool close = false;
        uint dead = OverlayColors.Rgba(24, 19, 17, 235), live = OverlayColors.Rgba(58, 38, 22, 240), liveHover = OverlayColors.Rgba(104, 66, 30, 250);
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * sc);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Prestige###endlessstrand_tree",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            bool Hit(string id, float bx, float by, float bw, float bh, uint colour, uint hover, uint border)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, border);
                bool hit = CardButton(ui, id, bx * sc, by * sc, bw * sc, bh * sc, colour, hover);
                ui.PopStyleColor(1);
                return hit;
            }
            for (int j = 0; j < PrTabs.Length; j++)
                if (Hit($"###es_pr_tab{j}", 20f + j * (PrTabW + 8f), PrTabY, PrTabW, PrTabH, _prTab == j ? BtnHover : dead, BtnHover, _prTab == j ? Gold : OverlayColors.Rgba(92, 66, 40))) tab = j;

            if (_prTab == 0)
            {
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = nodes[i];
                    var (nx, ny, nw) = PrNodeBox(n, col[i]);
                    // Card body (hover only) and the Buy slot under it: two buttons that never overlap.
                    Hit($"###es_pr_n{i}", nx, PrBody + ny, nw, PrSlotY - 2f, 0u, OverlayColors.Rgba(255, 220, 160, 22), 0u);
                    bool hov = ui.IsItemHovered();
                    if (n.Buy)
                    {
                        if (Hit($"###es_pr_b{i}", nx + 10f, PrBody + ny + PrSlotY, nw - 20f, PrSlotH, OverlayColors.Rgba(30, 64, 38, 235), OverlayColors.Rgba(44, 96, 56, 245), Green)
                            && _buyWait <= 0) buy = n.Id;
                        hov |= ui.IsItemHovered();
                    }
                    if (hov)
                    {
                        string now = n.Now.Length > 0 ? $"now {n.Now}" : "", nxt = n.Next.Length > 0 && n.R < n.M ? $"next {n.Next}" : "";
                        hint = $"{n.N}: " + string.Join("  ·  ", new[] { now, nxt, n.Buy || n.R >= n.M ? "" : n.Why }.Where(t => t.Length > 0));
                    }
                }
                bool canRespec = tree.Spent > 0;
                if (Hit("###es_pr_respec", PrW - 270f, PrFootY, 250f, 50f, canRespec ? (_respecLeft > 0 ? PrRed : live) : dead,
                        canRespec ? (_respecLeft > 0 ? PrRedHover : liveHover) : dead, canRespec ? Rim : OverlayColors.Rgba(62, 50, 42)) && canRespec)
                {
                    if (_respecLeft > 0) { _respecLeft = 0; PrSend("respec"); }
                    else { _respecLeft = 5f; Log("respec asked"); }
                }
                if (ui.IsItemHovered()) hint = canRespec ? "Free. Gives back every point you spent. Click twice." : "Nothing spent yet.";
            }
            else if (_prTab == 2)
            {
                if (_retireAsk <= 0)
                {
                    if (Hit("###es_pr_retire", PrW / 2f - 200f, PrBody + PrRetY, 400f, 70f, ready ? PrRed : dead, ready ? PrRedHover : dead, ready ? Curse : OverlayColors.Rgba(62, 50, 42)) && ready)
                    { _retireAsk = 0.001f; Log("retire asked"); }
                }
                else
                {
                    if (Hit("###es_pr_keep", PrW / 2f - 330f, PrBody + PrRetY, 300f, 70f, OverlayColors.Rgba(30, 64, 38, 235), OverlayColors.Rgba(44, 96, 56, 245), Green))
                    { _retireAsk = 0; Log("retire cancelled"); }
                    bool unlocked = _retireAsk >= 3f;
                    if (Hit("###es_pr_yes", PrW / 2f + 30f, PrBody + PrRetY, 300f, 70f, unlocked ? PrRed : dead, unlocked ? PrRedHover : dead, unlocked ? Curse : OverlayColors.Rgba(62, 50, 42)) && unlocked)
                    { _retireAsk = 0; PrSend("retire"); }
                }
            }
            ui.SetCursorPosX(w - (CloseSize + 16f) * sc);
            ui.SetCursorPosY(16f * sc);
            close = ui.Button(Lang.T("###es_tree_close"), CloseSize * sc, CloseSize * sc);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(3);
            ui.PopStyleVar(4);
        }

        // ---- foreground: text and emblems (in Fontin when it loaded)
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        bool font = PrF.IsValid;
        if (font) ui.PushFont(PrF, 32f);
        try
        {
            CardText(ui, x + w - (CloseSize / 2f + 16f) * sc, y + 26f * sc, 36f * sc, CloseSize * sc, White, "X", 0.5f);
            DrawEmblem(ui, BX(62f), y + 52f * sc, 84f * sc, Math.Max(rank, 1), rank > 0);
            CardText(ui, BX(118f), y + 14f * sc, 38f * sc, 420f * sc, Gold, rank > 0 ? $"Prestige {rank}" : "No Prestige yet", 0f);
            CardText(ui, BX(118f), y + 58f * sc, 24f * sc, 440f * sc, tree.Points > 0 ? Green : Parch,
                $"{tree.Points} point{(tree.Points == 1 ? "" : "s")} to spend  ·  {tree.Spent} of {tree.Earned} spent", 0f);
            float lx = PrW - 470f;
            CardText(ui, BX(lx), y + 18f * sc, 26f * sc, 380f * sc, ready ? Green : Parch,
                need > 0 ? (ready ? $"Prestige {next} ready!" : $"Prestige {next} at level {need}  (you: {tree.Lvl})") : "", 0f);
            for (int j = 0; j < PrTabs.Length; j++)
                CardText(ui, BX(20f + j * (PrTabW + 8f) + PrTabW / 2f), y + (PrTabY + 8f) * sc, 28f * sc, (PrTabW - 20f) * sc, _prTab == j ? Gold : Dim, PrTabs[j], 0.5f);

            if (_prTab == 0)
            {
                for (int b = 0; b < 3; b++)
                    CardText(ui, BX(190f), BY(4f + PrRowY * b), 24f * sc, 300f * sc, PrBranchC[b], PrBranch[b], 0f);
                const float NameH = 21f, EffH = 17f, SlotH = 17f;
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = nodes[i];
                    var (nx, ny, nw) = PrNodeBox(n, col[i]);
                    bool locked = !n.Owned && !n.Buy;
                    var names = Wrap(ui, n.N, NameH * sc, (nw - 20f) * sc);
                    if (names.Count > 2) names = [names[0], string.Join(" ", names.Skip(1))];
                    for (int l = 0; l < names.Count; l++)
                        CardText(ui, BX(nx + 10f), BY(ny + 9f + l * 22f), NameH * sc, (nw - 20f) * sc, n.Owned ? Gold : n.Buy ? White : Dim, names[l], 0f);
                    float ey = 9f + names.Count * 22f + 6f;
                    // v38.3: effect lines at full size; if they don't fit above the pips, wrap again one step smaller (never squeezed into one line).
                    string eff = n.Owned ? n.Now : n.Next;
                    float eh = EffH, step = 19f;
                    var lines = Wrap(ui, eff, eh * sc, (nw - 20f) * sc);
                    if (ey + lines.Count * step > 110f) { eh = 15f; step = 16f; lines = Wrap(ui, eff, eh * sc, (nw - 20f) * sc); }
                    int room = Math.Max(1, (int)((110f - ey) / step));
                    if (lines.Count > room) lines = [.. lines.Take(room - 1), string.Join(" ", lines.Skip(room - 1))];
                    for (int l = 0; l < lines.Count; l++)
                        CardText(ui, BX(nx + 10f), BY(ny + ey + l * step), eh * sc, (nw - 20f) * sc, locked ? Dim : Parch, lines[l], 0f);
                    float sy = ny + PrSlotY;
                    string slot; uint sc2;
                    if (n.Buy) { slot = n.Cost > 1 ? $"Buy  ·  {n.Cost} pts" : "Buy"; sc2 = Green; }
                    else if (n.R >= n.M && n.R > 0) { slot = n.M > 1 ? "Maxed" : "Owned"; sc2 = Gold; }
                    else { slot = n.Why.Length > 0 ? Cap(n.Why) : "Locked"; sc2 = Dim; }
                    var sl = Wrap(ui, slot, SlotH * sc, (nw - 24f) * sc);
                    if (sl.Count <= 1) CardText(ui, BX(nx + nw / 2f), BY(sy + 6f), SlotH * sc, (nw - 24f) * sc, sc2, slot, 0.5f);
                    else
                    {
                        var s2 = Wrap(ui, slot, 15f * sc, (nw - 24f) * sc);
                        if (s2.Count > 2) s2 = [s2[0], string.Join(" ", s2.Skip(1))];
                        for (int l = 0; l < s2.Count; l++) CardText(ui, BX(nx + nw / 2f), BY(sy + l * 16f), 15f * sc, (nw - 24f) * sc, sc2, s2[l], 0.5f);
                    }
                    if (n.M > 1) CardText(ui, BX(nx + nw - 10f), BY(ny + 108f), 17f * sc, 60f * sc, n.Owned ? Gold : Dim, $"{n.R}/{n.M}", 1f);
                }
                CardText(ui, BX(PrW - 145f), y + (PrFootY + 12f) * sc, 26f * sc, 230f * sc, tree.Spent > 0 ? (_respecLeft > 0 ? White : Gold) : Dim,
                    _respecLeft > 0 ? "Click again" : "Respec", 0.5f);
                note = rank == 0 && tree.Earned == 0 ? $"Reach level {(need > 0 ? need : 80)} and retire on the Retire tab to earn your first points."
                        : tree.Points > 0 ? "Each node needs the one before it. Hover a node to see what it does."
                        : $"Deep Current needs {tree.Needs} points spent. Hover a node to see what it does.";
            }
            else if (_prTab == 1)
            {
                var hist = (tree.Hist ?? []).Reverse().Take(9).ToArray();
                if (hist.Length == 0)
                    CardText(ui, BX(PrW / 2f), BY(220f), 30f * sc, 900f * sc, Parch, "Nothing here yet. Retire once and Prestige 1 shows up.", 0.5f);
                for (int i = 0; i < hist.Length; i++)
                {
                    var p = hist[i];
                    float ry = 20f + i * 58f;
                    DrawEmblem(ui, BX(50f), BY(ry + 26f), 44f * sc, Math.Max(p.R, 1), true);
                    CardText(ui, BX(86f), BY(ry + 12f), 28f * sc, 200f * sc, Gold, $"Prestige {p.R}", 0f);
                    CardText(ui, BX(300f), BY(ry + 14f), 24f * sc, 200f * sc, Parch, $"Best Depth {p.D}", 0f);
                    var s = p.S ?? [];
                    string times = string.Join("   ·   ", RecordLevelsC.Select((lvl, j) => j < s.Length && s[j] > 0 ? $"{lvl} in {PrSpan(s[j])}" : null).OfType<string>());
                    CardText(ui, BX(520f), BY(ry + 14f), 24f * sc, 540f * sc, Dim, times.Length > 0 ? times : "no level times", 0f);
                }
                note = (tree.Hist?.Length ?? 0) > 9 ? $"Your last 9 of {tree.Hist!.Length} prestiges." : "One row per prestige: best Depth and how fast you got to 70, 90 and 100.";
            }
            else if (_prTab == 2)
            {
                int pts = 2 + (next == 5 || next == 10 ? 1 : 0);
                string[] heads = ["You get", "You keep", "You lose"];
                uint[] hc = [Green, Gold, Curse];
                string[][] body =
                [
                    [$"Prestige {next}", $"+{pts} tree points", $"The Prestige {Math.Min(next, 15)} emblem"],
                    ["Your Prestige tree and its points", "Your stash and gold", "Endless records"],
                    ["Your level: back to 1 with the class start kit", "Your gear: moved to a new Prestige stash tab", "Depth, picks, Pacts and Forge boosts",
                        "You are logged out: pick your character again"],
                ];
                float lh = 22f * sc;
                for (int c = 0; c < 3; c++)
                {
                    float cx = 20f + c * 380f;
                    CardText(ui, BX(cx + 180f), BY(34f), 32f * sc, 320f * sc, hc[c], heads[c], 0.5f);
                    float ly = 84f;
                    foreach (var t in body[c])
                    {
                        foreach (var line in Wrap(ui, t, lh, 320f * sc))
                        { CardText(ui, BX(cx + 20f), BY(ly), lh, 320f * sc, Parch, line, 0f); ly += 26f; }
                        ly += 10f;
                    }
                    if (c == 0) DrawEmblem(ui, BX(cx + 180f), BY(272f), 90f * sc, Math.Min(next, 15), true);
                }
                string status = ready ? $"Ready: you are level {tree.Lvl}." : tree.Elig.Length > 0 ? tree.Elig : "Not ready yet.";
                CardText(ui, BX(PrW / 2f), BY(350f), 28f * sc, 900f * sc, ready ? Green : Curse, status, 0.5f);
                if (_retireAsk <= 0)
                    CardText(ui, BX(PrW / 2f), BY(PrRetY + 18f), 34f * sc, 360f * sc, ready ? White : Dim, $"Retire to Prestige {next}", 0.5f);
                else
                {
                    CardText(ui, BX(PrW / 2f), BY(398f), 30f * sc, 900f * sc, Gold, "Sure? This resets your character to level 1.", 0.5f);
                    CardText(ui, BX(PrW / 2f - 180f), BY(PrRetY + 18f), 34f * sc, 260f * sc, White, "Keep playing", 0.5f);
                    int left = (int)MathF.Ceiling(3f - _retireAsk);
                    CardText(ui, BX(PrW / 2f + 180f), BY(PrRetY + 18f), 34f * sc, 260f * sc, left > 0 ? Dim : White, left > 0 ? $"Yes, retire ({left})" : "Yes, retire", 0.5f);
                }
                note = "You can also retire by talking to Navali in your hideout.";
            }
            else
            {
                for (int e = 1; e <= 15; e++)
                {
                    int c = (e - 1) % 5, r = (e - 1) / 5;
                    float cx = 20f + c * 226f, cy = 14f + r * 170f;
                    DrawEmblem(ui, BX(cx + 108f), BY(cy + 64f), 104f * sc, e, e <= rank);
                    CardText(ui, BX(cx + 108f), BY(cy + 124f), 24f * sc, 180f * sc, e <= rank ? Gold : Dim, e == 15 ? "Prestige 15+" : $"Prestige {e}", 0.5f);
                }
                note = "A new emblem every prestige. Each colour comes with wings, then a crown.";
            }
            if (hint.Length > 0) CardText(ui, BX(22f), y + (PrFootY + 14f) * sc, 22f * sc, (PrW - (_prTab == 0 ? 320f : 44f)) * sc, Parch, hint, 0f);
            if (note.Length > 0) TabNote(ui, BX(20f + 4f * (PrTabW + 8f) + 16f), BX(PrW - 64f), y + PrTabY * sc, PrTabH * sc, 21f * sc, Dim, note);
        }
        finally { if (font) ui.PopFont(); ui.EndScreenDraw(); }

        if (tab != _prTab) { _prTab = tab; _retireAsk = 0; _respecLeft = 0; Log($"prestige tab {PrTabs[tab]}"); }
        if (close) { _treeOpen = false; _retireAsk = 0; _respecLeft = 0; Log("prestige window closed"); }
        else if (buy is not null && _ctx is { } ctx)
        {
            _buyWait = 2;
            ctx.Net.Send(new TreeBuyRequest(buy));
            Log($"tree buy {buy} sent");
        }
    }

    static readonly int[] RecordLevelsC = [70, 90, 100];

    // Emblem: tier shape (circle, hexagon, diamond, shield, star) by colour; wings from the 2nd of a tier, a crown on the 3rd;
    // dots underneath = place in the tier. Locked = grey.
    static void DrawEmblem(IOverlayDraw ui, float cx, float cy, float size, int rank, bool lit)
    {
        int r = Math.Max(1, rank);
        int tier = Math.Min(4, (r - 1) / 3), place = r >= 15 ? 2 : (r - 1) % 3;
        uint c = lit ? PrTierC[tier] : OverlayColors.Rgba(92, 84, 78);
        uint dark = OverlayColors.Rgba(30, 20, 14, 250), edge = Fade(0xFF000000u, 0.6f);
        float R = size * 0.34f;
        if (place >= 1)
            foreach (float sgn in new[] { -1f, 1f })
            {
                ui.DrawTriangle(cx + sgn * R * 0.7f, cy - R * 0.35f, cx + sgn * R * 1.45f, cy - R * 0.8f, cx + sgn * R * 1.2f, cy + R * 0.25f, c, true, 1f);
                ui.DrawTriangle(cx + sgn * R * 0.7f, cy + R * 0.05f, cx + sgn * R * 1.25f, cy + R * 0.15f, cx + sgn * R * 0.95f, cy + R * 0.6f, c, true, 1f);
            }
        if (place >= 2)
            for (int i = -1; i <= 1; i++)
            {
                float bx = cx + i * R * 0.42f, by = cy - R * 1.02f, hw = R * 0.18f, th = i == 0 ? R * 0.55f : R * 0.4f;
                ui.DrawTriangle(bx - hw, by, bx + hw, by, bx, by - th, Gold, true, 1f);
            }
        Shape(ui, cx, cy, R * 1.1f, tier, edge);
        Shape(ui, cx, cy, R, tier, c);
        Shape(ui, cx, cy, R * 0.7f, tier, dark);
        Shape(ui, cx, cy, R * 0.34f, tier, c);
        float dy = cy + R * 1.3f, dr = MathF.Max(1.5f, size * 0.03f);
        for (int i = 0; i <= place; i++) ui.DrawCircle(cx + (i - place / 2f) * dr * 3.2f, dy, dr, c, true, 1f, 10);

        static void Shape(IOverlayDraw ui, float cx, float cy, float r, int tier, uint colour)
        {
            switch (tier)
            {
                case 0: ui.DrawCircle(cx, cy, r, colour, true, 1f, 32); break;
                case 1: Poly(ui, cx, cy, r, 6, 0f, colour); break;
                case 2: Poly(ui, cx, cy, r * 1.15f, 4, -MathF.PI / 2f, colour); break;
                case 3: Poly(ui, cx, cy, r * 1.05f, 5, MathF.PI / 2f, colour); break;   // point down: a shield
                default:
                    Poly(ui, cx, cy, r * 0.5f, 5, -MathF.PI / 2f + MathF.PI / 5f, colour);
                    for (int i = 0; i < 5; i++)
                    {
                        float a = -MathF.PI / 2f + i * 2f * MathF.PI / 5f, a1 = a - MathF.PI / 5f, a2 = a + MathF.PI / 5f;
                        ui.DrawTriangle(cx + MathF.Cos(a) * r * 1.15f, cy + MathF.Sin(a) * r * 1.15f, cx + MathF.Cos(a1) * r * 0.5f, cy + MathF.Sin(a1) * r * 0.5f,
                            cx + MathF.Cos(a2) * r * 0.5f, cy + MathF.Sin(a2) * r * 0.5f, colour, true, 1f);
                    }
                    break;
            }
        }
        static void Poly(IOverlayDraw ui, float cx, float cy, float r, int n, float rot, uint colour)
        {
            Span<float> xs = stackalloc float[n], ys = stackalloc float[n];
            for (int i = 0; i < n; i++) { float a = rot + i * 2f * MathF.PI / n; xs[i] = cx + MathF.Cos(a) * r; ys[i] = cy + MathF.Sin(a) * r; }
            ui.DrawConvexPolyFilled(xs, ys, colour);
        }
    }

    const float CloseSize = 56f;   // HUD units
    static bool CloseButton(IOverlayDraw ui, string id, float k) => ui.Button(Lang.T("X###" + id), CloseSize * k, CloseSize * k);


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
            ui.TextColored(Gold, Lang.T(_banner.ToUpperInvariant()));
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(2);
        }
    }

    // v40: the Endless window (job 4): Run | Rewards | Records in the shared box (PrRect), Fontin, hides behind the stash.
    // Same 3 layers as Prestige: cards on Background, a see-through button window, text and art on Foreground. One layout for every tab.
    static readonly string[] EsTabs = ["Run", "Rewards", "Records"];
    static readonly (string N, string B, int Z, string Art, string L)[] EsUniques =
    [
        ("The Long Way Down", "Slink Boots", 15, "Art/2DItems/Armours/Boots/WanderlustAlt3.dds",
            "160-200% evasion, 55-75 life, 30-40% cold res, 30-35% move speed. Killed recently: +15% move speed and 30-40% damage. Can't be slowed below base speed."),
        ("Nothing Behind You", "Vermillion Ring", 25, "Art/2DItems/Rings/BloodRIng.dds",
            "5-7% life, 15-20 to all attributes, 17-23% chaos res, 20-25% damage, 10-15% attack and cast speed. Skills chain +1 time."),
        ("Last Light Out", "Onyx Amulet", 35, "Art/2DItems/Amulets/BloodAmuletALT.dds",
            "10-16 to all attributes, 50-70 life, 10-15% all res. Count as on low life while not on full life. On low life: 60-80% damage and Onslaught."),
        ("Breakwater", "Murder Mitts", 50, "Art/2DItems/Armours/Gloves/BloodGrip.dds",
            "150-200% evasion and ES, 60-80 life, 20-30% fire and lightning res, 6-10% attack and cast speed, 15-20% area. 20-30% chance kills explode for a quarter of their life as chaos."),
    ];
    static readonly string[] EsRules =
    [
        "Each zone cleared: monsters get +2% life and +1% damage",
        "Every 10 zones: +1 rare pack and +5% pack size",
        "One pick per zone, and a Pact pick every 5th zone",
        "The bank grows every zone: a portal home pays it out",
        "Death loses the bank. Tree points and records stay",
    ];
    static readonly uint[] EsMedal = [OverlayColors.Rgba(255, 214, 90), OverlayColors.Rgba(205, 210, 222), OverlayColors.Rgba(205, 127, 50)];
    static readonly uint EsAmber = OverlayColors.Rgba(255, 180, 80);
    const string EsIcon = "Art/2DItems/Currency/CurrencyImprintOrb.dds";
    const int EsRecRows = 14;
    bool _endlessOpen;
    int _esTab, _esHover = -1;
    float _esStartAsk, _claimWait;

    void DrawEndless(IOverlayDraw ui, EndlessLine en, StrandState s, float k, float dw, float dh)
    {
        if (_ctx?.Game.Screens.ActiveStashTab is not null) return;   // same spot as the stash: wait behind it
        var (x, y, w, h, sc) = PrRect(k, dw, dh);
        int best = en.Best, pts = Math.Min(best / 10, 5);
        bool open = !(s.Cleared || !s.CanReroll);   // the Re-roll button's rule: Start closes this Strand (free)
        var recs = en.Records ?? [];
        int me = en.Me.Length > 0 ? Array.FindIndex(recs, r => r.N == en.Me) : -1;
        var rows = new List<int>();
        for (int i = 0; i < recs.Length && i < EsRecRows; i++) rows.Add(i);
        if (me >= EsRecRows) rows.Add(me);   // your row pinned last, with its real rank
        float BX(float v) => x + v * sc;
        float BY(float v) => y + (PrBody + v) * sc;
        float TX(int z) => 70f + (PrW - 140f) * Math.Clamp(z, 0, 50) / 50f;   // the Rewards track: zone 0 to 50
        float RowY(int j) => 56f + j * 36f + (rows[j] >= EsRecRows ? 6f : 0f);
        uint card = OverlayColors.Rgba(29, 20, 15, 245);
        void Card(float x0, float y0, float x1, float y1, uint rim, float t)
        {
            ui.DrawRect(BX(x0), BY(y0), BX(x1), BY(y1), card, true, 1f, 5f * sc);
            ui.DrawRect(BX(x0), BY(y0), BX(x1), BY(y1), rim, false, MathF.Max(1.5f, t * sc), 5f * sc);
        }

        // ---- background: panel, tabs, cards, track
        ui.BeginScreenDraw(OverlayDrawLayer.Background);
        try
        {
            ui.DrawRect(x - 5f * sc, y - 5f * sc, x + w + 5f * sc, y + h + 5f * sc, Fade(0xFF000000u, 0.55f), true, 1f, 10f * sc);
            ui.DrawRect(x, y, x + w, y + h, OverlayColors.Rgba(16, 10, 8, 246), true, 1f, 6f * sc);
            for (int b = 0; b < 8; b++)
                ui.DrawRect(x + 3f * sc, y + (3f + b * 9f) * sc, x + w - 3f * sc, y + (12f + b * 9f) * sc, Fade(OverlayColors.Rgba(122, 62, 24), 0.42f * (1f - b / 8f)), true, 1f, 0f);
            ui.DrawRect(x, y, x + w, y + h, Rim, false, MathF.Max(1.5f, 2.5f * sc), 6f * sc);
            ui.DrawLine(x + 16f * sc, y + (PrBody - 8f) * sc, x + w - 16f * sc, y + (PrBody - 8f) * sc, Fade(Rim, 0.6f), MathF.Max(1f, 1.5f * sc));
            if (_esTab == 0)
            {
                Card(20f, 20f, 400f, 250f, Gold, 2f);
                Card(420f, 20f, PrW - 20f, 250f, Fade(Rim, 0.8f), 1.5f);
                Card(20f, 266f, PrW - 20f, 500f, Fade(Rim, 0.8f), 1.5f);
            }
            else if (_esTab == 1)
            {
                for (int i = 0; i < EsUniques.Length; i++)
                {
                    float cx0 = 20f + i * 285f;
                    bool got = best >= EsUniques[i].Z;
                    Card(cx0, 20f, cx0 + 265f, 250f, _esHover == i ? White : got ? Gold : PrLocked, got || _esHover == i ? 2f : 1.5f);
                }
                float ty = BY(310f), lt = MathF.Max(2f, 6f * sc);
                ui.DrawLine(BX(TX(0)), ty, BX(TX(50)), ty, PrLocked, lt);
                if (best > 0) ui.DrawLine(BX(TX(0)), ty, BX(TX(best)), ty, Gold, lt);
                for (int z = 0; z <= 50; z += 5)
                {
                    float tl = (z % 10 == 0 ? 12f : 7f) * sc;
                    ui.DrawLine(BX(TX(z)), ty - tl, BX(TX(z)), ty + tl, best >= z ? Gold : PrLocked, MathF.Max(1f, 2f * sc));
                }
                foreach (var u in EsUniques)   // where each unique unlocks, above the track
                    ui.DrawCircle(BX(TX(u.Z)), ty - 26f * sc, 8f * sc, best >= u.Z ? Gold : Dim, best >= u.Z, MathF.Max(1f, 2f * sc), 16);
                if (best > 0) ui.DrawCircle(BX(TX(best)), ty, 13f * sc, Green, true, 1f, 20);
                for (int z = 10; z <= 50; z += 10)   // tree points, below
                    ui.DrawCircle(BX(TX(z)), BY(436f), 20f * sc, best >= z ? Gold : PrLocked, best >= z, MathF.Max(1.5f, 2.5f * sc), 24);
                Card(20f, 498f, PrW - 20f, 614f, Fade(Rim, 0.8f), 1.5f);
            }
            else
            {
                for (int j = 0; j < rows.Count; j++)
                {
                    int i = rows[j];
                    float ry = RowY(j);
                    bool mine = i == me;
                    ui.DrawRect(BX(20f), BY(ry), BX(PrW - 20f), BY(ry + 32f), mine ? OverlayColors.Rgba(30, 52, 34, 245) : card, true, 1f, 4f * sc);
                    ui.DrawRect(BX(20f), BY(ry), BX(PrW - 20f), BY(ry + 32f), mine ? Green : i < 3 ? Fade(EsMedal[i], 0.8f) : Fade(Rim, 0.45f), false,
                        mine ? MathF.Max(1.5f, 2f * sc) : 1f, 4f * sc);
                }
            }
        }
        finally { ui.EndScreenDraw(); }

        // ---- buttons
        string hint = "", note = "";   // v40.8
        int tab = _esTab, hover = -1, claim = -1;
        var claimed = new HashSet<string>(en.Cl ?? [], StringComparer.Ordinal);
        bool close = false, start = false;
        uint dead = OverlayColors.Rgba(24, 19, 17, 235);
        ui.SetNextWindowPos(x, y, OverlayCond.Always, 0f, 0f);
        ui.SetNextWindowSize(w, h, OverlayCond.Always);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 0f, 0f);
        ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
        ui.PushStyleVar(OverlayStyleVar.FrameRounding, 4f * sc);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1f);
        ui.PushStyleColor(OverlayStyleColor.Button, Btn);
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, BtnHover);
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, BtnHover);
        ui.BeginWindow("Endless###endlessstrand_endless",
            NoKeys | OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoResize | OverlayWindowFlags.NoMove | OverlayWindowFlags.NoCollapse | OverlayWindowFlags.NoBackground
            | OverlayWindowFlags.NoScrollbar | OverlayWindowFlags.NoScrollWithMouse | OverlayWindowFlags.NoSavedSettings);
        try
        {
            bool Hit(string id, float bx, float by, float bw, float bh, uint colour, uint hov, uint border)
            {
                ui.PushStyleColor(OverlayStyleColor.Border, border);
                bool hit = CardButton(ui, id, bx * sc, by * sc, bw * sc, bh * sc, colour, hov);
                ui.PopStyleColor(1);
                return hit;
            }
            for (int j = 0; j < EsTabs.Length; j++)
                if (Hit($"###es_e_tab{j}", 20f + j * (PrTabW + 8f), PrTabY, PrTabW, PrTabH, _esTab == j ? BtnHover : dead, BtnHover, _esTab == j ? Gold : OverlayColors.Rgba(92, 66, 40))) tab = j;
            if (_esTab == 0)
            {
                bool ask = _esStartAsk > 0;
                start = Hit("###es_e_start", PrW / 2f - 220f, PrBody + 542f, 440f, 70f,
                    ask ? OverlayColors.Rgba(122, 90, 22, 245) : BtnGreen, ask ? OverlayColors.Rgba(150, 112, 30, 250) : OverlayColors.Rgba(46, 98, 56, 245), ask ? Gold : Green);
                if (ui.IsItemHovered())
                    hint = open ? "Closes your open Strand for free (you keep its Depth). Click twice." : "A fresh run from zone 1, with its own Depth, picks and Pacts.";
            }
            else if (_esTab == 1)
                for (int i = 0; i < EsUniques.Length; i++)
                {
                    float cx0 = 20f + i * 285f;
                    Hit($"###es_e_u{i}", cx0, PrBody + 20f, 265f, 172f, 0u, OverlayColors.Rgba(255, 220, 160, 22), 0u);
                    if (ui.IsItemHovered()) hover = i;
                    if (best >= EsUniques[i].Z && !claimed.Contains(EsUniques[i].N))   // v40.1: one free copy each
                    {
                        if (Hit($"###es_e_claim{i}", cx0 + 52.5f, PrBody + 198f, 160f, 42f, BtnGreen, OverlayColors.Rgba(46, 98, 56, 245), Green) && _claimWait <= 0) claim = i;
                        if (ui.IsItemHovered()) { hover = i; hint = "Free, once. Goes to your inventory, or the Endless Rewards stash tab if it's full."; }
                    }
                }
            ui.SetCursorPosX(w - (CloseSize + 16f) * sc);
            ui.SetCursorPosY(16f * sc);
            close = ui.Button(Lang.T("###es_endless_close"), CloseSize * sc, CloseSize * sc);
        }
        finally
        {
            ui.EndWindow();
            ui.PopStyleColor(3);
            ui.PopStyleVar(4);
        }
        _esHover = hover;

        // ---- foreground: text and art (in Fontin when it loaded)
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        bool font = PrF.IsValid;
        if (font) ui.PushFont(PrF, 32f);
        try
        {
            CardText(ui, x + w - (CloseSize / 2f + 16f) * sc, y + 26f * sc, 36f * sc, CloseSize * sc, White, "X", 0.5f);
            Art(ui, EsIcon, BX(20f), y + 12f * sc, 84f * sc, 1f);
            CardText(ui, BX(118f), y + 14f * sc, 38f * sc, 420f * sc, Gold, "Endless", 0f);
            CardText(ui, BX(118f), y + 58f * sc, 24f * sc, 440f * sc, Parch, best > 0 ? $"Best run: zone {best}" : "No run yet", 0f);
            CardText(ui, BX(PrW - 470f), y + 18f * sc, 26f * sc, 380f * sc, pts > 0 ? Green : Parch, $"Tree points from Endless: {pts} of 5", 0f);
            for (int j = 0; j < EsTabs.Length; j++)
                CardText(ui, BX(20f + j * (PrTabW + 8f) + PrTabW / 2f), y + (PrTabY + 8f) * sc, 28f * sc, (PrTabW - 20f) * sc, _esTab == j ? Gold : Dim, EsTabs[j], 0.5f);

            if (_esTab == 0)
            {
                CardText(ui, BX(210f), BY(36f), 24f * sc, 340f * sc, Dim, "YOUR BEST", 0.5f);
                CardText(ui, BX(210f), BY(64f), 120f * sc, 340f * sc, best > 0 ? Gold : Dim, best.ToString(), 0.5f);
                CardText(ui, BX(210f), BY(198f), 28f * sc, 340f * sc, Parch, best == 1 ? "zone" : "zones", 0.5f);
                CardText(ui, BX(450f), BY(36f), 24f * sc, 660f * sc, Dim, "NEXT REWARD", 0f);
                int nz = best >= 50 ? 0 : (best / 10 + 1) * 10;
                int nu = Array.FindIndex(EsUniques, u => u.Z > best);
                CardText(ui, BX(450f), BY(80f), 28f * sc, 660f * sc, Gold,
                    nz > 0 ? $"Tree point at zone {nz}  ·  {nz - best} to go" : "All 5 tree points earned", 0f);
                CardText(ui, BX(450f), BY(126f), 28f * sc, 660f * sc, Gold,
                    nu >= 0 ? $"{EsUniques[nu].N} unlocks at zone {EsUniques[nu].Z}  ·  {EsUniques[nu].Z - best} to go" : "Every Endless unique unlocked", 0f);
                CardText(ui, BX(450f), BY(180f), 22f * sc, 660f * sc, Dim, "Chase rolls (Exalted, Divine, Annulment, Stacked Decks) from zone 10", 0f);
                CardText(ui, BX(50f), BY(284f), 24f * sc, 400f * sc, Dim, "RULES", 0f);
                for (int i = 0; i < EsRules.Length; i++)
                {
                    float ly = 322f + i * 34f;
                    ui.DrawCircle(BX(56f), BY(ly + 13f), 5f * sc, Gold, true, 1f, 12);
                    CardText(ui, BX(76f), BY(ly), 25f * sc, 1040f * sc, Parch, EsRules[i], 0f);
                }
                if (open) CardText(ui, BX(PrW / 2f), BY(510f), 24f * sc, 1080f * sc, EsAmber, $"Starting closes your open Strand (free: you keep Depth {s.Depth})", 0.5f);
                CardText(ui, BX(PrW / 2f), BY(542f + 18f), 34f * sc, 400f * sc, White, _esStartAsk > 0 ? "Click again to start" : "Start Endless run", 0.5f);
                note = "Clear each zone's boss and take your pick to go on. Portal home to cash out the bank.";
            }
            else if (_esTab == 1)
            {
                for (int i = 0; i < EsUniques.Length; i++)
                {
                    var u = EsUniques[i];
                    bool got = best >= u.Z;
                    float mid = 20f + i * 285f + 132.5f;
                    Art(ui, u.Art, BX(mid - 60f), BY(34f), 120f * sc, got ? 1f : 0.35f);
                    CardText(ui, BX(mid), BY(166f), 24f * sc, 240f * sc, got ? Gold : Dim, u.N, 0.5f);
                    if (!got) CardText(ui, BX(mid), BY(200f), 20f * sc, 240f * sc, Dim, $"Unlocks at zone {u.Z}", 0.5f);
                    else if (claimed.Contains(u.N)) CardText(ui, BX(mid), BY(204f), 22f * sc, 240f * sc, Green, "Claimed", 0.5f);
                    else CardText(ui, BX(mid), BY(198f + 9f), 24f * sc, 150f * sc, White, _claimWait > 0 ? "..." : "Claim", 0.5f);
                }
                for (int z = 0; z <= 50; z += 10)
                    CardText(ui, BX(TX(z)), BY(332f), 20f * sc, 60f * sc, best >= z ? Parch : Dim, z.ToString(), 0.5f);
                if (best > 0) CardText(ui, BX(TX(best)), BY(360f), 22f * sc, 220f * sc, Green, $"You: zone {best}", 0.5f);
                CardText(ui, BX(20f), BY(412f), 22f * sc, 220f * sc, Gold, "TREE POINTS", 0f);
                CardText(ui, BX(20f), BY(440f), 20f * sc, 220f * sc, Parch, $"{pts} of 5 earned", 0f);
                for (int z = 10; z <= 50; z += 10)
                    CardText(ui, BX(TX(z)), BY(462f), 20f * sc, 80f * sc, best >= z ? Gold : Dim, "+1", 0.5f);
                string title = hover >= 0 ? $"{EsUniques[hover].N}  ·  {EsUniques[hover].B}" : "DROP ODDS";
                string body = hover >= 0 ? EsUniques[hover].L
                    : "Clearing a unique's unlock zone: 25% for that one. Every other zone from 15: 5%, plus 1% a zone past 15 (up to 30%), for any you've unlocked. Uniques go into the bank: death loses them.";
                CardText(ui, BX(40f), BY(510f), 22f * sc, 1080f * sc, Gold, title, 0f);
                var lines = Wrap(ui, body, 21f * sc, 1080f * sc);
                for (int l = 0; l < lines.Count && l < 3; l++)
                    CardText(ui, BX(40f), BY(540f + l * 24f), 21f * sc, 1080f * sc, Parch, lines[l], 0f);
                note = "Unlock a unique to claim one free copy. More drop in runs. Hover a card for its lines.";
            }
            else
            {
                if (recs.Length == 0)
                    CardText(ui, BX(PrW / 2f), BY(240f), 30f * sc, 900f * sc, Parch, "No runs yet. Start one on the Run tab.", 0.5f);
                else
                {
                    float[] cx = [40f, 100f, 560f, 720f, 850f];
                    string[] heads = ["#", "Name", "Best", "Level", "Ascendancy"];
                    for (int c = 0; c < cx.Length; c++) CardText(ui, BX(cx[c]), BY(24f), 22f * sc, 200f * sc, Dim, heads[c], 0f);
                    for (int j = 0; j < rows.Count; j++)
                    {
                        int i = rows[j];
                        var r = recs[i];
                        float ry = RowY(j) + 4f;
                        uint c = i == me ? Green : i < 3 ? EsMedal[i] : Parch;
                        CardText(ui, BX(cx[0]), BY(ry), 24f * sc, 56f * sc, c, (i + 1).ToString(), 0f);
                        CardText(ui, BX(cx[1]), BY(ry), 24f * sc, 440f * sc, c, r.N, 0f);
                        CardText(ui, BX(cx[2]), BY(ry), 24f * sc, 150f * sc, c, $"Zone {r.Z}", 0f);
                        CardText(ui, BX(cx[3]), BY(ry), 24f * sc, 120f * sc, c, r.L > 0 ? r.L.ToString() : "-", 0f);
                        CardText(ui, BX(cx[4]), BY(ry), 24f * sc, 270f * sc, c, r.C.Length > 0 ? r.C : "-", 0f);
                    }
                }
                note = recs.Length > EsRecRows ? $"Top {EsRecRows} of {recs.Length}{(me >= EsRecRows ? ", your row last" : "")}. Every league character with a run, best first."
                    : "Every league character with a run, best first.";
            }
            if (hint.Length > 0) CardText(ui, BX(22f), y + (PrFootY + 14f) * sc, 22f * sc, (PrW - 44f) * sc, Parch, hint, 0f);
            if (note.Length > 0) TabNote(ui, BX(20f + 3f * (PrTabW + 8f) + 16f), BX(PrW - 64f), y + PrTabY * sc, PrTabH * sc, 21f * sc, Dim, note);
        }
        finally { if (font) ui.PopFont(); ui.EndScreenDraw(); }

        if (tab != _esTab) { _esTab = tab; _esStartAsk = 0; _esHover = -1; Log($"endless tab {EsTabs[tab]}"); }
        if (claim >= 0 && _ctx is { } cctx)
        {
            _claimWait = 2f;
            cctx.Net.Send(new EndlessClaimRequest(EsUniques[claim].N));
            Log($"endless claim {EsUniques[claim].N} sent");
        }
        if (close) { _endlessOpen = false; _esStartAsk = 0; Log("endless window closed"); }
        else if (start)
        {
            if (open && _esStartAsk <= 0) { _esStartAsk = 5f; Log("endless start asked (open Strand)"); }
            else { _esStartAsk = 0; _endlessOpen = false; StartEndless(); }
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
        if (_ctx is not { } ctx || _clearedDepth == 0 || _pickWait > 0) return;
        _pickWait = 1f;
        ctx.Net.Send(new PortalNextRequest());
        Log("portal to next sent");
    }

    void SecondButton()
    {
        if (_ctx is not { } ctx || _clearedDepth == 0 || _pickWait > 0) return;
        bool home = _clearedHome;
        if (!home) _clearedDepth = 0;
        _pickWait = 1f;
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
        int generation = Volatile.Read(ref _areaGeneration);
        ctx.Scheduler.RunOnGameThread(() =>
        {
            if (!ReferenceEquals(ctx, _ctx) || generation != Volatile.Read(ref _areaGeneration)) return;
            try { action(); } catch (Exception e) { Log($"error: {e.Message}"); }
        });
    }

    void Log(string text) => _ctx?.Logger.Info($"endlessstrand client: {text}");
}
