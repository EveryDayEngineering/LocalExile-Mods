namespace LocalExile.Mods.Mirage;

/// <summary>The mod's settings (settings.json keys).</summary>
public sealed record MirageSettings(
    int mirage_chance = 50,
    int zarokh_anomalies = 4,
    int cache_chance = 50)
{
    public static MirageSettings Clamp(MirageSettings s) => s with
    {
        mirage_chance = Math.Clamp(s.mirage_chance, 0, 100),
        zarokh_anomalies = Math.Clamp(s.zarokh_anomalies, 0, 12),
        cache_chance = Math.Clamp(s.cache_chance, 0, 100),
    };
}
