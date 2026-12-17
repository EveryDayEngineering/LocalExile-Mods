using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Mirage's numbers in one map: the mod's settings plus what the map's own stats add. The stats are the hand-over
/// for an Atlas passive tree (or a map mod, a scarab, another mod): whatever puts them in a map's stats changes the
/// Mirage there, with nothing to change in this mod. <c>map_mirage_chance_+%</c> is 3.30's own Atlas stat; the 3.29
/// client has none of these, so they are server-only stats (<see cref="global::Stat.Of"/> gives them ids the client
/// never sees) until a client table adds them.
/// </summary>
sealed record MirageTuning(
    int Chance,
    int WishRounds,
    int WishChoices,
    int WishEffect,
    int AnomaliesIncreased,
    MonsterRarity AnomalyRarity,
    int CacheChance,
    int ChainCaches,
    bool Empowered = false,
    int AnomalyGoldIncreased = 0,
    int ChanceIncreased = 0)
{
    /// <summary><see cref="Chance"/> of the setting that stands for the game's chance in each map (<see cref="MirageChance"/>).</summary>
    public const int GameChance = -1;

    /// <summary>
    /// The chance for a captive in a map whose own chance is <paramref name="areaChance"/>: the setting's, or the area's
    /// with <see cref="GameChance"/>, increased by the map's stat the way the client increases a league's chance
    /// (rounded down); an Empowered Mirage map always holds one.
    /// </summary>
    public int ChanceIn(int areaChance) =>
        Empowered ? 100 : (int)Math.Clamp((Chance == GameChance ? areaChance : Chance) * (100L + ChanceIncreased) / 100, 0, 100);

    /// <summary>Wish windows at most, one after another.</summary>
    public const int MaxRounds = 5;

    /// <summary>Cards in a wish window at most: the 3.29 window has three places.</summary>
    public const int MaxChoices = 3;

    public const int MaxChainCaches = 5;

    /// <summary>Anomalies in a mirage at most, whatever adds them.</summary>
    public const int MaxAnomalies = 40;

    // Stat names: "+%" is increased (or reduced) by a percentage, "additional" adds to the setting.
    public const string ChanceStat = "map_mirage_chance_+%";
    public const string RoundsStat = "map_mirage_additional_wishes";
    public const string ChoicesStat = "map_mirage_additional_wish_choices";
    public const string EffectStat = "map_mirage_wish_effect_+%";
    public const string AnomaliesStat = "map_mirage_astral_anomalies_+%";
    public const string MagicAnomaliesStat = "map_mirage_astral_anomaly_monsters_are_at_least_magic";
    public const string RareAnomaliesStat = "map_mirage_astral_anomaly_monsters_are_at_least_rare";
    public const string CacheChanceStat = "map_mirage_djinn_cache_chance_+%";
    public const string ChainCachesStat = "map_mirage_additional_chain_caches";
    public const string AnomalyGoldStat = "map_mirage_astral_anomaly_monsters_gold_+%";

    sealed record Ids(uint Chance, uint Rounds, uint Choices, uint Effect, uint Anomalies, uint Magic, uint Rare, uint CacheChance,
        uint ChainCaches, uint Gold);

    // Resolved once (Stat.Of is a catalog lookup, not for every read).
    static readonly Lazy<Ids> StatIds = new(() => new(
        global::Stat.Of(ChanceStat), global::Stat.Of(RoundsStat), global::Stat.Of(ChoicesStat), global::Stat.Of(EffectStat),
        global::Stat.Of(AnomaliesStat), global::Stat.Of(MagicAnomaliesStat), global::Stat.Of(RareAnomaliesStat),
        global::Stat.Of(CacheChanceStat), global::Stat.Of(ChainCachesStat), global::Stat.Of(AnomalyGoldStat)));

    /// <summary>
    /// The sigil of a wish's djinn (3.30.0), applied mod-side rather than through server-only client-bound stats:
    /// Kelari, the anomalies' monsters drop 500% increased gold; Navira, they are at least magic; Ruzhan, 100% more
    /// anomalies.
    /// </summary>
    public static MirageTuning WithSigil(MirageTuning tuning, int djinn) => djinn switch
    {
        MirageData.Kelari => tuning with { AnomalyGoldIncreased = tuning.AnomalyGoldIncreased + 500 },
        MirageData.Navira => tuning with { AnomalyRarity = tuning.AnomalyRarity < MonsterRarity.Magic ? MonsterRarity.Magic : tuning.AnomalyRarity },
        MirageData.Ruzhan => tuning with { AnomaliesIncreased = tuning.AnomaliesIncreased + 100 },
        _ => tuning,
    };

    /// <summary>Applies the sigils of the chosen FaridunWishes rows (each djinn once per chosen wish).</summary>
    public static MirageTuning WithSigils(MirageTuning tuning, IEnumerable<int> wishRows)
    {
        foreach (int row in wishRows.Distinct())
            if (MirageData.ByRow(row) is { } wish) tuning = WithSigil(tuning, wish.Djinn);
        return tuning;
    }

    public static MirageTuning For(IReadOnlyDictionary<uint, int>? stats) => For(stats, MirageMod.Settings);

    public static MirageTuning For(IReadOnlyDictionary<uint, int>? stats, MirageSettings settings)
    {
        // No stats (the load log): the settings alone, without resolving the stat names.
        var ids = stats is null ? null : StatIds.Value;
        // A stat's value is bounded so the sums and percentages below stay in range whatever puts it on the map.
        int Get(Func<Ids, uint> id) => ids is null ? 0 : Math.Clamp(stats!.GetValueOrDefault(id(ids)), -StatBound, StatBound);
        var rarity = settings.anomaly_rarity switch { "rare" => MonsterRarity.Rare, "magic" => MonsterRarity.Magic, _ => MonsterRarity.Normal };
        if (Get(i => i.Magic) > 0 && rarity < MonsterRarity.Magic) rarity = MonsterRarity.Magic;
        if (Get(i => i.Rare) > 0) rarity = MonsterRarity.Rare;
        // An Empowered Mirage map (map_is_overrun_by_faridun) always holds the captive djinn.
        bool empowered = MirageMaps.Empowered(stats);
        return new(
            Chance: settings.mirage_chance,
            WishRounds: Math.Clamp(settings.wish_rounds + Get(i => i.Rounds), 1, MaxRounds),
            WishChoices: Math.Clamp(settings.wish_choices + Get(i => i.Choices), 1, MaxChoices),
            WishEffect: Math.Clamp(settings.wish_effect + Get(i => i.Effect), -100, StatBound),
            AnomaliesIncreased: Math.Clamp(Get(i => i.Anomalies), -100, StatBound),
            AnomalyRarity: rarity,
            CacheChance: Math.Clamp(Increased(settings.cache_chance, Get(i => i.CacheChance)), 0, 100),
            ChainCaches: Math.Clamp(settings.chain_caches + Get(i => i.ChainCaches), 0, MaxChainCaches),
            Empowered: empowered,
            AnomalyGoldIncreased: Math.Clamp(Get(i => i.Gold), -100, StatBound),
            ChanceIncreased: Math.Clamp(Get(i => i.Chance), -100, StatBound));
    }

    const int StatBound = 10_000;

    /// <summary>The anomalies of a mirage: the setting and the wishes' packs, increased by the map's stat.</summary>
    public int Anomalies(int baseCount) => Math.Clamp(Increased(baseCount, AnomaliesIncreased), 0, MaxAnomalies);

    /// <summary>A wish's percentage scaled by the wishes' increased effect (rounded away from zero).</summary>
    public int Scaled(int value) => WishEffect == 0 ? value : (int)Math.Round(value * (100 + WishEffect) / 100.0, MidpointRounding.AwayFromZero);

    static int Increased(int value, int percent) => (int)Math.Round(value * Math.Max(0, 100 + percent) / 100.0, MidpointRounding.AwayFromZero);

    public override string ToString() =>
        $"chance {(Chance == GameChance ? "the game's" : $"{Chance}%")}{(ChanceIncreased != 0 ? $" +{ChanceIncreased}%" : "")}, {WishRounds} wish(es) of {WishChoices}, wish effect +{WishEffect}%, anomalies +{AnomaliesIncreased}% "
        + $"({AnomalyRarity} or better{(AnomalyGoldIncreased != 0 ? $", {AnomalyGoldIncreased}% increased gold" : "")}), "
        + $"cache chance {CacheChance}%, {ChainCaches} chain cache(s)"
        + (Empowered ? ", empowered (the whole map)" : "");
}
