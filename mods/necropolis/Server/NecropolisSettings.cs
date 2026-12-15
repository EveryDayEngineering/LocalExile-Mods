namespace Necropolis;

/// <summary>
/// User-configurable mod settings from <c>settings.json</c> / <c>data/mods/necropolis.json</c> (Waypoint).
/// Property names match <c>settings.json</c> keys for <c>IModContext.Settings&lt;T&gt;</c>.
/// </summary>
public sealed record NecropolisSettings(
    double coffin_drop_rate_multiplier = 1.0,
    bool boss_guaranteed_coffin = true,
    bool auto_collect_coffins = true,
    double auto_collect_radius = 140.0,
    double toast_duration_sec = 3.5,
    double adjacency_effect_multiplier = 1.0,
    bool show_hideout_widget = true,
    bool enableMonsterDrops = true,
    double coffinDropChancePct = 3.0,
    bool debugLogging = false)
{
    public static NecropolisSettings Clamp(NecropolisSettings s) => s with
    {
        coffin_drop_rate_multiplier = Step(s.coffin_drop_rate_multiplier, 0.1, 5.0, 0.1, 1.0),
        auto_collect_radius = Step(s.auto_collect_radius, 50.0, 300.0, 10.0, 140.0),
        toast_duration_sec = Step(s.toast_duration_sec, 0.0, 10.0, 0.5, 3.5),
        adjacency_effect_multiplier = Step(s.adjacency_effect_multiplier, 0.5, 2.0, 0.1, 1.0),
        coffinDropChancePct = Step(s.coffinDropChancePct, 0.0, 100.0, 0.5, 3.0),
    };

    static double Step(double value, double min, double max, double step, double fallback)
    {
        if (!double.IsFinite(value))
            return fallback;
        double clamped = Math.Clamp(value, min, max);
        double snapped = Math.Round(clamped / step, MidpointRounding.AwayFromZero) * step;
        return Math.Round(Math.Clamp(snapped, min, max), 4, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Server-side drop and level-scaling settings loaded from <c>world.db</c> (<c>necropolis_settings</c>).</summary>
public sealed record NecropolisWorldSettings(
    double CoffinBaseDropChance = 0.03,
    double MagicMultiplier = 2.0,
    double RareMultiplier = 4.0,
    double UniqueMultiplier = 6.0,
    int MagicLevelBonus = 1,
    int RareLevelBonus = 2,
    int UniqueLevelBonus = 2);
