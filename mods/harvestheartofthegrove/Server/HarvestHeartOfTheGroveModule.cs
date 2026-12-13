using GameServer.Modding;
using GameServer.Modules.Harvest;

namespace GameServer.Modules.HarvestHeartOfTheGrove;

/// <summary>
/// The Heart of the Grove (3.13 only; 3.14 removed it): on rare occasions a map's Sacred Grove has no crops and Oshabi's
/// encounter instead, a soul tree in the grove. The chance is the chancePercent setting [G: the wiki gives none] times
/// 1 + map_harvest_chance_for_oshabi_+% / 100 (no 3.29 table grants that stat; it is read so that any source applies).
/// The tree stands at the grove's centre [G]. The rewards are Oshabi's 3.29 ones (Core Harvest's world.db rows), not
/// 3.13's, and there is no Groveseed Altar (bloodlines are 3.29).
/// </summary>
public sealed class HarvestHeartOfTheGroveModule : IModule
{
    static readonly uint ChanceStat = Stat.MapHarvestChanceForOshabiPlusPct;
    // What a map's saved grove records as its replacement: the module's id, kept as it was so that a grove saved before
    // the module became this mod is still the Heart of the Grove.
    const string Key = "HarvestHeartOfTheGrove";

    const double DefaultChancePercent = 2;

    sealed record Choices
    {
        public double ChancePercent { get; init; } = DefaultChancePercent;
    }

    static double ClampChance(double chance) =>
        double.IsFinite(chance) ? Math.Clamp(chance, 0.0, 100.0) : DefaultChancePercent;

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        double basePercent = ClampChance(module.Settings<Choices>().ChancePercent);
        string id = module.Manifest.Id;
        // Harvest can still hold a snapshot of the replacements after this registration is disposed.
        bool Enabled(Player player) => module.Lifetime.IsActive && LeagueFor(player).Modules.Contains(id);

        module.Lifetime.Own(SacredGrove.AddReplacement(new(Key, Roll: (player, _, random) =>
        {
            if (!Enabled(player)) return false;
            int increase = MapModsOf(player)?.Get(ChanceStat) ?? 0;
            double chance = ClampChance(basePercent * (1 + increase / 100.0));
            if (random.NextDouble() * 100 >= chance) return false;
            module.Log($"{player.Layout.Id}: the Sacred Grove is the Heart of the Grove (chance {chance:0.##}%: {basePercent:0.##}% "
                + $"x (1 + {increase}%))");
            return true;
        },
        // A reload places it again: the encounter's own saved state keeps its progress.
        Place: (player, site) => Enabled(player)
            ? OshabiEncounter.Place(player, site.Centre, site.Level, new(Altar: false, Log: "Heart of the Grove"))
            : Task.CompletedTask)));
    }
}
