using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: Champion Strands (Phase 6). Which Strands, placement along the route, champion spawns.
public sealed partial class EndlessStrandMod
{
    // 6c Champion Strands (Boss Strands on hold): on the act boss ladder levels (13..67, once each) and every RepeatEvery-th
    // Depth from zone 68, the fort boss is replaced by a champion: a rare pack leader from the zone's own packs, rolled by the
    // server's rare roller with a Pantheon touch (core's map mod), bigger, on the minimap, more life, with its own magic pack.
    const string ChampionName = "Champion of the Strand";

    static readonly ActBoss RepeatChampion = new(0, RepeatFromLevel, "a Strand champion", [], []);

    const int ChampionPackMin = 4, ChampionPackMax = 7, ChampionAffixes = 7, ChampionScale = 80, EarlyTouchDepth = 10;
    static int ChampionAffixesAt(int depth) => depth <= 5 ? 3 : depth <= 10 ? 4 : depth <= 15 ? 5 : ChampionAffixes;   // Dec 11 (design)
      // base_actor_scale_+%

    static readonly double[] ChampionRoute = [0.30, 0.55, 0.80];   // where along the walkable route the champions stand

    const double RepeatUniqueChance = 0.25;   // a repeat Champion Strand's boss: unique chance (the act-level ones always drop one)

    static readonly string[] ChampionTouches =
    [
        "MonsterModLunarisTouched", "MonsterModSolarisTouched", "MonsterModArakaaliTouched",
        "MonsterModBrineKingTouched", "MonsterModTukohamaTouched", "MonsterModAbberathTouched",
        "MonsterModShakariTouched", "MonsterModInnocenceTouched", "MonsterModKitavaTouched",
    ];

    static int ChampionLifePct(int zone) => 100 + Math.Clamp((zone - 13) * 200 / 55, 0, 200);   // x2 life at zone 13 -> x4 from 68

    readonly Dictionary<string, ActBoss?> _champHere = new(StringComparer.Ordinal);

    readonly HashSet<ulong> _actChested = [];   // instance numbers whose x1.5 chest dropped (kept over a reload: State)

    ActBoss? ChampionOf(Player player, int zoneLevel)
    {
        if (BossStrandsEnabled || zoneLevel < BossFullLevel || InEndless(player)) return null;
        var p = Of(player);
        CatchUpLadder(player, p, zoneLevel);
        if (ActBosses.FirstOrDefault(b => !b.Endgame && zoneLevel >= b.Level && !p.Acts.Contains(b.Act)) is { } ladder) return ladder;
        return zoneLevel >= RepeatFromLevel && (p.Depth + 1) % RepeatEvery == 0 ? RepeatChampion : null;
    }

    // Ladder catch-up (Dec 7): a character far above the ladder owes only the LadderOwedMax highest ladder Champion Strands at or
    // below its zone; the older ones count as beaten (zone 45/67's Kitava flags are still set, as their clear would).
    const int LadderOwedMax = 2;

    void CatchUpLadder(Player player, Progress p, int zoneLevel)
    {
        List<ActBoss> skipped;
        lock (p.Acts)
        {
            var owed = ActBosses.Where(b => !b.Endgame && zoneLevel >= b.Level && !p.Acts.Contains(b.Act)).OrderBy(b => b.Level).ToList();
            if (owed.Count <= LadderOwedMax) return;
            skipped = owed.Take(owed.Count - LadderOwedMax).ToList();
            foreach (var b in skipped) p.Acts.Add(b.Act);
        }
        Save();
        var flags = skipped.Select(b => b.Flag).OfType<string>().ToList();
        if (flags.Count > 0) _ = Program.WorldOf(player).SetQuestFlagsAsync(flags);
        _mod.Log($"endlessstrand {Name(player)}: ladder catch-up at zone {zoneLevel}: acts {string.Join(", ", skipped.Select(b => b.Act))} counted as beaten{(flags.Count > 0 ? $", flags {string.Join(", ", flags)} set" : "")}");
    }

    ActBoss? ChampionHere(Player player)
    {
        if (!IsStrand(player) || InEndless(player)) return null;
        lock (_champHere) if (_champHere.TryGetValue(CharacterKey(player), out var cached)) return cached;
        return Game.MapRunOf(player) is { Area.Level: > 0 } m ? ChampionOf(player, m.Area.Level) : null;
    }

    // Champions this instance spawned: object ids, and their varieties as a fallback (the drop roll carries the variety's
    // name, not the champion's, and may carry no object id).
    sealed class ChampSet { public readonly HashSet<uint> Ids = []; public readonly HashSet<string> Varieties = new(StringComparer.Ordinal); }

    readonly Dictionary<ulong, ChampSet> _champs = [];   // by instance number (kept over a reload: State)

    bool IsChampion(Player player, MonsterInfo m)
    {
        ChampSet? c; lock (_champs) _champs.TryGetValue(player.InstanceNumber, out c); if (m.Rarity != MonsterRarity.Rare || c is null) return false;
        lock (c.Ids) return m.ObjectId != 0 ? c.Ids.Contains(m.ObjectId) : c.Varieties.Contains(m.VarietyId);
    }

    static T Pick<T>(IReadOnlyList<(T Item, int Weight)> list, Random rng)
    {
        int total = list.Sum(e => Math.Max(1, e.Weight)), r = rng.Next(total);
        foreach (var e in list) { r -= Math.Max(1, e.Weight); if (r < 0) return e.Item; }
        return list[^1].Item;
    }

    // Kamikazes out (NoKamikaze): champions and exile packs draw from these too.
    static List<(PackCatalog.Pack Pack, int Weight)> ChampionPacks(int zone) => WithoutKamikazes(ChampionPacksRaw(zone));

    static List<(PackCatalog.Pack Pack, int Weight)> ChampionPacksRaw(int zone)
    {
        var acts = Acts();
        int i = Array.FindIndex(acts, a => zone <= a.Top);
        if (i >= 0 && acts[i].Packs.Count > 0) return acts[i].Packs;
        if (Game.Packs.For(StrandMap) is { } m && m.Scattered.Concat(m.Pool).ToList() is { Count: > 0 } all) return all;
        return acts[^1].Packs;
    }

    async Task PlaceChampion(Player player)
    {
        try
        {
            if (ChampionHere(player) is not { } champ) return;
            await Task.Delay(1500, _stopping);
            foreach (double fraction in ChampionRoute)
            {
                if (player.Closed || player.LeavingArea || !IsStrand(player)) return;
                if (RouteSpots(player, fraction) is not { } route) { _mod.Log("endlessstrand: no walkable route for the champions"); return; }
                int spot = route.Spots[Random.Shared.Next(route.Spots.Count)];
                await SpawnChampion(player, spot % route.W, spot / route.W, champ);
            }
        }
        catch (Exception e) { _mod.Log($"endlessstrand: champion placement failed: {e.GetBaseException().Message}"); }
    }

    async Task<uint?> SpawnChampion(Player player, int x, int y, ActBoss champ)
    {
        int zone = AreaLevel(player);
        var rng = Random.Shared;
        var packs = ChampionPacks(zone);
        if (packs.Count == 0) { _mod.Log($"endlessstrand: no packs for a champion at level {zone}"); return null; }
        MonsterCatalog.Variety? leader = null;
        PackCatalog.Pack? pack = null;
        for (int i = 0; i < 12 && leader is null; i++)
        {
            pack = Pick(packs, rng);
            var rows = pack.BossVarieties.Count > 0 ? pack.BossVarieties.ToList() : pack.Entries.Select(e => e.Variety).ToList();
            if (rows.Count > 0 && Game.Monsters.Find(rows[rng.Next(rows.Count)].ToString()) is { Supported: true } v) leader = v;
        }
        if (leader is null || pack is null) { _mod.Log($"endlessstrand: no champion variety at level {zone}"); return null; }
        // Dec 11 (design): early Strands were too tanky. Fewer affixes to Depth 15 and no god-touched mod before Depth 11.
        int champDepth = Of(player).Depth + 1;
        string touchId = ChampionTouches[rng.Next(ChampionTouches.Length)];
        var forced = champDepth > EarlyTouchDepth && Game.MonsterModRolls.Mods.ById(touchId) is { } touch ? new List<ModCatalog.Mod> { touch } : null;
        if (forced is null) touchId = "no touch";
        var mods = Game.MonsterModRolls.Roll(leader, zone, MonsterRarity.Rare, rng, count: ChampionAffixesAt(champDepth), forced: forced);
        int lifePct = ChampionLifePct(zone);
        mods = mods with { Effects = mods.Effects.Combine(new Dictionary<uint, int> { [Stat.MaximumLifePlusPct] = lifePct, [Stat.BaseActorScalePlusPct] = ChampionScale }) };
        uint? id = await Program.WorldOf(player).SpawnMonsterAsync(leader.Id, x, y, new MonsterSpawnOptions(Level: (byte)zone, Rarity: MonsterRarity.Rare,
            Name: ChampionName, Mods: mods, ExtraStats: [(Stat.MonsterMinimapIcon, EarlyBossIcon)]));
        if (id is uint cid and > 0)
        {
            ChampSet? c; lock (_champs) { if (!_champs.TryGetValue(player.InstanceNumber, out c)) _champs[player.InstanceNumber] = c = new ChampSet(); }
            lock (c.Ids) { c.Ids.Add(cid); c.Varieties.Add(leader.Id); }
        }
        var members = pack.Entries.Where(e => Game.Monsters.Find(e.Variety.ToString()) is { Supported: true }).ToList();
        int count = rng.Next(ChampionPackMin, ChampionPackMax + 1), made = 0;
        for (int i = 0; i < count && members.Count > 0; i++)
        {
            var mv = Game.Monsters.Find(Pick(members, rng).ToString())!;
            double ang = rng.NextDouble() * Math.PI * 2;
            int rr = 4 + rng.Next(8);
            var at = player.Layout.Near((x + (int)(Math.Cos(ang) * rr), y + (int)(Math.Sin(ang) * rr)));
            if (await Program.WorldOf(player).SpawnMonsterAsync(mv.Id, at.X, at.Y, new MonsterSpawnOptions(Level: (byte)zone, Rarity: MonsterRarity.Magic)) is > 0) made++;
        }
        _mod.Log($"endlessstrand {Name(player)}: champion {leader.Name} ({leader.Id.Split('/')[^1]}, pack {pack.Id}) at ({x}, {y}) level {zone}, {mods.Mods.Count} mods incl. {touchId}{(forced is null ? " (missing)" : "")}, life +{lifePct}%, size +{ChampionScale}%, pack {made}/{count} magic, {(champ.Act > 0 ? $"act {champ.Act} ladder" : "repeat")}: {(id is > 0 ? "ok" : "failed")}");
        return id;
    }
}
