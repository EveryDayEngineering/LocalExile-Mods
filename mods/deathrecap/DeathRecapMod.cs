using System.Collections.Concurrent;
using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace LocalExile.Mods.DeathRecap;

/// <summary>
/// PoE2's Death Summary for PoE1. Records, for the last <see cref="WindowSeconds"/>, every monster hit on the player
/// (<see cref="GameEvents.MonsterHitTaken"/>) and every tick of damage over time (<see cref="GameEvents.PlayerDamageOverTime"/>:
/// bleeding is Physical, poison Chaos, ignite Fire, degens their own type). On death it builds the recap (damage taken
/// and how fast, each type taken and mitigated with its over-time part, the attackers, the debuffs and what they dealt,
/// the killing blow), opens the LECE panel when the client has it, and keeps it for /recap.
/// </summary>
public sealed class DeathRecapMod : IMod, IDisposable
{
    const double WindowSeconds = 10;
    const double TickBucketSeconds = 0.25; // over-time damage arrives every frame: kept in quarter-second buckets
    const double DebuffRefreshSeconds = 0.5; // non-lethal debuff snapshot cadence (lethal hits snapshot immediately)
    const string Usage = "/recap (your last death: damage taken by type and by attacker)";

    // DeathRecapProtocol.Types order: Physical, Fire, Cold, Lightning, Chaos.
    static readonly DamageType[] Order = [DamageType.Physical, DamageType.Fire, DamageType.Cold, DamageType.Lightning, DamageType.Chaos];

    internal readonly record struct Hit(
        double Now, string Attacker, int Damage,
        int T0, int T1, int T2, int T3, int T4,
        int M0, int M1, int M2, int M3, int M4)
    {
        public int TakenAt(int i) => i switch { 0 => T0, 1 => T1, 2 => T2, 3 => T3, _ => T4 };
        public int MitigatedAt(int i) => i switch { 0 => M0, 1 => M1, 2 => M2, 3 => M3, _ => M4 };
    }

    /// <summary>Damage over time of one type and source within one bucket.</summary>
    internal sealed class Tick(double start, int type, string source)
    {
        public readonly double Start = start;
        public double Now = start;
        public readonly int Type = type;
        public readonly string Source = source;
        public int Amount;
    }

    sealed class State
    {
        public readonly object Gate = new();
        public readonly Queue<Hit> Hits = new();
        public readonly Queue<Tick> Ticks = new();
        public readonly Tick?[] LastTick = new Tick?[5]; // O(1) current bucket per damage type
        public DeathRecapNotification? Last;
        public DeathRecapDebuff[] Debuffs = []; // as of the lethal hit or latest throttled refresh
        public double DebuffsAt = double.NegativeInfinity;
    }

    readonly ConcurrentDictionary<string, State> _states = new(StringComparer.Ordinal);
    readonly NativeBridgeProtocol _bridge = new();
    readonly List<IDisposable> _subscriptions = [];

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _subscriptions.Add(GameEvents.MonsterHitTaken.Add(id, OnHit));
        _subscriptions.Add(GameEvents.PlayerDamageOverTime.Add(id, OnDamageOverTime));
        _subscriptions.Add(GameEvents.PlayerDeath.Add(id, OnDeath));
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, (player, _) => { _bridge.Remove(player); return Task.CompletedTask; }));
        _subscriptions.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(id, _bridge.TryHandleRulesetActionAsync));
        _subscriptions.Add(GameEvents.Command(id, "recap", Usage, async (player, _) =>
        {
            var last = StateOf(player) is { } s ? s.Last : null;
            foreach (string line in last is null ? ["No death recorded yet this session."] : Describe(last))
                await player.Commands!.Reply(line);
            if (last is not null && _bridge.IsPluginReady(player)) await _bridge.SendRecapAsync(player, last with { OpenPanel = true });
        }));
    }

    public void Dispose()
    {
        foreach (var sub in _subscriptions) sub.Dispose();
        _subscriptions.Clear();
        _bridge.Clear();
        _states.Clear();
    }

    State? StateOf(Player player) => _states.GetValueOrDefault(Program.CharacterName(player));

    static int TypeIndex(DamageType type) => type switch
    {
        DamageType.Physical => 0,
        DamageType.Fire => 1,
        DamageType.Cold => 2,
        DamageType.Lightning => 3,
        DamageType.Chaos => 4,
        _ => -1,
    };

    // Under the combat lock: zero-allocation struct enqueue, debuffs captured immediately on lethal hits or at 2 Hz.
    void OnHit(MonsterHitTaken hit)
    {
        if (hit.Damage <= 0) return;
        double t0 = Math.Max(0, hit.Taken[DamageType.Physical].Min);
        double t1 = Math.Max(0, hit.Taken[DamageType.Fire].Min);
        double t2 = Math.Max(0, hit.Taken[DamageType.Cold].Min);
        double t3 = Math.Max(0, hit.Taken[DamageType.Lightning].Min);
        double t4 = Math.Max(0, hit.Taken[DamageType.Chaos].Min);
        double landedTotal = t0 + t1 + t2 + t3 + t4;
        // Taken is per type before the last whole-hit scalings (fortification, guards); spread the final total over it.
        double scale = landedTotal > 0 ? hit.Damage / landedTotal : 0;
        int tk0 = (int)Math.Round(t0 * scale), m0 = Math.Max(0, (int)Math.Round(hit.Incoming[DamageType.Physical].Min) - tk0);
        int tk1 = (int)Math.Round(t1 * scale), m1 = Math.Max(0, (int)Math.Round(hit.Incoming[DamageType.Fire].Min) - tk1);
        int tk2 = (int)Math.Round(t2 * scale), m2 = Math.Max(0, (int)Math.Round(hit.Incoming[DamageType.Cold].Min) - tk2);
        int tk3 = (int)Math.Round(t3 * scale), m3 = Math.Max(0, (int)Math.Round(hit.Incoming[DamageType.Lightning].Min) - tk3);
        int tk4 = (int)Math.Round(t4 * scale), m4 = Math.Max(0, (int)Math.Round(hit.Incoming[DamageType.Chaos].Min) - tk4);

        var state = _states.GetOrAdd(Program.CharacterName(hit.Player), static _ => new State());
        DeathRecapDebuff[]? debuffs = null;
        if (hit.Player.PlayerLife == 0 || hit.Now - state.DebuffsAt >= DebuffRefreshSeconds)
            debuffs = Debuffs(hit.Player, hit.Now);
        var entry = new Hit(hit.Now, NameOf(hit.Attacker), hit.Damage, tk0, tk1, tk2, tk3, tk4, m0, m1, m2, m3, m4);
        lock (state.Gate)
        {
            if (debuffs is not null) { state.Debuffs = debuffs; state.DebuffsAt = hit.Now; }
            state.Hits.Enqueue(entry);
            Prune(state, hit.Now);
        }
    }

    // Under the combat lock, every frame a damage over time ticks: O(1) bucket add, debuff refresh on lethal or at 2 Hz.
    void OnDamageOverTime(Player player, DamageType type, int amount, double now)
    {
        int index = TypeIndex(type);
        if (index < 0 || amount <= 0) return;
        string source = SourceOf(player, type, now);
        var state = _states.GetOrAdd(Program.CharacterName(player), static _ => new State());
        DeathRecapDebuff[]? debuffs = null;
        if (player.PlayerLife <= (uint)amount || now - state.DebuffsAt >= DebuffRefreshSeconds)
            debuffs = Debuffs(player, now);
        lock (state.Gate)
        {
            if (debuffs is not null) { state.Debuffs = debuffs; state.DebuffsAt = now; }
            var bucket = state.LastTick[index];
            if (bucket is null || !string.Equals(bucket.Source, source, StringComparison.Ordinal) || now - bucket.Start >= TickBucketSeconds)
            {
                bucket = new Tick(now, index, source);
                state.Ticks.Enqueue(bucket);
                state.LastTick[index] = bucket;
            }
            bucket.Amount += amount;
            bucket.Now = now;
            Prune(state, now);
        }
    }

    static void Prune(State state, double now)
    {
        while (state.Hits.TryPeek(out var old) && now - old.Now > WindowSeconds) state.Hits.Dequeue();
        while (state.Ticks.TryPeek(out var old) && now - old.Now > WindowSeconds)
        {
            state.Ticks.Dequeue();
            if (ReferenceEquals(state.LastTick[old.Type], old)) state.LastTick[old.Type] = null;
        }
    }

    /// <summary>What a tick of damage over time came from, by the ailments the player has as it ticks.</summary>
    static string SourceOf(Player player, DamageType type, double now) => type switch
    {
        DamageType.Physical => player.IncomingAilments.Bleeding(now) ? "Bleeding"
            : Game.PlayerCorruptedBloodInfo(player, now).Stacks > 0 ? "Corrupted Blood" : "Physical degeneration",
        DamageType.Chaos => player.IncomingAilments.PoisonStacks(now) > 0 ? "Poison"
            : Game.PlayerDecayInfo(player, now).Active ? "Decay" : "Chaos degeneration",
        DamageType.Fire => player.ElementalAilments.ActiveIgnites(now) > 0 ? "Ignite" : "Burning",
        _ => $"{type} degeneration",
    };

    async Task OnDeath(PlayerDiedContext death)
    {
        var player = death.Player;
        var state = _states.GetOrAdd(Program.CharacterName(player), static _ => new State());
        Hit[] hits;
        Tick[] ticks;
        DeathRecapDebuff[] debuffs;
        lock (state.Gate)
        {
            hits = [.. state.Hits];
            ticks = [.. state.Ticks];
            debuffs = state.Debuffs;
            state.Hits.Clear();
            state.Ticks.Clear();
            Array.Clear(state.LastTick);
            state.Debuffs = [];
            state.DebuffsAt = double.NegativeInfinity;
        }
        var recap = Build(hits, ticks, debuffs);
        lock (state.Gate) state.Last = recap;

        if (_bridge.IsPluginReady(player)) await _bridge.SendRecapAsync(player, recap);
        if (player.Commands is { } chat)
            await chat.Reply(recap.TotalDamage == 0
                ? "Death Recap: no damage recorded in your last 10 seconds."
                : string.Create(CultureInfo.InvariantCulture,
                    $"Death Recap: took {recap.TotalDamage:N0} damage in {recap.Seconds:0.0} seconds from {recap.Hits} hits and damage over time. {recap.KillingBlow}. /recap for details."));
    }

    sealed class AttackerAcc(string name)
    {
        public readonly string Name = name;
        public int Hits, Damage, T0, T1, T2, T3, T4;
    }

    internal static DeathRecapNotification Build(IReadOnlyList<Hit> hits, IReadOnlyList<Tick> ticks, IReadOnlyList<DeathRecapDebuff> debuffs)
    {
        var c = CultureInfo.InvariantCulture;
        if (hits.Count == 0 && ticks.Count == 0)
            return new(0, 0, 0, [.. DeathRecapProtocol.Types.Select(t => new DeathRecapType(t, 0, 0))], [], "No damage recorded", []);

        Span<int> taken = stackalloc int[5];
        Span<int> mitigated = stackalloc int[5];
        Span<int> overTime = stackalloc int[5];
        var attackerMap = new Dictionary<string, AttackerAcc>(Math.Min(hits.Count, 16), StringComparer.Ordinal);

        for (int h = 0; h < hits.Count; h++)
        {
            var hit = hits[h];
            taken[0] += hit.T0; taken[1] += hit.T1; taken[2] += hit.T2; taken[3] += hit.T3; taken[4] += hit.T4;
            mitigated[0] += hit.M0; mitigated[1] += hit.M1; mitigated[2] += hit.M2; mitigated[3] += hit.M3; mitigated[4] += hit.M4;
            if (!attackerMap.TryGetValue(hit.Attacker, out var acc))
                attackerMap[hit.Attacker] = acc = new AttackerAcc(hit.Attacker);
            acc.Hits++;
            acc.Damage += hit.Damage;
            acc.T0 += hit.T0; acc.T1 += hit.T1; acc.T2 += hit.T2; acc.T3 += hit.T3; acc.T4 += hit.T4;
        }

        var dealt = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, int>?[] typeSources = new Dictionary<string, int>?[5];
        Tick? lastTick = null;
        for (int k = 0; k < ticks.Count; k++)
        {
            var tick = ticks[k];
            overTime[tick.Type] += tick.Amount;
            taken[tick.Type] += tick.Amount;
            dealt[tick.Source] = dealt.GetValueOrDefault(tick.Source) + tick.Amount;
            var map = typeSources[tick.Type] ??= new Dictionary<string, int>(StringComparer.Ordinal);
            map[tick.Source] = map.GetValueOrDefault(tick.Source) + tick.Amount;
            if (lastTick is null || tick.Now > lastTick.Now) lastTick = tick;
        }

        var types = new DeathRecapType[5];
        int totalDamage = 0;
        for (int i = 0; i < 5; i++)
        {
            totalDamage += taken[i];
            string sources = "";
            if (typeSources[i] is { Count: > 0 } srcMap)
            {
                if (srcMap.Count == 1)
                {
                    var only = srcMap.First();
                    sources = string.Create(c, $"{only.Key} {only.Value:N0}");
                }
                else
                {
                    var sorted = new List<KeyValuePair<string, int>>(srcMap);
                    sorted.Sort((a, b) => b.Value.CompareTo(a.Value));
                    sources = string.Join(", ", sorted.Select(s => string.Create(c, $"{s.Key} {s.Value:N0}")));
                }
            }
            types[i] = new DeathRecapType(DeathRecapProtocol.Types[i], taken[i], mitigated[i], overTime[i], sources);
        }

        var attackers = new List<DeathRecapAttacker>(attackerMap.Count);
        foreach (var acc in attackerMap.Values)
            attackers.Add(new DeathRecapAttacker(acc.Name, acc.Hits, acc.Damage, acc.T0, acc.T1, acc.T2, acc.T3, acc.T4));
        attackers.Sort((a, b) => b.Damage.CompareTo(a.Damage));

        // Each damaging debuff gets what it dealt over the window, paired with its type's row.
        var paired = new List<DeathRecapDebuff>(debuffs.Count + 2);
        for (int i = 0; i < debuffs.Count; i++)
        {
            var d = debuffs[i];
            if (DebuffSource(d.Kind) is { } src && dealt.GetValueOrDefault(src.Source) is > 0 and var amount)
                paired.Add(d with { Lines = [.. d.Lines, string.Create(c, $"Dealt {amount:N0} {src.Type} over time")] });
            else
                paired.Add(d);
        }
        foreach (var (kind, source, type) in DamagingDebuffs)
        {
            if (dealt.GetValueOrDefault(source) is > 0 and var amount)
            {
                bool exists = false;
                for (int i = 0; i < paired.Count; i++)
                    if (paired[i].Kind == kind) { exists = true; break; }
                if (!exists)
                    paired.Add(new(kind, kind, [string.Create(c, $"Dealt {amount:N0} {type} over time"), "Expired before death"]));
            }
        }

        double first = Math.Min(hits.Count > 0 ? hits[0].Now : double.MaxValue, ticks.Count > 0 ? ticks[0].Start : double.MaxValue);
        double lastHitAt = hits.Count > 0 ? hits[^1].Now : double.MinValue;
        string killing;
        double end;
        if (lastTick is not null && lastTick.Now > lastHitAt)
        {
            killing = string.Create(c, $"Killing blow: {lastTick.Source}, {lastTick.Amount:N0} ({DeathRecapProtocol.Types[lastTick.Type]} over time)");
            end = lastTick.Now;
        }
        else
        {
            var last = hits[^1];
            int top = 0, topVal = last.T0;
            for (int i = 1; i < 5; i++)
            {
                int v = last.TakenAt(i);
                if (v > topVal) { topVal = v; top = i; }
            }
            killing = string.Create(c, $"Killing blow: {last.Attacker}, {last.Damage:N0} ({DeathRecapProtocol.Types[top]})");
            end = last.Now;
        }
        return new(totalDamage, end - first, hits.Count, types, attackers, killing, paired);
    }

    static readonly (string Kind, string Source, string Type)[] DamagingDebuffs =
    [
        ("Bleeding", "Bleeding", "Physical"),
        ("CorruptedBlood", "Corrupted Blood", "Physical"),
        ("Poisoned", "Poison", "Chaos"),
        ("Decay", "Decay", "Chaos"),
        ("Ignited", "Ignite", "Fire"),
    ];

    /// <summary>The over-time source a damaging debuff deals, and its type; null for one that deals none.</summary>
    static (string Source, string Type)? DebuffSource(string kind) => kind switch
    {
        "Bleeding" => ("Bleeding", "Physical"),
        "CorruptedBlood" => ("Corrupted Blood", "Physical"),
        "Poisoned" => ("Poison", "Chaos"),
        "Decay" => ("Decay", "Chaos"),
        "Ignited" => ("Ignite", "Fire"),
        _ => null,
    };

    /// <summary>All active ailments and debuffs on the player: elemental ailments, alternate elemental ailments,
    /// damaging ailments/DoTs, Blind, and every active PlayerDebuff (Crushed, Maimed, Hindered, Withered, Exposures,
    /// Curses, Marks, Grounds, and boss/hazard debuffs).</summary>
    static DeathRecapDebuff[] Debuffs(Player player, double now)
    {
        var c = CultureInfo.InvariantCulture;
        List<DeathRecapDebuff>? list = null;
        void Add(DeathRecapDebuff d) => (list ??= new List<DeathRecapDebuff>(8)).Add(d);

        // 1. Elemental ailments (Ignite, Freeze, Chill, Shock)
        if (player.ElementalAilments.HasEffects)
        {
            var (ignite, chill, freeze, shock) = player.ElementalAilments.Snapshot(now);
            if (ignite)
            {
                double igniteDps = player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now);
                Add(new("Ignited", "Ignited", [igniteDps > 0
                    ? string.Create(c, $"{igniteDps:N0} Fire per second")
                    : "Fire damage over time"]));
            }
            if (freeze) Add(new("Frozen", "Frozen", ["Cannot act"]));
            if (chill > 0) Add(new("Chilled", string.Create(c, $"Chilled ({chill}%)"), [string.Create(c, $"{chill}% reduced Action Speed")]));
            if (shock > 0) Add(new("Shocked", string.Create(c, $"Shocked ({shock}%)"), [string.Create(c, $"{shock}% increased Damage taken")]));
        }

        // 2. Alternate elemental ailments (Scorch, Brittle, Sap)
        if ((int)player.RuleAilments.Magnitude((int)Game.AlternateKind.Scorch, now) is > 0 and var scorch)
            Add(new("Scorched", string.Create(c, $"Scorched ({scorch}%)"), [string.Create(c, $"-{scorch}% to Elemental Resistances")]));
        if (player.RuleAilments.Magnitude((int)Game.AlternateKind.Brittle, now) is > 0 and var brittleRaw)
        {
            double brittle = brittleRaw / 100.0;
            Add(new("Brittle", string.Create(c, $"Brittle (+{brittle:0.#}%)"), [string.Create(c, $"+{brittle:0.#}% Critical Strike Chance taken")]));
        }
        if ((int)player.RuleAilments.Magnitude((int)Game.AlternateKind.Sap, now) is > 0 and var sap)
            Add(new("Sapped", string.Create(c, $"Sapped ({sap}%)"), [string.Create(c, $"{sap}% less Damage dealt")]));

        // 3. Damaging ailments & DoT debuffs (Bleeding, Poison, Corrupted Blood, Decay)
        var ailments = player.IncomingAilments;
        if (!ailments.Idle)
        {
            if (ailments.Bleeding(now))
                Add(new("Bleeding", "Bleeding", [
                    string.Create(c, $"{ailments.BleedPerSecond(now):N0} Physical per second"),
                    string.Create(c, $"{Math.Max(0, ailments.BleedingUntil(now) - now):0.0}s remaining")]));
            if (ailments.PoisonStacks(now) is > 0 and var poisons)
                Add(new("Poisoned", poisons == 1 ? "Poisoned" : string.Create(c, $"Poisoned x{poisons}"), [
                    string.Create(c, $"{poisons} stack{(poisons == 1 ? "" : "s")}"),
                    string.Create(c, $"{ailments.PoisonPerSecond(now):N0} Chaos per second"),
                    string.Create(c, $"{Math.Max(0, ailments.PoisonUntil(now) - now):0.0}s remaining")]));
        }
        var cb = Game.PlayerCorruptedBloodInfo(player, now);
        if (cb.Stacks > 0)
            Add(new("CorruptedBlood", cb.Stacks == 1 ? "Corrupted Blood" : string.Create(c, $"Corrupted Blood x{cb.Stacks}"), [
                string.Create(c, $"{cb.Stacks} stack{(cb.Stacks == 1 ? "" : "s")}"),
                string.Create(c, $"{cb.Dps:N0} Physical per second"),
                string.Create(c, $"{Math.Max(0, cb.Until - now):0.0}s remaining")]));
        var decay = Game.PlayerDecayInfo(player, now);
        if (decay.Active)
            Add(new("Decay", "Decay", [
                "Chaos damage over time",
                string.Create(c, $"{Math.Max(0, decay.Until - now):0.0}s remaining")]));

        // 4. Blind
        var blind = Game.PlayerBlindInfo(player);
        if (blind.Less > 0)
        {
            var lines = new List<string>(2) { string.Create(c, $"{blind.Less}% less Accuracy & Evasion") };
            if (double.IsFinite(blind.Until) && blind.Until > now)
                lines.Add(string.Create(c, $"{Math.Max(0, blind.Until - now):0.0}s remaining"));
            Add(new("Blinded", string.Create(c, $"Blinded ({blind.Less}%)"), lines));
        }

        // 5. All PlayerDebuffs (Crushed, Maimed, Hindered, Withered, Intimidated, Unnerved, Covered in Ash/Frost,
        //    Exposures, Curses/Marks/Silence, Marked for Death, Grounds, and boss/hazard debuffs).
        var activeDebuffs = Game.ActivePlayerDebuffs(player, now);
        if (activeDebuffs.Count > 0)
        {
            foreach (var group in activeDebuffs.GroupBy(d => d.Row))
            {
                if (DescribePlayerDebuff(group.Key, [.. group], now, c) is { } entry
                    && (list is null || !list.Any(existing => existing.Kind == entry.Kind && existing.Name == entry.Name)))
                    Add(entry);
            }
        }

        return list is null ? [] : [.. list];
    }

    static DeathRecapDebuff? DescribePlayerDebuff(ushort row, List<Game.PlayerDebuff> instances, double now, CultureInfo c)
    {
        var first = instances[0];
        var info = BuffRows.Of(row);
        string id = info?.Id ?? "";
        int stacks = instances.Count;
        double maxUntil = instances.Max(d => d.Until);
        string? rem = double.IsFinite(maxUntil) ? string.Create(c, $"{Math.Max(0, maxUntil - now):0.0}s remaining") : null;

        int SumStat(uint stat)
        {
            long sum = 0;
            foreach (var d in instances) sum += d.Stats.GetValueOrDefault(stat);
            return (int)Math.Clamp(sum, int.MinValue, int.MaxValue);
        }

        List<string> WithRem(params string[] lines)
        {
            var r = new List<string>(lines.Length + 1);
            foreach (string l in lines) if (!string.IsNullOrEmpty(l)) r.Add(l);
            if (rem is not null) r.Add(rem);
            return r;
        }

        // Combat non-damaging debuffs
        if (row == Game.CrushedBuffRow || id == "crushed")
        {
            int pct = Math.Abs(SumStat(Stat.BaseAdditionalPhysicalDamageReductionPct));
            if (pct == 0) pct = Game.CrushReductionPct;
            return new("Crushed", string.Create(c, $"Crushed ({pct}%)"),
                WithRem(string.Create(c, $"-{pct}% Physical Damage Reduction")));
        }
        if (row == Game.MaimedBuffRow || id == "maim")
        {
            int slow = Math.Abs(SumStat(Stat.BaseMovementVelocityPlusPct));
            int physTaken = SumStat(Stat.PhysicalDamageTakenPlusPct);
            var lines = new List<string>(3);
            lines.Add(slow > 0 ? string.Create(c, $"{slow}% reduced Movement Speed") : "30% reduced Movement Speed");
            if (physTaken > 0) lines.Add(string.Create(c, $"{physTaken}% increased Physical taken"));
            if (rem is not null) lines.Add(rem);
            return new("Maimed", slow > 0 ? string.Create(c, $"Maimed ({slow}%)") : "Maimed (30%)", lines);
        }
        if (row == 505 || id == "hinder")
        {
            int slow = Math.Abs(SumStat(Stat.BaseMovementVelocityPlusPct));
            if (slow == 0) slow = 30;
            return new("Hindered", string.Create(c, $"Hindered ({slow}%)"),
                WithRem(string.Create(c, $"{slow}% reduced Movement Speed")));
        }
        if (row == Game.IntimidatedBuffRow || id.StartsWith("intimidated", StringComparison.Ordinal))
            return new("Intimidated", "Intimidated (10%)", WithRem("10% increased Attack Damage taken"));
        if (row == Game.UnnervedBuffRow || id == "unnerved")
            return new("Unnerved", "Unnerved (10%)", WithRem("10% increased Spell Damage taken"));
        if (row == Game.CoveredInAshBuffRow || id == "cover_in_ash")
            return new("CoveredInAsh", "Covered in Ash (20%)", WithRem("20% increased Fire Damage taken", "20% less Movement Speed"));
        if (id == "cover_in_frost")
            return new("CoveredInFrost", "Covered in Frost (20%)", WithRem("20% increased Cold Damage taken"));
        if (id == "withered")
        {
            int chaosTaken = SumStat(Stat.ChaosDamageTakenPlusPct);
            if (chaosTaken == 0) chaosTaken = stacks * 6;
            return new("Withered", stacks == 1 ? string.Create(c, $"Withered ({chaosTaken}%)") : string.Create(c, $"Withered x{stacks} ({chaosTaken}%)"),
                WithRem(string.Create(c, $"{chaosTaken}% increased Chaos Damage taken")));
        }
        if (id == "blinded")
            return new("Blinded", "Blinded (20%)", WithRem("20% less Accuracy & Evasion"));
        if (id.Contains("debilitat", StringComparison.Ordinal))
            return new("Debilitated", "Debilitated", WithRem("10% less Damage dealt", "20% less Movement Speed"));

        // Exposures (BuffDefinitions 1268/1269/1270: reduced_fire/cold/lightning_resistance_from_skill)
        if (row == Game.ExposureBuffRows[0] || id is "reduced_fire_resistance_from_skill" || id.Contains("fire_exposure", StringComparison.Ordinal))
        {
            int val = Math.Abs(SumStat(Stat.BaseFireDamageResistancePct));
            return new("FireExposure", val > 0 ? string.Create(c, $"Fire Exposure ({val}%)") : "Fire Exposure",
                WithRem(val > 0 ? string.Create(c, $"-{val}% Fire Resistance") : "Reduced Fire Resistance"));
        }
        if (row == Game.ExposureBuffRows[1] || id is "reduced_cold_resistance_from_skill" || id.Contains("cold_exposure", StringComparison.Ordinal))
        {
            int val = Math.Abs(SumStat(Stat.BaseColdDamageResistancePct));
            return new("ColdExposure", val > 0 ? string.Create(c, $"Cold Exposure ({val}%)") : "Cold Exposure",
                WithRem(val > 0 ? string.Create(c, $"-{val}% Cold Resistance") : "Reduced Cold Resistance"));
        }
        if (row == Game.ExposureBuffRows[2] || id is "reduced_lightning_resistance_from_skill" || id.Contains("lightning_exposure", StringComparison.Ordinal))
        {
            int val = Math.Abs(SumStat(Stat.BaseLightningDamageResistancePct));
            return new("LightningExposure", val > 0 ? string.Create(c, $"Lightning Exposure ({val}%)") : "Lightning Exposure",
                WithRem(val > 0 ? string.Create(c, $"-{val}% Lightning Resistance") : "Reduced Lightning Resistance"));
        }

        // Curses & Marks
        if (id == "curse_vulnerability")
        {
            int pct = SumStat(Stat.PhysicalDamageTakenPlusPct);
            return new("Vulnerability", pct > 0 ? string.Create(c, $"Vulnerability ({pct}%)") : "Vulnerability",
                WithRem(pct > 0 ? string.Create(c, $"{pct}% increased Physical taken") : "Increased Physical Damage taken"));
        }
        if (id == "curse_temporal_chains")
        {
            int pct = Math.Abs(SumStat(Stat.TemporalChainsActionSpeedPlusPctFinal) - SumStat(Stat.ActionSpeedMinusPct));
            return new("TemporalChains", pct > 0 ? string.Create(c, $"Temporal Chains ({pct}%)") : "Temporal Chains",
                WithRem(pct > 0 ? string.Create(c, $"{pct}% less Action Speed") : "Reduced Action Speed"));
        }
        if (id == "curse_enfeeble")
            return new("Enfeeble", "Enfeeble", WithRem("Reduced Accuracy, Crit & Damage"));
        if (id == "curse_elemental_weakness")
        {
            int pct = Math.Abs(SumStat(Stat.BaseResistAllElementsPct));
            return new("ElementalWeakness", pct > 0 ? string.Create(c, $"Elemental Weakness ({pct}%)") : "Elemental Weakness",
                WithRem(pct > 0 ? string.Create(c, $"-{pct}% to Elemental Resistances") : "Reduced Elemental Resistances"));
        }
        if (id == "curse_fire_weakness")
        {
            int pct = Math.Abs(SumStat(Stat.BaseFireDamageResistancePct));
            return new("Flammability", pct > 0 ? string.Create(c, $"Flammability ({pct}%)") : "Flammability",
                WithRem(pct > 0 ? string.Create(c, $"-{pct}% Fire Resistance") : "Reduced Fire Resistance"));
        }
        if (id == "curse_cold_weakness")
        {
            int pct = Math.Abs(SumStat(Stat.BaseColdDamageResistancePct));
            return new("Frostbite", pct > 0 ? string.Create(c, $"Frostbite ({pct}%)") : "Frostbite",
                WithRem(pct > 0 ? string.Create(c, $"-{pct}% Cold Resistance") : "Reduced Cold Resistance"));
        }
        if (id == "curse_lightning_weakness")
        {
            int pct = Math.Abs(SumStat(Stat.BaseLightningDamageResistancePct));
            return new("Conductivity", pct > 0 ? string.Create(c, $"Conductivity ({pct}%)") : "Conductivity",
                WithRem(pct > 0 ? string.Create(c, $"-{pct}% Lightning Resistance") : "Reduced Lightning Resistance"));
        }
        if (id == "curse_chaos_weakness")
        {
            int pct = Math.Abs(SumStat(Stat.BaseChaosDamageResistancePct));
            return new("Despair", pct > 0 ? string.Create(c, $"Despair ({pct}%)") : "Despair",
                WithRem(pct > 0 ? string.Create(c, $"-{pct}% Chaos Resistance") : "Reduced Chaos Resistance"));
        }
        if (id is "curse_punishment" or "curse_newpunishment")
            return new("Punishment", "Punishment", WithRem("Increased Damage taken on Low Life"));
        if (id is "curse_silence" or "curse_aura_silence")
            return new("Silence", "Silence", WithRem("Cannot cast Spells or Warcries"));
        if (id == "player_marked_for_death")
            return new("MarkedForDeath", "Marked for Death (50%)", WithRem("50% increased Damage taken"));
        if (id.StartsWith("curse_", StringComparison.Ordinal))
            return new("Curse", PrettyId(id["curse_".Length..]), WithRem("Cursed"));

        // Hostile Grounds & Hazards
        if (id.Contains("ground_fire", StringComparison.Ordinal) || id.Contains("burning_ground", StringComparison.Ordinal))
            return new("BurningGround", "Burning Ground", WithRem("Fire damage over time"));
        if (id.Contains("caustic", StringComparison.Ordinal))
            return new("CausticGround", "Caustic Ground", WithRem("Chaos damage over time"));
        if (id.Contains("desecrat", StringComparison.Ordinal))
            return new("DesecratedGround", "Desecrated Ground", WithRem("Chaos damage over time"));
        if (id.Contains("chilled_ground", StringComparison.Ordinal) || id.Contains("ground_ice", StringComparison.Ordinal))
        {
            int pct = Math.Abs(SumStat(Stat.ActionSpeedMinusPct));
            return new("ChilledGround", pct > 0 ? string.Create(c, $"Chilled Ground ({pct}%)") : "Chilled Ground",
                WithRem(pct > 0 ? string.Create(c, $"{pct}% reduced Action Speed") : "Reduced Action Speed"));
        }
        if (id.Contains("shocked_ground", StringComparison.Ordinal) || id.Contains("ground_lightning", StringComparison.Ordinal))
            return new("ShockedGround", "Shocked Ground", WithRem("Increased Damage taken"));
        if (id.Contains("quicksand", StringComparison.Ordinal) || id.Contains("tar", StringComparison.Ordinal)
            || id.Contains("web", StringComparison.Ordinal) || id.Contains("temporal_bubble", StringComparison.Ordinal)
            || id.Contains("petrif", StringComparison.Ordinal) || id.Contains("tether", StringComparison.Ordinal))
        {
            int slow = Math.Abs(SumStat(Stat.BaseMovementVelocityPlusPct));
            string label = PrettyId(id);
            return new("Slowed", slow > 0 ? string.Create(c, $"{label} ({slow}%)") : label,
                WithRem(slow > 0 ? string.Create(c, $"{slow}% reduced Movement Speed") : "Movement impaired"));
        }

        // Fallback for any other visible PlayerDebuff row
        if (row == 0 || info is { Invisible: true }) return null;
        string name = id.Length > 0 ? PrettyId(id) : $"Debuff #{row}";
        return new("Other", stacks > 1 ? string.Create(c, $"{name} x{stacks}") : name, WithRem("Active debuff"));
    }

    static string PrettyId(string id)
    {
        var parts = id.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        return string.Join(' ', parts);
    }

    /// <summary>The recap as chat lines (the /recap command, and the panel's content for a client without LECE).</summary>
    internal static IEnumerable<string> Describe(DeathRecapNotification r)
    {
        var c = CultureInfo.InvariantCulture;
        yield return string.Create(c, $"Death Summary: taken {r.TotalDamage:N0} damage in {r.Seconds:0.0} seconds ({r.Hits} hits)");
        if (r.TotalDamage == 0) { yield return "No damage recorded in the last 10 seconds."; yield break; }
        yield return "Damage taken: " + string.Join(", ", r.Types.Where(t => t.Taken > 0).Select(t =>
            string.Create(c, $"{t.Type} {t.Taken:N0}{(t.OverTime > 0 ? $" ({t.OverTime:N0} over time)" : "")}")));
        foreach (var a in r.Attackers.Take(DeathRecapProtocol.AttackerRows))
            yield return string.Create(c, $"  {a.Name}: {a.Damage:N0} in {a.Hits} hit{(a.Hits == 1 ? "" : "s")} ({Pct(a.Damage, r.TotalDamage)}%)");
        foreach (var d in r.Debuffs) yield return $"  {d.Name}: {string.Join(", ", d.Lines)}";
        yield return r.KillingBlow;
    }

    internal static int Pct(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole);

    static string NameOf(SpawnedMonster m) => m.Variety?.Name is { Length: > 0 } name ? name : m.Label;
}
