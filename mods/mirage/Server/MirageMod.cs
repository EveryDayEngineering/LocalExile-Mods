using GameServer.Modding;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Mirage league (3.28) as content for every league: a captive djinn in maps, Varashta's Wishes, the Mirage
/// of the map with its Astral Chain, Zarokh's anomalies and the Djinn's caches.
/// </summary>
public sealed class MirageMod : IMod, IDisposable
{
    internal static MirageSettings Settings { get; private set; } = new();
    static Action<string>? _log;

    internal static void Log(string message) => _log?.Invoke(message);

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        Settings = MirageSettings.Clamp(mod.Settings<MirageSettings>());
        _log = mod.Log;

        mod.Lifetime.Own(GameEvents.AreaRuleset.Add(id, MirageSource.Ruleset));
        mod.Lifetime.Own(GameEvents.AreaPopulated.Add(id, area =>
        {
            MirageSource.Populated(area);
            MirageRealm.Populated(area);
            return Task.CompletedTask;
        }));
        mod.Lifetime.Own(GameEvents.AreaGenerated.Add(id, async player =>
        {
            await MirageSource.Generated(player);
            await MirageRealm.Generated(player);
        }));
        mod.Lifetime.Own(GameEvents.PlayerEntered.Add(id, async player =>
        {
            await MirageSource.Entered(player);
            await MirageRealm.Entered(player);
        }));
        mod.Lifetime.Own(GameEvents.MonsterKilled.Add(id, async kill =>
        {
            await MirageSource.Killed(kill);
            await MirageRealm.Killed(kill);
        }));
        mod.Lifetime.Own(GameEvents.RulesetEvent.Add(id, MirageSource.RulesetEvent));
        mod.Lifetime.Own(GameEvents.RulesetAction(MirageData.RulesetRow).Add(id, MirageSource.Action));
        mod.Lifetime.Own(GameEvents.ObjectUse.Add(id, async (player, use, requestedAt) =>
            await MirageSource.Use(player, use, requestedAt) || await MirageRealm.Use(player, use, requestedAt)));
        mod.Lifetime.Own(GameEvents.PortalBlocked.Add(id, MirageSource.IsMirage));
        mod.Lifetime.Own(GameEvents.GrantedSkills.Add(id, MirageRealm.Skills));

        // A reload while players are in a map with the encounter (or in a mirage): the objects were removed by the old
        // load's cleanup, so each such player builds them again from the instance's ContentState on its next frame.
        // Only the players already in an area now: later arrivals build through AreaGenerated / PlayerEntered.
        var present = new System.Collections.Concurrent.ConcurrentDictionary<Player, byte>(
            global::Program.Instances.Snapshot().SelectMany(i => i.InGamePlayers()).Select(p => KeyValuePair.Create(p, (byte)0)));
        // In a mirage, each frame also watches for a player near one of Zarokh's anomalies.
        mod.Lifetime.Own(GameEvents.AreaTick.Add(id, player =>
        {
            var rebuild = present.TryRemove(player, out _) && (MirageSource.NeedsBuild(player) || MirageRealm.NeedsBuild(player)) ? Rebuild() : null;
            var watch = MirageRealm.Watch(player);
            if (rebuild is null || watch is null) return rebuild ?? watch;
            return async (p, seconds) =>
            {
                await rebuild(p, seconds);
                await watch(p, seconds);
            };
        }));
        mod.Lifetime.Own(new Cleanup(() =>
        {
            MirageSource.Clear();
            MirageRealm.Clear();
        }));

        mod.Log($"Mirage: a captive djinn in {Settings.mirage_chance}% of maps; {MirageTuning.For(null)}");
    }

    public void Dispose() => _log = null;

    /// <summary>Area work that builds the player's encounter once, in the area's frame after this tick.</summary>
    static Func<Player, double, Task> Rebuild()
    {
        int started = 0;
        return (player, seconds) =>
        {
            if (Interlocked.Exchange(ref started, 1) == 0)
                _ = MirageSource.Settle(AreaFrames.Start(async () =>
                {
                    await MirageSource.Entered(player);
                    await MirageRealm.Entered(player);
                }));
            return Task.CompletedTask;
        };
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
