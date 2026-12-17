using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The wishes' effects LocalExile does not apply itself. A wish puts its stats on the mirage (the copy's area stats), and
/// LocalExile already reads the drop, rarity, soul, wisp and Allflame ones; these are the rest: what a mirage's kills and
/// caches drop, the players' buffs and ground, the monsters and objects a wish adds, and the caches at the broken chain.
/// Everything here reads the mirage's own stats, so it works without a map run, and only in a mirage.
/// </summary>
static class MirageWishes
{
    // FaridunWishes stats (client Stats rows + 1). Values are the wish's, scaled by the wishes' effect.
    const uint Rebirth = 22377;          // map_monster_chance_%_to_revive_on_death
    const uint Horizons = 22381;         // map_map_drop_chance_+%_final_from_faridun_wish
    const uint Fountain = 22387;         // map_contains_gold_fountain
    const uint Rust = 22391;             // map_contains_faridun_miniboss
    const uint Adrenaline = 22395;       // map_player_has_adrenaline
    const uint Onslaught = 22396;        // map_player_has_onslaught
    const uint Pursuit = 22468;          // map_monster_golden_volatile_on_death_chance_%
    const uint Oases = 22469;            // map_ground_oasis_base_magnitude
    const uint Wisdom = 22574;           // map_wisdom_scrolls_drop_as_currency_instead
    const uint PortalScrolls = 22575;    // map_portal_scrolls_drop_as_currency_instead
    const uint Trinkets = 22576;         // map_jewellery_drop_as_jewels_instead
    const uint Divine = 22730;           // map_player_has_divine_shrine
    const uint Echoing = 22731;          // map_player_has_echoing_shrine
    const uint Terror = 22733;           // map_boss_spawn_standalone_pinnacle
    const uint Croaks = 22772;           // map_contains_x_additional_toad_packs
    const uint UniqueJewel = 22804;      // faridun_grant_unique_jewel_on_breaking_chain
    const uint UniqueMap = 22805;        // faridun_grant_unique_map_on_breaking_chain
    const uint Elements = 22806;         // map_faridun_proliferation_buff
    const uint SkillQuality = 22807;     // map_active_skill_to_quality_active_skill
    const uint SupportQuality = 22808;   // map_support_to_quality_support
    const uint RedCoin = 22833, BlueCoin = 22834, GreenCoin = 22835;   // faridun_grant_*_coin_on_breaking_chain
    const uint Risk = 22836;             // map_mirage_contains_x_additional_atlas_packs
    const uint Titans = 22837;           // map_mirage_contains_additional_atlas_bosses
    const uint Uncertainty = 20314;      // map_num_additional_random_scarab_effects
    const uint CacheCurrency = 22724, CacheScarabs = 22725, CacheDecks = 22726, CacheMaps = 22727;   // faridun_grant_cache_*_on_breaking_chain
    const int FishesRow = 0;             // Wish for Fishes: no stat, the wish's row

    const int Salt = 0x67650020;

    // Monsters and items.
    const int Ridan = 10489;             // Metadata/Monsters/FaridunLeague/FaridunWildBoss/FaridunWildBoss
    const int Volatile = 10542;          // Metadata/Monsters/FaridunLeague/GoldenVolatile (Opulent Volatile)
    static readonly int[] Pinnacles = [5278, 6380, 7605, 8386, 10388];   // the *StandaloneMirage varieties
    const string RidanPack = "FaridunOverworldMinibossPack";
    const string FrogPack = "FaridunFrogPack";
    const string FountainPack = "FaridunFountainPack";
    const string FountainObject = "Metadata/MiscellaneousObjects/Faridun/FaridunFountain";
    const string BlackBarya = "Metadata/Items/MapFragments/CurrencyFaridunBossKey";
    const string StackedDeck = "Metadata/Items/DivinationCards/DivinationCardDeck";
    const string FishingRod = "Metadata/Items/Weapons/TwoHandWeapon/FishingRods/FishingRod1";
    const string WisdomScroll = "Metadata/Items/Currency/CurrencyIdentification";
    const string PortalScroll = "Metadata/Items/Currency/CurrencyPortal";

    /// <summary>The Atlas's uber packs (MonsterPacks 3040-3083): the Wish for Risk's "difficult and rewarding monsters".</summary>
    static readonly string[] RiskPacks =
    [
        .. Enumerable.Range(1, 8).Select(i => $"AtlasUber-fire{i}"),
        .. Enumerable.Range(1, 5).Select(i => $"Atlasuber-cold{i}"),
        .. Enumerable.Range(1, 6).Select(i => $"AtlasUber-Lightning{i}"),
        .. Enumerable.Range(1, 6).Select(i => $"AtlasUber-Chaos{i}"),
        .. Enumerable.Range(1, 19).Select(i => $"AtlasUber-Physical{i}"),
    ];

    // Where the wishes' additions go in a new mirage: "kind:x,y;...", and how many of them are made already.
    const string KeySpawns = "mirage.wishspawns";
    const string KeySpawned = "mirage.wishspawned";
    const string KeyFountainUsed = "mirage.fountain";
    // Rust's and Terror's bosses came to the broken chain (each kept once it stands).
    const string KeyRustBoss = "mirage.boss.rust", KeyTerrorBoss = "mirage.boss.terror";
    // The monsters a wish marks, kept with the instance so a reload of the mod knows them: "id,id,...".
    const string KeyAnomalous = "mirage.anomalous", KeyReborn = "mirage.reborn";

    const int OasisSpots = 6, MaxRisk = 12, MaxCroaks = 10, TitanBosses = 2;
    const double OasisRadius = 12, BuffSeconds = 6, BuffEverySeconds = 2;

    sealed class State(InstanceState instance)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<uint> Anomalous = Ids(instance, KeyAnomalous);   // Zarokh's monsters (a Kelari sigil's gold)
        public readonly HashSet<uint> Reborn = Ids(instance, KeyReborn);         // risen once already (Wish for Rebirth)
        public SharedObject? Fountain;
        public bool Bosses;   // the chain's bosses are being made
    }

    static HashSet<uint> Ids(InstanceState instance, string key) =>
        [.. (instance.ContentState.GetValueOrDefault(key) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) ? id : 0).Where(id => id != 0)];

    static void Keep(InstanceState instance, HashSet<uint> ids, string key)
    {
        lock (ids) instance.ContentState[key] = string.Join(',', ids);
    }

    static readonly ConditionalWeakTable<InstanceState, State> States = new();

    static State StateOf(InstanceState instance) => States.GetValue(instance, i => new State(i));

    /// <summary>An instance's fountain object, if this load made it (for blocking each arrival).</summary>
    public static SharedObject? FountainOf(InstanceState instance) =>
        States.TryGetValue(instance, out var state) ? state.Fountain : null;

    static bool StillIn(Player player, InstanceState instance) =>
        !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance);

    // A fixed owner for the Oasis grounds (not the per-connection Player.Id): every arrival expires the previous visit's
    // grounds, and unload can expire them too without knowing which connection placed them.
    const uint OasisOwner = 0x4F415349;   // "OASI"

    /// <summary>Removes the fountains and oasis ground and ends the wishes' timed buffs; the next load makes them again
    /// from the instances' ContentState.</summary>
    public static void Clear()
    {
        foreach (var (instance, state) in States)
            if (state.Fountain is { Removed: false } fountain) MirageObjects.Remove(instance, fountain);
        States.Clear();
        foreach (var instance in global::Program.Instances.Snapshot())
            foreach (var player in instance.InGamePlayers())
            {
                if (player.Closed) continue;
                ExpireHostileGrounds(player, OasisOwner);
                foreach (var (_, template) in BuffWishes)
                    if (Buff(template) is { } spec) RemoveTimedBuffLocked(player, spec.Id);
            }
        Buffs.Clear();
        Told.Clear();
    }

    /// <summary>A completed Mirage made again (its instance closed): its wishes gave their bosses already.</summary>
    public static void Spent(InstanceState instance)
    {
        instance.ContentState[KeyRustBoss] = "1";
        instance.ContentState[KeyTerrorBoss] = "1";
        MirageProvidence.Spent(instance);
        MirageReflection.Spent(instance);
    }

    static int Stat(InstanceState instance, uint stat) => instance.KeptAreaStats?.GetValueOrDefault(stat) ?? 0;

    static bool In(Player player, out InstanceState instance)
    {
        instance = player.Instance!;
        return instance is not null && MirageSource.IsMirage(player);
    }

    // ── Stat overlays (at load): what LocalExile's own stats do for a wish's map stat ─────────────────────────────

    /// <summary>
    /// Hindrance: the mirage's monsters are chilled and hindered; Power: the players' kills explode. The map stats name
    /// the stats LocalExile already applies (chill's action speed, hinder's movement speed, the explosion chance).
    /// </summary>
    public static IDisposable Overlay(string owner) => GameData.AddFxTableOverlay(owner,
        areaMonsterStats:
        [
            new GameDataStore.FxAreaStatRow("map_monsters_are_chilled", "action_speed_-%", 15),
            new GameDataStore.FxAreaStatRow("map_monsters_are_hindered", "base_movement_velocity_+%", -30),
        ],
        areaPlayerStats:
        [
            new GameDataStore.FxAreaStatRow("map_player_explode_enemies_for_10%_life_as_random_element_on_kill_chance_%",
                "explode_enemies_for_10%_life_as_random_element_on_kill_chance_%", 1),
        ]);

    // ── A new mirage: the wishes' additions get their spots ─────────────────────────────────────────────────────

    /// <summary>How many spots of the region the wishes' additions need (after the chain and the anomalies).</summary>
    public static int SpotsWanted(InstanceState instance) =>
        (Stat(instance, Oases) > 0 ? OasisSpots : 0)
        + (Stat(instance, Titans) > 0 ? 1 : 0)
        + Math.Clamp(Stat(instance, Risk), 0, MaxRisk)
        + Math.Clamp(Stat(instance, Croaks), 0, MaxCroaks)
        + (Stat(instance, Fountain) > 0 ? 1 : 0)
        + MirageMod.Settings.afarud_packs;

    /// <summary>Keeps where each addition goes, in the order <see cref="SpotsWanted"/> counts them.</summary>
    public static void Plan(Player player, InstanceState instance, IReadOnlyList<(int X, int Y)> spots)
    {
        var plan = new List<string>();
        int next = 0;
        void Take(string kind, int count)
        {
            for (int i = 0; i < count && next < spots.Count; i++, next++) plan.Add($"{kind}:{spots[next].X},{spots[next].Y}");
        }
        Take("oasis", Stat(instance, Oases) > 0 ? OasisSpots : 0);
        Take("titans", Stat(instance, Titans) > 0 ? 1 : 0);
        Take("risk", Math.Clamp(Stat(instance, Risk), 0, MaxRisk));
        Take("croaks", Math.Clamp(Stat(instance, Croaks), 0, MaxCroaks));
        Take("fountain", Stat(instance, Fountain) > 0 ? 1 : 0);
        // Not a wish: every Mirage has its Afarud packs.
        Take("afarud", MirageMod.Settings.afarud_packs);
        instance.ContentState[KeySpawns] = string.Join(';', plan);
        if (plan.Count > 0) MirageMod.Log($"{CharacterName(player)}: the wishes add {string.Join(", ", plan)}");
    }

    static List<(string Kind, (int X, int Y) At)> Planned(InstanceState instance)
    {
        var result = new List<(string, (int, int))>();
        foreach (string entry in (instance.ContentState.GetValueOrDefault(KeySpawns) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = entry.IndexOf(':');
            if (colon <= 0) continue;
            var xy = entry[(colon + 1)..].Split(',');
            if (xy.Length == 2 && int.TryParse(xy[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                && int.TryParse(xy[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                result.Add((entry[..colon], (x, y)));
        }
        return result;
    }

    /// <summary>The Zarokh monsters' ids of the instance (a Kelari sigil gives them more gold).</summary>
    public static ICollection<uint> AnomalyIds(InstanceState instance) => StateOf(instance).Anomalous;

    /// <summary>Keeps the Zarokh monsters' ids with the instance (after an anomaly's packs came).</summary>
    public static void KeepAnomalies(InstanceState instance) => Keep(instance, StateOf(instance).Anomalous, KeyAnomalous);

    // ── Building: the wishes' monsters (once per instance) and the fountain (each load of the mod) ─────────────

    /// <param name="complete">The mirage's chain is broken: no more monsters come.</param>
    public static async Task Build(Player player, InstanceState instance, bool complete)
    {
        var plan = Planned(instance);
        if (plan.Count == 0) return;
        var state = StateOf(instance);
        long generation = MirageMod.Generation;
        await state.Gate.WaitAsync();
        try
        {
            if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
            if (!complete) await SpawnAll(player, instance, plan);
            if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
            if (state.Fountain is null && instance.ContentState.GetValueOrDefault(KeyFountainUsed) != "1"
                && plan.FirstOrDefault(p => p.Kind == "fountain") is { Kind: not null } fountain)
            {
                var at = MirageObjects.Walkable(player, fountain.At);
                if (MirageObjects.Describe(FountainObject, at.X, at.Y, clickable: true) is { } obj)
                {
                    state.Fountain = obj;
                    if (!await MirageObjects.Create(player, obj, $"Mirage: the fountain of wealth at ({at.X}, {at.Y})")) state.Fountain = null;
                }
                else Once("fountain", $"the fountain object {FountainObject} could not be described");
            }
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
            MirageMod.Log($"{CharacterName(player)}: the wishes' additions could not be made: {e}");
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>
    /// The plan's monsters, from the first entry not made yet: each entry is kept made once it is spawned with the player
    /// still here, so a mirage left midway (everyone gone, a restart, a reload) makes the rest when it is built again.
    /// </summary>
    static async Task SpawnAll(Player player, InstanceState instance, List<(string Kind, (int X, int Y) At)> plan)
    {
        long generation = MirageMod.Generation;
        int start = int.TryParse(instance.ContentState.GetValueOrDefault(KeySpawned), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out int made) ? Math.Max(0, made) : 0;
        if (start >= plan.Count) return;
        byte level = MirageSource.Level(player);
        int seed = AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ Salt;
        int risk = 0, croaks = 0, titans = 0, afarud = 0;
        for (int index = start; index < plan.Count; index++)
        {
            if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) break;
            var (kind, at) = plan[index];
            var rng = new Random(seed ^ (index * 0x9e37));
            switch (kind)
            {
                case "risk":
                    // Wish for Risk: packs of the Atlas's hardest monsters, at least magic.
                    risk += await MirageSource.SpawnPack(player, RiskPacks[rng.Next(RiskPacks.Length)], at, level, rng, MonsterRarity.Magic);
                    break;
                case "croaks":
                    croaks += await MirageSource.SpawnPack(player, FrogPack, at, level, rng);
                    break;
                case "afarud":
                    afarud += await MirageSource.SpawnPack(player, MirageAfarud.Packs[rng.Next(MirageAfarud.Packs.Length)], at, level, rng);
                    break;
                case "titans":
                    // Wish for Titans: an additional pack of Atlas bosses.
                    var bosses = MapScarabBosses.Bosses;
                    if (bosses.Count == 0) break;
                    foreach (int pick in Enumerable.Range(0, bosses.Count).OrderBy(_ => rng.Next()).Take(TitanBosses))
                    {
                        var boss = bosses[pick];
                        var cell = MirageObjects.Walkable(player, (at.X + rng.Next(-6, 7), at.Y + rng.Next(-6, 7)));
                        if (await SpawnMonster(player, boss, level, MonsterRarity.Unique, cell.X, cell.Y, log: false, alone: false,
                                placement: MonsterPlacement.Established, instanceOwned: true) != 0)
                            titans++;
                    }
                    break;
            }
            // Interrupted (the player left or the mod reloaded during the spawn): the entry comes again with the next build.
            if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) break;
            instance.ContentState[KeySpawned] = (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        if (risk + croaks + titans > 0)
            MirageMod.Log($"{CharacterName(player)}: the wishes' monsters: {risk} of risk, {croaks} toads, {titans} Atlas bosses");
        if (afarud > 0) MirageMod.Log($"{CharacterName(player)}: the Mirage's Afarud: {afarud} monster(s)");
    }

    // ── Each arrival and the area's clock: the players' ground and buffs ───────────────────────────────────────

    /// <summary>Wish for Oases: patches of Oasis ground that regenerate the players' life and mana, for each arrival.</summary>
    public static void Arrived(Player player, InstanceState instance)
    {
        int magnitude = Stat(instance, Oases);
        if (magnitude <= 0) return;
        var spots = Planned(instance).Where(p => p.Kind == "oasis").Select(p => p.At).ToList();
        if (spots.Count == 0) return;
        if (GroundKindOf("Oasis") is not { } kind)
        {
            Once("oasis", "the Oasis ground is not known");
            return;
        }
        // Each 10 of the stat regenerates 2% of life and mana a second (per minute: 120%).
        if (Program.Stats.Key("life_regeneration_rate_per_minute_%") is not { } life
            || Program.Stats.Key("mana_regeneration_rate_per_minute_%") is not { } mana)
        {
            Once("oasis-stats", "the regeneration stats are not known");
            return;
        }
        var stats = new Dictionary<uint, int> { [life] = magnitude * 12, [mana] = magnitude * 12 };
        long generation = MirageMod.Generation;
        _ = MirageSource.Settle(AreaFrames.Start(async () =>
        {
            if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
            ExpireHostileGrounds(player, OasisOwner);
            foreach (var at in spots)
            {
                if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
                await PlaceHostileGround(player, OasisOwner, kind, stats, at, OasisRadius, 3600);
            }
        }));
    }

    static readonly (uint Stat, string Template)[] BuffWishes =
    [
        (Onslaught, "MapModPlayerOnslaught"),
        (Adrenaline, "MapModPlayerAdrenaline"),
        (Elements, "FaridunProliferationBuff"),        // Blessing of the Storm
        (Echoing, "shrine_echoing_player"),
        (Divine, "DivineShrineBuff"),
    ];

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BuffSpec?> Buffs = new(StringComparer.Ordinal);

    static BuffSpec? Buff(string template) => Buffs.GetOrAdd(template, t =>
    {
        try { return BuffFromTemplate(t); }
        catch (Exception e) when (e is FormatException or KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            Once("buff:" + t, $"the buff {t} is not known: {e.Message}");
            return null;
        }
    });

    /// <summary>
    /// AreaTick in a mirage: the buffs of Momentum (Onslaught, Adrenaline), Elements (Blessing of the Storm) and Godhood
    /// (Echoing and Divine shrines) last while the player stays in it, renewed every few seconds.
    /// </summary>
    public static Func<Player, double, Task>? Watch(Player player)
    {
        if (!In(player, out var instance)) return null;
        long generation = MirageMod.Generation;
        var buffs = BuffWishes.Where(b => Stat(instance, b.Stat) > 0).Select(b => Buff(b.Template)).OfType<BuffSpec>().ToArray();
        if (buffs.Length == 0) return null;
        double wait = 0;
        return (p, seconds) =>
        {
            if (!MirageMod.IsCurrent(generation)) return Task.CompletedTask;
            if ((wait -= seconds) > 0) return Task.CompletedTask;
            wait = BuffEverySeconds;
            // The tick runs in the area's frame already.
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !ReferenceEquals(p.Instance, instance)) return Task.CompletedTask;
            foreach (var buff in buffs) GainTimedBuff(p, buff, BuffSeconds);
            return Task.CompletedTask;
        };
    }

    // ── Kills ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Rebirth: a monster may rise again once where it died. Pursuit: a monster may release an Opulent Volatile. Cheap
    /// for every kill: one dictionary lookup outside a mirage.
    /// </summary>
    public static void Kill(KillContext kill)
    {
        var player = kill.Player;
        if (!In(player, out var instance)) return;
        var monster = kill.Monster;
        if (monster.Variety is not { } variety || !monster.OriginallyHostile || monster.AlliedMinion || monster.TemporarilyAllied
            || monster.NoRewards) return;
        int rebirth = Stat(instance, Rebirth), pursuit = Stat(instance, Pursuit);
        if (rebirth <= 0 && pursuit <= 0) return;
        if (MirageSource.IsGuard(kill.VarietyId)) return;
        var state = StateOf(instance);
        var rng = AreaRng(player);
        bool rise;
        lock (state.Reborn)
            rise = rebirth > 0 && monster.Rarity != MonsterRarity.Unique && variety.Row != Volatile
                && !state.Reborn.Contains(monster.ObjectId) && rng.Next(100) < rebirth;
        bool release = pursuit > 0 && variety.Row != Volatile && rng.Next(100) < pursuit;
        if (rise || release) After(kill, instance, state, monster, variety, rise, release);
    }

    /// <summary>A kill's rise or volatile, after the kill (its own method: the closure is made only when one comes).</summary>
    static void After(KillContext kill, InstanceState instance, State state, SpawnedMonster monster, MonsterCatalog.Variety variety,
        bool rise, bool release)
    {
        var player = kill.Player;
        var at = kill.At;
        byte level = monster.Level;
        var rarity = monster.Rarity;
        var mods = monster.Mods;
        long generation = MirageMod.Generation;
        kill.Later(() =>
        {
            // Not awaited: the kill's later work runs in order, and a spawn waits on the area's frame.
            _ = MirageSource.Settle(AreaFrames.Start(async () =>
            {
                if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
                if (rise)
                {
                    // Kept as it is added (before it can die), so a risen monster never rises again.
                    uint risen = await SpawnMonster(player, variety, level, rarity, at.X, at.Y, log: false, alone: false, mods: mods,
                        placement: MonsterPlacement.Established, instanceOwned: true,
                        owned: (id, _) => { lock (state.Reborn) state.Reborn.Add(id); });
                    if (!MirageMod.IsCurrent(generation)) return;
                    if (risen != 0) Keep(instance, state.Reborn, KeyReborn);
                }
                if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
                if (release && Monsters.Find(Volatile) is { Supported: true } opulent)
                    await MirageVolatiles.Spawn(player, opulent, level, at);
                else if (release) Once("volatile", "the Opulent Volatile is not supported");
            }));
            return Task.CompletedTask;
        });
    }

    // ── Drops ──────────────────────────────────────────────────────────────────────────────────────────────────

    static string? volatileId, ridanId;

    /// <summary>A mirage's kills: Horizons' maps, a Kelari sigil's gold, an Opulent Volatile's gold, Ridan's Black
    /// Barya, and the changes of Glittering, Glyphs and Trinkets.</summary>
    public static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        if (!In(player, out var instance))
        {
            MirageAfarud.Drops(roll, mirage: false, astral: false);
            return;
        }
        int horizons = Stat(instance, Horizons);
        if (horizons != 0) roll.MapRelated *= Math.Max(0, 1 + horizons / 100.0);
        var state = StateOf(instance);
        bool anomalous;
        lock (state.Anomalous) anomalous = roll.Monster.ObjectId != 0 && state.Anomalous.Contains(roll.Monster.ObjectId);
        MirageAfarud.Drops(roll, mirage: true, astral: anomalous);
        if (anomalous && MirageTuning.WithSigils(MirageTuning.For(instance.KeptAreaStats),
            MirageSource.SourceOf(player.InstanceNumber) is { } source ? MirageSource.Chosen(source) : []).AnomalyGoldIncreased is var gold and not 0)
            roll.Gold *= Math.Max(0, 1 + gold / 100.0);
        volatileId ??= Monsters.Find(Volatile)?.Id;
        ridanId ??= Monsters.Find(Ridan)?.Id;
        // A touched volatile's pile is placed by MirageVolatiles; one killed by a skill drops its gold here.
        if (MirageVolatiles.Cancels(player, roll.Monster.ObjectId)) roll.Cancel = true;
        else if (volatileId is not null && roll.Monster.VarietyId == volatileId) roll.Gold *= 10;
        if (ridanId is not null && roll.Monster.VarietyId == ridanId) roll.Items.Add(BlackBarya);
        if (Change(player, instance) is { } change) roll.Changes.Add(change);
    }

    /// <summary>A mirage's chests (its caches and the map's own copied ones): the same changes as its kills.</summary>
    public static void ChestDrops(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        if (!In(player, out var instance)) return;
        if (Change(player, instance) is { } change) Apply(change, AreaRng(player), drops);
    }

    static void Apply(Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>> change, Random rng, List<ItemDrops.Drop> drops)
    {
        var changed = drops.SelectMany(d => change(d, rng)).ToList();
        drops.Clear();
        drops.AddRange(changed);
    }

    /// <summary>
    /// Glittering: gems drop with random quality; Glyphs: scrolls of wisdom and portal drop as other currency; Trinkets:
    /// rings, amulets and belts drop as jewels. Null when the mirage has none of them.
    /// </summary>
    static Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>>? Change(Player player, InstanceState instance)
    {
        bool skills = Stat(instance, SkillQuality) > 0, supports = Stat(instance, SupportQuality) > 0;
        bool wisdom = Stat(instance, Wisdom) > 0, portals = Stat(instance, PortalScrolls) > 0, trinkets = Stat(instance, Trinkets) > 0;
        if (!(skills || supports || wisdom || portals || trinkets)) return null;
        return (drop, rng) =>
        {
            var type = drop.Type;
            if (type.Quest is not null) return [drop];
            if ((skills && type.Class == "Active Skill Gem" || supports && type.Class == "Support Skill Gem") && drop.Item.Quality == 0)
                return [drop with { Item = drop.Item with { Quality = (byte)rng.Next(1, 21) } }];
            if (wisdom && type.Id == WisdomScroll || portals && type.Id == PortalScroll)
                return DropsFor(player).CurrencyDrop(MirageSource.Level(player), rng, excludeScrolls: true) is { } currency ? [currency] : [drop];
            // Not uniques: the Mirage's own Afarud and Restored uniques are amulets and belts too.
            if (trinkets && type.Class is "Ring" or "Amulet" or "Belt" && drop.Item.Rarity != ItemRarity.Unique)
                return DropsFor(player).Container(MirageSource.Level(player), 1, 0, rng, t => t.Class is "Jewel" or "AbyssJewel") is { Count: > 0 } jewels
                    ? jewels : [drop];
            return [drop];
        };
    }

    // ── The chain breaks ───────────────────────────────────────────────────────────────────────────────────────

    static readonly (uint Stat, string Chest, string Kind)[] CacheWishes =
    [
        (CacheCurrency, "Metadata/Chests/Faridun/WishCacheCurrency", "Wish:Currency"),        // Fortune
        (CacheScarabs, "Metadata/Chests/Faridun/WishCacheScarabs", "Wish:Scarabs"),           // Skittering
        (CacheDecks, "Metadata/Chests/Faridun/WishCacheStackedDecks", "Wish:StackedDecks"),   // Augury
        (CacheMaps, "Metadata/Chests/Faridun/WishCacheMaps", "Wish:Maps"),                    // Distant Horizons
        (UniqueMap, "Metadata/Chests/Faridun/WishCacheUniqueMap", "Wish:UniqueMap"),          // Strange Horizons
        (RedCoin, "Metadata/Chests/Faridun/WishCacheRedCoin", "Wish:RedCoin"),                // Flame
        (BlueCoin, "Metadata/Chests/Faridun/WishCacheBlueCoin", "Wish:BlueCoin"),             // Tides
        (GreenCoin, "Metadata/Chests/Faridun/WishCacheGreenCoin", "Wish:GreenCoin"),          // Sands
        (UniqueJewel, "Metadata/Chests/Faridun/WishCacheUniqueJewel", "Wish:UniqueJewel"),    // Eminence
    ];

    /// <summary>The wishes' Astral caches that come near the chain when it breaks (wiki: "Wishes that spawn an Astral
    /// Cache will do so near the Astral Chain's location after completing the mirage").</summary>
    public static List<(string Chest, string Kind)> ChainCaches(Player player, InstanceState instance)
    {
        var result = CacheWishes.Where(c => Stat(instance, c.Stat) > 0).Select(c => (c.Chest, c.Kind)).ToList();
        if (MirageSource.SourceOf(player.InstanceNumber) is { } source && MirageSource.Chosen(source).Contains(FishesRow))
            result.Add(("Metadata/Chests/Faridun/WishCacheUniqueWeapon", "Wish:Fishes"));
        return result;
    }

    /// <summary>
    /// Rust: Ridan and his guard come at the broken chain; Terror: a pinnacle boss. Each once per mirage, kept once it
    /// stands: a completed mirage whose boss never came (everyone left as the chain broke, a restart, a spawn cut short)
    /// brings it with the next arrival. A completed Mirage made again (<see cref="Spent"/>) brings none.
    /// </summary>
    public static async Task ChainBroken(Player player, InstanceState instance, (int X, int Y) at)
    {
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
        try { await MirageProvidence.Show(player, instance, at); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or ObjectDisposedException)
        {
            Once("seer", $"Mirage: the Nameless Seer could not come: {e.Message}");
        }
        if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
        try { await MirageReflection.Show(player, instance, at); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or ObjectDisposedException)
        {
            Once("mist", $"Mirage: the Reflecting Mist could not come: {e.Message}");
        }
        if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance)) return;
        bool rust = Stat(instance, Rust) > 0 && instance.ContentState.GetValueOrDefault(KeyRustBoss) != "1";
        bool terror = Stat(instance, Terror) > 0 && instance.ContentState.GetValueOrDefault(KeyTerrorBoss) != "1";
        if (!rust && !terror) return;
        var state = StateOf(instance);
        lock (state)
        {
            if (state.Bosses) return;
            state.Bosses = true;
        }
        try
        {
            byte level = MirageSource.Level(player);
            var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ Salt ^ 0x100);
            if (rust && MirageMod.IsCurrent(generation) && StillIn(player, instance))
            {
                var cell = MirageObjects.Walkable(player, (at.X + 14, at.Y));
                if (Monsters.Find(Ridan) is { Supported: true } ridan)
                {
                    if (await SpawnMonster(player, ridan, level, MonsterRarity.Unique, cell.X, cell.Y, log: false, alone: false,
                            placement: MonsterPlacement.Established, instanceOwned: true) != 0)
                    {
                        if (!MirageMod.IsCurrent(generation)) return;
                        instance.ContentState[KeyRustBoss] = "1";
                        if (!StillIn(player, instance)) return;
                        int guard = await MirageSource.SpawnPack(player, RidanPack, cell, level, rng);
                        if (!MirageMod.IsCurrent(generation)) return;
                        MirageMod.Log($"{CharacterName(player)}: the Wish for Rust brings Ridan and {guard} of his guard");
                    }
                }
                else
                {
                    instance.ContentState[KeyRustBoss] = "1";
                    Once("ridan", "Ridan is not supported");
                }
            }
            if (terror && MirageMod.IsCurrent(generation) && StillIn(player, instance))
            {
                var supported = Pinnacles.Select(p => Monsters.Find(p)).Where(v => v is { Supported: true }).ToList();
                if (supported.Count > 0)
                {
                    var boss = supported[rng.Next(supported.Count)]!;
                    var cell = MirageObjects.Walkable(player, (at.X - 14, at.Y));
                    if (await SpawnMonster(player, boss, level, MonsterRarity.Unique, cell.X, cell.Y, log: false, alone: false,
                            placement: MonsterPlacement.Established, instanceOwned: true) != 0)
                    {
                        if (!MirageMod.IsCurrent(generation)) return;
                        instance.ContentState[KeyTerrorBoss] = "1";
                        if (!MirageMod.IsCurrent(generation)) return;
                        MirageMod.Log($"{CharacterName(player)}: the Wish for Terror brings {boss.Name}");
                    }
                }
                else
                {
                    instance.ContentState[KeyTerrorBoss] = "1";
                    Once("terror", "no pinnacle boss is supported");
                }
            }
        }
        finally
        {
            lock (state) state.Bosses = false;
        }
    }

    /// <summary>What a wish's Astral cache holds; null for any other cache.</summary>
    public static List<ItemDrops.Drop>? CacheDrops(Player player, string kind, Random rng)
    {
        if (!kind.StartsWith("Wish:", StringComparison.Ordinal)) return null;
        var drops = DropsFor(player);
        int level = MirageSource.Level(player);
        var list = new List<ItemDrops.Drop>();
        void Add(ItemDrops.Drop? drop)
        {
            if (drop is not null) list.Add(drop);
        }
        void Repeat(int count, Func<ItemDrops.Drop?> roll)
        {
            for (int i = 0; i < count; i++) Add(roll());
        }
        switch (kind[5..])
        {
            case "Currency": Repeat(8, () => drops.CurrencyDrop(level, rng, excludeScrolls: true)); break;
            case "Scarabs": Repeat(6, () => drops.Scarab(rng, level)); break;
            case "StackedDecks": Add(Stack(player, StackedDeck, 5)); break;
            case "Maps":
                int tier = MapRunOf(player)?.Area.Tier is > 0 and var t ? t : Math.Clamp(level - 67, 1, 16);
                Repeat(6, () => drops.MapAtTier(Math.Min(16, tier + rng.Next(0, 2)), level, MonsterRarity.Unique, rng, 0, false));
                break;
            case "UniqueMap": Add(drops.UniqueMapDrop(level, rng)); break;
            case "RedCoin": Add(Stack(player, "Metadata/Items/Currency/CurrencyWishSupportGemRed", 1)); break;
            case "BlueCoin": Add(Stack(player, "Metadata/Items/Currency/CurrencyWishSupportGemBlue", 1)); break;
            case "GreenCoin": Add(Stack(player, "Metadata/Items/Currency/CurrencyWishSupportGemGreen", 1)); break;
            case "UniqueJewel": Add(drops.UniqueDrop(level, rng, b => b.Class is "Jewel" or "AbyssJewel")); break;
            case "Fishes":
                Add(drops.UniqueDrop(level, rng, b => b.Id == FishingRod)
                    ?? (ItemsFor(player).ById(FishingRod) is { } rod ? drops.RollBase(rod, level, MonsterRarity.Rare, rng) : null));
                break;
        }
        // Nothing of its kind to roll (no unique map, say): the cache holds random items instead of nothing.
        return list.Count > 0 ? list : null;
    }

    static ItemDrops.Drop? Stack(Player player, string id, int count) =>
        ItemsFor(player).ById(id) is { } type
            ? new ItemDrops.Drop(ItemCatalog.Create(type) with { StackSize = (ushort)Math.Clamp(count, 1, Math.Max(1, (int)type.MaxStack)) }, type)
            : null;

    // ── The fountain of wealth (Wish for Prosperity) ───────────────────────────────────────────────────────────

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !States.TryGetValue(instance, out var state)
            || state.Fountain is not { } fountain || fountain.Id != use.TargetId)
            return false;
        long generation = MirageMod.Generation;
        if (!await MirageCaches.WalkUp(player, use, requestedAt, fountain)) return true;
        if (!MirageMod.IsCurrent(generation) || !StillIn(player, instance) || fountain.Removed) return true;
        lock (fountain)
        {
            if (fountain.Opened) return true;
            fountain.Opened = true;
        }
        byte level = MirageSource.Level(player);
        var rng = AreaRng(player);
        // Its gold, and the volatiles it wakes.
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>();
        try
        {
            if (Environment.GetEnvironmentVariable("Game_DROPS") != "0" && GameEvents.AllowsLoot(player))
                for (int i = 0; i < 8; i++)
                    if (DropsFor(player).Gold(level, MonsterRarity.Unique, rng, 3) is { } gold)
                    {
                        var at = player.Layout.Near((fountain.X + rng.Next(-4, 5), fountain.Y + rng.Next(-4, 5)));
                        var ground = new WorldItemObject(at.X, at.Y, gold.Item);
                        uint gid = instance.Ground.Add(ground, player, shared: true);
                        placed.Add((gid, ground, "Mirage: gold from the fountain of wealth"));
                    }
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
            // Nothing given: the fountain stays to be used again.
            if (placed.Count == 0)
            {
                lock (fountain) fountain.Opened = false;
                MirageMod.Log($"{CharacterName(player)}: the fountain of wealth failed: {e}");
                return true;
            }
            MirageMod.Log($"{CharacterName(player)}: the fountain of wealth gave {placed.Count} pile(s) before it failed: {e}");
        }
        // Used once its gold is on the ground: from here on a failure only loses the show, not the reward.
        instance.ContentState[KeyFountainUsed] = "1";
        await MirageObjects.SetStates(player, fountain, ("activated", 1));
        await PresentDrops(player, placed, 0.3);
        int volatiles = await MirageSource.SpawnPack(player, FountainPack, (fountain.X, fountain.Y), level, rng);
        MirageMod.Log($"{CharacterName(player)}: the fountain of wealth gives {placed.Count} gold pile(s) and {volatiles} volatile(s)");
        return true;
    }

    // ── Uncertainty: the mirage's random scarab effects ────────────────────────────────────────────────────────

    /// <summary>
    /// Wish for Uncertainty: the mirage gets the effects of random scarabs (their implicit stats, rolled), added to its
    /// stats as the copy is made.
    /// </summary>
    public static Dictionary<uint, int> WithScarabs(Player player, Dictionary<uint, int> stats, uint seed)
    {
        int count = Math.Clamp(stats.GetValueOrDefault(Uncertainty), 0, 20);
        if (count == 0) return stats;
        var scarabs = ItemsFor(player).All
            .Where(t => t.Id.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal) && t.Implicits is { Count: > 0 })
            .ToList();
        if (scarabs.Count == 0) return stats;
        var rng = new Random(unchecked((int)seed) ^ Salt ^ 0x200);
        var names = new List<string>();
        int added = 0;
        for (int i = 0; i < count; i++)
        {
            var scarab = scarabs[rng.Next(scarabs.Count)];
            names.Add(scarab.Name);
            foreach (var mod in scarab.Implicits!)
                foreach (var stat in mod.Stats)
                {
                    // Only the area's own stats (map_…): what the map device alone reads has no place in the area.
                    if (!Program.Stats.Name(stat.Id).StartsWith("map_", StringComparison.Ordinal)) continue;
                    int value = stat.Min >= stat.Max ? stat.Min : rng.Next(stat.Min, stat.Max + 1);
                    stats[stat.Id] = stats.GetValueOrDefault(stat.Id) + value;
                    added++;
                }
        }
        MirageMod.Log($"{CharacterName(player)}: the Wish for Uncertainty adds {string.Join(", ", names)} ({added} stat(s))");
        return stats;
    }

    // ── Logging ────────────────────────────────────────────────────────────────────────────────────────────────

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Told = new(StringComparer.Ordinal);

    static void Once(string key, string message)
    {
        if (Told.TryAdd(key, 0)) MirageMod.Log($"Mirage wishes: {message}");
    }
}
