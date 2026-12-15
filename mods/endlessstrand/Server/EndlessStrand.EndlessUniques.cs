using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand Phase 13b: Endless-only rewards (claude/es-endless-rewards.md).
// Uniques: our own names on stock bases, every line a stock Mods.dat row the client has text for and core reads, rolled like
// live uniques of the slot. EncounterOnly keeps them out of every drop pool: only an Endless bank gives them (EndlessUnlocks).
// Milestones: best Endless zone 10/20/30/40/50 = +1 prestige tree point each, worked out from the saved best (nothing to save).
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    // Each unique unlocks at its own zone (design: bigger milestones, the gloves at 50). Clearing exactly that zone: 25% for that
    // unique. Any other zone from the first unlock on: 5% + 1% per zone past it (cap 30%) for one of those unlocked so far.
    static readonly (string Name, int Zone)[] EndlessUnlocks =
        [("The Long Way Down", 15), ("Nothing Behind You", 25), ("Last Light Out", 35), ("Breakwater", 50)];
    const double EndlessUnlockChance = 0.25, EndlessOnlyChance = 0.05, EndlessOnlyPerZone = 0.01, EndlessOnlyMax = 0.30;
    const int EndlessMilestoneEvery = 10, EndlessMilestoneMax = 5;                         // tree points

    static readonly UniqueCatalog.Definition[] EndlessUniques =
    [
        // Kills explode (a quarter of their life as chaos), more area. Obliteration's 20% explode, up to 30.
        new("Breakwater", "Metadata/Items/Armours/Gloves/GlovesDexInt8",   // Murder Mitts
            ["LocalIncreasedEvasionAndEnergyShieldUnique__10", "IncreasedLifeUniqueGlovesInt3", "FireAndLightningResistUnique__1",
             "AttackAndCastSpeedUnique__4", "AreaOfEffectUnique__8", "ExplodeOnKillChaosUnique__1"],
            Ranges: [new("ExplodeOnKillChaosUnique__1", 0, 20, 30)], EncounterOnly: true)
            { CustomName = "Breakwater", VisualIdentityHash = 14257 },     // alternate-art Shadows and Dust

        // Run and gun: fast, faster and stronger while killing. 30% speed as Atziri's Step.
        new("The Long Way Down", "Metadata/Items/Armours/Boots/BootsDex9",   // Slink Boots
            ["LocalIncreasedEvasionRatingPercentUniqueBootsDex6", "IncreasedLifeUniqueBootsDex7", "ColdResistUnique__16",
             "MovementVelocityUniqueBootsA1", "MovementSpeedIfKilledRecentlyUnique___1", "AbyssDamageIfEnemySlainRecentlyJewel1",
             "MovementCannotBeSlowedBelowBaseUnique__1"],
            Ranges: [new("MovementVelocityUniqueBootsA1", 0, 30, 35), new("AbyssDamageIfEnemySlainRecentlyJewel1", 0, 30, 40)], EncounterOnly: true)
            { CustomName = "The Long Way Down", VisualIdentityHash = 42436 },   // alternate-art Wanderlust

        // Risk: any damage taken puts you on "low life": big damage and Onslaught until you are full again.
        new("Last Light Out", "Metadata/Items/Amulets/Amulet7",   // Onyx Amulet
            ["IncreasedLifeUnique__110", "AllResistancesUnique__14", "CountAsLowLifeWhenNotOnFullLifeUnique__1",
             "DamageOnLowLifeUniqueHelmetStrInt5", "OnslaughtOnLowLifeUnique__1"],
            Ranges: [new("DamageOnLowLifeUniqueHelmetStrInt5", 0, 60, 80)], EncounterOnly: true)
            { CustomName = "Last Light Out", VisualIdentityHash = 18439 },   // alternate-art Bloodgrip

        // Speed and +1 chain.
        new("Nothing Behind You", "Metadata/Items/Rings/RingAtlas3",   // Vermillion Ring
            ["AllAttributesUnique__20", "ChaosResistUnique__9", "AllDamageUnique__2", "AttackAndCastSpeedUnique__1", "AdditionalChainUnique__2"],
            EncounterOnly: true)
            { CustomName = "Nothing Behind You", VisualIdentityHash = 30136 },   // alternate-art Death Rush
    ];

    static bool IsEndlessUnique(string name) => EndlessUniques.Any(u => u.Name == name);

    void RegisterEndlessUniques()
    {
        foreach (var u in EndlessUniques) _overlays.Add(UniqueCatalog.RegisterOverlay(_mod.Manifest.Id, u, dropWeight: 0));
        foreach (var u in EndlessUniques)   // proof at load: each one can be made, with its rolls
            try
            {
                var item = Game.Uniques?.Create(u.Name, Random.Shared);
                _mod.Log($"endlessstrand: Endless unique {u.Name}: " + (item?.CustomName != u.Name ? "NOT MADE (or another unique has this name)" :
                    $"'{item!.CustomName}', {item.Sockets.Count} sockets, {item.Mods.Count} mods: " + string.Join(", ", item.Mods.Select(m => $"{m.Hash}={string.Join("/", m.Values)}"))));
            }
            catch (Exception e) { _mod.Log($"endlessstrand: Endless unique {u.Name}: check failed: {e.GetBaseException().Message}"); }
    }

    static double EndlessOnlyChanceAt(int zone) =>
        zone < EndlessUnlocks[0].Zone ? 0 : Math.Min(EndlessOnlyMax, EndlessOnlyChance + EndlessOnlyPerZone * (zone - EndlessUnlocks[0].Zone));

    // One zone clear's roll: the unique banked, or null.
    string? EndlessOnlyRoll(int zone)
    {
        foreach (var (name, at) in EndlessUnlocks)
            if (at == zone) return Random.Shared.NextDouble() < EndlessUnlockChance ? name : null;
        var open = EndlessUnlocks.Where(u => u.Zone <= zone).ToArray();
        return open.Length > 0 && Random.Shared.NextDouble() < EndlessOnlyChanceAt(zone) ? open[Random.Shared.Next(open.Length)].Name : null;
    }

    static int EndlessMilestonesAt(int best) => Math.Min(EndlessMilestoneMax, best / EndlessMilestoneEvery);

    int EndlessMilestonePoints(string name) => EndlessMilestonesAt(EndlessBestOf(name));

    // Dev (/strand uniques): one of each into the stash, the rolls in the log.
    async Task EndlessUniquesDev(Player player)
    {
        var stash = Game.PersonalStashOf(player);
        int placed = 0;
        foreach (var u in EndlessUniques)
        {
            if (Game.UniquesFor(player).Create(u.Name, Random.Shared) is not { } item) { _mod.Log($"endlessstrand: Endless unique {u.Name} could not be made"); continue; }
            bool ok = false;
            for (int tab = 0; tab < stash.Count && !ok; tab++)
            {
                AccountStash.Stacking? st = null;
                try { st = stash.AddStacked(tab, item, Game.ShapeOf, out _); } catch { }
                if (st is not { Any: true }) continue;
                ok = true;
                placed++;
                await Game.SendTabChange(player, stash, tab, [.. st.Changed.Select(c => c.Id)], [.. st.Changed, .. st.Added], "0x00bf Endless Strand: Endless unique (dev)");
                _mod.Log($"endlessstrand {Name(player)}: Endless unique {u.Name} into tab {tab} ({stash.NameOf(tab)}): "
                    + string.Join(", ", item.Mods.Select(m => $"{m.Section} {m.Hash}={string.Join("/", m.Values)}")));
            }
            if (!ok) _mod.Log($"endlessstrand: Endless unique {u.Name}: no room in any stash tab");
        }
        await Say(player, $"Endless Strand (dev): {placed} of {EndlessUniques.Length} Endless uniques put in your stash.", "Endless");
    }
}
