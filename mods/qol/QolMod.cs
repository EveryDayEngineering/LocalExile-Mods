using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Quality of life tools: deposit all, vendor a stash tab, sort the inventory and stash tabs, upgrade maps in the map
/// tab, filter-aware loot magnet, auto-collect gold, scroll-free portal keybind, pickup price popups, optional item
/// requirement toggles, and a Unique Copies overflow tab.
/// <para>The actions are triggered via the LECE in-game client mod, the Windows overlay (overlay/qol-overlay.ps1) over
/// loopback HTTP (127.0.0.1), or chat commands (/qol ...). They run on the player's next area tick, inside the game's
/// frame, as the game's own moves do.</para>
/// </summary>
public sealed partial class QolMod : IMod, IDisposable
{
    sealed record PriceChoices(bool Enabled = true, double MinimumChaos = 1, bool Standard = false, bool Overlay = true, double OverlayMinimum = 0.01,
        bool Remember = true, bool OverlayWithPopups = false, string PopupIcon = "gold", string Style = "float", double FloatSeconds = 3, double FloatHold = 1, string Place = "feet", int Scatter = 40, int FeetX = 0, int FeetY = 0, int FloatRise = 120, int FloatSize = 14);
    sealed record ButtonChoices(string Place = "below", int X = -1, int Y = 852);
    sealed record LootChoices(int MaxItems = 250, bool Gold = true, bool AutoCollectGold = false,
        bool AutoRemoveHidden = false, bool AutoRemoveKeepUniques = true, bool AutoRemoveKeepGems = true,
        bool AutoStashCurrency = false, bool AutoStashFilterOnly = false, double AutoLootIntervalSeconds = 1.5,
        bool PlayerDropped = false, int LeaveWithin = 12, string FilterFolder = "", bool IgnoreFilter = false);
    sealed record DepositChoices(string[] Keep, bool ShownTabLast = true, bool ChartLocker = true, bool SulphurToLocker = true);
    sealed record StashOpenChoices(bool DefaultLeftmost = true, bool ShiftOpensCurrency = true, bool CollapseTabList = true);
    sealed record MapChoices(string[] Rarities, bool Corrupted = false, int Top = 16);
    sealed record Choices(int Port, DepositChoices Deposit, LootChoices Loot, PriceChoices Prices, MapChoices Maps,
        bool UniqueCopies = true, bool VendorConfirm = true, bool StartOverlay = true,
        RequirementChoices? Requirements = null, bool HarvestPanel = true, bool Toasts = true, bool ToastSounds = true,
        int ToastSeconds = 7, ButtonChoices? StashButtons = null, bool OverlayWithInGameUi = false, bool FreePortalKey = true,
        StashOpenChoices? StashOpen = null);

    Choices _choices = new(6170, new(["Portal Scroll", "Scroll of Wisdom"]), new(), new(), new(["normal", "magic", "rare"]));
    Action<string> _log = _ => { };
    TcpListener? _listener;
    CancellationTokenSource? _stop;

    // The players this server has ticked lately, newest last: the overlay acts for the one ticked most recently.
    readonly ConditionalWeakTable<Player, PlayerState> _states = new();
    readonly List<WeakReference<Player>> _seen = [];

    sealed class PlayerState
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Asked = new();
        public double LastTick;
        public DateTime LastSeen;
        public string Message = "";
        public DateTime MessageAt;
        public DateTime VendorArmedUntil;
        public int VendorArmedTab = -1;
        public bool Prices = true;
        public long PendingGold;
        public int SawGroundGold;
        public object? AutoLootGround;
        public uint AutoLootSeenId;
        public DateTime NextAutoLootSweep;
        public DateTime LastPortalAt;
        public bool Busy;
        public DateTime NextWatch;
        // The overlay's price lines: what was picked up and its worth, newest last.
        public readonly List<(int Id, DateTime At, string Text)> Pickups = [];
        public int PickupId;
        // Pop-ups other mods ask for (localexile.qol.toast): the newest one shows, with its sound.
        public string Toast = "";
        public string ToastSound = "";
        public DateTime ToastAt;
        public int ToastId;
    }

    // The Player object is new in every area, so the price switch is kept by character name (and saved, unless the
    // settings say otherwise): it no longer goes back to its default on each area change.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _pricesOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoGoldOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoRemoveHiddenOn = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _autoStashCurrencyOn = new(StringComparer.OrdinalIgnoreCase);
    string _pricesFile = "";

    PlayerState StateOf(Player player) => _states.GetValue(player, p =>
        new() { Prices = _pricesOn.TryGetValue(p.Character.Name ?? "", out bool on) ? on : _choices.Prices.Enabled });

    void SetPrices(Player player, PlayerState state, bool on)
    {
        state.Prices = on;
        _pricesOn[player.Character.Name ?? ""] = on;
        if (!_choices.Prices.Remember || _pricesFile.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_pricesFile)!);
            File.WriteAllText(_pricesFile, JsonSerializer.Serialize(_pricesOn.ToDictionary(k => k.Key, k => k.Value)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"price switches not saved: {e.Message}"); }
    }

    void LoadPrices()
    {
        // Outside the mod's folder: a file changing there reloads the mod.
        _pricesFile = Path.GetFullPath(Path.Combine("data", "mods", "qol", "prices.json"));
        string readFrom = File.Exists(_pricesFile) ? _pricesFile : Path.GetFullPath(Path.Combine("data", "moddata", "qol", "prices.json"));
        if (!_choices.Prices.Remember || !File.Exists(readFrom)) return;
        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(readFrom)) is { } saved)
                foreach (var (name, on) in saved) _pricesOn[name] = on;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _log($"price switches not read: {e.Message}"); }
    }

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _log = mod.Log;
        LoadPrices();
        GameEvents.AreaTick.Add(id, GameEvents.Always(Tick));
        HookChartLocker(id);
        HookStashOpen(id);
        HookAutoGold(id);
        HookPriceWatch(id);
        // Any mod can show a pop-up on the overlay: (player, text, the full path of a .wav to play or null).
        AppDomain.CurrentDomain.SetData("localexile.qol.toast", (Action<Player, string, string?>)((player, text, sound) =>
        {
            if (!_choices.Toasts) return;
            var state = StateOf(player);
            lock (state.Pickups)
            {
                state.Toast = text;
                state.ToastSound = _choices.ToastSounds ? sound ?? "" : "";
                state.ToastAt = DateTime.UtcNow;
                state.ToastId++;
            }
        }));
        GameEvents.Command(id, "qol",
            "/qol deposit | vendor | sort | sorttab | id | idtab | idground | maps | loot | portal | recipes | autogold [on|off] | autohide [on|off] | autostash [on|off] | prices [on|off] | status (quality of life; the overlay does the same)",
            async (player, args) =>
            {
                string what = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
                if (what is "prices" or "autogold" or "autohide" or "autostash" && args.Length > 1) what = what + "-" + args[1].ToLowerInvariant();
                Ask(player, what);
                await Task.CompletedTask;
            });
        LoadRequirements(mod);
        StartListening();
        if (_choices.StartOverlay) StartOverlay(mod.Folder);
        mod.Log($"port 127.0.0.1:{_choices.Port}");
    }

    /// <summary>The overlay (overlay/qol-overlay.ps1) with Windows PowerShell; it keeps to one copy itself.</summary>
    void StartOverlay(string folder)
    {
        if (!OperatingSystem.IsWindows()) return;
        // Started even with the in-game QoL panels installed: it hides itself while they run (see PanelsLive), so
        // it is there when they are not.
        string script = Path.Combine(folder, "overlay", "qol-overlay.ps1");
        if (!File.Exists(script)) { _log($"no overlay at {script}"); return; }
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File \"{script}\"")
            { UseShellExecute = false, CreateNoWindow = true };
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { _log($"the overlay did not start: {e.Message}"); }
    }

    public void Dispose()
    {
        DisposeRequirements();
        _stop?.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _listener = null;
    }

    void Ask(Player player, string what) => StateOf(player).Asked.Enqueue(what);

    void Tell(Player player, string text)
    {
        var state = StateOf(player);
        state.Message = text;
        state.MessageAt = DateTime.UtcNow;
        _ = Program.PlayerOf(player).Tell("QoL: " + text);
    }

    async Task Tick(Player player, double now)
    {
        // Only a player at a keyboard: a body the server drives (Player bots in town, a copy in your party) has no overlay,
        // and taking it for yours made the stash buttons vanish whenever it ticked last.
        if (!player.HasClient) return;
        var state = StateOf(player);
        state.LastSeen = DateTime.UtcNow;
        state.LastTick = now;
        lock (_seen)
        {
            int count = _seen.Count;
            if (count == 0 || !_seen[count - 1].TryGetTarget(out var last) || !ReferenceEquals(last, player))
            {
                _seen.RemoveAll(w => !w.TryGetTarget(out var p) || ReferenceEquals(p, player) || p.Closed);
                _seen.Add(new(player));
            }
        }
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (Interlocked.Read(ref state.PendingGold) > 0 || Volatile.Read(ref state.SawGroundGold) != 0)
            await FlushAutoGold(player, state);
        // The watches run ten times a second at most; the asked actions on every tick.
        var nowUtc = DateTime.UtcNow;
        if (nowUtc >= state.NextWatch)
        {
            state.NextWatch = nowUtc.AddMilliseconds(100);
            if (nowUtc >= state.NextAutoLootSweep && (AutoRemoveHiddenOn(player) || AutoStashCurrencyOn(player)))
            {
                double secs = Math.Clamp(_choices.Loot.AutoLootIntervalSeconds, 0.5, 10.0);
                state.NextAutoLootSweep = nowUtc.AddSeconds(secs);
                await SweepAutoLoot(player, state);
            }
            await WatchPrices(player, state);
            await RefillUniques(player);
        }
        if (state.Busy) return;
        while (state.Asked.TryDequeue(out string? what))
        {
            state.Busy = true;
            try { await Run(player, state, what); }
            catch (Exception e)
            {
                _log($"{what} failed: {e}");
                Tell(player, $"{what} failed: {e.Message}");
            }
            finally { state.Busy = false; }
        }
    }

    async Task Run(Player player, PlayerState state, string what)
    {
        int? tabOverride = null;
        int q = what.IndexOf('?');
        if (q >= 0)
        {
            string query = what[(q + 1)..];
            what = what[..q].ToLowerInvariant();
            foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                if (part.StartsWith("tab=", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[4..], out int parsed))
                    tabOverride = parsed;
        }
        else
        {
            what = what.ToLowerInvariant();
        }
        switch (what)
        {
            case "deposit": await DepositAll(player, tabOverride); break;
            case "vendor": await VendorTab(player, state, tabOverride); break;
            case "sort": await SortInventory(player); break;
            case "sorttab": await SortTab(player, tabOverride); break;
            case "id":
            case "identify":
            case "idinv":
                await IdentifyInventory(player);
                break;
            case "idtab":
            case "identifytab":
                await IdentifyTab(player, tabOverride);
                break;
            case "idground":
            case "idloot":
            case "identifyground":
                await IdentifyGround(player);
                break;
            case "maps": await UpgradeMaps(player); break;
            case "loot": await BringLoot(player); break;
            case "portal": await OpenFreePortal(player, state); break;
            case "recipes":
            case "unlockrecipes":
            case "crafts":
            case "unlock":
                await UnlockAllCraftingRecipes(player);
                break;
            case "autogold":
            {
                bool next = !AutoCollectGoldOn(player);
                _autoGoldOn[player.Character.Name ?? ""] = next;
                if (next) Volatile.Write(ref state.SawGroundGold, 1);
                Tell(player, $"auto-collect gold {(next ? "on" : "off")}");
                break;
            }
            case "autogold-on":
                _autoGoldOn[player.Character.Name ?? ""] = true;
                Volatile.Write(ref state.SawGroundGold, 1);
                Tell(player, "auto-collect gold on");
                break;
            case "autogold-off":
                _autoGoldOn[player.Character.Name ?? ""] = false;
                Tell(player, "auto-collect gold off");
                break;
            case "autohide":
            {
                bool next = !AutoRemoveHiddenOn(player);
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = next;
                if (next) { state.AutoLootSeenId = 0; state.NextAutoLootSweep = default; }
                Tell(player, $"auto-remove hidden loot {(next ? "on" : "off")}");
                break;
            }
            case "autohide-on":
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = true;
                state.AutoLootSeenId = 0;
                state.NextAutoLootSweep = default;
                Tell(player, "auto-remove hidden loot on");
                break;
            case "autohide-off":
                _autoRemoveHiddenOn[player.Character.Name ?? ""] = false;
                Tell(player, "auto-remove hidden loot off");
                break;
            case "autostash":
            {
                bool next = !AutoStashCurrencyOn(player);
                _autoStashCurrencyOn[player.Character.Name ?? ""] = next;
                if (next) { state.AutoLootSeenId = 0; state.NextAutoLootSweep = default; }
                Tell(player, $"auto-stash currency {(next ? "on" : "off")}");
                break;
            }
            case "autostash-on":
                _autoStashCurrencyOn[player.Character.Name ?? ""] = true;
                state.AutoLootSeenId = 0;
                state.NextAutoLootSweep = default;
                Tell(player, "auto-stash currency on");
                break;
            case "autostash-off":
                _autoStashCurrencyOn[player.Character.Name ?? ""] = false;
                Tell(player, "auto-stash currency off");
                break;
            case "prices": SetPrices(player, state, !state.Prices); Tell(player, $"price popups {(state.Prices ? "on" : "off")}"); break;
            case "prices-on": SetPrices(player, state, true); Tell(player, "price popups on"); break;
            case "prices-off": SetPrices(player, state, false); Tell(player, "price popups off"); break;
            case "status":
                Tell(player, $"stash {(player.StashOpen ? "open" : "closed")}, price popups {(state.Prices ? "on" : "off")}, " +
                    $"auto-collect gold {(AutoCollectGoldOn(player) ? "on" : "off")}, " +
                    $"auto-remove hidden {(AutoRemoveHiddenOn(player) ? "on" : "off")}, " +
                    $"auto-stash currency {(AutoStashCurrencyOn(player) ? "on" : "off")}, overlay port 127.0.0.1:{_choices.Port}");
                break;
            case var hc when hc.StartsWith("hc:", StringComparison.Ordinal):
                // A Harvest craft from the overlay's Harvest panel, run by the harvestcrafts mod as /hc would.
                if (AppDomain.CurrentDomain.GetData("localexile.harvest.run") is Func<Player, string[], Task> craft)
                    await craft(player, hc[3..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                else Tell(player, "the harvestcrafts mod is not loaded");
                break;
            default: Tell(player, $"unknown action \"{what}\""); break;
        }
    }

    Player? Current()
    {
        lock (_seen)
        {
            for (int i = _seen.Count - 1; i >= 0; i--)
                if (_seen[i].TryGetTarget(out var p) && !p.Closed && _states.TryGetValue(p, out var s)
                    && DateTime.UtcNow - s.LastSeen < TimeSpan.FromSeconds(5)) return p;
        }
        return null;
    }

    // ---- the overlay's port: GET /state, GET /do/<action>; one request per connection ----

    void StartListening()
    {
        _stop = new();
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _choices.Port);
            _listener.Start();
        }
        catch (SocketException e)
        {
            _log($"the overlay port {_choices.Port} cannot be opened ({e.Message}): only the chat commands work");
            _listener = null;
            return;
        }
        var listener = _listener;
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop); }
                catch (Exception) when (stop.IsCancellationRequested) { return; }
                catch (Exception e) { _log($"overlay port: {e.Message}"); await Task.Delay(1000, CancellationToken.None); continue; }
                _ = Task.Run(() => Serve(client));
            }
        });
    }

    async Task Serve(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.ReceiveTimeout = 2000;
            var stream = client.GetStream();
            var buffer = new byte[2048];
            int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            string request = Encoding.ASCII.GetString(buffer, 0, read);
            string path = request.Split(' ') is [_, var p, ..] ? p : "/";
            string body = Answer(path);
            byte[] content = Encoding.UTF8.GetBytes(body);
            string head = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(content);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException or ObjectDisposedException) { }
    }

    // The in-game QoL panels (NativeMods client mod) ask for /state with panels=1. While they do, the overlay hides
    // itself (unless overlayWithInGameUi is on) and shows again when they stop: NativeMods off, or the panels did
    // not load.
    long _panelsSeenTicks;
    long _overlayFloatsSeenTicks;
    bool PanelsLive => DateTime.UtcNow.Ticks - Interlocked.Read(ref _panelsSeenTicks) < TimeSpan.FromSeconds(5).Ticks;
    bool OverlayFloatsLive => DateTime.UtcNow.Ticks - Interlocked.Read(ref _overlayFloatsSeenTicks) < TimeSpan.FromSeconds(5).Ticks;

    string Answer(string path)
    {
        bool isPanels = path.Contains("panels=1", StringComparison.Ordinal);
        bool isFloats = path.Contains("floats=1", StringComparison.Ordinal);
        if (isPanels)
            Interlocked.Exchange(ref _panelsSeenTicks, DateTime.UtcNow.Ticks);
        if (isFloats)
            Interlocked.Exchange(ref _overlayFloatsSeenTicks, DateTime.UtcNow.Ticks);
        // Legacy overlay copies ask without panels=1 or floats=1: hide them while the in-game panels run.
        // Updated overlay copies pass floats=1 so they can hide their button bars while still drawing smooth floating price text.
        if (!isPanels && !isFloats && !path.StartsWith("/do/", StringComparison.Ordinal)
            && PanelsLive && !_choices.OverlayWithInGameUi)
            return JsonSerializer.Serialize(new { connected = false, panels = true });
        var player = Current();
        if (path.StartsWith("/do/", StringComparison.Ordinal))
        {
            if (player is null) return JsonSerializer.Serialize(new { ok = false, message = "no character in game" });
            string what = Uri.UnescapeDataString(path[4..]).ToLowerInvariant();
            Ask(player, what);
            return JsonSerializer.Serialize(new { ok = true, message = $"{what} asked" });
        }
        if (player is null) return JsonSerializer.Serialize(new { connected = false, panels = PanelsLive, overlayWithPanels = _choices.OverlayWithInGameUi });
        var state = StateOf(player);
        string tabType = "", tabName = "";
        if (player.StashOpen)
        {
            try
            {
                var stash = Game.StashOf(player);
                int tab = stash.LastTab;
                tabType = stash.TypeOf(tab);
                tabName = stash.NameOf(tab);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        }
        bool fresh = DateTime.UtcNow - state.MessageAt < TimeSpan.FromSeconds(6);
        bool toastFresh = DateTime.UtcNow - state.ToastAt < TimeSpan.FromSeconds(Math.Max(1, _choices.ToastSeconds));
        // The Harvest panel: the station holds an item (harvestcrafts), and the crafts once the overlay asks (/state?crafts=1).
        bool station = _choices.HarvestPanel && AppDomain.CurrentDomain.GetData("localexile.harvest.station") is Func<Player, bool> atStation && atStation(player);
        string crafts = station && path.Contains("crafts=1", StringComparison.Ordinal) && AppDomain.CurrentDomain.GetData("localexile.harvest.crafts") is string[] menu
            ? string.Join("\n", menu) : "";
        // The gem panel's text, only while it is open (/state?gems=1): Exciting Items' alternate quality gems.
        string gems = "";
        if (path.Contains("gems=1", StringComparison.Ordinal))
            gems = AppDomain.CurrentDomain.GetData("localexile.altgems") is Func<Player, string[]> altGems
                ? (altGems(player) is { Length: > 0 } lines ? string.Join("\n", lines) : "No alternate quality gems in your backpack or sockets.")
                : "Exciting Items (with its legacy part) is not loaded: no alternate quality gems.";
        return JsonSerializer.Serialize(new
        {
            connected = true,
            panels = PanelsLive,
            overlayFloats = OverlayFloatsLive,
            overlayWithPanels = _choices.OverlayWithInGameUi,
            character = Program.PlayerOf(player).Character,
            stash = player.StashOpen,
            tabType,
            tabName,
            prices = state.Prices,
            freePortalKey = _choices.FreePortalKey,
            collapseTabList = (_choices.StashOpen ?? new()).CollapseTabList,
            vendorArmed = DateTime.UtcNow < state.VendorArmedUntil,
            message = fresh ? state.Message : "",
            pickups = Pickups(state, false),
            pickupList = Pickups(state, true),
            pickupStyle = _choices.Prices.Style,
            floatSeconds = _choices.Prices.FloatSeconds,
            floatHold = _choices.Prices.FloatHold,
            pickupPlace = _choices.Prices.Place,
            pickupScatter = _choices.Prices.Scatter,
            feetX = _choices.Prices.FeetX,
            feetY = _choices.Prices.FeetY,
            floatRise = _choices.Prices.FloatRise,
            floatSize = _choices.Prices.FloatSize,
            buttonsPlace = (_choices.StashButtons ?? new()).Place,
            buttonsX = (_choices.StashButtons ?? new()).X,
            buttonsY = (_choices.StashButtons ?? new()).Y,
            toast = toastFresh ? state.Toast : "",
            toastSound = toastFresh ? state.ToastSound : "",
            toastId = state.ToastId,
            gems,
            harvest = station,
            crafts,
        });
    }
}
