using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: Rogue Exiles as the map bosses, in the normal Strand and in Endless (design, Dec 10). From zone 10 the
// map's own bosses are left out and one random Rogue Exile stands at the boss's spot; below it the old bosses stay. Every
// 10th Depth it is a Giant (80% larger, double life). "Rogue" elsewhere in this mod is the picks, not these.
// Core's own roaming exiles are the same varieties, so ours are known by object id, never by variety (IsRunBoss).
// Core gives map bosses their life by variety and exiles aren't on that list: ExileLife makes up for it.
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    const bool ExileBossesEnabled = true;    // the zone switch: our own boss from ExileFromZone (an exile or a Boss Rare)
    // Boss Rare (design, Dec 10: the exiles felt weak): a big rare from the zone's packs instead of an exile. false = exiles.
    const bool BossRareEnabled = true;
    const int BossRareAffixes = 8, BossRareGiantAffixes = 9;    // a normal rare has up to 6 (3 prefixes, 3 suffixes)
    static readonly int[] BossRareAffixDepths = [85];   // Dec 12: Depth 68+ only (8/9, +1 at 85)
    const int BossRareLevelingMin = 4, BossRareLevelingMax = 6, BossRareMapDepth = 68;   // Dec 12 (design): 4-6 mods (touch included) before Depth 68, giants too
          // +1 mod at each of these Depths
    const int BossRareLifePerDepthPct = 1, BossRareLifeDepthCap = 50;   // normal Strand: +1% life per Depth (Endless has its own ramp)
    const int BossRareLifePct = 100;         // of Kraityn's real life at this level (his unique and map-boss bonuses in); the
                                             // rare's own bonuses, touch and life mods are divided back out (they stacked x8-12)
    const int BossRareScale = 70, BossRareGiantScale = 130;   // +% size
    const int BossRareXpPct = 15;            // more experience from its kill
    const int BossRarePackMin = 4, BossRarePackMax = 7;       // its magic pack
    const ushort BossRareGlow = 60;          // BuffVisuals 60 monster_nemesis_effect_buff: champions/orange (the rare glow, orange)
    const int ExileFromZone = 10;            // below this zone level: the old bosses
    const int ExileNoRepeat = 5;             // not one of the last n
    const int ExileGiantEvery = 10;          // every nth Depth: a Giant
    const int ExileScale = 40, ExileGiantScale = 80;   // +% size
    const int ExileLifePct = 100;            // of the boss it replaces (a Giant has twice that)
    const double ExileGiantLife = 2;
    const double ExileRouteAt = 0.95;        // no boss spot in the map: this far along the route
    const string ExileLifeModel = "Metadata/Monsters/BanditLeaderDexInt/MapBanditLeaderKraityn";   // the boss whose life it matches
    // Skills core can't play for an exile. One that has any of these needs at least 3 others.
    static readonly string[] ExileBrokenSkills = ["ToxicRain", "RaiseZombie", "RagingSpirit", "IceGolem", "Cremation", "VolatileDead"];

    sealed record ExileRow(MonsterCatalog.Variety Variety, int MinLevel, MonsterCatalog.Variety? Giant);

    IReadOnlyList<ExileRow>? _exileRows;
    Dictionary<int, int> _exileMoreLife = [];

    // Our exile in each instance (0: being placed, or none could be) and the last ones per character. In the process's own
    // data, so a mod reload mid-run keeps them; a server restart drops them, as it does the instances.
    static T ExileShared<T>(string key) where T : class, new()
    {
        lock (typeof(AppDomain))
        {
            if (AppDomain.CurrentDomain.GetData(key) is T kept) return kept;
            var made = new T();
            AppDomain.CurrentDomain.SetData(key, made);
            return made;
        }
    }
    static Dictionary<ulong, uint> ExileIds => ExileShared<Dictionary<ulong, uint>>("endlessstrand.exile.ids");
    static Dictionary<string, List<string>> ExileRecent => ExileShared<Dictionary<string, List<string>>>("endlessstrand.exile.recent");

    // The boss a run clears on: the old bosses by variety, or our exile by its id.
    bool IsRunBoss(Player player, MonsterInfo monster) => IsStrandBoss(monster.VarietyId) || IsOurExile(player, monster) || IsPickedMapBoss(player, monster.VarietyId);

    static bool IsOurExile(Player player, MonsterInfo monster) => IsOurExileId(player, monster.ObjectId);

    static bool IsOurExileId(Player player, uint objectId)
    {
        if (objectId == 0) return false;
        var ids = ExileIds;
        lock (ids) return ids.TryGetValue(player.InstanceNumber, out uint id) && id == objectId;
    }

    // Whether this run's boss is an exile. Asked when the packs are planned and again on arrival: only things that don't
    // change between the two.
    bool ExileZone(Player player) => ExileBossesEnabled && IsStrand(player) && AreaLevel(player) >= ExileFromZone
        && (InEndless(player) || BossStrandHere(player) is null) && ExileRows().Count > 0;

    bool ExileGiantHere(Player player) => (Of(player).Depth + 1) % ExileGiantEvery == 0;

    IReadOnlyList<ExileRow> ExileRows()
    {
        if (_exileRows is { } done) return done;
        if (Game.Monsters is null) return [];   // the server's tables aren't loaded yet
        var rows = new List<ExileRow>();
        try
        {
            MonsterCatalog.Variety? Find(ClientTable varieties, int? row) =>
                row is int r && varieties.Row(r)?.Text("Id") is { } id && Game.Monsters.Find(id) is { Supported: true } v && v.Id == id ? v : null;
            if (ClientTables.TableOrNull("RogueExiles") is { } exiles && ClientTables.TableOrNull("MonsterVarieties") is { } varieties)
            {
                var giants = new Dictionary<string, MonsterCatalog.Variety>(StringComparer.Ordinal);
                foreach (var g in ClientTables.TableOrEmpty("RogueExileGiants"))
                    if (Find(varieties, g.IntOrNull("Id")) is { } giant) giants.TryAdd(giant.Name, giant);
                foreach (var e in exiles)
                    if ((e.BoolOrNull("__col1") ?? false) && Find(varieties, e.IntOrNull("MonsterVarietiesKey")) is { } v
                        && rows.All(r => r.Variety.Id != v.Id))
                        rows.Add(new(v, e.IntOrNull("__col2") ?? 1, giants.GetValueOrDefault(v.Name)));
            }
            var life = new Dictionary<int, int>();
            foreach (var r in ClientTables.TableOrEmpty("RogueExileLifeScalingPerLevel")) life[r.Int("Level")] = r.Int("MoreLife");
            _exileMoreLife = life;
        }
        catch (Exception e) { _mod.Log($"endlessstrand: exiles not read, the old bosses stay: {e.GetBaseException().Message}"); rows.Clear(); }
        _mod.Log($"endlessstrand: {rows.Count} Rogue Exiles, {rows.Count(r => r.Giant is not null)} with a Giant, life table {_exileMoreLife.Count} levels");
        return _exileRows = rows;
    }

    // How many of an exile's skills core plays, and whether that is enough for a boss.
    static (int Plays, int Has, bool Enough) ExileKit(Player player, MonsterCatalog.Variety v, int level)
    {
        var granted = v.GrantedEffects ?? [];
        try
        {
            int plays = BossKits.Kit(player, v, (byte)level, unique: true).Count;
            var catalog = Game.SkillsFor(player);
            bool broken = granted.Any(g => catalog.EffectId(g) is { } id && ExileBrokenSkills.Any(b => id.Contains(b, StringComparison.Ordinal)));
            return (plays, granted.Count, ExileEnough(plays, broken));
        }
        catch { return (-1, granted.Count, true); }   // can't tell: core drops what it can't play anyway
    }

    internal static bool ExileEnough(int plays, bool hasBroken) => plays >= (hasBroken ? 3 : 2);

    // The candidates left once the last few are out (never all of them out).
    internal static List<string> ExileFresh(IReadOnlyList<string> allowed, IReadOnlyList<string> recent, int noRepeat)
    {
        for (int n = Math.Min(noRepeat, recent.Count); n > 0; n--)
        {
            var last = recent.Skip(recent.Count - n).ToHashSet(StringComparer.Ordinal);
            var fresh = allowed.Where(a => !last.Contains(a)).ToList();
            if (fresh.Count > 0) return fresh;
        }
        return [.. allowed];
    }

    ExileRow? ExilePick(Player player, int level, bool giant)
    {
        var can = ExileRows().Where(r => r.MinLevel <= level && ExileKit(player, r.Variety, level).Enough).ToList();
        if (giant && can.Where(r => r.Giant is not null).ToList() is { Count: > 0 } giants) can = giants;
        if (can.Count == 0) return null;
        var shared = ExileRecent;
        lock (shared)
        {
            if (!shared.TryGetValue(CharacterKey(player), out var recent)) shared[CharacterKey(player)] = recent = [];
            var fresh = ExileFresh(can.Select(r => r.Variety.Id).ToList(), recent, ExileNoRepeat);
            string id = fresh[Random.Shared.Next(fresh.Count)];
            recent.Add(id);
            if (recent.Count > ExileNoRepeat) recent.RemoveAt(0);
            return can.First(r => r.Variety.Id == id);
        }
    }

    // More life, in percent, so that an exile's base life comes out as the map boss it stands in for (or its own more life,
    // where that is higher).
    internal static int ExileLife(double exileBase, double bossBase, int bossMorePct, int exileMorePct, int tunePct, double times)
    {
        double asBoss = exileBase > 0 ? bossBase * (1 + bossMorePct / 100.0) * tunePct / 100.0 / exileBase : 1;
        double more = Math.Max(Math.Max(asBoss, 1 + exileMorePct / 100.0), 1) * times;
        return (int)Math.Min(Math.Round((more - 1) * 100), 1_000_000);
    }

    // Spawns one and returns its object id (0: it couldn't).
    async Task<uint> SpawnExile(Player player, ExileRow exile, int level, (int X, int Y) at, bool giant)
    {
        var variety = giant && exile.Giant is { } g ? g : exile.Variety;
        var scale = Game.Monsters.MapBossScaling(level);   // a map boss's more life and damage (1: none)
        int bossMore = (int)Math.Round((scale.Life - 1) * 100), bossDamage = (int)Math.Round((scale.Damage - 1) * 100);
        double own = Game.Monsters.BaseLife(variety, (byte)level) ?? 0;
        double boss = Game.Monsters.Find(ExileLifeModel) is { } model ? Game.Monsters.BaseLife(model, (byte)level) ?? own : own;
        int life = ExileLife(own, boss, bossMore, _exileMoreLife.GetValueOrDefault(level), (int)Math.Round(ExileLifePct * (InEndless(player) ? 1 : LevelingBossLife(Of(player).Depth + 1))), giant ? ExileGiantLife : 1);   // leveling: GearBoost.cs
        var effects = new Dictionary<uint, int>
        {
            [MonsterModCatalog.EncounterLifeStat] = life,
            [MonsterModCatalog.MapHiddenDamageStat] = bossDamage,
            [Stat.BaseActorScalePlusPct] = giant ? ExileGiantScale : ExileScale,
        };
        uint id = await Program.WorldOf(player).SpawnMonsterAsync(variety.Id, at.X, at.Y,
            new MonsterSpawnOptions(Level: (byte)level, Rarity: MonsterRarity.Unique,
                ExtraMods: new MonsterModSet([], [], new MonsterModEffects(effects)),
                ExtraStats: [(Stat.IsRogueExile, 1), (Stat.MonsterMinimapIcon, EarlyBossIcon)])) ?? 0;
        var kit = ExileKit(player, variety, level);
        _mod.Log($"endlessstrand {Name(player)}: exile {variety.Name}{(giant ? " (Giant)" : "")} [{variety.Id.Split('/')[^1]}] level {level} at ({at.X}, {at.Y}), "
            + $"life +{life}% (base {own:0}, boss {boss:0} +{bossMore}%), skills {kit.Plays}/{kit.Has}: {(id == 0 ? "NOT CREATED" : $"object 0x{id:x}")}");
        return id;
    }

    // Places the run's exile, once per instance. Its id; 0 when there is none (the caller, or nobody, places an old boss).
    async Task<uint> PlaceExile(Player player)
    {
        ulong here = player.InstanceNumber;
        var ids = ExileIds;
        lock (ids)
        {
            if (ids.TryGetValue(here, out uint placed)) return placed;
            if (ids.Count > 300) ids.Clear();
            ids[here] = 0;
        }
        int level = AreaLevel(player);
        // The boss core left out: where it would stand is known once the area's monsters are placed.
        (int X, int Y)? at = null;
        for (int i = 0; i < 8 && at is null; i++)
        {
            if (player.Closed || player.LeavingArea || player.InstanceNumber != here) { lock (ids) ids.Remove(here); return 0; }
            foreach (var spot in player.LaterFormPoints.Values.ToArray()) { at = spot; break; }
            if (at is null) await Task.Delay(250, _stopping);
        }
        string where = "boss spot";
        // A plain "mapboss" point (the Strand's fort) isn't kept in LaterFormPoints: read it from the level's rooms.
        if (at is null && ExileBossPoints(player) is { } points)
        {
            var layout = player.Layout;
            if (points.FirstOrDefault(p => p.Name.StartsWith("mapboss", StringComparison.OrdinalIgnoreCase)
                    && !p.Name.StartsWith("mapbosswarband", StringComparison.OrdinalIgnoreCase)
                    && !p.Name.StartsWith("mapbossexile", StringComparison.OrdinalIgnoreCase)) is { } point)
            {
                at = layout.Near((point.X, point.Y));
                where = $"room point {point.Name} ({point.X}, {point.Y})";
            }
        }
        if (at is null && RouteSpots(player, ExileRouteAt) is { } route)
        {
            int spot = route.Spots[Random.Shared.Next(route.Spots.Count)];
            at = (spot % route.W, spot / route.W);
            where = "route's end";
        }
        bool giant = ExileGiantHere(player);
        if (BossRareEnabled && at is { } rareCell)
        {
            if (player.Closed || player.LeavingArea || player.InstanceNumber != here) { lock (ids) ids.Remove(here); return 0; }
            _mod.Log($"endlessstrand {Name(player)}: Boss Rare, Depth {Of(player).Depth + 1}, {where}");
            uint rare = await SpawnBossRare(player, level, rareCell, giant);
            lock (ids) ids[here] = rare;
            return rare;
        }
        if (at is not { } cell || ExilePick(player, level, giant) is not { } exile)
        {
            _mod.Log($"endlessstrand {Name(player)}: no exile ({(at is null ? "no spot" : $"none for level {level}")}): old boss");
            return 0;
        }
        if (player.Closed || player.LeavingArea || player.InstanceNumber != here) { lock (ids) ids.Remove(here); return 0; }
        _mod.Log($"endlessstrand {Name(player)}: exile boss, Depth {Of(player).Depth + 1}, {where}");
        uint id = await SpawnExile(player, exile, level, cell, giant);
        // One more try, with another and not a Giant.
        if (id == 0 && ExilePick(player, level, false) is { } other) id = await SpawnExile(player, other, level, cell, false);
        lock (ids) ids[here] = id;
        return id;
    }

    // A Boss Rare: a rare leader from the zone's own packs (as the champions), more mods, Kraityn-like life, bigger, an
    // orange glow, its magic pack. Its id; 0 when none could be made.
    async Task<uint> SpawnBossRare(Player player, int level, (int X, int Y) at, bool giant)
    {
        var rng = Random.Shared;
        var packs = ChampionPacks(level);
        MonsterCatalog.Variety? leader = null;
        PackCatalog.Pack? pack = null;
        var skipped = new List<string>();
        for (int i = 0; i < 30 && leader is null && packs.Count > 0; i++)
        {
            pack = Pick(packs, rng);
            var rows = pack.BossVarieties.Count > 0 ? pack.BossVarieties.ToList() : pack.Entries.Select(e => e.Variety).ToList();
            if (rows.Count == 0 || Game.Monsters.Find(rows[rng.Next(rows.Count)].ToString()) is not { Supported: true } v) continue;
            if (BossRareCan(v)) leader = v;
            else if (skipped.Count < 6 && !skipped.Contains(v.Name)) skipped.Add(v.Name);
        }
        if (skipped.Count > 0) _mod.Log($"endlessstrand {Name(player)}: Boss Rare skipped (can't act as a boss): {string.Join(", ", skipped)}");
        if (leader is null || pack is null) { _mod.Log($"endlessstrand {Name(player)}: no Boss Rare variety at level {level}"); return 0; }
        string touchId = ChampionTouches[rng.Next(ChampionTouches.Length)];
        var forced = Game.MonsterModRolls.Mods.ById(touchId) is { } touch ? new List<ModCatalog.Mod> { touch } : null;
        int depth = Of(player).Depth + 1;
        int want = depth < BossRareMapDepth ? rng.Next(BossRareLevelingMin, BossRareLevelingMax + 1)
            : (giant ? BossRareGiantAffixes : BossRareAffixes) + BossRareAffixDepths.Count(d => depth >= d);   // Dec 12 (design): 4-6 until Depth 68 (was 4/5/6 to 15, then 8-10)
        var mods = BossRareMods(leader, level, want, forced, rng);
        int lifePct = (int)Math.Round((BossRareLifePct + (InEndless(player) ? 0 : Math.Min(depth * BossRareLifePerDepthPct, BossRareLifeDepthCap))) * (InEndless(player) ? 1 : LevelingBossLife(depth)));   // leveling: GearBoost.cs
        var scale = Game.Monsters.MapBossScaling(level);
        int bossMore = (int)Math.Round((scale.Life - 1) * 100), bossDamage = (int)Math.Round((scale.Damage - 1) * 100);
        int own = Game.Monsters.BaseLife(leader, (byte)level) ?? 0;
        // What it would have with what it rolled, and what Kraityn has here (core's own life rule for both): the encounter
        // life lands it on lifePct of Kraityn whatever its rarity, touch and mods add. Map mods still come on top (as on him).
        int rolled = mods.Effects.MaxLife(own, level);
        int kraityn = Game.Monsters.Find(ExileLifeModel) is { } model && Game.Monsters.BaseLife(model, (byte)level) is int kb
            ? Game.MonsterModRolls.Roll(model, level, MonsterRarity.Unique, rng).Effects.MaxLife((int)Math.Round(kb * scale.Life), level) : rolled;
        double target = kraityn * lifePct / 100.0 * (giant ? ExileGiantLife : 1);
        int life = rolled > 0 ? (int)Math.Clamp(Math.Round((target / rolled - 1) * 100), -90, 1_000_000) : 0;
        mods = mods with { Effects = mods.Effects.Combine(new Dictionary<uint, int>
        {
            [MonsterModCatalog.EncounterLifeStat] = life,
            [MonsterModCatalog.MapHiddenDamageStat] = bossDamage,
            [Stat.BaseActorScalePlusPct] = giant ? BossRareGiantScale : BossRareScale,
        }) };
        uint id = await Program.WorldOf(player).SpawnMonsterAsync(leader.Id, at.X, at.Y, new MonsterSpawnOptions(Level: (byte)level, Rarity: MonsterRarity.Rare,
            Mods: mods, ExtraStats: [(Stat.MonsterMinimapIcon, EarlyBossIcon)])) ?? 0;
        if (id != 0) BossRareGlowOn(player, id, BossRareGlow);
        long full = (long)Math.Round(rolled * (1 + life / 100.0));
        var members = pack.Entries.Where(e => Game.Monsters.Find(e.Variety.ToString()) is { Supported: true }).ToList();
        int count = id == 0 ? 0 : rng.Next(BossRarePackMin, BossRarePackMax + 1), made = 0;
        for (int i = 0; i < count && members.Count > 0; i++)
        {
            var mv = Game.Monsters.Find(Pick(members, rng).ToString())!;
            double ang = rng.NextDouble() * Math.PI * 2;
            int rr = 5 + rng.Next(8);
            var p = player.Layout.Near((at.X + (int)(Math.Cos(ang) * rr), at.Y + (int)(Math.Sin(ang) * rr)));
            if (await Program.WorldOf(player).SpawnMonsterAsync(mv.Id, p.X, p.Y, new MonsterSpawnOptions(Level: (byte)level, Rarity: MonsterRarity.Magic)) is > 0) made++;
        }
        _mod.Log($"endlessstrand {Name(player)}: Boss Rare{(giant ? " (Giant)" : "")} {leader.Name} [{leader.Id.Split('/')[^1]}] level {level} at ({at.X}, {at.Y}), "
            + $"Depth {depth}, {mods.Mods.Count(m => m.Section == ModSection.Explicit)}/{want} mods incl. {touchId}, life ~{full} before map mods (Kraityn {kraityn} x{lifePct}%{(giant ? " x2" : "")}; it rolled {rolled}, encounter {life:+0;-0}%), "
            + $"size +{(giant ? BossRareGiantScale : BossRareScale)}%, glow {BossRareGlow}, pack {made}/{count}: {(id == 0 ? "NOT CREATED" : $"object 0x{id:x}")}");
        return id;
    }

    // More mods than a rare's 3 prefixes / 3 suffixes: core's roll stops at those, but its forced mods aren't checked. So:
    // one normal roll, then extra rolls for mods of other families, then all of them forced into the final roll.
    static MonsterModSet BossRareMods(MonsterCatalog.Variety leader, int level, int want, IReadOnlyList<ModCatalog.Mod>? forced, Random rng)
    {
        var rolls = Game.MonsterModRolls;
        List<ModCatalog.Mod> Explicit(MonsterModSet set) =>
            set.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => rolls.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        var picked = Explicit(rolls.Roll(leader, level, MonsterRarity.Rare, rng, count: 6, forced: forced));
        if (picked.Count > want)   // Dec 12: the plain roll can give 6 (3+3); trim to want, the forced touch kept
            picked = [.. picked.OrderByDescending(m => forced?.Any(f => f.Hash == m.Hash) == true).Take(want)];
        for (int tries = 0; tries < 10 && picked.Count < want; tries++)
            foreach (var m in Explicit(rolls.Roll(leader, level, MonsterRarity.Rare, rng, count: 6)))
                if (picked.Count < want && !picked.Any(c => c.Hash == m.Hash || c.Families.Intersect(m.Families).Any())) picked.Add(m);
        return rolls.Roll(leader, level, MonsterRarity.Rare, rng, count: picked.Count, forced: picked);
    }

    // A leader that fights where it stands: not one that rises from the ground (a spawned one stays buried: Rakango, the
    // Taniwha, sat there), not a boss-bar variety (created asleep), not one that can't move.
    static bool BossRareCan(MonsterCatalog.Variety v) => !v.BossHealthBar && !v.Immobile && v.MovementSpeed > 0
        && (Game.Emerges is null || Game.Emerges.Kind(v, MonsterRarity.Rare) == EmergeKind.None);

    // The orange glow: the rare glow's own buff row (invisible, no stats) drawn with another BuffVisuals row. Same key as
    // core's rare glow, so it replaces the gold one.
    static void BossRareGlowOn(Player player, uint id, ushort visual) =>
        player.Area.Buffs.Set(id, new Buff(MonsterRarityBuffs.RareRow, Visual: visual));

    // The level's monster room points (core's AreaPopulation.LayoutRoomPoints, as the Vaal side areas read them).
    static IReadOnlyList<AreaPopulation.RoomPoint>? ExileBossPoints(Player player) =>
        player.Layout.Level?.Records is { Count: > 0 } records ? AreaPopulation.LayoutRoomPoints(records).MonsterPoints : null;

    // The normal Strand: on arrival, unless this Strand is already cleared.
    async Task PlaceStrandExile(Player player)
    {
        try
        {
            ulong here = player.InstanceNumber;
            if (Of(player).ClearedInstance == here) return;
            lock (ExileIds) if (ExileIds.ContainsKey(here)) return;
            if (await PlaceExile(player) != 0) return;
            // Nothing spawned and the fort is empty: an old boss, or the Strand could never be cleared.
            if (player.Closed || player.InstanceNumber != here || RouteSpots(player, ExileRouteAt) is not { } route) return;
            int spot = route.Spots[Random.Shared.Next(route.Spots.Count)];
            uint? made = await Program.WorldOf(player).SpawnMonsterAsync(ExileLifeModel, spot % route.W, spot / route.W,
                new MonsterSpawnOptions(Level: (byte)AreaLevel(player), Rarity: MonsterRarity.Unique, ExtraStats: [(Stat.MonsterMinimapIcon, EarlyBossIcon)]));
            _mod.Log($"endlessstrand {Name(player)}: old boss placed instead of an exile: {(made is > 0 ? "ok" : "FAILED")}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: exile boss failed: {e.GetBaseException().Message}"); }
    }

    // Endless: our boss for this zone is an exile (false: the caller places an old one).
    async Task<bool> EndlessPlaceExile(Player player, EndlessRun run)
    {
        if (!ExileZone(player)) return false;
        uint id = await PlaceExile(player);
        if (id != 0 && player.InstanceNumber == run.Instance) run.Boss = id;
        return id != 0;
    }

    void HookExiles(string id)
    {
        HookHexes(id);   // the hex banes as real curses (Hexes)
        // The map's own bosses are left out (core then keeps their spot in LaterFormPoints).
        GameEvents.InstancePacks.Add(id, (player, area) =>
        {
            if (area.Bosses.Count == 0 || !ExileZone(player)) return area;
            _mod.Log($"endlessstrand {Name(player)}: {area.AreaId}: {area.Bosses.Count} map boss(es) left out for an exile");
            return area with { Absent = Enumerable.Range(0, area.Bosses.Count).ToHashSet() };
        });

        GameEvents.PlayerEntered.Add(id, player =>
        {
            if (!InEndless(player) && ExileZone(player)) _ = PlaceStrandExile(player);
            return Task.CompletedTask;
        });

        // Boss Rare: more experience from its kill (its pack: the normal amount).
        GameEvents.Experience.Add(id, gain =>
        {
            if (!BossRareEnabled || !IsOurExile(gain.Player, gain.Monster)) return;
            uint before = gain.Experience;
            gain.Experience = (uint)Math.Clamp(gain.Experience * (1 + BossRareXpPct / 100.0), 0, uint.MaxValue);
            _mod.Log($"endlessstrand {Name(gain.Player)}: Boss Rare xp +{BossRareXpPct}%: {before} -> {gain.Experience}");
        });

        // /bossrare [giant] [boss]: one beside you ("boss": the one this run clears on). /bossrare glow <BuffVisuals row>:
        // re-colours this run's Boss Rare (60 orange champion, 59 gold, 465 orange storm, 404 Kaom body glow, 341 lava hound).
        GameEvents.Command(id, "bossrare", "/bossrare [giant] [boss] | /bossrare glow <row>", async (player, args) =>
        {
            if (await DevOnly(player, "bossrare", args)) return;   // beta: dev commands off
            if (!IsStrand(player)) { await Say(player, "Only inside a Strand or an Endless zone.", "Boss Rare"); return; }
            if (args is ["glow", var r] && ushort.TryParse(r, out ushort row))
            {
                uint boss; lock (ExileIds) boss = ExileIds.GetValueOrDefault(player.InstanceNumber);
                if (boss == 0) { await Say(player, "No Boss Rare in this zone.", "Boss Rare"); return; }
                BossRareGlowOn(player, boss, row);
                _mod.Log($"endlessstrand {Name(player)}: Boss Rare 0x{boss:x} glow -> {row}");
                await Say(player, $"Glow {row}.", "Boss Rare");
                return;
            }
            var (px, py) = player.Walk.Position(Game.AreaTime(player));
            uint made = await SpawnBossRare(player, Math.Max(1, AreaLevel(player)), player.Layout.Near((px + 14, py)), args.Contains("giant"));
            if (made != 0 && args.Contains("boss"))
            {
                lock (ExileIds) ExileIds[player.InstanceNumber] = made;
                if (EndlessOf(player) is { Over: false } run && InEndless(player)) run.Boss = made;
            }
            await Say(player, made == 0 ? "No Boss Rare made: see the log." : $"Boss Rare{(args.Contains("boss") ? " (this run's boss)" : "")}.", "Boss Rare");
        });

        // /exile list | /exile <name> [giant] [boss]: tests. "boss" makes it the one this run clears on.
        GameEvents.Command(id, "exile", "/exile list | /exile <name or next> [giant] [boss]", async (player, args) =>
        {
            if (await DevOnly(player, "exile", args)) return;   // beta: dev commands off
            int level = Math.Max(1, AreaLevel(player));
            if (args.Length == 0 || args[0] == "list")
            {
                foreach (var r in ExileRows().OrderBy(r => r.MinLevel))
                {
                    var k = ExileKit(player, r.Variety, level);
                    var names = (r.Variety.GrantedEffects ?? []).Select(g => Game.SkillsFor(player).EffectId(g) ?? $"#{g}");
                    _mod.Log($"endlessstrand exile: {r.Variety.Name} [{r.Variety.Id.Split('/')[^1]}] from {r.MinLevel}, skills {k.Plays}/{k.Has}{(k.Enough ? "" : " LEFT OUT")}{(r.Giant is null ? ", no Giant" : "")}: {string.Join(", ", names)}");
                }
                int usable = ExileRows().Count(r => r.MinLevel <= level && ExileKit(player, r.Variety, level).Enough);
                await Say(player, $"{usable} of {ExileRows().Count} exiles can be the boss at level {level}. Full list in the log.", "Exiles");
                return;
            }
            if (!IsStrand(player)) { await Say(player, "Only inside a Strand or an Endless zone.", "Exiles"); return; }
            bool giant = args.Contains("giant"), asBoss = args.Contains("boss");
            string want = string.Join(" ", args.Where(a => a is not ("giant" or "boss")));
            var pick = want is "next" or "" ? ExilePick(player, level, giant)
                : ExileRows().FirstOrDefault(r => r.Variety.Name.Contains(want, StringComparison.OrdinalIgnoreCase));
            if (pick is null) { await Say(player, $"No exile \"{want}\". Try /exile list.", "Exiles"); return; }
            var (px, py) = player.Walk.Position(Game.AreaTime(player));
            var here = player.Layout.Near((px + 12, py));
            uint made = await SpawnExile(player, pick, level, here, giant);
            if (made != 0 && asBoss)
            {
                lock (ExileIds) ExileIds[player.InstanceNumber] = made;
                if (EndlessOf(player) is { Over: false } run && InEndless(player)) run.Boss = made;
            }
            await Say(player, made == 0 ? $"{pick.Variety.Name} couldn't be created: see the log." : $"{pick.Variety.Name}{(asBoss ? " (this run's boss)" : "")}.", "Exiles");
        });
    }
}
