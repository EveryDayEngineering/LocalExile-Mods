using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Opulent Volatiles of the fountain of wealth (Wish for Prosperity) and of Pursuit: orbs of gold that flee from the
/// player, and a player who touches one turns it into a pile of gold (wiki Mirage). The variety's only skill,
/// GSGoldenVolatileExplosion, deals no damage (base_deal_no_damage), and the ordinary AI would make it an attack and add
/// a weapon shot; so they are spawned scripted (no chase, no attack) and this watch runs them.
/// </summary>
static class MirageVolatiles
{
    public const int Row = 10542;            // Metadata/Monsters/FaridunLeague/GoldenVolatile (Opulent Volatile)
    const double TouchCells = 7;              // a player this close touches it (cells, 10 to the metre)
    const double FleeCells = 40;              // a player this close makes it run
    const double WatchSeconds = 0.25;
    const double GoldMultiplier = 10;         // its pile against an ordinary normal monster's
    /// <summary>A rare's pile is always there and 6 times a normal's (ItemDrops.GoldRoll); a normal's drops only a quarter
    /// of the time, and a touched volatile always turns to gold.</summary>
    const double RareGoldTimes = 6;

    sealed class Herd
    {
        public readonly HashSet<uint> Ids = [];
        public readonly HashSet<uint> Touched = [];
        public readonly Dictionary<uint, double> RunsUntil = [];
        public readonly HashSet<uint> Ran = [];    // logged its first flight
        public readonly Dictionary<uint, long> Born = [];   // Environment.TickCount64 at spawn
    }

    /// <summary>A new volatile runs before it can be touched: the fountain wakes them next to the player who used it.</summary>
    const long GraceMilliseconds = 1500;

    static readonly ConditionalWeakTable<InstanceState, Herd> Herds = new();

    public static bool Is(MonsterCatalog.Variety variety) => variety.Row == Row;

    /// <summary>One volatile, scripted and watched.</summary>
    public static Task<uint> Spawn(Player player, MonsterCatalog.Variety variety, byte level, (int X, int Y) at) =>
        SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y, log: false, alone: false, scripted: true,
            placement: MonsterPlacement.Established, instanceOwned: true, owned: Owned(player.Instance));

    /// <summary>The spawn's callback that adds a volatile to its instance's herd.</summary>
    public static Action<uint, SpawnedMonster> Owned(InstanceState instance) => (id, _) =>
    {
        var herd = Herds.GetValue(instance, _ => new Herd());
        lock (herd)
        {
            herd.Ids.Add(id);
            herd.Born[id] = Environment.TickCount64;
        }
    };

    /// <summary>A touched volatile's kill rolls no ordinary loot: its pile is placed by <see cref="Touch"/>.</summary>
    public static bool Cancels(Player player, uint objectId)
    {
        if (objectId == 0 || player.Instance is not { } instance || !Herds.TryGetValue(instance, out var herd)) return false;
        lock (herd) return herd.Touched.Contains(objectId);
    }

    /// <summary>AreaTick in a mirage: volatiles near the player run from it, and one within reach is touched.</summary>
    public static Func<Player, double, Task>? Watch(Player player)
    {
        if (!MirageSource.IsMirage(player)) return null;
        long generation = MirageMod.Generation;
        double wait = 0;
        bool adopted = false;
        return (p, seconds) =>
        {
            if (!MirageMod.IsCurrent(generation)) return Task.CompletedTask;
            if ((wait -= seconds) > 0) return Task.CompletedTask;
            wait = WatchSeconds;
            if (p.Closed || p.LeavingArea || p.Instance is not { } instance) return Task.CompletedTask;
            // After a reload (or a saved instance) the herd is gone but its volatiles are still scripted: take them back.
            if (!adopted)
            {
                adopted = true;
                foreach (var (id, m) in p.Area.Monsters)
                    if (m.Scripted && m.Variety?.Row == Row && !m.Dead && m.Life > 0)
                    {
                        var adopt = Herds.GetValue(instance, _ => new Herd());
                        lock (adopt) adopt.Ids.Add(id);
                    }
            }
            if (!Herds.TryGetValue(instance, out var herd)) return Task.CompletedTask;
            uint[] ids;
            lock (herd)
            {
                if (herd.Ids.Count == 0) return Task.CompletedTask;
                ids = [.. herd.Ids];
            }
            double now = AreaTime(p);
            var here = p.Walk.Position(now);
            long tick = Environment.TickCount64;
            List<uint>? touch = null, run = null;
            foreach (uint id in ids)
            {
                if (!p.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0)
                {
                    lock (herd)
                    {
                        herd.Ids.Remove(id);
                        herd.RunsUntil.Remove(id);
                        herd.Ran.Remove(id);
                        herd.Born.Remove(id);
                    }
                    continue;
                }
                double distance = MirageObjects.Distance(here, m.Walk.Position(now));
                if (distance > FleeCells) continue;
                lock (herd)
                {
                    bool young = tick - herd.Born.GetValueOrDefault(id) < GraceMilliseconds;
                    if (distance <= TouchCells && !young) (touch ??= []).Add(id);
                    else if (herd.RunsUntil.GetValueOrDefault(id) <= now) (run ??= []).Add(id);
                }
            }
            // In the area's frame (a kill and a walk change the area's state), after this tick.
            if (touch is not null || run is not null)
                _ = MirageSource.Settle(AreaFrames.Start(() => MirageMod.IsCurrent(generation)
                    ? Act(p, instance, herd, touch, run, generation) : Task.CompletedTask));
            return Task.CompletedTask;
        };
    }

    static async Task Act(Player player, InstanceState instance, Herd herd, List<uint>? touch, List<uint>? run, long generation)
    {
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        foreach (uint id in touch ?? [])
        {
            if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            await Touch(player, instance, herd, id, generation);
        }
        foreach (uint id in run ?? [])
        {
            if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            await Run(player, herd, id);
        }
    }

    /// <summary>The player touches it: it dies by the ordinary path (its death, the kill's experience and events), its
    /// loot cancelled, and a pile of gold lies where it was.</summary>
    static async Task Touch(Player player, InstanceState instance, Herd herd, uint id, long generation)
    {
        if (!MirageMod.IsCurrent(generation) || !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) return;
        lock (herd)
        {
            if (!herd.Touched.Add(id)) return;
            herd.RunsUntil.Remove(id);
        }
        double now = AreaTime(player);
        var at = m.Walk.Position(now);
        byte level = m.Level;
        int damage = (int)Math.Min(int.MaxValue, m.Life);
        if (ApplyMonsterHitLocked(player, m, damage) is not { } hit)
        {
            lock (herd) herd.Touched.Remove(id);
            return;
        }
        await NotifyMonsterHit(player, id, m, hit, damage, "Mirage: an Opulent Volatile touched", log: false);
        if (hit.Life != 0 || !MirageMod.IsCurrent(generation))
        {
            lock (herd) herd.Touched.Remove(id);
            return;
        }
        lock (herd) { herd.Ids.Remove(id); herd.Ran.Remove(id); herd.Touched.Remove(id); }
        var live = !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)
            ? player : instance.InGamePlayers().FirstOrDefault();
        if (live is null) return;
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(live)
            || DropsFor(live).Gold(level, MonsterRarity.Rare, AreaRng(live), GoldMultiplier / RareGoldTimes) is not { } gold)
        {
            MirageMod.Log($"{CharacterName(live)}: touched an Opulent Volatile 0x{id:x} at ({at.X}, {at.Y}) (no loot)");
            return;
        }
        var spot = live.Layout.Near(at);
        var ground = new WorldItemObject(spot.X, spot.Y, gold.Item);
        uint gid = instance.Ground.Add(ground, live, shared: true);
        MirageMod.Log($"{CharacterName(live)}: touched an Opulent Volatile 0x{id:x} at ({at.X}, {at.Y}); it turns to {gold.Item.StackSize} gold");
        await PresentDrops(live, [(gid, ground, "Mirage: an Opulent Volatile turns to gold")], 0.2);
    }

    /// <summary>It runs from the player: to a floor cell away from it (the game's flee point), along a clear line.</summary>
    static async Task Run(Player player, Herd herd, uint id)
    {
        if (player.Closed || player.LeavingArea || player.Instance is null || !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) return;
        double now = AreaTime(player);
        var from = m.Walk.Position(now);
        var away = player.Walk.Position(now);
        var layout = player.Layout;
        if (MonsterFlee.Point(from, away, (x, y) => ClearLine(layout, from, (x, y)), AreaRng(player)) is not { } to)
        {
            lock (herd) herd.RunsUntil[id] = now + 1;
            return;
        }
        double seconds = MirageObjects.Distance(from, to) / Math.Max(1, m.Walk.Speed);
        bool first;
        lock (herd)
        {
            herd.RunsUntil[id] = now + seconds;
            first = herd.Ran.Add(id);
        }
        if (first)
            MirageMod.Log($"{CharacterName(player)}: an Opulent Volatile 0x{id:x} runs from ({from.X}, {from.Y}) to ({to.X}, {to.Y})");
        m.Walk.Cancel(now);
        m.Walk.Slide(to.X, to.Y, seconds, now);
        await MirageSource.Quietly(() => SendWorldRecord(player, id,
            InstanceProtocol.MoveTo(id, to.X, to.Y, (float)seconds, InstanceProtocol.FollowTerrain), null));
    }

    /// <summary>Every cell on the straight line is floor: the slide goes through no wall.</summary>
    static bool ClearLine(AreaLayout layout, (int X, int Y) from, (int X, int Y) to)
    {
        int steps = (int)Math.Ceiling(MirageObjects.Distance(from, to));
        for (int i = 1; i <= steps; i++)
        {
            int x = from.X + (int)Math.Round((to.X - from.X) * (double)i / steps);
            int y = from.Y + (int)Math.Round((to.Y - from.Y) * (double)i / steps);
            if (!layout.WalkableFor(x, y, 1)) return false;
        }
        return true;
    }

    public static void Clear() => Herds.Clear();
}
