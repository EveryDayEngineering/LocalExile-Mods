using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Quality of life tools: deposit all, vendor a stash tab, sort the inventory and stash tabs, upgrade maps in the map
/// tab, filter-aware loot magnet, auto-collect gold, scroll-free portal keybind, pickup price popups, optional item
/// requirement toggles, and a Unique Copies overflow tab.
/// <para>The actions are triggered via the LECE in-game client mod over <c>HostRuleset</c> (<c>qol</c> channel) or
/// chat commands (<c>/qol ...</c>). They run on the player's next area tick, inside the game's frame, as the game's own
/// moves do.</para>
/// </summary>
public sealed partial class QolMod : IMod, IDisposable
{
    sealed record PriceChoices(bool Enabled = true, double MinimumChaos = 1, bool Standard = false, bool Overlay = true, double OverlayMinimum = 0.01,
        bool Remember = true, bool OverlayWithPopups = false, string PopupIcon = "gold");
    sealed record LootChoices(int MaxItems = 250, bool Gold = true, bool AutoCollectGold = false,
        bool AutoRemoveHidden = false, bool AutoRemoveKeepUniques = true, bool AutoRemoveKeepGems = true,
        bool AutoStashCurrency = false, bool AutoStashFilterOnly = false, double AutoLootIntervalSeconds = 1.5,
        bool PlayerDropped = false, int LeaveWithin = 12, string FilterFolder = "", bool IgnoreFilter = false);
    sealed record DepositChoices(string[] Keep, bool ShownTabLast = true, bool ChartLocker = true, bool SulphurToLocker = true);
    sealed record StashOpenChoices(bool DefaultLeftmost = true, bool ShiftOpensCurrency = true, bool CollapseTabList = true);
    sealed record MapChoices(string[] Rarities, bool Corrupted = false, int Top = 16);
    sealed record Choices(DepositChoices Deposit, LootChoices Loot, PriceChoices Prices, MapChoices Maps,
        bool UniqueCopies = true, bool VendorConfirm = true,
        RequirementChoices? Requirements = null, bool HarvestPanel = true, bool Toasts = true, bool ToastSounds = true,
        int ToastSeconds = 7, bool FreePortalKey = true,
        StashOpenChoices? StashOpen = null);

    Choices _choices = new(new(["Portal Scroll", "Scroll of Wisdom"]), new(), new(), new(["normal", "magic", "rare"]));
    Action<string> _log = _ => { };
    readonly QolNativeBridge _bridge = new();

    readonly ConditionalWeakTable<Player, PlayerState> _states = new();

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
        // Recent price lines for the LECE HUD panel: what was picked up and its worth, newest last.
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
        // Any mod can show a toast in the LECE HUD: (player, text, virtual audio path or null).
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
            _bridge.InvalidateLastPush(player);
        }));
        GameEvents.Command(id, "qol",
            "/qol deposit | vendor | sort | sorttab | id | idtab | idground | maps | loot | portal | recipes | autogold [on|off] | autohide [on|off] | autostash [on|off] | prices [on|off] | status (quality of life; LECE panels do the same)",
            async (player, args) =>
            {
                string what = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
                if (what is "prices" or "autogold" or "autohide" or "autostash" && args.Length > 1) what = what + "-" + args[1].ToLowerInvariant();
                Ask(player, what);
                await Task.CompletedTask;
            });
        LoadRequirements(mod);
        Client.OnRuleset(id, QolNativeBridge.HostRulesetId, (channel, payload) =>
            _bridge.TryHandleRulesetAsync(channel, payload, Ask, (player, st, ch) =>
                _bridge.SendStateIfChangedAsync(st, ch, BuildStateJson(player, st.Prefs?.WantGems ?? false, st.Prefs?.WantCrafts ?? false))));
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.RemovePlayer(player);
            return Task.CompletedTask;
        });
        mod.Log("native LECE bridge + chat fallback ready");
    }

    public void Dispose()
    {
        DisposeRequirements();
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
        if (!player.HasClient) return;
        var state = StateOf(player);
        state.LastSeen = DateTime.UtcNow;
        state.LastTick = now;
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
        if (!state.Busy)
        {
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
        if (_bridge.TryGetState(player, out var bridgeState) && bridgeState.Channel is { } channel)
            await _bridge.SendStateIfChangedAsync(bridgeState, channel,
                BuildStateJson(player, bridgeState.Prefs?.WantGems ?? false, bridgeState.Prefs?.WantCrafts ?? false));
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
                    $"auto-stash currency {(AutoStashCurrencyOn(player) ? "on" : "off")}, lece {(_bridge.TryGetState(player, out _) ? "connected" : "off")}");
                break;
            case var hc when hc.StartsWith("hc:", StringComparison.Ordinal):
                // A Harvest craft from the LECE Harvest panel, run by the harvestcrafts mod as /hc would.
                if (AppDomain.CurrentDomain.GetData("localexile.harvest.run") is Func<Player, string[], Task> craft)
                    await craft(player, hc[3..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                else Tell(player, "the harvestcrafts mod is not loaded");
                break;
            default: Tell(player, $"unknown action \"{what}\""); break;
        }
    }

    string BuildStateJson(Player player, bool wantGems, bool wantCrafts)
    {
        var state = StateOf(player);
        string tabType = "";
        if (player.StashOpen && !player.TradeStashOpen && !player.GuildStashOpen && player.Shop is null && player.Sale is null)
        {
            try
            {
                var stash = Game.PersonalStashOf(player);
                tabType = stash.TypeOf(stash.LastTab);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        }
        bool fresh = DateTime.UtcNow - state.MessageAt < TimeSpan.FromSeconds(6);
        bool toastFresh = DateTime.UtcNow - state.ToastAt < TimeSpan.FromSeconds(Math.Max(1, _choices.ToastSeconds));
        // The Harvest panel: the station holds an item (harvestcrafts), and the crafts once the panel asks (wantCrafts).
        bool station = _choices.HarvestPanel && AppDomain.CurrentDomain.GetData("localexile.harvest.station") is Func<Player, bool> atStation && atStation(player);
        string crafts = station && wantCrafts && AppDomain.CurrentDomain.GetData("localexile.harvest.crafts") is string[] menu
            ? string.Join("\n", menu) : "";
        // The gem panel's text, only while it is open (wantGems): alternate quality gems provider if loaded.
        string gems = "";
        if (wantGems)
            gems = AppDomain.CurrentDomain.GetData("localexile.altgems") is Func<Player, string[]> altGems
                ? (altGems(player) is { Length: > 0 } lines ? string.Join("\n", lines) : "No alternate quality gems in your backpack or sockets.")
                : "Exciting Items (with its legacy part) is not loaded: no alternate quality gems.";

        var buffer = new System.Buffers.ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteBoolean("connected", true);
            w.WriteBoolean("prices", state.Prices);
            w.WriteBoolean("freePortalKey", _choices.FreePortalKey);
            w.WriteBoolean("collapseTabList", (_choices.StashOpen ?? new()).CollapseTabList);
            w.WriteString("tabType", tabType);
            w.WriteBoolean("vendorArmed", DateTime.UtcNow < state.VendorArmedUntil);
            w.WriteString("message", fresh ? state.Message : "");
            w.WriteString("pickups", Pickups(state, false));
            w.WriteString("toast", toastFresh ? state.Toast : "");
            w.WriteString("toastSound", toastFresh ? state.ToastSound : "");
            w.WriteNumber("toastId", state.ToastId);
            w.WriteString("gems", gems);
            w.WriteBoolean("harvest", station);
            w.WriteString("crafts", crafts);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
