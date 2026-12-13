using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the hex banes (Vulnerable, Shackled, Weakened) as real curses (design, Dec 10). Before, they rode on the
// map as map_player_has_level_X_* (core folds those quietly: a gem-level curse with curses' 40-50% cut on players, no
// icon; level 7 Elemental Weakness came to about -12%). Now every Strand/Endless zone entry puts the curse's own buff on
// the player (its icon in the debuff bar) with the monster version's numbers for the zone level: the Diabolist's
// Elemental Weakness (-20/-25/-30/-40% at zone 10/40/56/71), the Exiles' Vulnerability (25-39% more physical damage
// taken) and Temporal Chains (-20% action speed, buffs 25% slower). The bane's size no longer changes the strength.
public sealed partial class EndlessStrandMod
{
    static readonly bool HexCursesEnabled = true;
    const int HexCurseDelayMs = 1500;        // after entry: the player's own stats are built
    const double HexCurseSeconds = 7200;     // the buff goes with the area anyway

    sealed record HexCurse(string Key, string Name, ushort BuffRow, Func<int, Dictionary<uint, int>> Stats);

    static int HexStep(int zone, (int Zone, int Value)[] steps)
    {
        int v = steps[0].Value;
        foreach (var (z, x) in steps) if (zone >= z) v = x;
        return v;
    }

    // NecromancerElementalWeakness levels 1-4 (monster level 10/40/56/71); ExileVulnerability levels 1-30 (24-88).
    static readonly (int, int)[] HexEleWeak = [(0, -20), (40, -25), (56, -30), (71, -40)];
    static readonly (int, int)[] HexVuln = [(0, 25), (30, 26), (35, 27), (40, 28), (46, 29), (50, 30), (54, 31), (58, 32), (62, 33), (66, 34),
        (70, 35), (74, 36), (78, 37), (82, 38), (86, 39)];

    // Buff rows: core's MapHexes (79 Vulnerability, 69 Temporal Chains, 70 Elemental Weakness).
    static readonly HexCurse[] HexCurses =
    [
        new("hex_eleweak", "Elemental Weakness", 70, z => new() { [Stat.BaseResistAllElementsPct] = HexStep(z, HexEleWeak) }),
        new("hex_vuln", "Vulnerability", 79, z => new() { [Stat.PhysicalDamageTakenPlusPct] = HexStep(z, HexVuln) }),
        new("hex_temporal", "Temporal Chains", 69, _ => new() { [Stat.TemporalChainsActionSpeedPlusPctFinal] = -20, [Stat.BuffTimePassedPlusPctOtherThanTemporalChains] = -25 }),
    ];

    async Task ApplyHexCurses(Player player)
    {
        try
        {
            ulong here = player.InstanceNumber;
            await Task.Delay(HexCurseDelayMs, _stopping);
            if (player.Closed || player.LeavingArea || player.InstanceNumber != here || !IsStrand(player)) return;
            int zone = AreaLevel(player);
            var done = new List<string>();
            foreach (var h in HexCurses)
            {
                if (Math.Round(RogueTotal(player, h.Key)) <= 0) continue;
                var stats = h.Stats(zone);
                bool ok = await Program.WorldOf(player).ApplyTimedBuffAsync(player.Id, h.BuffRow, stats, HexCurseSeconds);
                done.Add($"{h.Name} ({string.Join(", ", stats.Select(s => $"{s.Key}={s.Value}"))}){(ok ? "" : " FAILED")}");
            }
            if (done.Count > 0) _mod.Log($"endlessstrand {Name(player)}: hex curses at zone {zone} in {here}: {string.Join("; ", done)}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: hex curses failed: {e.GetBaseException().Message}"); }
    }

    void HookHexes(string id)
    {
        if (!HexCursesEnabled) return;
        // The old way off: the keys stay (Forge and Pacts look them up), they just add no map stat.
        foreach (var h in HexCurses) if (RogueMapStats.ContainsKey(h.Key)) RogueMapStats[h.Key] = [];
        GameEvents.PlayerEntered.Add(id, player =>
        {
            if (IsStrand(player)) _ = ApplyHexCurses(player);
            return Task.CompletedTask;
        });
    }
}
