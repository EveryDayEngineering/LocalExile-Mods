using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// The 17 unique Sentinels of 3.18.0 (poewiki "List of unique sentinels"). The client has their names (Words wordlist 6),
/// their art (ItemVisualIdentity UniqueSentinel*) and their mods (Mods SentinelDrone*Unique*), but not which belong
/// together: that is listed here, the art from each item's icon (poedb). They are kept out of the general unique pool
/// (drop weight 0) and drop only as Sentinel rewards (<see cref="Roll"/>).
/// </summary>
internal static class SentinelUniques
{
    const string Cosmic = "Metadata/Items/Sentinel/SentinelUniqueMapBossC1";

    /// <summary>Ours: GGG did not publish how often a Sentinel reward is a unique one.</summary>
    internal const double RewardChance = 0.03;

    /// <summary>A Cosmic Apex Sentinel's reward: one of these, rolled when it drops.</summary>
    static readonly string[] TagDrops =
    [
        "SentinelDroneTagDropsCurrencyRewardsUnique1", "SentinelDroneTagDropsSentinelRewardsUnique1",
        "SentinelDroneTagDropsDivinationCardsRewardsUnique1", "SentinelDroneTagDropsScarabsRewardsUnique1",
        "SentinelDroneTagDropsUniquesRewardsUnique1", "SentinelDroneTagDropsMapsRewardsUnique1",
        "SentinelDroneTagDropsFragmentsRewardsUnique1",
    ];

    /// <summary>The Benefactor's auras: five of these.</summary>
    static readonly string[] Auras =
    [
        "SentinelDroneAngerAuraUnique1", "SentinelDroneDeterminationAuraUnique1", "SentinelDroneFireResistAuraUnique1",
        "SentinelDronePurityAuraUnique1", "SentinelDroneHatredAuraUnique1", "SentinelDroneGraceAuraUnique1",
        "SentinelDroneColdReistAuraUnique1", "SentinelDroneHasteAuraUnique1", "SentinelDroneWrathAuraUnique1",
        "SentinelDroneDisciplineAuraUnique1", "SentinelDroneLightningResistAuraUnique1",
        "SentinelDroneZealotryAuraUnique1", "SentinelDroneMalevolenceAuraUnique1",
    ];

    /// <summary>A unique and the area level it drops from (its base's drop level).</summary>
    internal sealed record Entry(UniqueCatalog.Definition Definition, int Level);

    static Entry Unique(string name, string baseId, int level, string visual, string flavour, params string[] mods) =>
        new(new(name, baseId, mods) { VisualIdentityId = visual, FlavourText = flavour, DropWeight = 0 }, level);

    /// <summary>A Cosmic Apex Sentinel: it empowers only one map boss, which drops a number of one reward type.</summary>
    static Entry Boss(string name, int target, string visual, string flavour) =>
        Unique(name, Cosmic, 75, visual, flavour, $"SentinelDroneTagSpecificUnique{target}", "SentinelDroneDestroyOnTag",
            "SentinelDroneTagMapQuantityAppliesToRewards") is var entry
            ? entry with { Definition = entry.Definition with { RollGroups = [new(1, TagDrops)] } }
            : entry;

    internal static readonly Entry[] All =
    [
        Unique("Escalation", "Metadata/Items/Sentinel/SentinelA4", 38, "UniqueSentinel7_",
            "A life without risk is no life at all.",
            "SentinelDroneAdditionalTagsUnique2", "SentinelDroneEmpowermentPerMonsterTaggedUnique1",
            "SentinelDroneRewardChancePerMonsterTaggedUnique1"),
        Unique("The Hollow-Eyed Skull", "Metadata/Items/Sentinel/SentinelA5", 58, "UniqueSentinel1",
            "Destruction incarnate leaves a bitter aftertaste\nas one soul is imbued with remnants of another,\nand the earth is salted by rivers of blood.",
            "SentinelDroneAdditionalTagsUnique3", "SentinelDroneGrantModsToKillerUnique1"),
        Unique("The Megalomaniac", "Metadata/Items/Sentinel/SentinelA2", 5, "UniqueSentinel4",
            "In the wake of tyranny,\nThe battlefields have been left barren.",
            "SentinelDroneIncreasedDurationUnique1", "SentinelDroneAdditionalTagsUnique1", "SentinelDroneNoDropsUnique1",
            "SentinelDroneCannotAddRewardsUnique1", "SentinelDroneExperienceIncreaseUnique1"),
        Unique("The Infested", "Metadata/Items/Sentinel/SentinelA6", 67, "UniqueSentinel11",
            "Mechanisms gone awry, circuitry in flux.\nThis experiment became something truly perverse.",
            "SentinelDroneSpawnWormsUnique1"),
        Unique("The Benefactor", "Metadata/Items/Sentinel/SentinelA3", 59, "UniqueSentinel9",
            "Otherworldly incantations echo across the battlefield,\nAnd the warrior readies his blade.",
            "SentinelDroneCannotTagEnemiesUnique1") is var benefactor
            ? benefactor with { Definition = benefactor.Definition with { RollGroups = [new(5, Auras)] } }
            : benefactor,
        Unique("The Arbiter", "Metadata/Items/Sentinel/SentinelB3", 54, "UniqueSentinel8",
            "On judgement day, only those who are worthy will survive.",
            "SentinelDroneEmpowermentUnique1", "SentinelDroneLocalChargeUnique1", "SentinelDroneIncreasedTagsUnique1",
            "SentinelDroneRewardChanceUnique1"),
        Unique("The Basilisk", "Metadata/Items/Sentinel/SentinelB4", 80, "UniqueSentinel2",
            "Alone among the powers of artifice, there is one against\nwhich the horrors of Wraeclast have never adapted.",
            "SentinelDronePetrifyTaggedMonstersUnique1"),
        Unique("The Torturer", "Metadata/Items/Sentinel/SentinelB5", 68, "UniqueSentinel12",
            "Torture something enough, and you just might force a reaction.",
            "SentinelDroneLocalChargeUnique2", "SentinelDroneUpgradeToRareChanceUnique1"),
        Unique("The Ancient Angler", "Metadata/Items/Sentinel/SentinelC4", 58, "UniqueSentinel6",
            "Under clouds of black beset by crimson lightning, we sailed stormy seas of poison and disease. Only one light shone in that darkness; only one Flame to keep hope alive.",
            "SentinelDroneCleanseFishUnique1", "SentinelDronePurifyWaterUnique1"),
        Boss("The Angel of Vengeance", 1, "UniqueSentinel3_",
            "She stands grim, wreathed in flame, awaiting the crusader's call."),
        Boss("The Narcissist", 2, "UniqueSentinel3b",
            "Knowing the human body to harbour infinite potential,\nshe endowed her subjects with the most potent forces at her disposal,\nstriving invariably for improvement."),
        Boss("The Epiphany", 3, "UniqueSentinel3c",
            "Some artists wait a lifetime for inspiration. He waited for five."),
        Boss("The Depraved", 4, "UniqueSentinel3d",
            "Even after she harvested their tongues, they were still able to scream."),
        Boss("The Twisted Trinity", 5, "UniqueSentinel3e",
            "This grotesque conglomerate is truly an abomination to behold.\nYou feel a strange sense of déjà vu when you gaze upon its hideous visage..."),
        Boss("The Raging Inferno", 6, "UniqueSentinel3f",
            "A fiery horror from a distant plane of existence,\nit feasts upon the charred corpses subsumed by lava pits.\nDon't fall in..."),
        Boss("The Unbridled Tempest", 7, "UniqueSentinel3g", "Lightning always strikes twice."),
        Boss("Insomnia", 8, "UniqueSentinel3h_",
            "He feeds on the nightmares of the Atlas' denizens.\nIf you fall asleep in the Atlas, he'll be waiting..."),
    ];

    /// <summary>Adds the uniques to the catalogue until the mod unloads, out of the general drop pool.</summary>
    internal static void Register(string owner, IModuleContext module)
    {
        foreach (var entry in All)
            module.Lifetime.Own(UniqueCatalog.RegisterOverlay(owner, entry.Definition, dropWeight: 0, ruthlessDropWeight: 0));
    }

    /// <summary>A unique Sentinel that drops in an area of this level, with full charge, or null when none does.</summary>
    internal static Item? Roll(Player player, int level, Random rng)
    {
        var candidates = All.Where(e => e.Level <= level).ToArray();
        if (candidates.Length == 0) return null;
        var definition = candidates[rng.Next(candidates.Length)].Definition with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
        return Create(player, definition, rng);
    }

    /// <summary>The unique's item with full charge, unidentified as Sentinels drop.</summary>
    internal static Item? Create(Player player, UniqueCatalog.Definition definition, Random rng)
    {
        if (UniquesFor(player).Create(definition, rng) is not { } item) return null;
        var catalog = ItemsFor(player);
        if (SentinelItems.DroneOf(catalog, item) is not { } drone) return null;
        int max = SentinelItems.MaxCharges(item, catalog.Mods, drone);
        return SentinelItems.WithCharges(item, max, max) with { Identified = false };
    }
}
