using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: early gear boost and Forge boost cost scaling (design, Dec 10). Normal Strands only: Endless is untouched.
// Gear: full strength to Depth 15, fading to none by Depth 40. A drop tally per Strand is logged at the boss.
public sealed partial class EndlessStrandMod
{
    const bool GearBoostEnabled = true;    // Dec 10: back on, fades out at Depth 67 (leveling); bases lean to your build
    const int GearFullDepth = 15, GearZeroDepth = 67;
    const double GearEquipWeight = 0.75, GearRarity = 0.6;       // x1.75 gear share of drops, x1.6 rarity at full strength
    const double GearExtraMagic = 0.15, GearExtraRare = 0.40;    // extra weapon or jewellery roll per magic / rare kill
    const int GearChampionPieces = 2, GearBossPieces = 3;
    // Forge boost cost (design, Dec 10): gentle +5%/tier to Tier 12 (Depth 55-59, x1.55), then +20%/tier (T16 x2.35).
    // Chaos costs are cut on top: x0.7 at Depth 1 rising to x0.9 at Depth 80.
    const double BoostCostEarly = 0.05, BoostCostLate = 0.20, BoostChaosLo = 0.7, BoostChaosHi = 0.9;
    const int BoostCostRampTier = 12;

    static readonly string[] GearArmour = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield"];
    static readonly string[] GearWeapons = ["One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre", "Dagger", "Claw", "Wand",
        "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Staff", "Bow"];
    static readonly string[] GearJewellery = ["Ring", "Amulet", "Belt"];
    readonly Dictionary<string, List<ItemCatalog.BaseType>> _gearBases = new();
    readonly Dictionary<ulong, int[]> _gearTally = new();   // instance -> normal, magic, rare, unique gear, jewellery, weapons, currency, gems, flasks

    BoostSize BoostScaled(Player player, BoostSize sz)
    {
        int depth = Of(player).Depth + 1, t = StrandTier(depth);
        double m = t <= BoostCostRampTier ? 1 + BoostCostEarly * (t - 1)
            : 1 + BoostCostEarly * (BoostCostRampTier - 1) + BoostCostLate * (t - BoostCostRampTier);
        if (sz.Cur == "chaos") m *= BoostChaosLo + (BoostChaosHi - BoostChaosLo) * (Math.Clamp(depth, 1, 80) - 1) / 79.0;
        return sz with { Cost = Math.Max(1, (int)Math.Ceiling(sz.Cost * m - 1e-9)) };
    }

    // Boss life while leveling (design, Dec 10: leveling shouldn't be a struggle): exile and Boss Rare life x0.5 at Depth 1,
    // rising to the full value by Depth 67 (maps). Normal Strands only; used in Exiles.cs.
    const double LevelingBossLifeStart = 0.5; const int LevelingBossLifeFullDepth = 67;
    static double LevelingBossLife(int depth) => depth >= LevelingBossLifeFullDepth ? 1
        : LevelingBossLifeStart + (1 - LevelingBossLifeStart) * (Math.Max(1, depth) - 1) / (LevelingBossLifeFullDepth - 1.0);

    // Strand loot roll (design, Dec 10, TEST): each Strand rolls its own item quantity and rarity, so maps feel different.
    // Range per Depth: 3-4% each (Depth 100: 300-400%). Seeded by character + Depth (re-entry shows the same). Normal Strands only.
    static readonly bool StrandLootRollEnabled = false;   // Dec 10: off (design: loot % should come from picks, not Depth)
    const int StrandLootLoPerDepth = 3, StrandLootHiPerDepth = 4, StrandLootDepthCap = 100;

    void StrandLootRoll(Player player, int depth, Dictionary<uint, int> stats)
    {
        if (!StrandLootRollEnabled) return;
        int d = Math.Clamp(depth, 1, StrandLootDepthCap), lo = d * StrandLootLoPerDepth, hi = d * StrandLootHiPerDepth;
        int seed;
        unchecked { seed = (int)2166136261; foreach (char c in CharacterKey(player)) seed = (seed ^ c) * 16777619; seed = (seed ^ depth) * 16777619; }
        var rng = new Random(seed);
        int q = lo + rng.Next(hi - lo + 1), r = lo + rng.Next(hi - lo + 1);
        stats[Stat.MapItemDropQuantityPlusPct] = stats.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct) + q;
        stats[Stat.MapItemDropRarityPlusPct] = stats.GetValueOrDefault(Stat.MapItemDropRarityPlusPct) + r;
        _mod.Log($"endlessstrand {Name(player)}: strand loot roll depth {depth}: quantity +{q}%, rarity +{r}% (range {lo}-{hi}%)");
    }

    static double GearFactor(int depth) => depth <= GearFullDepth ? 1 : depth >= GearZeroDepth ? 0
        : (GearZeroDepth - depth) / (double)(GearZeroDepth - GearFullDepth);

    // ---- Build-matched bases and the boss upgrade drop (design, Dec 10: no trading, so gear must be self-found) ----
    const bool UpgradeDropEnabled = true;
    const int UpgradeDropMaxDepth = 67;          // leveling only; maps have Greed cards
    const double ArmourMatchWeight = 3;          // armour bases with your attribute tags: about 2x as common
    const double WeaponMatchChance = 0.5;        // an extra weapon is your equipped weapon type half the time
    readonly HashSet<ulong> _upgradeDone = new();

    static readonly (byte Row, string Label)[] UpgradeSlots =
    [
        (PlayerInventories.Weapon1, "weapon"), (PlayerInventories.BodyArmour, "body"), (PlayerInventories.Offhand1, "offhand"),
        (PlayerInventories.Helmet, "helmet"), (PlayerInventories.Gloves, "gloves"), (PlayerInventories.Boots, "boots"),
        (PlayerInventories.Belt, "belt"), (PlayerInventories.Amulet, "amulet"), (PlayerInventories.Ring1, "ring 1"), (PlayerInventories.Ring2, "ring 2"),
    ];

    bool UpgradeOnce(ulong inst)
    {
        lock (_upgradeDone) { if (_upgradeDone.Count > 50) _upgradeDone.Clear(); return _upgradeDone.Add(inst); }
    }

    ItemCatalog.BaseType? GearBase(Player player, string[] classes, int level, Random rng, string[]? tags = null)
    {
        if (ForgeCatalog(player) is not { } items) return null;
        string cls = classes[rng.Next(classes.Length)];
        List<ItemCatalog.BaseType> all;
        lock (_gearBases)
            if (!_gearBases.TryGetValue(cls, out all!))
                _gearBases[cls] = all = items.All.Where(t => t.Class == cls && ItemDrops.Droppable(t)).ToList();
        var pool = all.Where(t => t.DropLevel <= level).ToList();
        if (pool.Count == 0) return null;
        int top = pool.Max(t => t.DropLevel);
        var near = pool.Where(t => t.DropLevel >= top - 20).ToList();   // bases a zone of this level shows, not level-1 ones
        if (tags is not { Length: > 0 }) return near[rng.Next(near.Count)];
        double W(ItemCatalog.BaseType t) => t.Tags.Any(tags.Contains) ? ArmourMatchWeight : 1;
        double x = rng.NextDouble() * near.Sum(W);
        foreach (var t in near) if ((x -= W(t)) <= 0) return t;
        return near[^1];
    }

    // An extra piece: armour leans to your attribute, a weapon to your weapon type.
    ItemCatalog.BaseType? GearPiece(Player p, string[] classes, int level, Random rng)
    {
        if (ForgeCatalog(p) is not { } items) return null;
        if (classes == GearWeapons && !CraftSlotFocused(p) && rng.NextDouble() < WeaponMatchChance && WeaponClass(p, items) is { } wc) classes = [wc];   // Crafting's Equip Slot Focus replaces this lean
        return GearBase(p, classes, level, rng, classes == GearArmour ? ArmourTags(p, items) : null);
    }

    static readonly HashSet<string> NotWeapons = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield", "Quiver", "Ring", "Amulet", "Belt", "Jewel"];
    string? WeaponClass(Player p, ItemCatalog items) =>
        Game.ItemsOf(p).Items(PlayerInventories.Weapon1).FirstOrDefault() is { } w && items.ByHash(w.Item.TypeHash) is { } t
            && ItemDrops.EquipmentClasses.Contains(t.Class) && !NotWeapons.Contains(t.Class) ? t.Class : null;

    // Your attribute: the tag of the body armour you wear, else your class's.
    string[] ArmourTags(Player p, ItemCatalog items)
    {
        if (Game.ItemsOf(p).Items(PlayerInventories.BodyArmour).FirstOrDefault() is { } body && items.ByHash(body.Item.TypeHash) is { } bt
            && bt.Tags.FirstOrDefault(t => t.EndsWith("_armour", StringComparison.Ordinal)) is { } tag) return [tag];
        return ClassIndex(p) switch
        {
            0 => ["str_armour"], 1 => ["int_armour"], 3 => ["dex_armour"],
            4 => ["str_dex_armour", "str_armour", "dex_armour"], 5 => ["dex_int_armour", "dex_armour", "int_armour"],
            6 => ["str_int_armour", "str_armour", "int_armour"], _ => [],
        };
    }

    // 0 (empty or far behind) .. 1 (up to date): half from its affixes' levels, a third from its base level, the rest rarity.
    static double ItemScore(ItemCatalog items, GameServer.Core.Protocol.Instance.Item it, int area, out string why)
    {
        var bt = items.ByHash(it.TypeHash);
        if (it.Rarity == ItemRarity.Unique) { why = $"{bt?.Name ?? "?"} unique"; return 1; }
        var lv = it.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => Game.MonsterModRolls.Mods.ByHash(m.Hash)?.Level ?? 0).ToList();
        double modLv = lv.Count == 0 ? 0 : lv.Average(), baseLv = bt?.DropLevel ?? 0, a = Math.Max(1, area);
        double rar = it.Rarity switch { ItemRarity.Rare => 1, ItemRarity.Magic => 0.5, _ => 0 };
        why = $"{bt?.Name ?? "?"} affixes L{modLv:0} base L{baseLv:0} {it.Rarity}";
        if (bt is not null && GearJewellery.Contains(bt.Class))   // jewellery: the base level says nothing (Gold Amulet is level 15)
            return 0.8 * Math.Min(1, modLv / a) + 0.2 * rar;
        return 0.5 * Math.Min(1, modLv / a) + 0.33 * Math.Min(1, baseLv / a) + 0.17 * rar;
    }

    (ItemCatalog.BaseType? Base, string Why) UpgradeDrop(Player p, int level, Random rng)
    {
        if (ForgeCatalog(p) is not { } items) return (null, "no catalog");
        var inv = Game.ItemsOf(p);
        string? weapon = WeaponClass(p, items);
        bool bow = weapon == "Bow", twoHand = weapon is not null && (weapon.StartsWith("Two Hand", StringComparison.Ordinal) || weapon is "Staff" or "Warstaff");
        var parts = new List<string>();
        double best = 2; string bestLabel = ""; string[]? bestClasses = null;
        foreach (var (row, label) in UpgradeSlots)
        {
            string[] classes;
            if (row == PlayerInventories.Weapon1) classes = weapon is null ? GearWeapons : [weapon];
            else if (row == PlayerInventories.Offhand1) { if (twoHand) continue; classes = bow ? ["Quiver"] : ["Shield"]; }
            else classes = row switch
            {
                PlayerInventories.BodyArmour => ["Body Armour"], PlayerInventories.Helmet => ["Helmet"], PlayerInventories.Gloves => ["Gloves"],
                PlayerInventories.Boots => ["Boots"], PlayerInventories.Belt => ["Belt"], PlayerInventories.Amulet => ["Amulet"], _ => ["Ring"],
            };
            double s; string why;
            if (inv.Items(row).FirstOrDefault() is { } have)
            {
                s = ItemScore(items, have.Item, level, out why);
                if (row == PlayerInventories.Offhand1 && items.ByHash(have.Item.TypeHash) is { } ot) classes = [ot.Class];
            }
            else { s = 0; why = "empty"; }
            parts.Add($"{label} {s:0.00} ({why})");
            if (s < best - 1e-9) { best = s; bestLabel = label; bestClasses = classes; }
        }
        if (bestClasses is null) return (null, string.Join(", ", parts));
        var b = GearBase(p, bestClasses, level, rng, bestClasses.Any(c => GearArmour.Contains(c)) ? ArmourTags(p, items) : null);
        return (b, $"weakest {bestLabel} {best:0.00}; slots: {string.Join(", ", parts)}");
    }

    void HookGearBoost(string id)
    {
        GameEvents.Drops.Add(id, drops =>
        {
            var p = drops.Player;
            if (!IsStrand(p) || InEndless(p)) return;
            var pd = Of(p);
            int depth = pd.ClearedInstance == p.InstanceNumber ? pd.Depth : pd.Depth + 1;
            double f = GearBoostEnabled ? GearFactor(depth) : 0;
            var m = drops.Monster;
            bool boss = IsRunBoss(p, m), champ = !boss && ChampionHere(p) is not null && IsChampion(p, m);
            ulong inst = p.InstanceNumber;
            drops.AddTransform(list => GearTally(p, inst, depth, f, boss, list));
            if (UpgradeDropEnabled && boss && depth <= UpgradeDropMaxDepth && UpgradeOnce(inst))
            {
                var (ub, why) = UpgradeDrop(p, m.Level, Random.Shared);
                if (ub is not null) drops.RolledItems.Add(ub.Id);
                _mod.Log($"endlessstrand {Name(p)}: upgrade drop depth {depth}: {(ub is null ? "none" : ub.Name)}; {why}");
            }
            if (f <= 0) return;
            drops.Weights.Equipment *= 1 + GearEquipWeight * f;
            drops.Rarity *= 1 + GearRarity * f;
            var rng = Random.Shared;
            int lv = m.Level, added = 0; var got = new List<string>();
            double extra = m.Rarity == MonsterRarity.Magic ? GearExtraMagic : m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique ? GearExtraRare : 0;
            if (extra > 0 && rng.NextDouble() < extra * f && GearPiece(p, rng.Next(2) == 0 ? GearWeapons : GearJewellery, lv, rng) is { } b) { drops.RolledItems.Add(b.Id); got.Add(b.Name); added++; }
            double want = (boss ? GearBossPieces : champ ? GearChampionPieces : 0) * f;
            int n = (int)want + (rng.NextDouble() < want - (int)want ? 1 : 0);
            for (int i = 0; i < n; i++)
            {
                double r = rng.NextDouble();
                if (GearPiece(p, r < 0.4 ? GearArmour : r < 0.7 ? GearWeapons : GearJewellery, lv, rng) is { } g) { drops.RolledItems.Add(g.Id); got.Add(g.Name); added++; }
            }
            if (boss || champ)
                _mod.Log($"endlessstrand {Name(p)}: gear boost depth {depth} x{f:0.00} from {(boss ? "boss" : "champion")} {m.Name}: +{added} rolled gear [{string.Join(", ", got)}], equipment weight x{1 + GearEquipWeight * f:0.00}, rarity x{1 + GearRarity * f:0.00}");
        });
        GameEvents.Command(id, "gearcheck", "/gearcheck (Endless Strand: score your gear slots, 0 = empty or far behind, 1 = up to date; the boss upgrade drop goes to the lowest)", async (player, args) =>
        {
            if (await DevOnly(player, "gearcheck", args)) return;   // beta: dev commands off
            var (b, why) = UpgradeDrop(player, AreaLevel(player), new Random());
            await player.Commands!.Reply($"Area level {AreaLevel(player)}. Next upgrade drop would be: {(b is null ? "none" : b.Name)}.");
            foreach (var part in why.Split("; slots: ")[^1].Split(", ")) await player.Commands!.Reply("  " + part);
            _mod.Log($"endlessstrand {Name(player)}: gearcheck: {(b is null ? "none" : b.Name)}; {why}");
        });
        _mod.Log($"endlessstrand: gear boost on (Depth 1-{GearFullDepth} full, none from {GearZeroDepth}; normal Strands only), boost cost +5%/tier to T{BoostCostRampTier}, then +20%/tier, chaos x0.7-0.9");
    }

    void GearTally(Player p, ulong inst, int depth, double f, bool boss, List<ItemDrops.Drop> list)
    {
        int[] t;
        lock (_gearTally)
        {
            if (!_gearTally.TryGetValue(inst, out t!)) { if (_gearTally.Count > 20) _gearTally.Clear(); _gearTally[inst] = t = new int[9]; }
            foreach (var d in list)
            {
                string c = d.Type.Class;
                if (ItemDrops.EquipmentClasses.Contains(c))
                {
                    t[Math.Clamp((int)d.Item.Rarity, 0, 3)]++;
                    if (GearJewellery.Contains(c)) t[4]++;
                    else if (!GearArmour.Contains(c) && c is not "Quiver" and not "Jewel") t[5]++;
                }
                else if (c == "StackableCurrency") t[6]++;
                else if (c.Contains("Gem")) t[7]++;
                else if (c.Contains("Flask")) t[8]++;
            }
            t = (int[])t.Clone();
        }
        if (boss)
            _mod.Log($"endlessstrand {Name(p)}: drop tally depth {depth} (gear boost x{f:0.00}) at the boss: gear {t[0] + t[1] + t[2] + t[3]} (normal {t[0]}, magic {t[1]}, rare {t[2]}, unique {t[3]}), jewellery {t[4]}, weapons {t[5]}, currency {t[6]}, gems {t[7]}, flasks {t[8]}");
    }
}
