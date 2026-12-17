using GameServer.Core.Protocol.Instance;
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
    static volatile IModuleLifetime? _lifetime;

    internal static void Log(string message) => _log?.Invoke(message);

    /// <summary>This load's generation; a continuation captured under an older generation is stale and stops.</summary>
    internal static long Generation => _lifetime?.Generation ?? 0;

    internal static bool IsCurrent(long generation) =>
        _lifetime is { IsActive: true } lifetime && lifetime.Generation == generation;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        var lifetime = mod.Lifetime;
        _lifetime = lifetime;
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
        mod.Lifetime.Own(GameEvents.MonsterKilled.Add(id, Killed));
        // Minion, totem, damage over time and party kills raise only Kill. A guard counts once by its object id, so a
        // kill heard on both events counts once. The handler runs inside the kill's commit: the work goes in Later.
        mod.Lifetime.Own(GameEvents.Kill.Add(id, kill =>
        {
            MirageWishes.Kill(kill);
            if (!MirageSource.IsGuard(kill.VarietyId)) return;
            var monster = ModMonster(kill.Monster, kill.At);
            kill.Later(() => Killed(new MonsterKill(kill.Player, monster)));
        }));
        mod.Lifetime.Own(GameEvents.RulesetEvent.Add(id, MirageSource.RulesetEvent));
        mod.Lifetime.Own(GameEvents.NpcQuestConversation.Add(id, MirageSource.Conversation));
        mod.Lifetime.Own(GameEvents.RulesetAction(MirageData.RulesetRow).Add(id, MirageSource.Action));
        mod.Lifetime.Own(GameEvents.ObjectUse.Add(id, async (player, use, requestedAt) =>
            await MirageSource.Use(player, use, requestedAt) || await MirageRealm.Use(player, use, requestedAt)
            || await MirageWishes.Use(player, use, requestedAt) || await MirageReflection.Use(player, use, requestedAt)));
        mod.Lifetime.Own(GameEvents.PortalBlocked.Add(id, MirageSource.IsMirage));
        mod.Lifetime.Own(GameEvents.TravelRefusal.Add(id, MirageRealm.Refusal));
        mod.Lifetime.Own(GameEvents.GrantedSkills.Add(id, MirageRealm.Skills));
        mod.Lifetime.Own(GameEvents.GroundItemPreparing.Add(id, MirageMaps.Prepare));
        // The wishes' effects LocalExile does not apply itself (MirageWishes).
        mod.Lifetime.Own(MirageWishes.Overlay(id));
        mod.Lifetime.Own(GameEvents.Drops.Add(id, MirageWishes.Drops));
        mod.Lifetime.Own(GameEvents.ChestDrops.Add(id, MirageWishes.ChestDrops));
        // The Wish for Providence: the Nameless Seer's gift window (MirageProvidence).
        mod.Lifetime.Own(GameEvents.NpcOption.Add(id, MirageProvidence.Option));
        mod.Lifetime.Own(GameEvents.NpcDialogueClosing.Add(id, MirageProvidence.Close));
        mod.Lifetime.Own(GameEvents.PlayerDied.Add(id, (player, _) => MirageProvidence.Close(player)));
        mod.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, (player, _) => MirageProvidence.Close(player)));
        mod.Lifetime.Own(GameEvents.Packet(InstanceNpcs.BuyId).Add(id, MirageProvidence.Buy));
        mod.Lifetime.Own(GameEvents.Packet(InstanceNpcs.CtrlBuyId).Add(id, MirageProvidence.CtrlBuy));
        // The Wish for Reflection: the Reflecting Mist's window, in LakeRules (MirageReflection).
        mod.Lifetime.Own(GameEvents.AreaRuleset.Add(id, MirageReflection.Ruleset));
        mod.Lifetime.Own(GameEvents.RulesetAction(MirageReflection.LakeRules).Add(id, MirageReflection.Reflect));
        mod.Lifetime.Own(GameEvents.InventoryPick.Add(id, MirageReflection.Pick));
        mod.Lifetime.Own(GameEvents.Packet(0xfe).Add(id, MirageReflection.QuickPick));
        mod.Lifetime.Own(GameEvents.Packet(InstanceBench.CloseId).Add(id, MirageReflection.ClosePacket));
        mod.Lifetime.Own(GameEvents.PlayerDied.Add(id, async (player, _) => await MirageReflection.CloseWindow(player)));
        mod.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, async (player, _) => await MirageReflection.CloseWindow(player, leaving: true)));

        // A reload while players are in a map with the encounter (or in a mirage): the objects were removed by the old
        // load's cleanup, so each such player builds them again from the instance's ContentState on its next frame.
        // Only the players already in an area now: later arrivals build through AreaGenerated / PlayerEntered.
        var present = new System.Collections.Concurrent.ConcurrentDictionary<Player, byte>(
            global::Program.Instances.Snapshot().SelectMany(i => i.InGamePlayers()).Select(p => KeyValuePair.Create(p, (byte)0)));
        // In a mirage, each frame also watches for a player near one of Zarokh's anomalies and renews the wishes' buffs.
        mod.Lifetime.Own(GameEvents.AreaTick.Add(id, player =>
        {
            var rebuild = present.TryRemove(player, out _) && (MirageSource.NeedsBuild(player) || MirageRealm.NeedsBuild(player)) ? Rebuild() : null;
            Func<Player, double, Task>?[] work = [rebuild, MirageRealm.Watch(player), MirageWishes.Watch(player), MirageVolatiles.Watch(player)];
            var all = work.OfType<Func<Player, double, Task>>().ToArray();
            if (all.Length <= 1) return all.FirstOrDefault();
            return async (p, seconds) =>
            {
                foreach (var step in all) await step(p, seconds);
            };
        }));
        mod.Lifetime.Own(new Cleanup(() =>
        {
            if (ReferenceEquals(_lifetime, lifetime)) _lifetime = null;
            MirageSource.Clear();
            MirageRealm.Clear();
            MirageRegion.Clear();
            MirageWishes.Clear();
            MirageShockwave.Clear();
            MirageProvidence.Clear();
            MirageReflection.Clear();
            MirageVolatiles.Clear();
        }));

        mod.Log($"Mirage: a captive djinn in {(Settings.mirage_chance == MirageTuning.GameChance
            ? "the game's share of maps (5% of the Atlas's, 8% of older ones)" : $"{Settings.mirage_chance}% of maps")}; {MirageTuning.For(null)}; "
            + $"{Settings.empowered_chance}% of dropped maps are Empowered Mirage maps");
    }

    public void Dispose() => _log = null;

    static async Task Killed(MonsterKill kill)
    {
        await MirageSource.Killed(kill);
        await MirageRealm.Killed(kill);
    }

    /// <summary>Area work that builds the player's encounter once, in the area's frame after this tick.</summary>
    static Func<Player, double, Task> Rebuild()
    {
        int started = 0;
        long generation = MirageMod.Generation;
        return (player, seconds) =>
        {
            if (MirageMod.IsCurrent(generation) && Interlocked.Exchange(ref started, 1) == 0)
                _ = MirageSource.Settle(AreaFrames.Start(async () =>
                {
                    if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || player.Instance is null) return;
                    await MirageSource.Entered(player, arrival: false);
                    if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || player.Instance is null) return;
                    await MirageRealm.Entered(player, arrival: false);
                }));
            return Task.CompletedTask;
        };
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
