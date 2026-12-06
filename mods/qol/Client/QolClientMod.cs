using System.Reflection;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Qol.Client;

/// <summary>
/// The QoL mod's in-game LECE UI: buttons on the HUD, inventory, stash and map tab, keybinds, server messages and
/// pop-ups as toasts, price lines, alternate quality gems panel, and Harvest panel. Communicates directly with the
/// <c>qol</c> server half over LECE's <see cref="INetChannel"/>.
/// </summary>
public sealed class QolClientMod : IClientMod
{
    const string HarvestUi = "Metadata/UI/Mods/Qol/Harvest.ui", GemsUi = "Metadata/UI/Mods/Qol/Gems.ui", PricesUi = "Metadata/UI/Mods/Qol/Prices.ui";
    const int HarvestRows = 12, GemRows = 20, PriceRows = 10;

    sealed record QolActionRequest(string Action);
    sealed record QolPollRequest(bool WantGems, bool WantCrafts);
    sealed record QolShiftRequest(bool Held);

    IClientContext? _ctx;
    Settings _s = new();
    volatile string _stateJson = "";
    string _parsedJson = "";
    State _parsedState = State.None;
    volatile bool _wantGems, _wantCrafts;
    bool _sentWantGems, _sentWantCrafts, _shiftHeld;
    volatile bool _dirty = true;
    bool _hidden, _unloading;
    double _sinceApply, _sinceHeartbeat;

    /// <summary>One button: either a HUD window (placed in 1600-high screen coordinates) or a child window attached
    /// directly inside its owning panel (Stash or Inventory) so it renders on top of that panel.</summary>
    sealed class Btn(string id, string path, string action, Place place, GamePanel panel)
    {
        public readonly string Id = id, Path = path, Action = action;
        public readonly Place Place = place;
        public readonly GamePanel Panel = panel;
        public IUiWindow? Window;
        public IUiControl? Face;
        public nint ParentHandle;
        public bool Failed;
        public int RetryTicks;
        public float SetX = float.NaN, SetY = float.NaN;
        public string Text = "", Ui = "";
    }
    readonly List<Btn> _buttons = [];
    bool _buttonsFailed;
    // PoE reuses InGameUI panels (Hud, Stash, Inventory) across area transitions, so panel-attached buttons remain
    // alive when zoning. Only drop and re-attach windows when GamePanel.Hud (or a button's owning panel) gets a new
    // NativeHandle (e.g., after logging out to Character Select and back in).
    volatile bool _areaTransition;
    nint _hudHandle;
    int _settle = 15, _tries, _retryTicks, _priceRetryTicks;
    int _gen, _panelSeq;
    readonly HashSet<string> _freshPaths = [];

    string FreshPanel(string path, string text, int seq)
    {
        int slash = path.LastIndexOf('/');
        string fresh = path[..slash] + "/p" + seq + path[slash..];
        string seqStr = seq.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string uniqueUi = text.Contains("__SEQ__", StringComparison.Ordinal)
            ? text.Replace("__SEQ__", seqStr)
            : MakeRootIdUnique(text, seqStr);
        if (_freshPaths.Add(fresh)) _ctx!.TrackDisposable(_ctx.Game.Files.RegisterVirtualTextFile(fresh, uniqueUi, priority: 50));
        return fresh;
    }

    static string MakeRootIdUnique(string ui, string seqStr)
    {
        int at = ui.IndexOf("id = ", StringComparison.Ordinal);
        if (at < 0) return ui;
        int semi = ui.IndexOf(';', at);
        if (semi < 0) return ui;
        return ui[..semi] + "_p" + seqStr + ui[semi..];
    }
    Btn? _loot, _idGround, _invSort, _invIdentify, _prices, _deposit, _vendor, _sortTab, _idTab, _maps;
    int? _activeTabIndex;
    bool _wasStashOpen;
    int _collapseTabListTicks;

    string _lastMessage = "";
    int _lastToastId = -1;

    IDisposable? _portalKeyHandle;
    KeyChord _portalKeyChord = KeyChord.None;
    DateTime _portalConfigCheckedAt;
    DateTime _portalConfigWritten;
    string? _portalConfigPath;
    KeyChord _poePortalChord = KeyChord.None;

    IUiWindow? _priceWindow, _gemWindow, _harvestWindow;
    nint _priceParentHandle, _gemParentHandle, _harvestParentHandle;
    bool _showGems, _harvestDismissed;
    int _gemPage, _harvestPage, _harvestPick = -1;
    readonly List<(string Args, string Label)> _crafts = [];
    string[] _gemLines = [];

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _sentWantGems = false;
        _sentWantCrafts = false;
        _shiftHeld = false;
        _s = Settings.Read(Path.Combine(context.ModDirectory, "settings.json"), context.Logger);
        IGameServices game = context.Game;

        foreach (string name in new[] { "Harvest.ui", "Gems.ui", "Prices.ui" })
            context.TrackDisposable(game.Files.RegisterVirtualTextFile("Metadata/UI/Mods/Qol/" + name, Resource(name), priority: 50));

        Buttons bs = _s.Buttons;
        _loot = Button("loot", "Loot", "loot", bs.Loot, "Bring the loot your filter shows to your feet", GamePanel.Hud);
        _idGround = Button("idground", "ID loot", "identifyground", bs.IdentifyGround, "Identify all filter-shown unidentified items on the ground in this area", GamePanel.Hud);
        _invSort = Button("invsort", "Sort", "sort", bs.InventorySort, "Sort the inventory", GamePanel.Inventory);
        _invIdentify = Button("invid", "Identify", "identify", bs.InventoryIdentify, "Identify all unidentified items in your inventory", GamePanel.Inventory);
        _prices = Button("prices", "Prices: on", "prices", bs.Prices, "Price lines on picking up currency: on or off", GamePanel.Hud);
        _deposit = Button("deposit", "Deposit all", "deposit", bs.Deposit,
            "Put the inventory into the stash: special tabs, affinity tabs, tabs named after the item's kind, then this tab", GamePanel.Stash);
        _sortTab = Button("sorttab", "Sort tab", "sorttab", bs.SortTab, "Sort the normal, premium or quad tab shown", GamePanel.Stash);
        _idTab = Button("idtab", "ID stash", "identifytab", bs.IdentifyTab, "Identify all unidentified items in the tab shown", GamePanel.Stash);
        _vendor = Button("vendor", "Vendor tab", "vendor", bs.Vendor, "Sell everything in the tab shown (press twice)", GamePanel.Stash);
        _maps = Button("maps", "Upgrade maps", "maps", bs.Maps, "Three maps of a tier make one of the next tier", GamePanel.Stash);

        foreach (var (action, label) in new[] { ("identifyground", "QoL: identify filter-shown ground loot"), ("loot", "QoL: bring loot"),
                     ("sort", "QoL: sort inventory"), ("identify", "QoL: identify inventory"), ("deposit", "QoL: deposit all"),
                     ("prices", "QoL: price lines on/off"), ("hide", "QoL: hide/show the QoL buttons"), ("gems", "QoL: alternate quality gems"),
                     ("maps", "QoL: upgrade maps"), ("vendor", "QoL: vendor tab"), ("sorttab", "QoL: sort tab"), ("identifytab", "QoL: identify stash tab") })
        {
            if (!_s.Keys.TryGetValue(action, out string? key) || string.IsNullOrWhiteSpace(key)) continue;
            if (!KeyChord.TryParse(key, out KeyChord chord)) { context.Logger.Warn($"qol: key '{key}' for {action} is not a key"); continue; }
            string what = action;
            context.TrackDisposable(game.Input.Keybinds.Register("qol." + action, label, chord, () => Key(what),
                allowWhenTextInputFocused: false, suppressGameInput: _s.KeysBlockTheGame));
        }

        game.Frame += OnFrame;
        game.Screens.ScreenChanged += OnScreenChanged;
        game.Screens.ActiveStashTabChanged += OnActiveStashTabChanged;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.AreaEntered += OnAreaEntered;
        context.TrackDisposable(context.Net.On<JsonElement>(el =>
        {
            _stateJson = el.GetRawText();
            _dirty = true;
        }, "StatePush"));
        SendPoll();
        context.Logger.Info("qol in-game panels: connected via LECE channel 'qol'");
    }

    void OnScreenChanged(ScreenChangedEventArgs _) => _dirty = true;
    void OnActiveStashTabChanged(ActiveStashTabChangedEventArgs _) => _dirty = true;

    public void Unload()
    {
        _unloading = true;
        try { _portalKeyHandle?.Dispose(); } catch (Exception) { }
        _portalKeyHandle = null;
        _portalKeyChord = KeyChord.None;
        if (_ctx is { } ctx)
        {
            ctx.Game.Frame -= OnFrame;
            ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
            ctx.Game.Screens.ActiveStashTabChanged -= OnActiveStashTabChanged;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
        }
        foreach (var w in new[] { _priceWindow, _gemWindow, _harvestWindow }) try { w?.Close(); } catch (Exception) { }
        _priceWindow = _gemWindow = _harvestWindow = null;
        foreach (Btn b in _buttons) try { b.Window?.Close(); } catch (Exception) { }
        _buttons.Clear();
        _buttonsFailed = false;
        _gen = 0;
        _freshPaths.Clear();
        _crafts.Clear();
        _ctx = null;
    }

    static string Resource(string name)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException("no resource " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    Btn? Button(string id, string text, string action, Place place, string tip, GamePanel panel)
    {
        if (!place.Show) return null;
        float w = Math.Clamp(place.Width, 20, 600), h = Math.Clamp(place.Height, 12, 200);
        string path = $"Metadata/UI/Mods/Qol/Button_{id}.ui";
        string clean(string t) => t.Replace('"', '\'').Replace('\n', ' ').Replace('\r', ' ');
        // HUD windows sit on the root control and need aspect_mode = scaley; panel-attached windows inherit their
        // parent panel's scaling (StashPanel / InventoryPanel) so setting scaley again would double-scale them.
        string aspectLine = panel == GamePanel.None ? "\taspect_mode = scaley;\n" : "";
        string ui = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"""
            // QoL (in-game panels): the {id} button
            <DEFINITIONS>

            begin Frame
            	id = qol_button_{id}_p__SEQ__;
            {aspectLine}	size = {w}, {h};
            	location = 0, 0;
            	visible = false;
            	mouse_enabled = true;
            	propagate_properties = false;
            	background_colour = argb( 236, 14, 12, 10 );
            	pixel_border_colour = rgb( 137, 100, 64 );

            	begin Button
            		id = btn;
            		location = 0, 0;
            		size = {w}, {h};
            		text = "{clean(text)}";
            	end
            end

            """);
        _ctx!.TrackDisposable(_ctx.Game.Files.RegisterVirtualTextFile(path, ui, priority: 50));
        var b = new Btn(id, path, action, place, panel) { Text = text, Ui = ui };
        _buttons.Add(b);
        return b;
    }

    /// <summary>Shows or hides a button; its window is made the first time it shows. Every button attaches directly
    /// inside a live game panel (Hud, Stash, or Inventory) via CreateWindowInto so we never call Ui.Load on a freed
    /// loading-screen root.</summary>
    void Show(Btn? b, bool visible, float screenWidth, IUiControl hud, IUiControl? stashPanel, UiRect stashRect,
        IUiControl? invPanel, UiRect invRect, float dx = 0, string? text = null)
    {
        if (b is null) return;
        IUiControl? panel = b.Panel switch
        {
            GamePanel.Hud => hud,
            GamePanel.Stash => stashPanel,
            GamePanel.Inventory => invPanel,
            _ => null,
        };
        UiRect panelRect = b.Panel switch
        {
            GamePanel.Stash => stashRect,
            GamePanel.Inventory => invRect,
            _ => default,
        };
        ShowInPanel(b, visible, screenWidth, panel, panelRect, dx, text);
    }

    void ShowInPanel(Btn b, bool visible, float screenWidth, IUiControl? panel, UiRect panelRect, float dx, string? text)
    {
        // One native UI creation failure means the game's UI loader is unsafe in this area; stop all button creation
        // until the next area transition so we never cascade into a client crash.
        if (_buttonsFailed) return;

        if (!visible)
        {
            if (b.Window is { IsOpen: true } w && w.Visible)
                try { w.Visible = false; } catch (Exception) { }
            return;
        }

        if (panel is null || panel.NativeHandle == 0)
            return;

        // If the owning panel was rebuilt (or switched to a different window matching the same GamePanel enum, such as
        // StashPanel vs AsyncTradeStashWindow), hide and close the stale window before dropping it.
        if (b.Window is { IsOpen: true } && b.ParentHandle != panel.NativeHandle)
        {
            try { b.Window.Visible = false; } catch (Exception) { }
            try { b.Window.Close(); } catch (Exception) { }
            b.Window = null;
            b.Face = null;
            b.ParentHandle = 0;
            b.Failed = false;
            b.SetX = b.SetY = float.NaN;
        }

        if (b.Window is not { IsOpen: true })
        {
            if (!visible || (b.Panel != GamePanel.Hud && (!panel.Visible || panelRect.Width <= 100f || panelRect.Height <= 100f))) return;
            if (b.Failed) return;
            try
            {
                int seq = ++_panelSeq;
                b.Window = _ctx!.Game.Ui.CreateWindowInto(panel, FreshPanel(b.Path, b.Ui, seq), $"qol_button_{b.Id}_p{seq}");
                b.Window.Visible = false;
                b.Face = b.Window.Find<IButton>("btn");
                // NativeHost returns a managed fallback wrapper with NativeHandle == 0 when ui_create_window fails.
                // Treat NativeHandle == 0 as a hard failure and stop creating UI in this area immediately.
                if (b.Window.NativeHandle == 0 || b.Face is null)
                {
                    try { b.Window.Close(); } catch (Exception) { }
                    b.Window = null;
                    b.Face = null;
                    b.Failed = true;
                    _buttonsFailed = true;
                    _ctx.Logger.Warn($"qol: the game did not attach the {b.Id} button to {b.Panel} (stopping UI creation until next area)");
                    return;
                }
                if (b.Face is IButton face) { string action = b.Action; face.Clicked += () => Do(action); }
                b.ParentHandle = panel.NativeHandle;
                b.SetX = b.SetY = float.NaN;
            }
            catch (Exception e)
            {
                b.Window = null;
                b.Face = null;
                b.ParentHandle = 0;
                b.Failed = true;
                _buttonsFailed = true;
                _ctx!.Logger.Warn($"qol: the {b.Id} button was not attached to {b.Panel}: {e.Message}");
                return;
            }
        }

        if (visible)
        {
            // GamePanel.Hud centres children relative to the full 1600-high screen width (2844.4 at 16:9),
            // even though hud.Rect.Width reports the 16:10 reference box (2560).
            float panelW = b.Panel == GamePanel.Hud ? screenWidth : (panelRect.Width > 100f ? panelRect.Width : 986f);
            float panelH = b.Panel == GamePanel.Hud ? 1600f : (panelRect.Height > 100f ? panelRect.Height : 1600f);
            float x = (b.Place.X < 0 ? panelW + b.Place.X : b.Place.X) + dx;
            float y = b.Place.Y;
            // A panel child Frame's SetPosition is measured from the centre of its parent panel:
            // (0, 0) centres the button inside the panel. Convert top-left panel coordinates to centre-relative unless
            // buttons.origin is "topleft".
            if (!string.Equals(_s.Buttons.Origin, "topleft", StringComparison.OrdinalIgnoreCase))
            {
                x -= (panelW - b.Place.Width) / 2f;
                y -= (panelH - b.Place.Height) / 2f;
            }
            if (!(Math.Abs(b.SetX - x) < 0.5f && Math.Abs(b.SetY - y) < 0.5f)) { b.Window.SetPosition(x, y); b.SetX = x; b.SetY = y; }
            if (text is not null && b.Face is { } f && b.Text != text) { f.Text = text; b.Text = text; }
        }
        if (b.Window.Visible != visible) b.Window.Visible = visible;
    }

    // Writes where the game says each button is (to nativemods-shim.log), a few times after the buttons are made
    // and whenever the stash or inventory opens or closes: what a wrong place is worked out from.
    string _lastReport = "";
    int _reports;
    void Report(float sw, bool stash, bool inventory)
    {
        if (!_s.Buttons.LogPlaces || _reports >= 12 || _buttons.TrueForAll(b => b.Window is null)) return;
        var sb = new System.Text.StringBuilder();
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"stash={stash} inventory={inventory} screenWidth={sw:0.#}");
        try
        {
            if (_ctx!.Game.Ui.GetRootControl() is { } root) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $" root={root.Rect.X:0.#},{root.Rect.Y:0.#} {root.Rect.Width:0.#}x{root.Rect.Height:0.#}");
            if (_ctx!.Game.Screens.GetPanelControl(GamePanel.Hud) is { } hp) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $" hudPanel={hp.Rect.X:0.#},{hp.Rect.Y:0.#} {hp.Rect.Width:0.#}x{hp.Rect.Height:0.#}");
            if (_ctx!.Game.Screens.GetPanelControl(GamePanel.Stash) is { } sp) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $" stashPanel={sp.Rect.X:0.#},{sp.Rect.Y:0.#} {sp.Rect.Width:0.#}x{sp.Rect.Height:0.#}");
            if (_ctx!.Game.Screens.GetPanelControl(GamePanel.Inventory) is { } ip) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $" invPanel={ip.Rect.X:0.#},{ip.Rect.Y:0.#} {ip.Rect.Width:0.#}x{ip.Rect.Height:0.#}");
        }
        catch (Exception) { }
        foreach (Btn b in _buttons)
        {
            if (b.Window is not { IsOpen: true } w) continue;
            UiRect r = w.Rect;
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $" | {b.Id}: shown={w.Visible} asked={b.SetX:0.#},{b.SetY:0.#} is={r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#}");
        }
        string line = sb.ToString();
        if (line == _lastReport) return;
        _lastReport = line;
        _reports++;
        _ctx!.Logger.Info("qol buttons: " + line);
    }

    /// <summary>The screen's width in the game's 1600-high coordinates (2844 at 16:9).</summary>
    float ScreenWidth()
    {
        // The game's own root control does not have the screen's shape (measured: the buttons came out 144 units to
        // the right with it), so the shape comes from the setting: 16:9 unless buttons.screenAspect says otherwise.
        float aspect = _s.Buttons.ScreenAspect > 0.5f ? _s.Buttons.ScreenAspect : 16f / 9f;
        return 1600f * aspect;
    }

    void Key(string action)
    {
        if (action == "hide") { _hidden = !_hidden; _dirty = true; return; }
        if (action == "gems") { _showGems = !_showGems; _wantGems = _showGems; _gemPage = 0; _dirty = true; return; }
        Do(action);
    }

    /// <summary>Watches PoE's own <c>use_portal_scroll</c> binding in <c>production_Config.ini</c> and registers it with
    /// <c>suppressGameInput: true</c> while QoL's free-portal setting is on, so pressing the game's portal keybind opens
    /// a portal directly without needing or consuming a Portal Scroll.</summary>
    void SyncPortalKeybind(IClientContext ctx, State st)
    {
        if (!st.Connected || !st.FreePortalKey)
        {
            if (_portalKeyHandle is not null)
            {
                try { _portalKeyHandle.Dispose(); } catch (Exception) { }
                _portalKeyHandle = null;
                _portalKeyChord = KeyChord.None;
            }
            return;
        }
        DateTime now = DateTime.UtcNow;
        if (now - _portalConfigCheckedAt >= TimeSpan.FromSeconds(2))
        {
            _portalConfigCheckedAt = now;
            RefreshPoePortalChord();
        }
        KeyChord desired = _poePortalChord;
        if (desired.IsEmpty)
        {
            if (_portalKeyHandle is not null)
            {
                try { _portalKeyHandle.Dispose(); } catch (Exception) { }
                _portalKeyHandle = null;
                _portalKeyChord = KeyChord.None;
            }
            return;
        }
        if (_portalKeyHandle is not null && _portalKeyChord == desired) return;
        try { _portalKeyHandle?.Dispose(); } catch (Exception) { }
        _portalKeyHandle = null;
        _portalKeyChord = KeyChord.None;
        try
        {
            const string bindId = "qol.poe_portal";
            _portalKeyHandle = ctx.Game.Input.Keybinds.Register(
                bindId,
                "QoL: PoE portal keybind (no scroll)",
                desired,
                () => { if (_ctx is { Game.Screens.IsInGame: true } && !_unloading) Do("portal"); },
                allowWhenTextInputFocused: false,
                suppressGameInput: true);
            if (ctx.Game.Input.Keybinds.GetBinding(bindId) != desired)
                ctx.Game.Input.Keybinds.Rebind(bindId, desired, out _);
            _portalKeyChord = desired;
            ctx.Logger.Info($"qol: bound PoE portal key ({desired}) without requiring a Portal Scroll");
        }
        catch (Exception e)
        {
            ctx.Logger.Warn($"qol: failed to bind PoE portal key {desired}: {e.Message}");
        }
    }

    void RefreshPoePortalChord()
    {
        string docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");
        string? path = null;
        foreach (string candidate in new[] { Path.Combine(docs, "LocalExile", "production_Config.ini"), Path.Combine(docs, "production_Config.ini") })
            if (File.Exists(candidate)) { path = candidate; break; }
        if (path is null) { _poePortalChord = KeyChord.None; return; }
        DateTime written;
        try { written = File.GetLastWriteTimeUtc(path); }
        catch (Exception) { return; }
        if (path == _portalConfigPath && written == _portalConfigWritten) return;
        _portalConfigPath = path;
        _portalConfigWritten = written;
        _poePortalChord = ReadPoePortalChord(path);
    }

    static KeyChord ReadPoePortalChord(string path)
    {
        try
        {
            bool inKeys = false;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    inKeys = line.Equals("[ACTION_KEYS]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inKeys || !line.StartsWith("use_portal_scroll=", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = line["use_portal_scroll=".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || !int.TryParse(parts[0], out int vk) || vk <= 0) return KeyChord.None;
                KeyModifiers mods = KeyModifiers.None;
                if (parts.Length >= 2 && int.TryParse(parts[1], out int mask))
                {
                    if ((mask & 1) != 0) mods |= KeyModifiers.Shift;
                    if ((mask & 2) != 0) mods |= KeyModifiers.Control;
                    if ((mask & 4) != 0) mods |= KeyModifiers.Alt;
                }
                return vk switch
                {
                    1 => KeyChord.FromMouse(MouseButton.Left, mods),
                    2 => KeyChord.FromMouse(MouseButton.Right, mods),
                    4 => KeyChord.FromMouse(MouseButton.Middle, mods),
                    5 => KeyChord.FromMouse(MouseButton.X1, mods),
                    6 => KeyChord.FromMouse(MouseButton.X2, mods),
                    _ => KeyChord.FromKey(vk, mods),
                };
            }
        }
        catch (Exception) { }
        return KeyChord.None;
    }

    void Do(string action)
    {
        if (_unloading || _ctx is null) return;
        string suffix = _activeTabIndex is int tab && action is "deposit" or "sorttab" or "identifytab" or "vendor" or "maps"
            ? $"?tab={tab}" : "";
        try { _ctx.Net.Send(new QolActionRequest(action + suffix), "Action"); }
        catch (Exception) { }
    }

    void SendPoll()
    {
        if (_unloading || _ctx is null) return;
        bool gems = _wantGems;
        bool crafts = _wantCrafts;
        _sentWantGems = gems;
        _sentWantCrafts = crafts;
        try { _ctx.Net.Send(new QolPollRequest(gems, crafts), "Poll"); }
        catch (Exception) { }
    }

    // ---- event-driven on the game thread (no polling thread when idle) ----

    void OnAreaLeft(string area) { _areaTransition = true; _dirty = true; }
    void OnAreaEntered(AreaEventArgs area) { _areaTransition = true; _dirty = true; SendPoll(); }

    /// <summary>Drops every window this mod made (without closing them: the game has freed them already), so each is
    /// made again under the game's new interface the next time it shows.</summary>
    void Failed(string what)
    {
        _buttonsFailed = true;
        _tries++;
        _retryTicks = 100;
        _ctx!.Logger.Warn(_tries < 2 ? $"qol: {what} (trying once more in 10 s)" : $"qol: {what} (no more tries until HUD rebuild)");
    }

    void ForgetWindows(string why)
    {
        _gen++;
        _settle = 15;
        _tries = 0;
        foreach (Btn b in _buttons) { b.Window = null; b.Face = null; b.ParentHandle = 0; b.Failed = false; b.RetryTicks = 0; b.SetX = b.SetY = float.NaN; }
        _priceWindow = _gemWindow = _harvestWindow = null;
        _priceParentHandle = _gemParentHandle = _harvestParentHandle = 0;
        _buttonsFailed = false;
        _reports = 0;
        _lastReport = "";
        if (_s.Buttons.LogPlaces) _ctx?.Logger.Info($"qol: windows made again ({why})");
    }

    void OnFrame(float dt)
    {
        if (_unloading || _ctx is null) return;
        bool shift = (_ctx.Game.Input.ActiveModifiers & KeyModifiers.Shift) != 0;
        if (shift != _shiftHeld)
        {
            _shiftHeld = shift;
            try { _ctx.Net.Send(new QolShiftRequest(shift), "Shift"); } catch { }
        }
        _sinceApply += dt;
        _sinceHeartbeat += dt;
        bool needWork = _dirty || _areaTransition || _settle > 0 || _buttonsFailed || _priceRetryTicks > 0 || _collapseTabListTicks > 0;
        if (!needWork)
        {
            // Calm 1.5s fallback resync when completely idle (zero per-frame native calls).
            if (_sinceHeartbeat < 1.5) return;
        }
        else if (_sinceApply < 0.08)
        {
            return;
        }
        _sinceApply = 0;
        _sinceHeartbeat = 0;
        try { Apply(); }
        catch (Exception e) { _ctx.Logger.Warn("qol: " + e.Message); }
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
            ForgetWindows("HUD panel recreated");
        _hudHandle = hud.NativeHandle;

        if (_settle > 0) { _settle--; return; }
        if (_buttonsFailed && _tries < 2 && --_retryTicks <= 0)
        {
            _buttonsFailed = false;
            foreach (Btn b in _buttons) b.Failed = false;
        }
        string raw = _stateJson;
        if (!ReferenceEquals(raw, _parsedJson) && !string.Equals(raw, _parsedJson, StringComparison.Ordinal))
        {
            _parsedJson = raw;
            _parsedState = State.Parse(raw);
        }
        State st = _parsedState;
        SyncPortalKeybind(ctx, st);
        bool show = st.Connected && !_hidden && ctx.Game.Screens.IsInGame;
        float sw = ScreenWidth();
        // Prefer the client's live ActiveStashTab (accurate even when switching back to already-loaded tabs where PoE
        // does not re-send C->S 0x00c7), falling back to the server's last-loaded TabType when unavailable.
        StashTabInfo? activeTab = null;
        try { activeTab = ctx.Game.Screens.ActiveStashTab; } catch (Exception) { }
        _activeTabIndex = activeTab?.Index;
        bool vendorOrTradeOpen = false;
        try { vendorOrTradeOpen = ctx.Game.Screens.IsPanelOpen(GamePanel.Vendor) || ctx.Game.Screens.IsPanelOpen(GamePanel.PlayerTrade); }
        catch (Exception) { }
        bool clientStashOpen = false;
        try { clientStashOpen = activeTab is not null || ctx.Game.Screens.IsPanelOpen(GamePanel.Stash); }
        catch (Exception) { }
        bool stash = show && !vendorOrTradeOpen && clientStashOpen && st.TabType.Length > 0;

        // Fetch Stash / Inventory panels ONLY when that panel should actually be shown.
        IUiControl? stashPanel = null;
        UiRect stashRect = default;
        if (stash)
        {
            try
            {
                stashPanel = ctx.Game.Screens.GetPanelControl(GamePanel.Stash);
                if (stashPanel is not null && stashPanel.NativeHandle != 0) stashRect = stashPanel.Rect;
            }
            catch (Exception) { }
            if (stashPanel is null || stashPanel.NativeHandle == 0 || !stashPanel.Visible || stashRect.Width <= 100f || stashRect.Height <= 100f)
            {
                stash = false;
                stashPanel = null;
            }
        }
        bool gridTab = stash && (activeTab is not null
            ? activeTab.Type is StashTabType.Normal or StashTabType.Premium or StashTabType.Quad
            : st.TabType is "NormalStash" or "PremiumStash" or "QuadStash");
        bool mapTab = stash && (activeTab is not null
            ? activeTab.Type == StashTabType.Map
            : st.TabType == "MapStash");
        bool idTabEligible = stash && (gridTab || mapTab || (activeTab is not null
            ? activeTab.Type is StashTabType.Flask or StashTabType.Unique
            : st.TabType is "FlaskStash" or "UniqueStash"));
        bool inventory = false;
        try { inventory = show && (stash || ctx.Game.Screens.IsPanelOpen(GamePanel.Inventory) || _s.Buttons.InventorySortAlways); }
        catch (Exception) { inventory = show && (stash || _s.Buttons.InventorySortAlways); }

        IUiControl? invPanel = null;
        UiRect invRect = default;
        if (inventory)
        {
            try
            {
                invPanel = ctx.Game.Screens.GetPanelControl(GamePanel.Inventory);
                if (invPanel is not null && invPanel.NativeHandle != 0) invRect = invPanel.Rect;
            }
            catch (Exception) { }
            if (invPanel is null || invPanel.NativeHandle == 0 || !invPanel.Visible || invRect.Width <= 100f || invRect.Height <= 100f)
            {
                inventory = false;
                invPanel = null;
            }
        }

        Show(_loot, show, sw, hud, stashPanel, stashRect, invPanel, invRect);
        Show(_idGround, show, sw, hud, stashPanel, stashRect, invPanel, invRect);
        Show(_prices, show, sw, hud, stashPanel, stashRect, invPanel, invRect, 0, st.Prices ? "Prices: on" : "Prices: off");
        Show(_invSort, inventory, sw, hud, stashPanel, stashRect, invPanel, invRect);
        Show(_invIdentify, inventory, sw, hud, stashPanel, stashRect, invPanel, invRect);
        // The stash row: the buttons that fit the tab shown, spaced cleanly and centered across the stash panel.
        float gap = _s.Buttons.StashGap;
        var stashRow = new (Btn? Button, bool On, string? Text)[]
        {
            (_deposit, stash, null),
            (_sortTab, stash && gridTab, null),
            (_idTab, stash && idTabEligible, null),
            (_vendor, stash && gridTab, st.VendorArmed ? "Sell all?" : "Vendor tab"),
            (_maps, stash && mapTab, null),
        };
        float panelW = stashRect.Width > 100f ? stashRect.Width : 986f;
        float totalRowW = 0;
        int visibleInRow = 0;
        foreach (var (b, on, _) in stashRow)
            if (on && b is { Failed: false } && b.Place.InRow)
            {
                if (visibleInRow > 0) totalRowW += gap;
                totalRowW += b.Place.Width;
                visibleInRow++;
            }
        float rowStart = _s.Buttons.CenterStashRow && visibleInRow > 0
            ? Math.Max(16f, (panelW - totalRowW) / 2f)
            : float.NaN;
        float dx = 0;
        foreach (var (b, on, text) in stashRow)
        {
            float offset = 0;
            if (b is not null && b.Place.InRow)
                offset = float.IsNaN(rowStart) ? dx : (rowStart + dx - b.Place.X);
            Show(b, on, sw, hud, stashPanel, stashRect, invPanel, invRect, offset, text);
            if (on && b is { Failed: false } && b.Place.InRow) dx += b.Place.Width + gap;
        }

        // Collapse the top-right stash tab list drawer(s) automatically when opening the stash (toggleable in QoL settings).
        bool stashVisiblyOpen = stash && stashPanel is { Visible: true } && stashRect.Width > 100f;
        if (stashVisiblyOpen && !_wasStashOpen)
            _collapseTabListTicks = st.CollapseTabList ? 6 : 0;
        else if (!stashVisiblyOpen)
            _collapseTabListTicks = 0;
        _wasStashOpen = stashVisiblyOpen;

        if (stashVisiblyOpen && st.CollapseTabList && _collapseTabListTicks > 0)
        {
            _collapseTabListTicks--;
            if (TryCollapseStashTabLists(hud, stashPanel!, stashRect))
                _collapseTabListTicks = 0;
        }

        Report(sw, stash, inventory);

        if (_s.MessagesAsToasts && st.Message.Length > 0 && st.Message != _lastMessage)
            ctx.Game.Toasts.Show("QoL", st.Message, ToastSeverity.Info, TimeSpan.FromSeconds(Math.Max(1, _s.MessageSeconds)));
        _lastMessage = st.Message;

        if (st.ToastId != _lastToastId)
        {
            if (_lastToastId >= 0 && _s.Popups && st.Toast.Length > 0)
            {
                ctx.Game.Toasts.Show("QoL", st.Toast, ToastSeverity.Success, TimeSpan.FromSeconds(Math.Max(1, _s.PopupSeconds)));
                if (_s.PopupSounds && st.ToastSound.Length > 0) PlayToastSound(st.ToastSound);
            }
            _lastToastId = st.ToastId;
        }

        PriceLines(show && st.Prices ? st.Pickups : "");
        Gems(show, st);
        Harvest(show, st);
        if (_wantGems != _sentWantGems || _wantCrafts != _sentWantCrafts)
            SendPoll();
    }

    /// <summary>Collapses PoE's right-side stash tab list drawer if it started open when the stash opened.
    /// Clicks only the matching <c>tab_list_button</c> and never touches a drawer that is already closed.</summary>
    static bool TryCollapseStashTabLists(IUiControl hud, IUiControl stashPanel, UiRect stashRect)
    {
        try
        {
            var drawer = FindVisibleTabListDrawer(stashPanel, stashPanel.NativeHandle, hud.NativeHandle, stashRect, maxDepth: 6)
                ?? FindVisibleTabListDrawer(hud, stashPanel.NativeHandle, hud.NativeHandle, stashRect, maxDepth: 3);
            if (drawer is null) return false;

            var buttons = new List<IButton>(4);
            CollectTabListButtons(stashPanel, buttons, maxDepth: 8);
            if (buttons.Count == 0 && stashPanel.Find<IButton>("tab_list_button") is { Visible: true } fallbackBtn)
                buttons.Add(fallbackBtn);
            if (buttons.Count == 0) return false;

            UiRect drawerRect = drawer.Rect;
            // Pick the visible tab_list_button closest vertically to the open drawer (handles top-level & folder bars).
            IButton best = buttons[0];
            float bestDist = Math.Abs(best.Rect.Y - drawerRect.Y);
            for (int i = 1; i < buttons.Count; i++)
            {
                float d = Math.Abs(buttons[i].Rect.Y - drawerRect.Y);
                if (d < bestDist) { bestDist = d; best = buttons[i]; }
            }
            best.Click();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static bool IsModOwnedControl(IUiControl c)
    {
        string id = c.Id ?? "";
        return id.StartsWith("qol_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("ec_", StringComparison.OrdinalIgnoreCase);
    }

    static IUiControl? FindVisibleTabListDrawer(IUiControl root, nint stashHandle, nint hudHandle, UiRect stashRect, int maxDepth)
    {
        if (maxDepth < 0 || root.NativeHandle == 0) return null;
        IReadOnlyList<IUiControl> children;
        try { children = root.GetChildren(); }
        catch (Exception) { return null; }

        float rightEdge = stashRect.X + stashRect.Width;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c.NativeHandle == 0 || !c.Visible || IsModOwnedControl(c)) continue;
            if (c.NativeHandle != stashHandle && c.NativeHandle != hudHandle)
            {
                UiRect r = c.Rect;
                // PoE's StashTabList drawer protrudes directly to the right of the 986-wide stash frame.
                if (r.X >= rightEdge - 100f && r.X <= rightEdge + 80f
                    && r.Y >= 0f && r.Y < 450f
                    && r.Width >= 120f && r.Width <= 520f
                    && r.Height >= 250f)
                {
                    return c;
                }
            }
            if (maxDepth > 0)
            {
                var found = FindVisibleTabListDrawer(c, stashHandle, hudHandle, stashRect, maxDepth - 1);
                if (found is not null) return found;
            }
        }
        return null;
    }

    static void CollectTabListButtons(IUiControl root, List<IButton> results, int maxDepth)
    {
        if (maxDepth < 0 || root.NativeHandle == 0) return;
        IReadOnlyList<IUiControl> children;
        try { children = root.GetChildren(); }
        catch (Exception) { return; }

        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c.NativeHandle == 0 || !c.Visible || IsModOwnedControl(c)) continue;
            if (string.Equals(c.Id, "tab_list_button", StringComparison.OrdinalIgnoreCase))
            {
                if (c is IButton btn) results.Add(btn);
                else if (root.Find<IButton>("tab_list_button") is { } wrapped) results.Add(wrapped);
            }
            if (maxDepth > 0)
                CollectTabListButtons(c, results, maxDepth - 1);
        }
    }

    IUiWindow? LoadIntoHud(string virtualPath, string text, string windowIdPrefix, out nint parentHandle)
    {
        parentHandle = 0;
        if (_buttonsFailed || _ctx is null) return null;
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
                _buttonsFailed = true;
                _tries = 2;
                _ctx.Logger.Warn($"qol: the game did not create {windowIdPrefix} (stopping UI creation until HUD rebuild)");
                return null;
            }
            parentHandle = hud.NativeHandle;
            return w;
        }
        catch (Exception e)
        {
            _buttonsFailed = true;
            _tries = 2;
            _ctx.Logger.Warn($"qol: {windowIdPrefix} failed: {e.Message}");
            return null;
        }
    }

    void PriceLines(string text)
    {
        string[] lines = _s.PriceLines ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
        if (_priceWindow is { IsOpen: true } && _priceParentHandle != _hudHandle) { _priceWindow = null; _priceParentHandle = 0; }
        if (lines.Length == 0)
        {
            if (_priceWindow is { IsOpen: true } && _priceWindow.Visible) _priceWindow.Visible = false;
            return;
        }
        if (_priceWindow is not { IsOpen: true })
        {
            if (_priceRetryTicks > 0) { _priceRetryTicks--; return; }
            _priceWindow = LoadIntoHud(PricesUi, Resource("Prices.ui"), "qol_prices", out _priceParentHandle);
            if (_priceWindow is null || _priceWindow.Find<ILabel>("line_0") is null)
            {
                try { _priceWindow?.Close(); } catch (Exception) { }
                _priceWindow = null;
                _priceParentHandle = 0;
                _priceRetryTicks = 100;
                return;
            }
            if (Math.Abs(_s.PriceLinesY - 520) > 0.5f) _priceWindow.SetPosition(_priceWindow.Rect.X, _s.PriceLinesY);
        }
        if (!_priceWindow.Visible) _priceWindow.Visible = true;
        int rows = Math.Clamp(_s.PriceLineRows, 1, PriceRows);
        string[] shown = lines.Length > rows ? lines[^rows..] : lines;
        for (int i = 0; i < PriceRows; i++)
            if (_priceWindow.Find<ILabel>($"line_{i}") is { } l)
            {
                string t = i < shown.Length ? shown[i] : "";
                if (l.Text != t) l.Text = t;
                if (l.Visible != (i < shown.Length)) l.Visible = i < shown.Length;
            }
    }

    void Gems(bool show, State st)
    {
        _wantGems = _showGems;
        if (_gemWindow is { IsOpen: true } && _gemParentHandle != _hudHandle) { _gemWindow = null; _gemParentHandle = 0; }
        if (!_showGems || !show)
        {
            if (_gemWindow is { IsOpen: true }) { try { _gemWindow.Close(); } catch (Exception) { } }
            _gemWindow = null;
            _gemParentHandle = 0;
            return;
        }
        if (st.Gems.Length > 0) _gemLines = st.Gems.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (_gemWindow is not { IsOpen: true })
        {
            var w = LoadIntoHud(GemsUi, Resource("Gems.ui"), "qol_gems", out _gemParentHandle);
            if (w is null) return;
            _gemWindow = w;
            w.Closed += () => { if (ReferenceEquals(_gemWindow, w)) { _gemWindow = null; _gemParentHandle = 0; _showGems = false; } };
            if (w.Find<IButton>("close_button") is { } c) c.Clicked += () => { _showGems = false; };
            if (w.Find<IButton>("prev_button") is { } pr) pr.Clicked += () => _gemPage = Math.Max(0, _gemPage - 1);
            if (w.Find<IButton>("next_button") is { } nx) nx.Clicked += () => _gemPage++;
        }
        int per = Math.Clamp(_s.GemRowsPerPage, 1, GemRows);
        int pages = Math.Max(1, (_gemLines.Length + per - 1) / per);
        _gemPage = Math.Clamp(_gemPage, 0, pages - 1);
        for (int i = 0; i < GemRows; i++)
            if (_gemWindow.Find<ILabel>($"line_{i}") is { } l)
            {
                int at = _gemPage * per + i;
                bool has = i < per && at < _gemLines.Length;
                string t = has ? _gemLines[at] : "";
                if (l.Text != t) l.Text = t;
                if (l.Visible != has) l.Visible = has;
            }
        if (_gemWindow.Find<ILabel>("page_label") is { } pl) pl.Text = $"Page {_gemPage + 1} of {pages}";
    }

    void Harvest(bool show, State st)
    {
        if (!st.Harvest) _harvestDismissed = false;
        if (_harvestWindow is { IsOpen: true } && _harvestParentHandle != _hudHandle) { _harvestWindow = null; _harvestParentHandle = 0; }
        if (!_s.HarvestPanel || !show || !st.Harvest || _harvestDismissed)
        {
            _wantCrafts = false;
            if (_harvestWindow is { IsOpen: true }) { try { _harvestWindow.Close(); } catch (Exception) { } }
            _harvestWindow = null;
            _harvestParentHandle = 0;
            return;
        }
        if (_crafts.Count == 0)
        {
            _wantCrafts = true;
            foreach (string line in st.Crafts.Split('\n'))
            {
                int bar = line.IndexOf('|');
                if (bar > 0) _crafts.Add((line[..bar], line[(bar + 1)..]));
            }
            if (_crafts.Count == 0) return;
            _wantCrafts = false;
        }
        if (_harvestWindow is not { IsOpen: true })
        {
            var w = LoadIntoHud(HarvestUi, Resource("Harvest.ui"), "qol_harvest", out _harvestParentHandle);
            if (w is null) return;
            _harvestWindow = w;
            w.Closed += () => { if (ReferenceEquals(_harvestWindow, w)) { _harvestWindow = null; _harvestParentHandle = 0; } };
            if (w.Find<IButton>("close_button") is { } c) c.Clicked += () => _harvestDismissed = true;
            if (w.Find<IButton>("prev_button") is { } pr) pr.Clicked += () => _harvestPage = Math.Max(0, _harvestPage - 1);
            if (w.Find<IButton>("next_button") is { } nx) nx.Clicked += () => _harvestPage++;
            if (w.Find<IButton>("craft_button") is { } cr) cr.Clicked += () =>
            {
                if (_harvestPick >= 0 && _harvestPick < _crafts.Count) Do("hc:" + _crafts[_harvestPick].Args);
            };
            for (int i = 0; i < HarvestRows; i++)
            {
                int row = i;
                if (w.Find<IButton>($"row_{i}") is { } b)
                    b.Clicked += () => { int at = _harvestPage * Math.Clamp(_s.HarvestRowsPerPage, 1, HarvestRows) + row; if (at < _crafts.Count) _harvestPick = at; };
            }
        }
        int per = Math.Clamp(_s.HarvestRowsPerPage, 1, HarvestRows);
        int pages = Math.Max(1, (_crafts.Count + per - 1) / per);
        _harvestPage = Math.Clamp(_harvestPage, 0, pages - 1);
        for (int i = 0; i < HarvestRows; i++)
        {
            int at = _harvestPage * per + i;
            bool has = i < per && at < _crafts.Count;
            if (_harvestWindow.Find<IUiControl>($"row_frame_{i}") is { } f && f.Visible != has) f.Visible = has;
            if (has && _harvestWindow.Find<IButton>($"row_{i}") is { } b)
            {
                string t = (at == _harvestPick ? "> " : "") + _crafts[at].Label;
                if (b.Text != t) b.Text = t;
            }
        }
        if (_harvestWindow.Find<ILabel>("page_label") is { } pl) pl.Text = $"Page {_harvestPage + 1} of {pages}";
        if (_harvestWindow.Find<ILabel>("selected_label") is { } sl)
        {
            string t = _harvestPick >= 0 && _harvestPick < _crafts.Count ? "Picked: " + _crafts[_harvestPick].Label + " (press Craft)" : "Pick a craft, then press Craft.";
            if (sl.Text != t) sl.Text = t;
        }
    }

    void PlayToastSound(string virtualPath)
    {
        if (_ctx is null || string.IsNullOrWhiteSpace(virtualPath)) return;
        try { _ctx.Game.Audio.PlaySoundFile(virtualPath, 1.0f); }
        catch (Exception) { }
    }

    // ---- the server mod's StatePush payload ----

    sealed record State(bool Connected, bool Prices, bool FreePortalKey, bool CollapseTabList, string TabType, bool VendorArmed, string Message, string Pickups,
        string Toast, string ToastSound, int ToastId, string Gems, bool Harvest, string Crafts)
    {
        public static readonly State None = new(false, false, false, true, "", false, "", "", "", "", -1, "", false, "");

        public static State Parse(string json)
        {
            if (json.Length == 0) return None;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                bool B(string n, bool def = false) => r.TryGetProperty(n, out var v)
                    ? (v.ValueKind == JsonValueKind.True ? true : v.ValueKind == JsonValueKind.False ? false : def)
                    : def;
                int I(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int x) ? x : -1;
                return new(B("connected"), B("prices"), B("freePortalKey"), B("collapseTabList", true), S("tabType"), B("vendorArmed"), S("message"), S("pickups"), S("toast"),
                    S("toastSound"), I("toastId"), S("gems"), B("harvest"), S("crafts"));
            }
            catch (JsonException) { return None; }
        }
    }

    /// <summary>Where a button is, in the game's 1600-high coordinates (at 1080p one pixel is about 1.48). A negative
    /// x counts from the right edge of the screen. inRow: it follows the stash buttons before it instead of using its
    /// own x.</summary>
    sealed class Place
    {
        public bool Show { get; set; } = true;
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; } = 130;
        public float Height { get; set; } = 36;
        public bool InRow { get; set; }
    }

    sealed class Buttons
    {
        // Beside the clock, above the flasks.
        public Place Loot { get; set; } = new() { X = 612, Y = 1393, Width = 86, Height = 30 };
        public Place IdentifyGround { get; set; } = new() { X = 704, Y = 1393, Width = 116, Height = 30 };
        // Above the top right cell of the backpack (Identify stacked directly above Sort).
        public Place InventorySort { get; set; } = new() { X = -205, Y = 810, Width = 140, Height = 36 };
        public Place InventoryIdentify { get; set; } = new() { X = -205, Y = 768, Width = 140, Height = 36 };
        public bool InventorySortAlways { get; set; }
        public Place Prices { get; set; } = new() { Show = false, X = 695, Y = 1393, Width = 150, Height = 30 };
        // The stash row, centered under the grid and above Highlight Items.
        public Place Deposit { get; set; } = new() { X = 150, Y = 1236, Width = 180, Height = 36, InRow = true };
        public Place SortTab { get; set; } = new() { X = 150, Y = 1236, Width = 146, Height = 36, InRow = true };
        public Place IdentifyTab { get; set; } = new() { X = 150, Y = 1236, Width = 146, Height = 36, InRow = true };
        public Place Vendor { get; set; } = new() { X = 150, Y = 1236, Width = 172, Height = 36, InRow = true };
        public Place Maps { get; set; } = new() { X = 150, Y = 1236, Width = 206, Height = 36, InRow = true };
        public float StashGap { get; set; } = 14;
        public bool CenterStashRow { get; set; } = true;
        public string Origin { get; set; } = "centre";
        public float ScreenAspect { get; set; }
        public bool LogPlaces { get; set; } = false;
    }

    sealed class Settings
    {
        public Dictionary<string, string> Keys { get; set; } = new()
        {
            ["identifyground"] = "F4", ["loot"] = "F5", ["sort"] = "F6", ["deposit"] = "F7", ["prices"] = "F8", ["hide"] = "F9", ["gems"] = "F10",
        };
        public bool KeysBlockTheGame { get; set; }
        public Buttons Buttons { get; set; } = new();
        public bool MessagesAsToasts { get; set; } = true;
        public int MessageSeconds { get; set; } = 5;
        public bool Popups { get; set; } = true;
        public int PopupSeconds { get; set; } = 7;
        public bool PopupSounds { get; set; } = true;
        public bool PriceLines { get; set; } = true;
        public float PriceLinesY { get; set; } = 520;
        public int PriceLineRows { get; set; } = 6;
        public bool HarvestPanel { get; set; } = true;
        public int HarvestRowsPerPage { get; set; } = 12;
        public int GemRowsPerPage { get; set; } = 20;

        public static Settings Read(string path, IModLogger log)
        {
            if (!File.Exists(path)) return new();
            try
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
                }) ?? new();
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                log.Warn($"qol: settings.json not read ({e.Message}): the defaults are used");
                return new();
            }
        }
    }
}
