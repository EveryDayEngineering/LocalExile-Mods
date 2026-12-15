using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: loot. Starting chest, boss Depth chest, champion and act chests, milestone unique, supports.
public sealed partial class EndlessStrandMod
{
    // Act 1 quest gem rewards per class (QuestRewards; class index = Characters row: Marauder, Witch, Scion, Ranger, Duelist, Shadow, Templar).
    // a1q1 drops in the starting chest; the others come from the boss chest when Depth first reaches 2, 4 and 6.
    static readonly Dictionary<string, string[][]> QuestGems = new()
    {
        ["a1q1"] = [["SkillGemGroundSlam", "SkillGemMoltenStrike", "SkillGemShieldCrush"], ["SkillGemBlight", "SkillGemFreezingPulse", "SkillGemKineticBolt", "SkillGemLightningTendrils", "SkillGemMagmaOrb", "SkillGemRaiseZombie"], ["SkillGemLightningTendrils", "SkillGemMoltenStrike", "SkillGemSplitArrow", "SkillGemSplittingSteel"], ["SkillGemFrostBlades", "SkillGemIceShot", "SkillGemPoisonArrow", "SkillGemShrapnelShot", "SkillGemSplitArrow"], ["SkillGemCleave", "SkillGemMoltenStrike", "SkillGemPerforate", "SkillGemShrapnelShot", "SkillGemSplittingSteel"], ["SkillGemBlight", "SkillGemCobraLash", "SkillGemEtherealKnives", "SkillGemFreezingPulse", "SkillGemShrapnelTrap", "SkillGemStormblastMine"], ["SkillGemFrostBolt", "SkillGemGlacialHammer", "SkillGemLightningTendrils", "SkillGemMagmaOrb", "SkillGemMoltenStrike", "SkillGemSanctify", "SkillGemSmite"]],
        ["a1q2"] = [["SkillGemEnduringCry", "SkillGemIntimidatingCry", "SkillGemLeapSlam", "SkillGemVitality"], ["SkillGemClarity", "SkillGemCorpseWarp", "SkillGemFlameDash", "SkillGemLightningWarp", "SkillGemSummonSkeletons", "SkillGemWither"], ["SkillGemBlinkArrow", "SkillGemClarity", "SkillGemFlameDash", "SkillGemLeapSlam", "SkillGemPrecision", "SkillGemVitality", "SkillGemWitheringStep"], ["SkillGemBlinkArrow", "SkillGemMirrorArrow", "SkillGemPrecision", "SkillGemSmokeMine", "SkillGemWhirlingBlades"], ["SkillGemBlinkArrow", "SkillGemEnduringCry", "SkillGemIntimidatingCry", "SkillGemLeapSlam", "SkillGemPrecision", "SkillGemVitality", "SkillGemWhirlingBlades"], ["SkillGemBoneLance", "SkillGemClarity", "SkillGemFlameDash", "SkillGemIceSiphonTrap", "SkillGemPrecision", "SkillGemSmokeMine", "SkillGemWhirlingBlades", "SkillGemWitheringStep"], ["SkillGemClarity", "SkillGemFlameDash", "SkillGemLeapSlam", "SkillGemVitality"]],
        ["a1q3"] = [["SkillGemChainHook", "SkillGemEarthshatter", "SkillGemInfernalBlow", "SkillGemStaticStrike", "SkillGemSunder", "SkillGemSweep", "SkillGemVolcanicFissure"], ["SkillGemArc", "SkillGemArcticBreath", "SkillGemBlazingSalvo", "SkillGemEssenceDrain", "SkillGemFireBeam", "SkillGemFleshOffering", "SkillGemIceNova", "SkillGemManabond", "SkillGemVolatileDead"], ["SkillGemBladeVortex", "SkillGemExsanguinate", "SkillGemFireBeam", "SkillGemIceNova", "SkillGemRainOfArrows", "SkillGemSpectralHelix", "SkillGemStaticStrike", "SkillGemStormBurst"], ["SkillGemElementalHit", "SkillGemLightningArrow", "SkillGemLightningStrike", "SkillGemPoisonousConcoction", "SkillGemRainOfArrows", "SkillGemReave", "SkillGemSiegeBallista", "SkillGemToxicRain"], ["SkillGemEarthshatter", "SkillGemLacerate", "SkillGemRainOfArrows", "SkillGemShatteringSteel", "SkillGemSweep"], ["SkillGemBladeVortex", "SkillGemEssenceDrain", "SkillGemFireTrap", "SkillGemFreezeMine", "SkillGemLightningTrap", "SkillGemReave", "SkillGemVenomGyre", "SkillGemVolatileDead", "SkillGemVoltaxicBurst"], ["SkillGemAbsolution", "SkillGemBlazingSalvo", "SkillGemFireBeam", "SkillGemIceNova", "SkillGemManabond", "SkillGemSearingBond", "SkillGemStaticStrike", "SkillGemStormBrand", "SkillGemStormBurst", "SkillGemStormCall", "SkillGemWintertideBrand"]],
        ["a1q4"] = [["SkillGemDecoyTotem", "SkillGemSteelskin", "SkillGemVengeance", "SkillGemVigilantStrike"], ["SkillGemContagion", "SkillGemDetonateDead", "SkillGemFlameWall", "SkillGemFrostBomb", "SkillGemOrbOfStorms", "SkillGemSummonRagingSpirit"], ["SkillGemBearTrap", "SkillGemDecoyTotem", "SkillGemFrostBomb", "SkillGemVigilantStrike"], ["SkillGemBearTrap", "SkillGemProjectileWeakness", "SkillGemPuncture", "SkillGemShrapnelBallista"], ["SkillGemBloodAndSand", "SkillGemDecoyTotem", "SkillGemProjectileWeakness", "SkillGemPuncture", "SkillGemVengeance", "SkillGemVigilantStrike", "SkillGemWarBanner"], ["SkillGemBearTrap", "SkillGemContagion", "SkillGemDetonateDead", "SkillGemOrbOfStorms"], ["SkillGemFlameTotem", "SkillGemFlameWall", "SkillGemFrostBomb", "SkillGemSummonRelic", "SkillGemVigilantStrike"]],
    };

    static readonly (int Depth, string Quest)[] GemMilestones = [(2, "a1q2"), (4, "a1q3"), (6, "a1q4")];

    // Descent: Champions uniques (client Mods *UniqueDescent*): level 1 bases, 3 linked white sockets as in the race.
    static readonly (string Name, string Base, string[] Mods, string[]? Implicits)[] DescentUniques =
    [
        ("Blood of Summer", "Weapons/OneHandWeapons/OneHandSwords/OneHandSword1", ["LocalAddedPhysicalDamageUniqueDescentOneHandSword1", "AreaOfEffectUniqueDescentOneHandSword1", "SocketedGemsGetIncreasedAreaOfEffectUniqueDescentOneHandSword1", "AreaDamageUniqueDescentOneHandSword1", "MovementVelocityPerFrenzyChargeUniqueDescentOneHandSword1_", "MaximumFrenzyChargesUniqueDescentOneHandSword1", "FrenzyChargeOnKillChanceUniqueDescentOneHandSword1"], null),
        ("Rust of Winter", "Weapons/OneHandWeapons/OneHandAxes/OneHandAxe1", ["LocalAddedPhysicalDamageUniqueDescentOneHandAxe1", "LocalAddedColdDamageUniqueDescentOneHandAxe1", "ChanceToAvoidChillUniqueDescentOneHandAxe1", "PhysicalDamageCanChillUniqueDescentOneHandAxe1"], null),
        ("Ashes of the Sun", "Weapons/OneHandWeapons/OneHandMaces/OneHandMace1", ["LocalAddedFireDamageUniqueDescentOneHandMace1", "LocalIncreasedAttackSpeedUniqueDescentOneHandMace1", "BurnDamageUniqueDescentOneHandMace1", "ChanceToIgniteUniqueDescentOneHandMace1", "BurnDurationUniqueDescentOneHandMace1"], null),
        ("Fragment of Eternity", "Weapons/OneHandWeapons/Daggers/Dagger1", ["LocalAddedPhysicalDamageUniqueDescentDagger1", "LocalIncreasedAttackSpeedUniqueDescentDagger1", "CriticalMultiplierUniqueDescentDagger1", "LocalCriticalStrikeChanceUniqueDescentDagger1", "PowerChargeOnKillChanceUniqueDescentDagger1"], null),
        ("Splinter of the Moon", "Weapons/OneHandWeapons/Wands/Wand1", ["SpellDamageUniqueDescentWand1", "IncreasedCastSpeedUniqueDescentWand1", "ChanceToFreezeShockIgniteUniqueDescentWand1", "AddedManaRegenerationUniqueDescentWand1"], null),
        ("Vestige of Divinity", "Weapons/TwoHandWeapons/Staves/Staff1", ["BlockPercentUniqueDescentStaff1", "LocalIncreasedPhysicalDamagePercentUniqueDescentStaff1", "LocalAddedPhysicalDamageUniqueDescentStaff1", "AreaOfEffectUniqueDescentStaff1", "LocalIncreasedMeleeWeaponRangeUniqueDescentStaff1", "ReflectDamageToAttackersOnBlockUniqueDescentStaff1"], null),
        ("Thunder of the Dawn", "Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword1", ["LocalAddedLightningDamageUniqueDescentTwoHandSword1_", "LightningResistUniqueDescentTwoHandSword1", "CullingStrikeUniqueDescentTwoHandSword1", "ChanceToShockUniqueDescentTwoHandSword1", "ShockNearbyEnemyOnShockedKillUniqueDescentTwoHandSword1_", "PhysicalDamageTakenAsLightningDescentTwoHandSword1"], null),
        ("Relic of the Cycle", "Weapons/TwoHandWeapons/Bows/Bow1", ["LocalIncreasedPhysicalDamagePercentUniqueDescentBow1", "LocalIncreasedAttackSpeedUniqueDescentBow1", "IncreasedAccuracyUniqueDescentBow1", "ReturningProjectilesUniqueDescentBow1"], null),
        ("Remnant of Empires", "Armours/Shields/ShieldStr1", ["IncreasedLifeUniqueDescentShield1", "AdditionalBlockChanceUniqueDescentShield1_", "SpellBlockUniqueDescentShieldStr1", "ChanceToGainEnduranceChargeOnBlockUniqueDescentShield1", "ReflectDamageToAttackersOnBlockUniqueDescentShield1", "ElementalResistancePerEnduranceChargeDescentShield1"], null),
        ("Chains of Time", "Belts/Belt1", ["BeltReducedFlaskDurationUniqueDescentBelt1", "BeltFlaskLifeRecoveryUniqueDescentBelt1", "BeltFlaskManaRecoveryUniqueDescentBelt1", "ElementalDamageUniqueDescentBelt1"], null),
        ("Tear of Entropy", "Armours/Helmets/HelmetStr1", ["IncreasedLifeUniqueDescentHelmet1", "AttackSpeedOnFullLifeUniqueDescentHelmet1", "IncreasedAttackSpeedWhenOnLowLifeUniqueDescentHelmet1", "CastSpeedOnFullLifeUniqueDescentHelmet1", "CastSpeedOnLowLifeUniqueDescentHelmet1"], null),
        ("Scar of Fate", "Weapons/OneHandWeapons/Claws/Claw1", ["LocalAddedPhysicalDamageUniqueDescentClaw1", "IncreasedPhysicalDamagePercentUniqueDescentClaw1", "LifeGainPerTargetUniqueDescentClaw1", "SocketedGemsHaveReducedManaCostUniqueDescentClaw1", "LifeGainedOnSpellHitUniqueDescentClaw1", "HatredSkillUniqueDescentClaw1"], null),
        ("Slivers of Providence", "Quivers/Quiver1", ["AllResistancesDescentUniqueQuiver1", "ChanceToFreezeShockIgniteDescentUniqueQuiver1", "WeaponPhysicalDamageAddedAsRandomElementDescentUniqueQuiver1", "ElementalStatusAilmentDurationDescentUniqueQuiver1"], ["AddedPhysicalDamageImplicitQuiverDescent"]),
    ];

    // Dec 12 (design): the Descent uniques were sized for a level-1 race; buffed to carry the first ~5 Depths.
    // Every weapon +1 socketed gem levels, flat damage about doubled, armour pieces get life/res. Values ride on Ranges.
    const string DescentGemLevel = "LocalIncreaseSocketedGemLevelUnique__4";
    static UniqueCatalog.RollRange DescentRange(string mod, int stat, int v) => new(mod, stat, v, v);
    static readonly Dictionary<string, (string[] Add, UniqueCatalog.RollRange[] Ranges)> DescentBuffs = new()
    {
        ["Blood of Summer"] = ([DescentGemLevel], [DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandSword1", 0, 4), DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandSword1", 1, 10)]),
        ["Rust of Winter"] = ([DescentGemLevel], [DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandAxe1", 0, 4), DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandAxe1", 1, 7), DescentRange("LocalAddedColdDamageUniqueDescentOneHandAxe1", 0, 4), DescentRange("LocalAddedColdDamageUniqueDescentOneHandAxe1", 1, 7)]),
        ["Ashes of the Sun"] = ([DescentGemLevel], [DescentRange("LocalAddedFireDamageUniqueDescentOneHandMace1", 0, 5), DescentRange("LocalAddedFireDamageUniqueDescentOneHandMace1", 1, 11)]),
        ["Fragment of Eternity"] = ([DescentGemLevel], [DescentRange("LocalAddedPhysicalDamageUniqueDescentDagger1", 0, 3), DescentRange("LocalAddedPhysicalDamageUniqueDescentDagger1", 1, 7)]),
        ["Splinter of the Moon"] = ([DescentGemLevel], [DescentRange("SpellDamageUniqueDescentWand1", 0, 30), DescentRange("IncreasedCastSpeedUniqueDescentWand1", 0, 15)]),
        ["Vestige of Divinity"] = ([DescentGemLevel], [DescentRange("LocalAddedPhysicalDamageUniqueDescentStaff1", 0, 5), DescentRange("LocalAddedPhysicalDamageUniqueDescentStaff1", 1, 9)]),
        ["Thunder of the Dawn"] = ([DescentGemLevel], [DescentRange("LocalAddedLightningDamageUniqueDescentTwoHandSword1_", 0, 2), DescentRange("LocalAddedLightningDamageUniqueDescentTwoHandSword1_", 1, 16)]),
        ["Relic of the Cycle"] = ([DescentGemLevel, "LocalAddedPhysicalDamageUniqueDescentOneHandSword1"], [DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandSword1", 0, 2), DescentRange("LocalAddedPhysicalDamageUniqueDescentOneHandSword1", 1, 5)]),
        ["Scar of Fate"] = ([DescentGemLevel], [DescentRange("LocalAddedPhysicalDamageUniqueDescentClaw1", 0, 4), DescentRange("LocalAddedPhysicalDamageUniqueDescentClaw1", 1, 9)]),
        ["Tear of Entropy"] = ([], [DescentRange("IncreasedLifeUniqueDescentHelmet1", 0, 30)]),
        ["Remnant of Empires"] = ([], [DescentRange("IncreasedLifeUniqueDescentShield1", 0, 30)]),
        ["Chains of Time"] = (["IncreasedLifeUniqueRing1"], [DescentRange("IncreasedLifeUniqueRing1", 0, 20)]),
        ["Slivers of Providence"] = ([], [DescentRange("AllResistancesDescentUniqueQuiver1", 0, 15)]),
    };

    // The 3 in each class's starting chest; the other 10 drop one per boss chest at Depth 3, 6, 9 ... (new heights).
    static readonly string[][] ClassUniques =
    [
        ["Ashes of the Sun", "Remnant of Empires", "Tear of Entropy"],          // Marauder
        ["Splinter of the Moon", "Tear of Entropy", "Chains of Time"],          // Witch
        ["Rust of Winter", "Blood of Summer", "Chains of Time"],                // Scion
        ["Relic of the Cycle", "Slivers of Providence", "Chains of Time"],      // Ranger
        ["Blood of Summer", "Thunder of the Dawn", "Chains of Time"],           // Duelist
        ["Fragment of Eternity", "Scar of Fate", "Chains of Time"],             // Shadow
        ["Vestige of Divinity", "Ashes of the Sun", "Tear of Entropy"],         // Templar
    ];

    static readonly string[] StartFlasks = ["Flasks/FlaskLife1", "Flasks/FlaskLife1", "Flasks/FlaskMana1", "Flasks/FlaskMana1"];

    const int UniqueEvery = 3, MilestoneUniqueLevels = 15;   // milestone unique: rolled 15 levels above the zone (cap 86)

    // Interim supports (until the pick window, Phase 7): every 2nd new Depth, 3 supports the class's Act 1-4 gem vendors sell,
    // whose level 1 requirement the character meets (as Lilly's stock), none given twice.
    const int SupportEvery = 2, SupportsPerMilestone = 3;

    static readonly string[] SupportVendors = ["Nessa", "Yeena", "Clarissa", "Petarus and Vanja"];

    const int ChestDistance = 45;   // cells between the arrival portal and the starting chest's centre

    static int ClassIndex(Player player) => player.Character.ClassRow is int c && c >= 0 && c < ClassUniques.Length ? c : 2;   // Scion fallback

    // Milestone items from the boss chest: a Descent unique every 3rd new Depth, the class's next quest gems at 2/4/6.
    async Task BossRewards(Player player, Progress p, bool newHeight)
    {
        try
        {
            if (!newHeight) return;
            var items = new List<(string Kind, string Id)>();
            // New heights 3, 6, 9...: a random unique from a higher tier than the zone usually drops (the server's own pool rolled
            // MilestoneUniqueLevels above the zone). The Descent uniques now only come in the starting chest.
            Item? rolled = null;
            if (p.Depth % UniqueEvery == 0 && Random.Shared.NextDouble() < MilestoneUniqueChance + TreeValue(CharacterKey(player), "collector") / 100.0   // Collector (Tree)
                && Game.DropsFor(player).UniqueDrop(Math.Min(AreaLevel(player) + MilestoneUniqueLevels, 86), Random.Shared, out string high) is { } hd)
            { rolled = hd.Item; items.Add(("rolled", high)); }
            // Supports and later quest gems no longer drop here: they come from hideout Lilly's quest reward window (next step).
            if (items.Count == 0) return;
            Save();
            await Task.Delay(600, _stopping);
            var (cx, cy) = Program.PlayerOf(player).Position;
            int k = 0;
            foreach (var (kind, itemId) in items)
            {
                double angle = k * 2.39996, r = 4 + 2.5 * Math.Sqrt(k++);
                (int X, int Y) at = (cx + (int)Math.Round(Math.Cos(angle) * r), cy + (int)Math.Round(Math.Sin(angle) * r));
                if (kind == "rolled" && rolled is not null) await DropItem(player, rolled, itemId, at);
                else if (kind == "unique") await DropUnique(player, itemId, at); else await Drop(player, itemId, 0, at);
            }
            _mod.Log($"endlessstrand {Name(player)}: boss chest milestone items: {string.Join(", ", items.Select(i => i.Id.Split('/')[^1]))}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: boss rewards failed: {e.GetBaseException().Message}"); }
    }

    List<string> PickSupports(Player player, Progress p)
    {
        if (Game.ItemsFor(player) is not ItemCatalog items || VendorCatalog.Default is not { } vendors) return [];
        int cls = ClassIndex(player), level = player.Pools.Level;
        var pool = SupportVendors.SelectMany(vendors.Gems).Where(r => r.Class == cls).Select(r => r.Base).Distinct()
            .Where(id => !id.Contains("Royale") && !id.Contains("Playtest"))   // Royale/playtest copies have their own requirements
            .Where(id => !p.Supports.Contains(id) && items.Find(id) is { Supported: true } t && t.Id == id
                && items.Gem(t) is { IsSupport: true, Variants.Count: > 0 } gem
                && Game.SkillsFor(player).PlayerLevelReq(gem.Variant(0).Effect, 1) <= level)   // the gem's real level 1 requirement
            .ToList();
        var picked = pool.OrderBy(_ => Random.Shared.Next()).Take(SupportsPerMilestone).ToList();
        foreach (var id in picked) p.Supports.Add(id);
        return picked;
    }

    async Task<bool> DropUnique(Player player, string name, (int X, int Y) at)
    {
        if (Game.UniquesFor(player).Create(name, Random.Shared) is not { } item) { _mod.Log($"endlessstrand: unique {name} could not be made"); return false; }
        item = item with { Sockets = [new(SocketColour.White), new(SocketColour.White), new(SocketColour.White)], Links = [(byte)3] };
        return await DropItem(player, item, name, at);
    }

    // The starting chest: the class's first-quest gems, its 3 Descent uniques and 4 flasks, in a spiral away from the arrival portal.
    async Task StartingChest(Player player)
    {
        try
        {
            await Task.Delay(800, _stopping);   // let the area finish entering
            // Burst away from the arrival portal (it stands where the player arrives), so loot clicks never hit it.
            var (px, py) = Program.PlayerOf(player).Position;
            var (cx, cy) = (px, py);
            for (int a = 0; a < 16; a++)
            {
                double angle = a * Math.PI / 8;
                (int X, int Y) spot = (px + (int)Math.Round(Math.Cos(angle) * ChestDistance), py + (int)Math.Round(Math.Sin(angle) * ChestDistance));
                if (player.Layout.Walkable is not { } walks || walks(spot.X, spot.Y)) { (cx, cy) = spot; break; }
            }
            int cls = ClassIndex(player);
            var p = Of(player);
            foreach (var u in ClassUniques[cls]) p.Uniques.Add(u);
            Save();
            var drops = QuestGems["a1q1"][cls].Select(g => ("gem", "Metadata/Items/Gems/" + g))
                .Concat(ClassUniques[cls].Select(u => ("unique", u)))
                .Concat(StartFlasks.Select(f => ("item", "Metadata/Items/" + f))).ToList();
            int k = 0, dropped = 0;
            foreach (var (kind, item) in drops)
            {
                if (player.Closed || player.LeavingArea) break;
                double angle = k * 2.39996, r = 3 + 2.5 * Math.Sqrt(k);
                k++;
                (int X, int Y) at = (cx + (int)Math.Round(Math.Cos(angle) * r), cy + (int)Math.Round(Math.Sin(angle) * r));
                if (kind == "unique" ? await DropUnique(player, item, at) : await Drop(player, item, 0, at)) dropped++;
                await Task.Delay(60, _stopping);
            }
            _mod.Log($"endlessstrand {Name(player)}: starting chest dropped {dropped}/{drops.Count}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: starting chest failed: {e.GetBaseException().Message}"); }
    }


    // Drops one item as the Game module's DropGroundItem does, with linked sockets (as the Wager's DropStack).

    async Task<bool> Drop(Player player, string itemId, int sockets, (int X, int Y) at)
    {
        if (Game.ItemsFor(player) is not ItemCatalog items || items.Find(itemId) is not { Supported: true } type || type.Id != itemId)
        {
            _mod.Log($"endlessstrand: {itemId} is not in the item data");
            return false;
        }
        SocketColour[] colours = [SocketColour.Red, SocketColour.Green, SocketColour.Blue];
        var item = sockets > 0
            ? ItemCatalog.Create(type, [.. Enumerable.Range(0, sockets).Select(i => new ItemSocket(colours[i % 3]))], [(byte)sockets])
            : ItemCatalog.Create(type);
        return await DropItem(player, item, type.Name, at);
    }

    async Task<bool> DropItem(Player player, Item item, string label, (int X, int Y) at)
    {
        var (x, y) = player.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? player.Layout.Near(at) : at;
        var ground = new WorldItemObject(x, y, item);
        uint id = player.Instance.Ground.Add(ground, player, shared: false);
        byte[] bytes = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true));
        return await Game.SendWorldCreate(player, id, () => bytes, $"0x02bb {label} 0x{id:x} from Endless Strand at ({x}, {y})",
            wake: true, awaitBirth: false);
    }

    // Phase 8 loot curve. Strand Tier = 1 + Depth/5 (T1..T16), like map tiers. The boss pile grows by additive % (as map
    // quantity does), currency rolls get better by tier, and one chase roll whose chance grows with tier and the run's juice
    // (Strand mods, Fortune/Bounty, curses held). Juice no longer grows the boss pile (Rogue skips bosses).
    const int TierDepth = 5, MaxTier = 16;
    const int BossQuantityBasePct = 25, BossQuantityPerDepthPct = 3, BossQuantityCapPct = 200;
    const int BossRarityBasePct = 20, BossRarityPerDepthPct = 3, BossRarityCapPct = 200;
    const int FortBonusPct = 50;   // act chest / first fort boss on a Champion Strand, on top of the boss %
    const int ChampQuantityPct = 100, ChampRarityPct = 50;
    const double ChampChaosChance = 0.4, MilestoneUniqueChance = 0.35, CurrencyBetterPerTier = 0.15;
    const int CurrencyRollsBase = 2, CurrencyRollsTierStep = 3;   // rolls = 2 + tier/3 (T1 2, T16 7)
    const double ChaseBasePct = 3, ChasePerTierPct = 1.5, ChaseCapPct = 40, JuicePerCurse = 2, JuiceDivisor = 400;   // Dec 8: chase hit its cap by Depth ~50
    const int ChaseUniqueLevels = 10;

    // Killstreak's currency weights; Tier = the Strand Tier it starts at. Weight x (1 + 0.15 x tiers past it) for Tier > 1.
    static readonly (string Item, double Weight, int Tier)[] BossCurrency =
    [
        ("Orb of Transmutation", 200, 1), ("Orb of Augmentation", 150, 1), ("Orb of Alteration", 150, 1), ("Chromatic Orb", 120, 1),
        ("Jeweller's Orb", 100, 1), ("Orb of Chance", 80, 1), ("Orb of Alchemy", 80, 1), ("Cartographer's Chisel", 80, 1),
        ("Orb of Fusing", 60, 3), ("Orb of Scouring", 50, 3), ("Blessed Orb", 50, 3), ("Chaos Orb", 50, 3),
        ("Regal Orb", 30, 5), ("Vaal Orb", 30, 5), ("Glassblower's Bauble", 25, 5), ("Orb of Regret", 20, 5),
        ("Stacked Deck", 15, 7), ("Gemcutter's Prism", 12, 7),
    ];

    // The chase table ("unique" = the server's pool rolled ChaseUniqueLevels above the boss, cap 86).
    static readonly (string Item, int Count, double Weight)[] ChaseTable =
        [("Exalted Orb", 1, 30), ("Divine Orb", 1, 20), ("Orb of Annulment", 1, 25), ("Stacked Deck", 3, 25), ("unique", 0, 30)];

    static int StrandTier(int depth) => Math.Min(1 + depth / TierDepth, MaxTier);

    static T WeightedPick<T>(IReadOnlyList<T> xs, Func<T, double> weight)
    {
        double roll = Random.Shared.NextDouble() * xs.Sum(weight);
        foreach (var x in xs) if ((roll -= weight(x)) < 0) return x;
        return xs[^1];
    }

    // Option B (design, Dec 8): only the first Strand boss killed in an instance gets the full Depth pile; every later boss
    // there (the map's own bosses after the early boss cleared it, a Champion fort's second boss) gets a smaller one:
    // ExtraPilePct of the quantity/rarity %, ExtraPileRollsPct of the currency rolls, no fixed Trans/Alt/Aug, no chase.
    const int ExtraPilePct = 50, ExtraPileRollsPct = 50;
    readonly HashSet<ulong> _bossPiled = [];   // instances that already gave their full pile (memory: a reload mid-Strand forgets)

    void BossLoot(DropRoll drops, int depth, int bonusPct)
    {
        var player = drops.Player;
        bool extra;
        lock (_bossPiled) extra = !_bossPiled.Add(player.InstanceNumber);
        int tier = StrandTier(depth), stacks = StackRolls(CharacterKey(player), depth).Count;
        // Undo the Strand mods' map quantity/rarity on the boss (core applies area IIQ linearly): they feed the chase instead.
        drops.Quantity /= 1 + StackQuantity * stacks / 100.0;
        drops.Rarity /= 1 + StackRarity * stacks / 100.0;
        int qtyPct = Math.Min(BossQuantityBasePct + BossQuantityPerDepthPct * depth + TreeValue(CharacterKey(player), "tidal"), BossQuantityCapPct) + bonusPct;   // Tidal Hoard (Tree)
        int rarPct = Math.Min(BossRarityBasePct + BossRarityPerDepthPct * depth, BossRarityCapPct);
        if (extra) { qtyPct = qtyPct * ExtraPilePct / 100; rarPct = rarPct * ExtraPilePct / 100; }
        drops.Quantity *= 1 + qtyPct / 100.0;
        drops.Rarity *= 1 + rarPct / 100.0;
        if (!extra)
        {
            drops.Stacks.Add(("Orb of Transmutation", 2));
            drops.Stacks.Add(("Orb of Alteration", 2));
            drops.Stacks.Add(("Orb of Augmentation", 1));
        }
        var pool = BossCurrency.Where(c => c.Tier <= tier)
            .Select(c => (c.Item, W: c.Weight * (c.Tier > 1 ? 1 + CurrencyBetterPerTier * (tier - c.Tier) : 1))).ToList();
        var got = new List<string>();
        int rolls = CurrencyRollsBase + tier / CurrencyRollsTierStep + TreeValue(CharacterKey(player), "prospector");   // Prospector (Tree)
        if (extra) rolls = Math.Max(1, rolls * ExtraPileRollsPct / 100);
        for (int i = 0, n = rolls; i < n; i++)
        {
            string c = WeightedPick(pool, x => x.W).Item;
            drops.Stacks.Add((c, 1));
            got.Add(c);
        }
        int curses; var rg = Of(player).Rogue; lock (rg) curses = rg.Picks.Sum(p => p.Curse2 is null ? 1 : 2);   // Greed = two curses (v0.2)
        double juice = (StackQuantity + StackRarity) * stacks + Math.Max(0, RogueTotal(player, "rarity"))
            + Math.Max(0, RogueTotal(player, "quantity"))
            + RogueTotal(player, "greed_rarity") + RogueTotal(player, "greed_quantity") + JuicePerCurse * curses + PactJuice(player);   // Pacts
        int glint = TreeValue(CharacterKey(player), "glint");   // Glint (Tree): chance and cap
        double chance = Math.Min((ChaseBasePct + ChasePerTierPct * tier) * (1 + juice / JuiceDivisor) + glint, ChaseCapPct + glint)
            + BoostHere(player, "jackpot");   // Forge Jackpot: past the cap
        string chase = extra ? "none (extra boss)" : Random.Shared.NextDouble() * 100 < chance ? ChaseDrop(drops) : "none";
        if (!extra && depth > 0 && depth % 10 == 0 && TreeRank(CharacterKey(player), "deepcurrent") > 0)   // Deep Current (Tree): a second chase roll
            chase += "; deep current " + (Random.Shared.NextDouble() * 100 < chance ? ChaseDrop(drops) : "none");
        _mod.Log($"endlessstrand {Name(player)}: loot curve{(extra ? " (extra boss, smaller pile)" : "")} depth {depth} T{tier} from {drops.Monster.Name}: quantity +{qtyPct}%, rarity +{rarPct}%, currency "
            + string.Join(", ", got.GroupBy(g => g).Select(g => $"{g.Key} x{g.Count()}")) + $"; chase {chance:0.#}% (juice {juice:0}) -> {chase}");
    }

    string ChaseDrop(DropRoll drops)
    {
        var (item, count, _) = WeightedPick(ChaseTable, c => c.Weight);
        if (item == "unique")
        {
            if (Game.DropsFor(drops.Player).UniqueDrop(Math.Min(drops.Monster.Level + ChaseUniqueLevels, 86), Random.Shared, out string name) is { } u)
            { drops.Made.Add(u.Item); return "unique " + name; }
            (item, count) = ("Exalted Orb", 1);
        }
        drops.Stacks.Add((item, count));
        return count > 1 ? $"{item} x{count}" : item;
    }

    void HookLoot(string id)
    {
        // The boss chest: the boss's own drop roll grows with Depth (more items, better rarity) plus a currency burst.
        GameEvents.Drops.Add(id, drops =>
        {
            if (!IsStrand(drops.Player)) return;
            var act = BossStrandHere(drops.Player);
            bool actKill = act is not null && InFamily(act, drops.Monster.VarietyId);
            if (ChampionHere(drops.Player) is { } champ)
            {
                if (IsChampion(drops.Player, drops.Monster))
                {
                    // A champion: a small burst of its own (the rare's normal drop roll does the rest).
                    int lv = drops.Monster.Level;
                    drops.Quantity *= 1 + ChampQuantityPct / 100.0;
                    drops.Rarity *= 1 + ChampRarityPct / 100.0;
                    drops.Stacks.Add(("Orb of Alchemy", 1 + lv / 30));
                    if (lv >= 33 && Random.Shared.NextDouble() < ChampChaosChance) drops.Stacks.Add(("Chaos Orb", 1));
                    _mod.Log($"endlessstrand {Name(drops.Player)}: champion burst at level {lv}");
                    return;
                }
                if (!IsRunBoss(drops.Player, drops.Monster)) return;
                // The fort has two bosses: only the first one killed gets the x1.5 chest and unique (both keep the Depth chest).
                bool first;
                lock (_actChested) first = !_actChested.Contains(drops.Player.InstanceNumber);
                if (first)
                {
                    lock (_actChested) _actChested.Add(drops.Player.InstanceNumber);
                    act = champ;
                    actKill = true;
                }
                else act = null;
            }
            else if (!actKill && (act is not null || !IsRunBoss(drops.Player, drops.Monster))) return;
            // The Strand's own Depth: the clear (Loop's ClearRun) already raised Depth when this instance is cleared, so it is
            // Depth then; before the clear (a minion kill clears 1.5 s later) it is Depth + 1. Was always Depth + 1 (one too high).
            var pd = Of(drops.Player);
            int depth = pd.ClearedInstance == drops.Player.InstanceNumber ? pd.Depth : pd.Depth + 1, bonusPct = 0;
            if (actKill)
            {
                // Act boss chest: the Depth chest x1.5, a guaranteed unique (the server's own level-weighted pool) and a burst.
                bonusPct += FortBonusPct;
                int tier = act!.Act == 0 ? 10 : Math.Min(act.Act, 10);   // a repeat champion (0) chests like act 10
                drops.Stacks.Add(("Orb of Alchemy", 1 + tier / 2));
                if (tier >= 3) drops.Stacks.Add(("Chaos Orb", tier / 3));
                if (tier >= 5) drops.Stacks.Add(("Regal Orb", 1));
                if (act.Fragment is { } frag) drops.Stacks.Add((frag, 1));
                string unique = "";
                if (act.Uniques is { Length: > 0 } own)
                {
                    // Pinnacle: one of its own uniques (encounter-only rows: never in the normal pool).
                    string name = own[Random.Shared.Next(own.Length)];
                    if (Game.UniquesFor(drops.Player).Create(name, Random.Shared) is { } item) { drops.Made.Add(item); unique = name; }
                    else _mod.Log($"endlessstrand: unique {name} could not be made");
                }
                else if ((act.Act > 0 || Random.Shared.NextDouble() < RepeatUniqueChance)
                    && Game.DropsFor(drops.Player).UniqueDrop(drops.Monster.Level, Random.Shared, out unique) is { } u) drops.Made.Add(u.Item);
                _mod.Log($"endlessstrand {Name(drops.Player)}: act {act.Act}{(act.Fragment is null ? "" : $" +{act.Fragment}")} chest from {drops.Monster.Name}: +{FortBonusPct}% quantity, unique {(unique.Length > 0 ? unique : "none")}");
            }
            BossLoot(drops, depth, bonusPct);
        });
    }
}
