using System.Runtime.CompilerServices;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// 3.28.0e: "On first moving after entering a Mirage, a powerful shockwave will trigger to stun enemies near the
/// player." The game's skill is GSFaridunArrivalShockwave (GrantedEffects 7343): it always stuns and knocks back, with
/// +200% knockback distance and speed and +400% stun duration. The server plays its effect where the player first
/// steps away from the arrival, stuns the hostile monsters around and pushes them away.
/// </summary>
static class MirageShockwave
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Faridun/mechanics/initial_shockwave/shockwave.ao";
    // Estimates: the skill's stat set names no radius; six metres (a cell is 0.1 m) reaches what waits at an arrival.
    const double Radius = 60;
    const double EffectSeconds = 3;
    // A step: the player left its arrival cell by more than this.
    const double StepCells = 3;
    // Knockback's 0.4 m minimum (4 cells) with +200% distance.
    const int PushCells = 12;
    // A stun's 0.35 s with +400% duration; always lands (no stun threshold, no energy shield avoidance).
    static readonly StunHit Stun = new(1, DurationPct: 400, Guaranteed: true) { PreRolledWon = true };

    sealed class Armed(InstanceState instance, (int X, int Y)? from, long generation)
    {
        public readonly InstanceState Instance = instance;
        public (int X, int Y)? From = from;
        public readonly long Generation = generation;
    }

    static readonly ConditionalWeakTable<Player, Armed> Waiting = new();

    /// <summary>A player arrived in a Mirage: its first step sends out the shockwave.</summary>
    public static void Arm(Player player, InstanceState instance)
    {
        if (!MirageMod.IsCurrent(MirageMod.Generation)) return;
        (int X, int Y)? from = null;
        try { from = player.Walk.Position(AreaTime(player)); }
        catch (InvalidOperationException) { }
        Waiting.AddOrUpdate(player, new Armed(instance, from, MirageMod.Generation));
    }

    public static void Clear() => Waiting.Clear();

    /// <summary>In the Mirage's watch: once the armed player has stepped away from where it arrived, the shockwave fires
    /// (in the area's frame, after this tick).</summary>
    public static void Check(Player player, (int X, int Y) here)
    {
        if (!Waiting.TryGetValue(player, out var armed)) return;
        if (!MirageMod.IsCurrent(armed.Generation) || !ReferenceEquals(player.Instance, armed.Instance))
        {
            Waiting.Remove(player);
            return;
        }
        if (armed.From is not { } from)
        {
            armed.From = here;
            return;
        }
        if (MirageObjects.Distance(from, here) < StepCells) return;
        Waiting.Remove(player);
        _ = MirageSource.Settle(AreaFrames.Start(() => MirageMod.IsCurrent(armed.Generation)
            ? Fire(player, armed.Instance, armed.Generation) : Task.CompletedTask));
    }

    static async Task Fire(Player player, InstanceState instance, long generation)
    {
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        // The effect goes out alongside the stun and push, not before them: a failed effect must not cost the shockwave.
        var effect = Effect(player, at);
        var stunned = new List<(uint Id, SpawnedMonster Monster)>();
        int pushed = 0;
        lock (player.Area.Monsters)
            foreach (var (id, m) in player.Area.MonstersNear(at, Radius))
            {
                if (m.WorldHidden || m.OwnerId is not null || !m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable) continue;
                // MonstersNear is a candidate query (a grid cell and some slack): the radius is tested here.
                var position = m.Walk.Position(now);
                double dx = position.X - at.X, dy = position.Y - at.Y;
                if (dx * dx + dy * dy > (double)Radius * Radius) continue;
                stunned.Add((id, m));
                // Only a monster the stun reaches is pushed: the stun cancels its action, the push alone would not.
                if (!Pushable(m, now) || !HitReaction.CanStun(m, now) || m.HitAnimations.Count == 0) continue;
                int size = Math.Max(0, LivingCollision.Size(m));
                if (Destination(player, at, position, size) is not { } to) continue;
                // The public overload a mod uses (no area): the next AI tick presents the move.
                KnockbackCommitLocked(m, to, now);
                player.Area.Grid.Set(new EntityId(id), to, m.StopRange);
                pushed++;
            }
        var flinches = stunned.Select(s => SendMonsterFlinch(player, s.Id, s.Monster, Stun, log: false));
        await Task.WhenAll(flinches.Append(effect));
        if (!MirageMod.IsCurrent(generation)) return;
        MirageMod.Log($"Mirage: {CharacterName(player)}'s first step sends out the shockwave at ({at.X}, {at.Y}): "
            + $"{stunned.Count} monster(s) stunned, {pushed} pushed back");
    }

    static async Task Effect(Player player, (int X, int Y) at)
    {
        try
        {
            await PlayEffect(player, Art, at, EffectSeconds);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MirageMod.Log($"Mirage: the shockwave's effect could not be played: {ex.Message}");
        }
    }

    /// <summary>What knockback itself may move (Game.KnockbackAllowed, which a mod cannot call): not staged, scripted or
    /// asleep, not immobile, not in a swing that cannot be knocked back, and not immune by its boss row or a mod.</summary>
    static bool Pushable(SpawnedMonster m, double now) =>
        !m.StageRunning && !m.Scripted && !m.Asleep
        && m.Variety is not ({ MovementSpeed: 0 } or { Immobile: true })
        && !(m.KnockbackImmuneSwing == m.ActionGeneration && m.SwingGeneration == m.ActionGeneration
            && now >= m.SwingOrderedAt && now < m.BusyUntil)
        && !BossMods.KnockbackImmune(m.Variety) && m.Effects[global::Stat.CannotBeKnockedBack] <= 0;

    /// <summary>Away from <paramref name="centre"/>, step by step up to <see cref="PushCells"/>, stopping at the first
    /// cell the monster cannot stand on (Game.KnockbackDestination's walk), so it never goes through a wall.</summary>
    static (int X, int Y)? Destination(Player player, (int X, int Y) centre, (int X, int Y) at, int size)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return null;
        dx /= length;
        dy /= length;
        (int X, int Y)? best = null;
        for (int step = 1; step <= PushCells; step++)
        {
            var cell = ((int)Math.Round(at.X + dx * step), (int)Math.Round(at.Y + dy * step));
            if (cell == at) continue;
            if (!player.Layout.WalkableFor(cell.Item1, cell.Item2, size) || player.Barrier.Contains(cell)) break;
            best = cell;
        }
        return best;
    }
}
