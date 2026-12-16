namespace LocalExile.Mods.Mirage;

/// <summary>The mod's settings (settings.json keys): the base of every map's <see cref="MirageTuning"/>.</summary>
public sealed record MirageSettings(
    int mirage_chance = MirageTuning.GameChance,
    int wish_rounds = 1,
    int wish_choices = 3,
    int wish_effect = 0,
    int zarokh_anomalies = 14,
    string anomaly_rarity = "normal",
    int cache_chance = 50,
    int chain_caches = 1,
    int empowered_chance = 2,
    int afarud_packs = 4,
    string wish_offer = "")
{
    public static MirageSettings Clamp(MirageSettings s) => s with
    {
        mirage_chance = Math.Clamp(s.mirage_chance, MirageTuning.GameChance, 100),
        wish_rounds = Math.Clamp(s.wish_rounds, 1, MirageTuning.MaxRounds),
        wish_choices = Math.Clamp(s.wish_choices, 1, MirageTuning.MaxChoices),
        wish_effect = Math.Clamp(s.wish_effect, 0, 500),
        zarokh_anomalies = Math.Clamp(s.zarokh_anomalies, 0, MirageTuning.MaxAnomalies),
        anomaly_rarity = s.anomaly_rarity is "magic" or "rare" ? s.anomaly_rarity : "normal",
        cache_chance = Math.Clamp(s.cache_chance, 0, 100),
        chain_caches = Math.Clamp(s.chain_caches, 0, MirageTuning.MaxChainCaches),
        empowered_chance = Math.Clamp(s.empowered_chance, 0, 100),
        afarud_packs = Math.Clamp(s.afarud_packs, 0, MirageAfarud.MaxPacks),
        wish_offer = s.wish_offer ?? "",
    };
}
