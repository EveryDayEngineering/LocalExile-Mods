using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: Boss Strands (Phase 6, on hold: BossStrandsEnabled = false until core bosses act like live).
public sealed partial class EndlessStrandMod
{
    // Phase 6, Boss Strands: each act's boss once per character, on the first Strand at or above its zone level (lowest
    // pending first). It blocks: a re-roll or a lost run keeps it. GGG's Gauntlet varieties (act bosses made for any map: boss
    // bar, no arena script; the generic boss kit plays their skills) replace the fort's boss through the instance's boss
    // list; the run clears when none of the family is left alive (second forms, Lunaris and Solaris).
    sealed record ActBoss(int Act, int Level, string Title, string[] Spawn, string[] Family, string? Flag = null,
        bool Skippable = false, string[]? Uniques = null, string? Fragment = null) { public bool Endgame => Act > 10; }

    static readonly ActBoss[] ActBosses =
    [
        new(1, 13, "Merveil, the Twisted", ["Metadata/Monsters/Seawitch/BossMerveil2Gauntlet"], ["BossMerveil2Gauntlet", "BossMerveilGauntlet"]),
        new(2, 23, "the Vaal Oversoul", ["Metadata/Monsters/IncaShadowBoss/BossIncaShadowGauntlet__"], ["BossIncaShadowGauntlet"]),
        new(3, 33, "Dominus", ["Metadata/Monsters/Pope/PopeGauntlet"], ["PopeGauntlet", "DominusdemonGAUNTLET"]),
        new(4, 40, "Malachai", ["Metadata/Monsters/Malachai/MalachaiBossGauntlet"], ["MalachaiBossGauntlet", "MalachaiBoss2Gauntlet"]),
        new(5, 45, "Kitava, the Insatiable", ["Metadata/Monsters/KitavaBoss/Kitava1Gauntlet"], ["Kitava1Gauntlet", "Kitava2Gauntlet"], "a5q6-CompletedBoss"),
        new(6, 50, "Tsoagoth, the Brine King", ["Metadata/Monsters/BrineKing/BrineKingGauntlet"], ["BrineKingGauntlet"]),
        new(7, 55, "Arakaali", ["Metadata/Monsters/VaalSpiderGod/ArakaaliGauntlet_"], ["ArakaaliGauntlet"]),
        new(8, 60, "Lunaris and Solaris", ["Metadata/Monsters/LunarisSolaris/Lunaris", "Metadata/Monsters/LunarisSolaris/Solaris"], ["LunarisSolaris/Lunaris", "LunarisSolaris/Solaris"]),
        new(9, 64, "the Depraved Trinity", ["Metadata/Monsters/UnholyTrio/UnholyTrioGauntlet"], ["UnholyTrioGauntlet"]),
        new(10, 67, "Kitava, the Insatiable", ["Metadata/Monsters/KitavaBoss/KitavaFinalGauntlet___"], ["KitavaFinalGauntlet"], "EndGameAvailable"),
        // Phase 6b, endgame ladder (ids 11+): Guardians (re-roll skips them for one Strand) drop their fragment and a unique from
        // the server's pool; pinnacles block and drop one of their own uniques. Shaper and Elder use their arena rows (the fight
        // kits key on those; the Gauntlet rows have none). After the ladder: every RepeatEvery-th Depth repeats a beaten one.
        new(11, 68, "the Guardian of the Phoenix", ["Metadata/Monsters/AtlasBosses/PhoenixBossStandaloneGauntlet"], ["PhoenixBossStandaloneGauntlet"], Skippable: true, Fragment: "Fragment of the Phoenix"),
        new(12, 69, "the Guardian of the Hydra", ["Metadata/Monsters/AtlasBosses/HydraBossStandaloneGauntlet"], ["HydraBossStandaloneGauntlet"], Skippable: true, Fragment: "Fragment of the Hydra"),
        new(13, 70, "the Guardian of the Minotaur", ["Metadata/Monsters/AtlasBosses/MinotaurBossStandaloneGauntlet"], ["MinotaurBossStandaloneGauntlet"], Skippable: true, Fragment: "Fragment of the Minotaur"),
        new(14, 71, "the Guardian of the Chimera", ["Metadata/Monsters/AtlasBosses/ChimeraBossStandaloneGauntlet"], ["ChimeraBossStandaloneGauntlet"], Skippable: true, Fragment: "Fragment of the Chimera"),
        new(15, 72, "the Enslaver", ["Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1Standalone"], ["ElderGuardian1Standalone"], Skippable: true, Fragment: "Fragment of Enslavement"),
        new(16, 73, "the Eradicator", ["Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2Standalone"], ["ElderGuardian2Standalone"], Skippable: true, Fragment: "Fragment of Eradication"),
        new(17, 74, "the Constrictor", ["Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3Standalone_"], ["ElderGuardian3Standalone"], Skippable: true, Fragment: "Fragment of Constriction"),
        new(18, 75, "the Purifier", ["Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_Standalone"], ["ElderGuardian4_Standalone"], Skippable: true, Fragment: "Fragment of Purification"),
        new(19, 76, "Atziri, Queen of the Vaal", ["Metadata/Monsters/Atziri/Atziri2Gauntlet"], ["Atziri2Gauntlet"], Uniques: ["Atziri's Disfavour", "Atziri's Acuity", "Atziri's Splendour", "The Vertex", "Atziri's Step", "Doryani's Invitation", "Atziri's Mirror"]),
        new(20, 78, "the Shaper", ["Metadata/Monsters/AtlasBosses/TheShaperBoss"], ["AtlasBosses/TheShaperBoss"], Uniques: ["Starforge", "Solstice Vigil", "Echoforge"]),
        new(21, 79, "the Elder", ["Metadata/Monsters/AtlasBosses/TheElder/TheElder"], ["TheElder/TheElder"], Uniques: ["Watcher's Eye", "Blasphemer's Grasp", "Cyclopean Coil", "Nebuloch", "Hopeshredder", "Shimmeron", "Impresence"]),
        new(22, 80, "Sirus, Awakener of Worlds", ["Metadata/Monsters/AtlasExiles/AtlasExile5Gauntlet"], ["AtlasExile5Gauntlet"], Uniques: ["Thread of Hope", "Crown of the Inward Eye", "Hands of the High Templar", "The Burden of Truth"]),
        new(23, 81, "the Maven", ["Metadata/Monsters/MavenBoss/TheMavenEnragedGauntlet"], ["TheMavenEnragedGauntlet"], Uniques: ["Legacy of Fury", "Arn's Anguish", "Doryani's Prototype", "Olesya's Delight", "Viridi's Veil"]),
        new(24, 82, "the Searing Exarch", ["Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBossGauntlet"], ["CleansingBossGauntlet"], Uniques: ["Annihilation's Approach", "Dissolution of the Flesh", "Forbidden Flame", "Crystallised Omniscience"]),
        new(25, 83, "the Eater of Worlds", ["Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossGauntlet"], ["ConsumeBossGauntlet"], Uniques: ["Ravenous Passion", "Forbidden Flesh", "Melding of the Flesh", "The Gluttonous Tide", "Ashes of the Stars", "Nimis"]),
    ];

    // On hold (Dec 7): act and endgame bosses don't act like live yet (Kitava invisible until dead). Off = the fort boss as before.
    const bool BossStrandsEnabled = false;

    const int RepeatEvery = 10, RepeatFromLevel = 68;   // after the ladder: every 10th Depth at zone 68+ repeats a beaten endgame boss

    const double ActChestFactor = 1.5;   // on top of the Depth chest

    const int ActCheckMs = 3000;         // after a family kill: time for a second form to appear before the run clears

    readonly Dictionary<string, ActBoss?> _here = new(StringComparer.Ordinal);   // the Boss Strand picked when this Strand generated

    readonly Dictionary<string, int> _skip = new(StringComparer.Ordinal);        // re-rolled Guardian: no Boss Strand at this Depth

    static bool InFamily(ActBoss b, string variety) => b.Family.Any(f => variety.Contains(f, StringComparison.Ordinal));

    // The act boss a Strand at this zone level holds: the lowest one not beaten yet whose level it reaches.
    // Lowest pending ladder boss; with none pending, every RepeatEvery-th Depth (zone 68+) repeats a beaten endgame boss, picked
    // from the Depth so it stays the same through the run. A re-rolled Guardian sits out the next Depth only.
    ActBoss? BossStrandOf(Player player, int zoneLevel)
    {
        if (!BossStrandsEnabled || InEndless(player)) return null;
        var p = Of(player);
        int next = p.Depth + 1;
        bool skipped(ActBoss b) { lock (_skip) return b.Skippable && _skip.GetValueOrDefault(CharacterKey(player)) == next; }
        if (ActBosses.FirstOrDefault(b => zoneLevel >= b.Level && !p.Acts.Contains(b.Act)) is { } ladder) return skipped(ladder) ? null : ladder;
        if (zoneLevel < RepeatFromLevel || next % RepeatEvery != 0) return null;
        var pool = ActBosses.Where(b => b.Endgame && b.Level <= zoneLevel).ToArray();
        if (pool.Length == 0) return null;
        uint h = 2166136261;
        foreach (char ch in CharacterKey(player) + "|" + next) h = (h ^ ch) * 16777619;
        var pick = pool[h % (uint)pool.Length];
        return skipped(pick) ? null : pick;
    }

    ActBoss? BossStrandHere(Player player)
    {
        if (!IsStrand(player) || InEndless(player)) return null;
        lock (_here) if (_here.TryGetValue(CharacterKey(player), out var cached)) return cached;
        return Game.MapRunOf(player) is { Area.Level: > 0 } m ? BossStrandOf(player, m.Area.Level) : null;
    }
}
