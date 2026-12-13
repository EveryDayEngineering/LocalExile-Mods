using GameServer.Modding;
using GameServer.Core;

// Endless Strand: no exploding monsters for now. LocalExile doesn't play their suicide explosion yet (Unstable Larva cast it
// at range like a spell, with no run-up or delay), so every variety whose skills hold a suicide/kamikaze explosion, or that
// summons kamikazes (Merveil's Attendant → Unstable Larva), is taken out of the league's packs. The pack's other members
// fill its count, and a pack left with nobody is dropped, so the zone's own monsters of that level take its place.
// Remove this file's hook (or empty the pattern) once core plays them like live.
public sealed partial class EndlessStrandMod
{
    static readonly System.Text.RegularExpressions.Regex KamikazeSkill =
        new(@"Kamikaze|SuicideExplo|SuicideZombie|SelfDestruct", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static HashSet<int>? _kamikazes;
    static readonly object _kamikazeLock = new();

    // MonsterVarieties rows (the key pack entries use) whose granted skills match KamikazeSkill. Instance method (it logs);
    // read once on the first instance's packs, before anything else (Champions, Exiles) picks packs.
    HashSet<int> Kamikazes()
    {
        lock (_kamikazeLock)
        {
            if (_kamikazes is { } done) return done;
            var rows = new HashSet<int>();
            try
            {
                if (ClientTables.TableOrNull("MonsterVarieties") is { } varieties && ClientTables.TableOrNull("GrantedEffects") is { } effects)
                    foreach (var v in varieties)
                        if (!v.IsNull("GrantedEffectsKeys")
                            && v.Ints("GrantedEffectsKeys").Any(k => effects.Row(k)?.Text("Id") is { } e && KamikazeSkill.IsMatch(e)))
                            rows.Add(v.Index);
            }
            catch (Exception e) { _mod.Log($"endlessstrand: kamikaze list not read, packs unchanged: {e.GetBaseException().Message}"); rows.Clear(); }
            _mod.Log($"endlessstrand: {rows.Count} exploding monster varieties kept out of the league's packs");
            return _kamikazes = rows;
        }
    }

    // The pack without kamikazes; null when nobody is left.
    static PackCatalog.Pack? WithoutKamikazes(PackCatalog.Pack pack)
    {
        var k = _kamikazes ?? [];
        if (k.Count == 0 || !pack.Entries.Any(e => k.Contains(e.Variety)) && !pack.BossVarieties.Any(k.Contains)) return pack;
        var entries = pack.Entries.Where(e => !k.Contains(e.Variety)).ToList();
        if (entries.Count == 0) return null;
        return pack with
        {
            Entries = entries,
            FixedEntries = [.. pack.FixedEntries.Where(e => !k.Contains(e.Variety))],
            RandomEntries = [.. pack.RandomEntries.Where(e => !k.Contains(e.Variety))],
            BossVarieties = [.. pack.BossVarieties.Where(v => !k.Contains(v))],
        };
    }

    static List<(PackCatalog.Pack Pack, int Weight)> WithoutKamikazes(IEnumerable<(PackCatalog.Pack Pack, int Weight)> packs) =>
        [.. packs.Select(p => (Pack: WithoutKamikazes(p.Pack), p.Weight)).Where(p => p.Pack is not null).Select(p => (p.Pack!, p.Weight))];

    void HookNoKamikaze(string id)
    {
        // Registered last, so it sees the packs every other hook chose (Strand acts, Endless zones, the map picker).
        GameEvents.InstancePacks.Add(id, (player, area) =>
        {
            if (Kamikazes().Count == 0) return area;
            var scattered = WithoutKamikazes(area.Scattered);
            var pool = WithoutKamikazes(area.Pool);
            var named = new Dictionary<string, PackCatalog.Pack>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, pack) in area.Named) if (WithoutKamikazes(pack) is { } kept) named[name] = kept;
            int cut = area.Scattered.Count - scattered.Count + area.Pool.Count - pool.Count + area.Named.Count - named.Count;
            bool changed = cut > 0 || scattered.Zip(area.Scattered).Any(z => !ReferenceEquals(z.First.Pack, z.Second.Pack))
                || pool.Zip(area.Pool).Any(z => !ReferenceEquals(z.First.Pack, z.Second.Pack))
                || named.Any(n => !ReferenceEquals(n.Value, area.Named[n.Key]));
            if (!changed) return area;
            if (scattered.Count == 0 && area.Scattered.Count > 0) scattered = [.. area.Scattered];   // never leave a zone empty
            _mod.Log($"endlessstrand {Name(player)}: {area.AreaId}: exploding monsters taken out of its packs ({cut} pack(s) left empty and dropped)");
            return area with { Scattered = scattered, Pool = pool, Named = named };
        });
    }
}
