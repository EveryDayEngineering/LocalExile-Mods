using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Modding;

namespace LocalExile.Mods.LootTools;

public sealed class LootToolsMod : IMod, IDisposable
{
    const string Usage = "/loottools magnet|pickup|merge [radius], automerge [on|off], status, help";

    // Timers and filter passes belong to one connection. Preferences belong to the character.
    sealed class AreaSession
    {
        public bool SnapshotSent;
        public double NextMerge;
        public LootToolsFilterPass? Pending;
        public double Expires;
    }

    readonly NativeBridgeProtocol _bridge = new();
    readonly ConditionalWeakTable<Player, AreaSession> _sessions = new();
    readonly List<IDisposable> _subscriptions = [];
    LootToolsService _service = null!;
    long _nextPass;

    public void Load(IModContext mod)
    {
        _service = new(mod.Settings<LootToolsSettings>());
        string id = mod.Manifest.Id;
        _subscriptions.Add(Client.OnRuleset(id, Client.DefaultRulesetId,
            (client, bytes) => _bridge.Receive(client, bytes, HandleRequest)));
        _subscriptions.Add(GameEvents.AreaGenerated.Add(id, PushState));
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _sessions.Remove(player);
            _bridge.Remove(player);
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.CharacterAtRest.Add(id, player =>
        {
            _service.ForgetCharacter(player);
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTick)));
        _subscriptions.Add(GameEvents.Command(id, "loottools", Usage, HandleCommand));
        mod.Log($"Loaded Loot Tools with a batch limit of {_service.Settings.MaxBatchSize} items.");
    }

    public void Dispose()
    {
        foreach (var sub in _subscriptions) sub.Dispose();
        _subscriptions.Clear();
        _bridge.Clear();
        _sessions.Clear();
        _service?.Clear();
    }

    async Task PushState(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || !_bridge.IsPluginReady(player)) return;
        var session = _sessions.GetOrCreateValue(player);
        await _bridge.Send(player, _service.Snapshot(player), LootJson.Default.LootToolsState);
        session.SnapshotSent = true;
    }

    async Task OnAreaTick(Player player, double _)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var session = _sessions.GetOrCreateValue(player);
        // Also recovers clients already in the area when the mod or settings reload.
        if (!session.SnapshotSent) await PushState(player);

        var prefs = _service.Preferences(player);
        if (!prefs.AutoMergeEnabled || !LootToolsService.Eligible(player)) return;
        double now = Game.AreaTime(player);
        if (now < session.NextMerge) return;
        session.NextMerge = now + _service.Settings.AutoMergeIntervalSeconds;

        if (prefs.ScopeMergeToFilter)
        {
            if (_bridge.IsPluginReady(player) && (session.Pending is null || session.Expires < now)
                && LootToolsService.HasPartialStacks(player, prefs.MergeRadius))
                await RequestFilterPass(player, prefs.MergeRadius, automatic: true);
            return;
        }
        var result = await _service.Merge(player, null, prefs.MergeRadius);
        if (result.Severity == "Success" && _bridge.IsPluginReady(player)) await Notify(player, result);
    }

    Task RequestFilterPass(Player player, int radius, bool automatic)
    {
        var session = _sessions.GetOrCreateValue(player);
        var pass = new LootToolsFilterPass(Interlocked.Increment(ref _nextPass),
            Math.Clamp(radius, LootToolsProtocol.MinRadiusCells, _service.Settings.MaxMergeRadius), automatic);
        session.Pending = pass;
        session.Expires = Game.AreaTime(player) + 3;
        return _bridge.Send(player, pass, LootJson.Default.LootToolsFilterPass);
    }

    Task Notify(Player player, LootToolsToastNotification result) =>
        _bridge.Send(player, result, LootJson.Default.LootToolsToastNotification);

    Task Apply(Player player, LootToolsPreferences prefs)
    {
        _sessions.GetOrCreateValue(player).Pending = null;
        _service.Apply(player, prefs);
        return PushState(player);
    }

    async Task HandleRequest(Player player, object request)
    {
        switch (request)
        {
            case LootToolsStateRequest:
                await PushState(player);
                break;
            case LootToolsPreferences prefs:
                await Apply(player, prefs);
                break;
            case LootMagnetRequest magnet:
                await Notify(player, await _service.Magnet(player, magnet.EntityIds, magnet.RadiusCells));
                break;
            case AoePickupRequest pickup:
                await Notify(player, await _service.Pickup(player, pickup.EntityIds, pickup.RadiusCells));
                break;
            case LootMergeRequest merge:
                bool automatic = false;
                int radius = merge.RadiusCells;
                if (merge.PassId != 0)
                {
                    var session = _sessions.GetOrCreateValue(player);
                    if (session.Pending is not { } pass || pass.PassId != merge.PassId) return;
                    session.Pending = null;
                    automatic = pass.Automatic;
                    if (session.Expires < Game.AreaTime(player) || (automatic && !_service.Preferences(player).AutoMergeEnabled))
                        return;
                    radius = pass.RadiusCells;
                }
                var outcome = await _service.Merge(player, merge.AllNearby ? null : merge.EntityIds, radius);
                if (!automatic || outcome.Severity == "Success") await Notify(player, outcome);
                break;
        }
    }

    async Task HandleCommand(Player player, string[] args)
    {
        var prefs = _service.Preferences(player);
        var settings = _service.Settings;
        Task Reply(string text) => Client.For(player).SendChat($"[Loot Tools] {text}");
        int Radius(int fallback) => args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int radius) ? radius : fallback;

        switch (args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status")
        {
            case "magnet":
                await Reply((await _service.Magnet(player, null, Radius(prefs.MagnetRadius))).Message);
                break;
            case "pickup":
                await Reply((await _service.Pickup(player, null, Radius(prefs.PickupRadius))).Message);
                break;
            case "merge":
                int radius = Radius(prefs.MergeRadius);
                if (prefs.ScopeMergeToFilter && _bridge.IsPluginReady(player) && LootToolsService.Eligible(player))
                    await RequestFilterPass(player, radius, automatic: false);
                else
                    await Reply((await _service.Merge(player, null, radius)).Message);
                break;
            case "automerge":
                bool? enabled = args.Length < 2 ? !prefs.AutoMergeEnabled : args[1].Trim().ToLowerInvariant() switch
                {
                    "on" or "true" or "1" or "enable" => true,
                    "off" or "false" or "0" or "disable" => false,
                    _ => null,
                };
                if (enabled is null)
                {
                    await Reply("Usage: /loottools automerge [on|off]");
                    break;
                }
                await Apply(player, prefs with { AutoMergeEnabled = enabled.Value });
                await Reply(enabled.Value && prefs.ScopeMergeToFilter && !_bridge.IsPluginReady(player)
                    ? "Auto-merge is waiting for the LECE Loot Tools filter."
                    : $"Auto-merge {(enabled.Value ? "enabled" : "disabled")} ({prefs.MergeRadius} cells).");
                break;
            case "status":
                await Reply($"Magnet {prefs.MagnetRadius}, pickup {prefs.PickupRadius}, merge {prefs.MergeRadius} cells. " +
                    $"Batch {settings.MaxBatchSize}, auto-merge {(prefs.AutoMergeEnabled ? "on" : "off")} " +
                    $"({settings.AutoMergeIntervalSeconds:0.##}s), filter only {(prefs.ScopeMergeToFilter ? "on" : "off")}. " +
                    (_bridge.IsPluginReady(player) ? "LECE connected." : "Chat only."));
                break;
            default:
                await Reply(Usage);
                break;
        }
    }
}
