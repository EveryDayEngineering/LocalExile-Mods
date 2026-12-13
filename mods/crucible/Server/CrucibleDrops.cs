using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Crucible's own drops (3.21) on <see cref="GameEvents.Drops"/>, in the kill's loot:
/// <list type="bullet">
/// <item>Igneous Geodes from the in-map Forge's monsters, and Crystalline Geodes from its unique monsters at full charge;</item>
/// <item>the three Crucible uniques from the Forge's monsters and those of the Forge of the Titans;</item>
/// <item>the Remnant's drop modifiers in the Forge of the Titans (cards, Magmatic Ore, items with a tree, unique weapons
/// and shields, and weapons and shields found fully linked, fully socketed or corrupted with an implicit).</item>
/// </list>
/// GGG never published a rate for any of them: every constant below that is not a Remnant's own value is ours.
/// </summary>
public static class CrucibleDrops
{
    /// <summary>The module's <c>geodeDropRate</c> setting.</summary>
    public static double GeodeDropRate = 1;

    // B1, Igneous: p = B × R(rarity) × A(areaLevel) × Q × geodeDropRate.
    /// <summary>Maps only: "endgame Crucible encounters" (poewiki, Igneous Geode), "high-tier Maps" (3.21.0b). Campaign
    /// geodes are unsourced.</summary>
    internal const int GeodeAreaLevel = 68;
    /// <summary>B, ours: calibrated so a full-charge encounter at area level 73 with 60% quantity averages 0.15-0.20
    /// Igneous Geodes (finisterre's ~60 from 300-400 encounters in yellow maps at 50-70% quantity; the test checks it).</summary>
    internal const double IgneousChance = 0.003;
    /// <summary>A, ours: GGG gave the direction only ("a higher chance to drop in high-tier Maps", 3.21.0b); T1 1.00,
    /// T16 (area level 83) 1.75.</summary>
    internal const double GeodeChancePerAreaLevel = 0.05;

    // B2, Crystalline: p = C × A(areaLevel) × Q × geodeDropRate, unique monsters at 100% charge only (poewiki).
    /// <summary>"At higher levels" (poewiki), read as T14 and above: ours.</summary>
    internal const int CrystallineAreaLevel = 81;
    /// <summary>C, ours: a full T16 encounter (two uniques) at no quantity gives about 1 in 50 (SoulMule saw none charging
    /// T16s to 100%; the Crystalline sell node weighs about 9.3 times less than the Igneous one, 228 vs 2125).</summary>
    internal const double CrystallineChance = 0.006;

    // B4, Crucible uniques: p = U × R(rarity) × Q per Crucible monster kill.
    /// <summary>U, ours: a full encounter at no quantity gives about 1 in 17 (the aim was 1 in 15 to 1 in 25).</summary>
    internal const double CrucibleUniqueChance = 0.002;
    /// <summary>The Crucible-only uniques and their drop levels (world.db unique_drop_levels, "estimated").</summary>
    internal static readonly (string Name, int Level)[] CrucibleUniques =
        [("El'Abin's Visage", 43), ("The Geomantic Gyre", 52), ("The Redblade", 60)];

    /// <summary>R, ours: "most of IG are from magic/rare" (finisterre); 3.21.0b rules out boss-only drops.</summary>
    internal static double RarityFactor(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Normal => 1,
        MonsterRarity.Magic => 2,
        _ => 4,
    };

    internal static double AreaFactor(int areaLevel) => 1 + GeodeChancePerAreaLevel * Math.Max(0, areaLevel - GeodeAreaLevel);

    internal static double IgneousChanceOf(MonsterRarity rarity, int areaLevel, double quantity, double dropRate) =>
        areaLevel < GeodeAreaLevel ? 0
            : Math.Clamp(IgneousChance * RarityFactor(rarity) * AreaFactor(areaLevel) * quantity * dropRate, 0, 1);

    internal static double CrystallineChanceOf(MonsterRarity rarity, float charge, int areaLevel, double quantity, double dropRate) =>
        rarity != MonsterRarity.Unique || !(charge >= 1f) || areaLevel < CrystallineAreaLevel ? 0
            : Math.Clamp(CrystallineChance * AreaFactor(areaLevel) * quantity * dropRate, 0, 1);

    internal static double CrucibleUniqueChanceOf(MonsterRarity rarity, double quantity) =>
        Math.Clamp(CrucibleUniqueChance * RarityFactor(rarity) * quantity, 0, 1);

    /// <summary>A Crucible monster's kill: an in-map Forge's (with its encounter's charge) or the Forge of the Titans'.</summary>
    internal readonly record struct Kill(MonsterRarity Rarity, int AreaLevel, float Charge, bool ForgeOfTheTitans, double Quantity);

    /// <summary>A1, A2 and A4: the geodes (never in the Forge of the Titans: its area mod 6260 sets
    /// <c>map_geode_drop_chance_+%</c> to -1000) and a Crucible unique.</summary>
    internal static void RollKill(in Kill kill, double dropRate, Random random, List<(string Item, int Count)> stacks, List<string> items)
    {
        if (!kill.ForgeOfTheTitans && dropRate > 0)
        {
            if (random.NextDouble() < IgneousChanceOf(kill.Rarity, kill.AreaLevel, kill.Quantity, dropRate))
                stacks.Add((CrucibleTables.IgneousGeodeId, 1));
            // Its own roll: a unique also keeps its Igneous one (ours).
            if (random.NextDouble() < CrystallineChanceOf(kill.Rarity, kill.Charge, kill.AreaLevel, kill.Quantity, dropRate))
                stacks.Add((CrucibleTables.CrystallineGeodeId, 1));
        }
        if (random.NextDouble() < CrucibleUniqueChanceOf(kill.Rarity, kill.Quantity))
        {
            int eligible = 0;
            foreach (var (_, level) in CrucibleUniques) if (level <= kill.AreaLevel) eligible++;
            if (eligible > 0)
            {
                int pick = random.Next(eligible);
                foreach (var (name, level) in CrucibleUniques)
                    if (level <= kill.AreaLevel && pick-- == 0) { items.Add(name); break; }
            }
        }
    }

    /// <summary>What a Remnant's drop modifier gives a Rare or Unique Crucible monster of the Forge of the Titans.</summary>
    internal enum RemnantDrop { WeaponCard, MagmaticOre, MeleeWithTree, RangedWithTree, ShieldWithTree, UniqueMelee, UniqueRanged, UniqueShield, UniqueWithTree }

    /// <summary>A3: each stat is its own roll at its value in percent per qualifying kill (from the "{0}% chance" text),
    /// not scaled by quantity. Who qualifies is the stat's own text: "Rare and Unique" or "Unique".</summary>
    internal static readonly (uint Stat, RemnantDrop Drop, bool UniqueOnly)[] RemnantDropStats =
    [
        (Stat.MapCrucibleRareUniqueMonsterDropUniqueWeaponDivinationCardsPctChance, RemnantDrop.WeaponCard, false),
        (Stat.MapCrucibleRareUniqueMonsterDropItemisedWeaponTreeExperiencePctChance, RemnantDrop.MagmaticOre, false),
        (Stat.MapCrucibleRareUniqueMonsterDropMeleeWeaponWithTreePctChance, RemnantDrop.MeleeWithTree, false),
        (Stat.MapCrucibleRareUniqueMonsterDropRangedWeaponWithTreePctChance, RemnantDrop.RangedWithTree, false),
        (Stat.MapCrucibleRareUniqueMonsterDropShieldWithTreePctChance, RemnantDrop.ShieldWithTree, false),
        (Stat.MapCrucibleUniqueMonsterDropUniqueMeleeWeaponPctChance, RemnantDrop.UniqueMelee, true),
        (Stat.MapCrucibleUniqueMonsterDropUniqueRangedWeaponPctChance, RemnantDrop.UniqueRanged, true),
        (Stat.MapCrucibleUniqueMonsterDropUniqueShieldPctChance, RemnantDrop.UniqueShield, true),
        (Stat.MapCrucibleUniqueMonsterDropUniqueWithWeaponTreePctChance, RemnantDrop.UniqueWithTree, true),
    ];

    internal static void RollRemnantDrops(MapMods mods, MonsterRarity rarity, Random random, List<RemnantDrop> drops)
    {
        if (rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return;
        foreach (var (stat, drop, uniqueOnly) in RemnantDropStats)
            if ((!uniqueOnly || rarity == MonsterRarity.Unique) && Chance(mods.Get(stat), random)) drops.Add(drop);
    }

    /// <summary>B5: "Magmatic Ore dropped from a modifier on Primeval Remnant only provide 40,000 or 100,000 experience"
    /// (poewiki). Half and half, and the same on Primordial, are ours.</summary>
    internal static int RemnantOreExperience(Random random) => random.Next(2) == 0 ? 40_000 : 100_000;

    /// <summary>B3: a Forge of the Titans pack's non-boss monster is Rare at this percent, scaled by
    /// <c>map_number_of_rare_packs_+%</c>. Ours: rares existed ("Defeat 100 Rare Crucible Monsters", Towering Titans), at
    /// no published rate.</summary>
    internal const int ForgeRarePercent = 10;

    /// <summary>B7: the cards whose reward is a unique weapon or shield (world.db divination_card_rewards, reward_kind
    /// unique, the reward's base a weapon or shield; quivers and the fishing rod left out). Nothing in client.db maps a
    /// card to its reward, so this is our list.</summary>
    internal static readonly string[] UniqueWeaponCards = [.. new[]
    {
        "ADabOfInk", "AnarchysPrice", "AssassinsGift", "BeautyThroughDeath", "BirthOfTheThree", "BrokenTruce",
        "DarkTemptation", "Death", "DesperateCrusade", "EchoesOfLove", "EnergySword", "ForbiddenPower",
        "FromBoneToAshes", "LastStand", "LetheanTemptation", "LuckyBastion", "MightIsRight", "PoisonedFaith",
        "TheAvenger", "TheBlazingFire", "TheDarkestDream", "TheDeepOnes", "TheDemoness", "TheDevastator",
        "TheEndlessDarkness", "TheFormlessSea", "TheGreatestIntentions", "TheHarvester", "TheHermit", "TheIncantation",
        "TheInsatiable", "TheLastOneStanding", "TheLastSupper", "TheLich", "TheLunarisPriestess", "ThePact",
        "TheShieldbearer", "TheSiren", "TheSoul", "TheSun", "TheWeddingGift", "TheWhiteout", "TheWind",
        "TheWolfsShadow", "TheWorldEater", "ThunderousSkies", "Tranquillity", "VilePower",
    }.Select(card => "Metadata/Items/DivinationCards/DivinationCard" + card)];

    static bool Chance(int percent, Random random) => percent > 0 && (percent >= 100 || random.Next(100) < percent);

    internal const string CrucibleMonsterPrefix = "Metadata/Monsters/LeagueCrucible/";

    /// <summary><see cref="GameEvents.Drops"/>: a released in-map Forge monster's kill (<see cref="CrucibleEncounter.OnKill"/>
    /// recorded it), or any kill in the Forge of the Titans. Other kills return at once and allocate nothing.</summary>
    public static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        bool titans = CrucibleTables.IsForgeArea(player.Layout.Id);
        CrucibleEncounter.CrucibleKill encounterKill = default;
        if (!titans && !CrucibleEncounter.TakeKill(player, roll.Monster.ObjectId, out encounterKill)) return;

        var random = Random.Shared;
        if (!titans)
        {
            // 3.21: Forge monsters dropped nothing but geodes and the Crucible uniques (Maxroll week 1, forum 3367893).
            roll.Cancel = true;
            RollKill(new(encounterKill.Rarity, encounterKill.AreaLevel, encounterKill.Charge, false,
                Quantity(roll, encounterKill.Body, encounterKill.AreaLevel)), GeodeDropRate, random, roll.Stacks, roll.Items);
            return;
        }

        var mods = MapModsOf(player) ?? MapMods.None;
        // B8: the Remnant's monster drops are the Crucible monsters' (poewiki): not the Beyond demons' of its Beyond mod.
        if (roll.Monster.VarietyId.StartsWith(CrucibleMonsterPrefix, StringComparison.Ordinal))
        {
            int level = roll.Monster.Level;
            var body = CrucibleForgeOfTheTitans.TakeKill(player, roll.Monster.ObjectId);
            RollKill(new(roll.Monster.Rarity, level, 0, true, Quantity(roll, body, level)), GeodeDropRate, random,
                roll.Stacks, roll.Items);
            var remnantDrops = new List<RemnantDrop>();
            RollRemnantDrops(mods, roll.Monster.Rarity, random, remnantDrops);
            foreach (var drop in remnantDrops) AddRemnantDrop(roll, drop, level, random);
        }

        // "Weapons and Shields found": every drop of the area. Core's FracturedDrops already does the fractured one.
        int linked = mods.Get(Stat.MapWeaponAndShieldsDropFullyLinkedPctChance);
        int socketed = mods.Get(Stat.MapWeaponAndShieldsDropFullySocketedPctChance);
        int corrupted = mods.Get(Stat.MapWeaponAndShieldsDropCorruptedWithImplicitPctChance);
        if (linked <= 0 && socketed <= 0 && corrupted <= 0) return;
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        roll.Changes.Add(Found(linked, socketed, corrupted, catalog, rolls));
        // Changes do not reach the ready-made items: ours get the same.
        for (int i = 0; i < roll.Made.Count; i++)
            if (catalog.ByHash(roll.Made[i].TypeHash) is { } type)
                roll.Made[i] = WeaponsAndShieldsFound(roll.Made[i], type, linked, socketed, corrupted, catalog, rolls, random);
    }

    // A method of its own so that its closure is allocated only for the kills that get it, not on every call of Drops.
    static Func<ItemDrops.Drop, Random, IEnumerable<ItemDrops.Drop>> Found(int linked, int socketed, int corrupted,
        ItemCatalog catalog, ItemRolls rolls) =>
        (drop, rng) => [drop with { Item = WeaponsAndShieldsFound(drop.Item, drop.Type, linked, socketed, corrupted, catalog, rolls, rng) }];

    /// <summary>Q: the kill's quantity (the server's item quantity for this monster, and the other mods' factor).</summary>
    static double Quantity(DropRoll roll, SpawnedMonster? monster, int areaLevel) =>
        roll.Quantity * LootModifiersOf(roll.Player, monster, areaLevel,
            (roll.Monster.X, roll.Monster.Y)).MonsterQuantityWithPartyFactor;

    static void AddRemnantDrop(DropRoll roll, RemnantDrop drop, int level, Random random)
    {
        var player = roll.Player;
        var catalog = ItemsFor(player);
        switch (drop)
        {
            case RemnantDrop.WeaponCard:
                roll.Items.Add(UniqueWeaponCards[random.Next(UniqueWeaponCards.Length)]);
                break;
            case RemnantDrop.MagmaticOre:
                if (catalog.Find(CrucibleTables.MagmaticOreId) is { Supported: true } ore)
                    roll.Made.Add(ItemCatalog.Create(ore) with { StackSize = 1, GemExperience = RemnantOreExperience(random) });
                break;
            case RemnantDrop.MeleeWithTree or RemnantDrop.RangedWithTree or RemnantDrop.ShieldWithTree:
            {
                var kind = drop switch
                {
                    RemnantDrop.MeleeWithTree => WeaponKind.Melee,
                    RemnantDrop.RangedWithTree => WeaponKind.Ranged,
                    _ => WeaponKind.Shield,
                };
                // shortcut: scans the catalogue on each such drop (a few per Forge of the Titans run); cache it per catalogue if it shows in a profile.
                var bases = catalog.All.Where(t => KindOf(t) == kind && ItemDrops.Droppable(t)
                    && t.DropLevel <= level && !t.Components.Contains("Transformed")).ToList();
                if (bases.Count == 0) break;
                var type = ItemDrops.PickLevelWeighted(bases, level, random);
                if (DropsFor(player).RollBase(type, level, roll.Monster.Rarity, random) is { } rolled)
                    roll.Made.Add(WithNewTree(player, rolled.Item, rolled.Type, random));
                break;
            }
            case RemnantDrop.UniqueMelee or RemnantDrop.UniqueRanged or RemnantDrop.UniqueShield or RemnantDrop.UniqueWithTree:
            {
                WeaponKind? kind = drop switch
                {
                    RemnantDrop.UniqueMelee => WeaponKind.Melee,
                    RemnantDrop.UniqueRanged => WeaponKind.Ranged,
                    RemnantDrop.UniqueShield => WeaponKind.Shield,
                    _ => null,
                };
                if (PickUnique(player, kind, level, random) is not { } name) break;
                if (drop != RemnantDrop.UniqueWithTree) roll.Items.Add(name);
                else if (ModDrop(player, name, level) is { } unique)
                    roll.Made.Add(WithNewTree(player, unique.Item, unique.Type, random));
                break;
            }
        }
    }

    /// <summary>B6: a fresh revealed tree, no experience, nothing allocated (no source covers these drops; 3.21.0c's
    /// sell-node uniques came with their first skill allocated).</summary>
    static Item WithNewTree(Player player, Item item, ItemCatalog.BaseType type, Random random)
    {
        var mods = ItemsFor(player).Mods;
        if (!CrucibleTreeEngine.CanHaveTree(item, type, mods)) return item;
        var tree = CrucibleTreeEngine.GenerateTree(item, type, mods, random, LeagueFor(player).HardMode);
        // As at the Antique Furnace, pruning all unfillable nodes must not leave an unusable tree on the item.
        return tree.Layout == 0 ? item : CrucibleTreeStorage.WithTree(item, tree, mods);
    }

    enum WeaponKind { Melee, Ranged, Shield }

    static WeaponKind? KindOf(ItemCatalog.BaseType type) =>
        type.Class switch
        {
            "Bow" or "Wand" => WeaponKind.Ranged,
            "FishingRod" => null,
            _ => CrucibleTreeEngine.CategoryOfClass(type.ClassRow) switch
            {
                CrucibleTreeEngine.WeaponCategory.Shield => WeaponKind.Shield,
                CrucibleTreeEngine.WeaponCategory.None => null,
                _ => WeaponKind.Melee,
            },
        };

    /// <summary>A unique the world drops at this level, of the kind (any weapon or shield for null), by its weight.</summary>
    static string? PickUnique(Player player, WeaponKind? kind, int level, Random random)
    {
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var pool = new List<(string Name, double Weight)>();
        double total = 0;
        foreach (var definition in UniquesFor(player).All)
        {
            if (catalog.Find(definition.BaseTypeId) is not { Supported: true } type
                || type.Components.Contains("Transformed") || KindOf(type) is not { } of
                || kind is { } wanted && of != wanted || !drops.IsDropEligibleUnique(definition, level)) continue;
            double weight = drops.UniqueWeight(definition.Name);
            if (weight <= 0) continue;
            pool.Add((definition.Name, weight));
            total += weight;
        }
        double pick = random.NextDouble() * total;
        foreach (var (name, weight) in pool)
            if ((pick -= weight) < 0) return name;
        return pool.Count > 0 ? pool[^1].Name : null;
    }

    /// <summary>"Weapons and Shields found have {0}% chance to drop Fully Linked / Fully Socketed / Corrupted with an
    /// Implicit Modifier": each its own roll. Sockets before links, so both make a fully linked item.</summary>
    internal static Item WeaponsAndShieldsFound(Item item, ItemCatalog.BaseType type, int linkedPct, int socketedPct, int corruptedPct,
        ItemCatalog catalog, ItemRolls rolls, Random random)
    {
        if (!(type.Tags.Contains("weapon") || type.Tags.Contains("shield")) || type.Stackable || type.Unmodifiable
            || item.Corrupted || item.Mirrored || item.Vestigial) return item;
        if (Chance(socketedPct, random)) item = FullySocketed(item, type, catalog, random);
        if (Chance(linkedPct, random)) item = FullyLinked(item);
        if (Chance(corruptedPct, random) && rolls.RollCorruptedImplicit(type, item.ItemLevel, random) is { } corruption)
        {
            // As a Vaal Orb's implicit outcome: it replaces the implicits, after any enchantment.
            var mods = item.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
            mods.Insert(mods.FindLastIndex(m => m.Section == ModSection.Enchant) + 1, corruption);
            item = item with { Mods = mods, Corrupted = true };
        }
        return item;
    }

    internal static Item FullySocketed(Item item, ItemCatalog.BaseType type, ItemCatalog catalog, Random random)
    {
        int maximum = CurrencyEffects.MaximumSockets(item, type);
        if (item.Sockets.Count >= maximum) return item;
        var requirements = catalog.Requirements(type);
        var sockets = item.Sockets.ToList();
        var links = (item.Links ?? []).ToList();
        int linkedSockets = links.Sum(l => l);
        while (sockets.Count < maximum) sockets.Add(new(SocketColours.Roll(requirements, item.ItemLevel, item.Quality, random)));
        // The new sockets stand alone.
        for (; linkedSockets < sockets.Count; linkedSockets++) links.Add(1);
        return item with { Sockets = sockets, Links = links };
    }

    internal static Item FullyLinked(Item item)
    {
        // Match the game's fully linked drops. Abyss sockets remain independent groups.
        int abyss = item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        int ordinary = item.Sockets.Count - abyss;
        if (ordinary <= 1) return item;
        return item with { Links = [(byte)ordinary, .. Enumerable.Repeat((byte)1, abyss)] };
    }
}
