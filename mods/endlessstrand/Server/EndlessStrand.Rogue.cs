using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the rogue-like layer (Phase 7). Pick 1 of 3 (a boon + a curse each) in the native quest reward window in
// the hideout after a clear; death wipes the picks. Champion steal: a killed champion's random affix for the whole next
// Strand. Stacking Strand mods: every 5th Depth adds a monster map mod (danger) with quantity and rarity (reward).
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    const int OfferDelayMs = 3000;          // after hideout entry (the ascendancy selector opens at 1.5 s)
    const int StealMax = 3;                 // stolen affixes held for the next Strand (one per champion kill)
    const double StealSeconds = 3600;       // a stolen affix lasts the Strand (re-applied on every entry)
    const int StackEvery = 5;               // one Strand mod per 5 Depth
    const int StackMax = 20;
    const int StackQuantity = 5, StackRarity = 8;   // reward per Strand mod (map quantity / rarity %)
    const ushort PickOfferRow = 0;          // QuestRewardOffers row the window is opened with (its frame only)
    static readonly string[] ChoiceBases = ["Metadata/Items/Jewels/JewelPrismatic", "Metadata/Items/Jewels/JewelInt"];

    // An effect: name, text ({0} = value), keys it changes, value per size step (choices are size 1, 2, 3), the Mods.dat rows
    // (HASH16, one per key) its tooltip line uses, weight, Fixed (value doesn't grow), the smallest size it is offered at.
    // Slots: per tooltip row, where the value goes among the row's stats ("v" value, "0" zero), comma-separated; "" = one stat each.
    sealed record RogueEffect(string Name, string Text, string[] Keys, double Per, ushort[] Rows, int Weight, bool Fixed = false, int MinSize = 1, string Slots = "");

    // Values grow with Strand Tier (1 + Depth/5), read live: curses +10% per tier (T16 = 2.5x), boons +5% (T16 = 1.75x).
    // Dec 11 (design): power boons start tiny and ramp with Tier (+10%/tier, T16 2.5x) so they build over Depth 1-100;
    // loot/content boons (LootBoons) +5%/tier.
    const double CurseTierStep = 0.10, BoonTierStep = 0.10, LootBoonTierStep = 0.05;
    static readonly HashSet<string> LootBoons = ["Greed", "Fortune", "Bounty", "Teeming", "Elite Hunt", "Swarm", "Diviner", "Boss Tithe", "Fracturing", "Trophy Hunter"];   // Fortune/Bounty keep +5%/tier (design, Dec 10)

    // v0.2 Greed cards (design, Dec 10): in 1 of 3 pick windows (normal Strands) one card becomes Greed: no boon for you,
    // item quantity + rarity (+ pack size from Depth 68) for two curses of the card's size. +5%/tier (LootBoons), own caps.
    static readonly bool GreedEnabled = true;
    const double GreedChance = 1.0 / 3;
    const int GreedPackDepth = 68;
    static readonly RogueEffect[] GreedParts =
    [
        new("Greed", "{0}% increased item quantity", ["greed_quantity"], 8, [3698], 0),
        new("Greed", "{0}% increased item rarity", ["greed_rarity"], 15, [48995], 0),
        new("Greed", "{0}% increased pack size", ["greed_pack"], 4, [9732], 0),
    ];
    static RogueEffect Greed => GreedParts[0];
    static IEnumerable<RogueEffect> GreedShown(int depth) => GreedParts.Where(g => g.Keys[0] != "greed_pack" || depth >= GreedPackDepth);
    static IEnumerable<RogueEffect?> PickEffects(RoguePick p) =>
        (p.Boon == "Greed" ? GreedParts : new RogueEffect?[] { BoonBy(p.Boon) }).Concat(new[] { CurseBy(p.Curse), p.Curse2 is null ? null : CurseBy(p.Curse2) });
    readonly HashSet<string> _greedNext = new(StringComparer.Ordinal);   // dev: /rogue greed

    // Tooltip rows are text only: the atlas "more" stats have no client text, so Savage/Stubborn/Bulwark/Culling borrow
    // look-alike rows (watchstone, heist sextant, beyond); the applied stat is always RogueMapStats.
    static readonly RogueEffect[] Boons =
    [
        new("Fury", "{0}% increased damage", ["damage"], 2, [64193], 4),   // Dec 10: small steps, rarer (design)
        new("Haste", "{0}% increased attack and cast speed", ["attack_speed", "cast_speed"], 1.5, [39662, 38764], 7),
        new("Reach", "{0}% increased area of effect", ["aoe"], 2.5, [8061], 7, Slots: "v000"),
        new("Precision", "{0}% increased critical strike chance", ["crit"], 6, [51243], 5),
        new("Fleet", "{0}% increased movement speed", ["move"], 1, [44729], 5),
        new("Fortune", "{0}% increased item rarity", ["rarity"], 15, [48995], 6),
        new("Bounty", "{0}% increased item quantity", ["quantity"], 6, [3698], 6),
        new("Vigor", "{0}% increased maximum life", ["life"], 1, [35463], 5),   // replaced Wisdom (experience: a Prestige reward later)
        new("Split", "+{0} projectile", ["projectiles"], 1, [27285], 1, Fixed: true, MinSize: 3),
        new("Alchemist", "{0}% increased flask effect", ["flask"], 2, [65133], 4, Slots: "v0000"),
        new("Tempo", "{0}% increased cooldown recovery rate", ["cooldown"], 2, [4927], 4, Slots: "000v"),
        new("Mending", "{0}% increased life and ES recovery rate", ["life_recovery", "es_recovery"], 2.5, [32733], 4, Slots: "0v"),
        // Dec 11 (design): reward/content boons from map rolls instead of weaker monsters (Executioner, Bulwark, Culling cut).
        new("Teeming", "{0}% increased pack size", ["pack_size"], 3, [9732], 6),
        new("Elite Hunt", "{0}% increased number of rare packs", ["rare_packs"], 6, [6561], 5),
        new("Swarm", "{0}% increased number of magic packs", ["magic_packs"], 8, [41234], 5),
        new("Diviner", "{0}% increased divination card drop chance", ["div_cards"], 10, [38396], 4),
        new("Boss Tithe", "Strand boss drops +{0} currency item", ["boss_currency"], 1, [24623], 3, Fixed: true, MinSize: 2),
        new("Fracturing", "rares have {0}% chance to fracture on death", ["rare_fracture"], 4, [29768], 3, Slots: "v0"),
        new("Trophy Hunter", "{0}% chance to gain a rare's mods for 20s on kill", ["hunter"], 4, [18537], 3),
    ];

    static readonly RogueEffect[] Curses =
    [
        new("Fragile", "{0}% increased damage taken", ["damage_taken"], 5, [42998], 8),
        new("Dull", "{0}% reduced damage", ["damage"], -2, [64193], 6),
        new("Sluggish", "{0}% reduced movement speed", ["move"], -1, [44729], 5),
        new("Heavy Hands", "{0}% reduced attack and cast speed", ["attack_speed", "cast_speed"], -1, [39662, 38764], 5),
        new("Savage", "monsters deal {0}% increased damage", ["monster_damage_inc"], 5, [62024], 9),
        new("Stubborn", "monsters have {0}% increased life", ["monster_life_inc"], 8, [4229], 9, Slots: "0v"),
        new("Poverty", "{0}% reduced item rarity", ["rarity"], -10, [48995], 4),
        new("Frenzied", "monsters +{0}% attack and cast speed", ["monster_attack_speed", "monster_cast_speed"], 3, [9724], 7, Slots: "vv"),
        new("Swift", "monsters +{0}% movement speed", ["monster_move"], 3, [39617], 6, Slots: "0v"),
        new("Burning", "monsters gain {0}% of physical as extra fire", ["monster_fire"], 5, [29838], 5),
        new("Freezing", "monsters gain {0}% of physical as extra cold", ["monster_cold"], 5, [31950], 5, Slots: "v0"),
        new("Shocking", "monsters gain {0}% of physical as extra lightning", ["monster_lightning"], 5, [39436], 5),
        new("Toxic", "monsters gain {0}% of physical as extra chaos", ["monster_chaos"], 4, [111], 4, Slots: "00v"),
        new("Volley", "monsters fire {0} additional projectile", ["monster_projectiles"], 1, [28895], 3, Fixed: true, MinSize: 2),
        new("Chaining", "monster skills chain {0} additional time", ["monster_chains"], 1, [10222], 3, Fixed: true, MinSize: 2, Slots: "0v"),
        new("Warded", "monsters +{0}% elemental and chaos resistance", ["monster_ele_res", "monster_chaos_res"], 3, [8569], 5, Slots: "0vv"),
        new("Shielded", "monsters gain {0}% of life as energy shield", ["monster_es"], 4, [14851], 4, Slots: "0v"),
        new("Unwavering", "monsters cannot be stunned", ["monster_unstunnable"], 1, [4854], 4, Fixed: true, Slots: "0v"),
        new("Thieving", "monsters steal charges on hit", ["monster_steal"], 100, [23178], 3, Fixed: true, MinSize: 2, Slots: "000v"),
        new("Blinding", "monsters have {0}% chance to blind on hit", ["monster_blind"], 5, [8881], 4, Slots: "000v"),
        new("Vulnerable", "you are cursed with level {0} Vulnerability", ["hex_vuln"], 3, [11921], 4, MinSize: 2, Slots: "0v"),
        new("Shackled", "you are cursed with level {0} Temporal Chains", ["hex_temporal"], 3, [17813], 4, MinSize: 2, Slots: "0v"),
        new("Weakened", "you are cursed with level {0} Elemental Weakness", ["hex_eleweak"], 3, [41976], 4, MinSize: 2, Slots: "0v"),
        new("Parched", "{0}% reduced flask effect", ["flask"], -2, [65133], 4, Slots: "v0000"),
        new("Withered", "{0}% reduced life and ES recovery rate", ["life_recovery", "es_recovery"], -2, [32733], 4, Slots: "0v"),
        new("Leechless", "{0}% reduced maximum leech rate", ["player_leech"], -8, [34602], 4, Slots: "v000"),
        // Experience picks removed both ways (design: experience is a Prestige reward later). Lock-out curses (no block/suppress, no regen, hexproof) removed (design): curses scale instead of switching things off.
        new("Piercing", "monster damage penetrates {0}% elemental resistances", ["monster_pen"], 2, [6981], 4, MinSize: 2, Slots: "0v"),
        new("Armoured", "monsters +{0}% physical damage reduction", ["monster_phys_dr"], 4, [4830], 4, Slots: "0v"),
        new("Volatile", "monsters have {0}% chance to ignite, freeze and shock", ["monster_ailments"], 4, [10289], 4, Slots: "v0"),
    ];

    static readonly Dictionary<string, (double Min, double Max)> RogueCaps = new()
    {
        ["damage"] = (-40, 50), ["attack_speed"] = (-30, 30), ["cast_speed"] = (-30, 30), ["aoe"] = (-30, 40),
        ["crit"] = (0, 150), ["move"] = (-25, 25), ["damage_taken"] = (0, 40), ["projectiles"] = (0, 2),
        ["rarity"] = (-50, 150), ["quantity"] = (-30, 75), ["experience"] = (-40, 100), ["life"] = (0, 30),
        ["monster_life_more"] = (0, 200), ["monster_damage_more"] = (0, 100), ["monster_life_less"] = (-45, 0),
        ["monster_damage_less"] = (-40, 0), ["monster_taken_more"] = (0, 60),
        // Dec 10: increased/reduced instead of more/less (design). Boon side lower; curse side as before.
        ["monster_taken_inc"] = (0, 20), ["monster_damage_red"] = (-25, 0), ["monster_life_red"] = (-30, 0), ["monster_damage_inc"] = (0, 100), ["monster_life_inc"] = (0, 200),
        ["flask"] = (-40, 30), ["cooldown"] = (-30, 30), ["life_recovery"] = (-50, 40), ["es_recovery"] = (-50, 40),
        ["monster_attack_speed"] = (0, 50), ["monster_cast_speed"] = (0, 50), ["monster_move"] = (0, 40),
        ["monster_fire"] = (0, 100), ["monster_cold"] = (0, 100), ["monster_lightning"] = (0, 100), ["monster_chaos"] = (0, 80),
        ["monster_projectiles"] = (0, 2), ["monster_chains"] = (0, 2), ["monster_ele_res"] = (0, 40), ["monster_chaos_res"] = (0, 40),
        ["monster_es"] = (0, 60), ["monster_unstunnable"] = (0, 1), ["monster_steal"] = (0, 100), ["monster_blind"] = (0, 60),
        ["monster_hexproof"] = (0, 1), ["hex_vuln"] = (0, 20), ["hex_temporal"] = (0, 20), ["hex_eleweak"] = (0, 20),
        ["player_aoe"] = (-30, 40), ["player_flask"] = (-40, 40), ["player_cooldown"] = (-30, 40), ["player_recovery"] = (-50, 50),
        ["player_leech"] = (-60, 0), ["no_block"] = (0, 1), ["no_regen"] = (0, 1),
        ["monster_pen"] = (0, 25), ["monster_phys_dr"] = (0, 50), ["monster_ailments"] = (0, 40),
        ["pack_size"] = (0, 40), ["rare_packs"] = (0, 60), ["magic_packs"] = (0, 80), ["div_cards"] = (0, 100),
        ["boss_currency"] = (0, 5), ["rare_fracture"] = (0, 30), ["hunter"] = (0, 30),
        ["greed_quantity"] = (0, 300), ["greed_rarity"] = (0, 300), ["greed_pack"] = (0, 60),
    };

    // Keys that ride on the Strand's map mods (core applies them: MapMonsterEffects, AtlasPairs "more", MapPlayerHexes,
    // player map stats). Vital = curses, deadly = boons: separate "more" multipliers on top of Hardy/Brutal.
    static readonly Dictionary<string, string[]> RogueMapStats = new()
    {
        ["monster_life_more"] = ["map_monster_life_+%_final_from_vital_atlas"], ["monster_damage_more"] = ["map_monster_damage_+%_final_from_vital_atlas"],
        ["monster_life_less"] = ["map_monster_life_+%_final_from_deadly_atlas"], ["monster_damage_less"] = ["map_monster_damage_+%_final_from_deadly_atlas"],
        ["monster_taken_more"] = ["map_monster_damage_taken_+%_final_from_atlas_keystone"],
        ["monster_taken_inc"] = ["map_monsters_damage_taken_+%"], ["monster_damage_red"] = ["map_monsters_damage_+%"], ["monster_life_red"] = ["map_monsters_life_+%"],
        ["monster_damage_inc"] = ["map_monsters_damage_+%"], ["monster_life_inc"] = ["map_monsters_life_+%"],
        ["monster_attack_speed"] = ["map_monsters_attack_speed_+%"], ["monster_cast_speed"] = ["map_monsters_cast_speed_+%"], ["monster_move"] = ["map_monsters_movement_speed_+%"],
        ["monster_fire"] = ["map_monsters_%_physical_damage_to_add_as_fire"], ["monster_cold"] = ["map_monsters_%_physical_damage_to_add_as_cold"],
        ["monster_lightning"] = ["map_monsters_%_physical_damage_to_add_as_lightning"], ["monster_chaos"] = ["map_monsters_%_physical_damage_to_add_as_chaos"],
        ["monster_projectiles"] = ["map_monsters_additional_number_of_projecitles"], ["monster_chains"] = ["map_monster_skills_chain_X_additional_times"],
        ["monster_ele_res"] = ["map_monsters_additional_elemental_resistance"], ["monster_chaos_res"] = ["map_monsters_additional_chaos_resistance"],
        ["monster_es"] = ["map_monsters_maximum_life_%_to_add_to_maximum_energy_shield"], ["monster_unstunnable"] = ["map_monsters_cannot_be_stunned"],
        ["monster_steal"] = ["map_monsters_steal_charges"], ["monster_blind"] = ["map_monsters_chance_to_blind_on_hit_%"], ["monster_hexproof"] = ["map_monsters_are_hexproof"],
        ["hex_vuln"] = ["map_player_has_level_X_vulnerability"], ["hex_temporal"] = ["map_player_has_level_X_temporal_chains"], ["hex_eleweak"] = ["map_player_has_level_X_elemental_weakness"],
        ["player_aoe"] = ["map_players_skill_area_of_effect_+%_final"], ["player_flask"] = ["map_player_flask_effect_+%_final"],
        ["player_cooldown"] = ["map_player_cooldown_speed_+%_final"], ["player_recovery"] = ["map_player_life_and_es_recovery_speed_+%_final"],
        ["player_leech"] = ["map_player_maximum_leech_rate_+%"], ["no_block"] = ["map_player_cannot_block", "map_player_cannot_suppress_spell_damage"],
        ["no_regen"] = ["map_players_no_regeneration_including_es"],
        ["monster_pen"] = ["map_monsters_penetrate_elemental_resistances_%"], ["monster_phys_dr"] = ["map_monsters_additional_physical_damage_reduction"],
        ["monster_ailments"] = ["map_monsters_%_chance_to_inflict_status_ailments"],
        ["pack_size"] = ["map_pack_size_+%"], ["rare_packs"] = ["map_number_of_rare_packs_+%"], ["magic_packs"] = ["map_number_of_magic_packs_+%"],
        ["div_cards"] = ["map_divination_card_drop_chance_+%"], ["boss_currency"] = ["map_boss_drops_additional_currency_items"],
        ["rare_fracture"] = ["map_rare_monster_fracture_on_death_chance_%"], ["hunter"] = ["map_players_gain_rare_monster_mods_on_kill_%_chance"], ["greed_pack"] = ["map_pack_size_+%"],
    };

    static readonly Dictionary<string, uint> RogueStatIds = new()
    {
        ["damage"] = Stat.DamagePlusPct, ["attack_speed"] = Stat.AttackSpeedPlusPct, ["cast_speed"] = Stat.BaseCastSpeedPlusPct,
        ["aoe"] = Stat.BaseSkillAreaOfEffectPlusPct, ["crit"] = Stat.CriticalStrikeChancePlusPct, ["move"] = Stat.BaseMovementVelocityPlusPct,
        ["damage_taken"] = Stat.BaseDamageTakenPlusPct, ["projectiles"] = Stat.NumberOfAdditionalProjectiles, ["life"] = Stat.MaximumLifePlusPct,
        ["flask"] = Stat.FlaskEffectPlusPct, ["cooldown"] = Stat.BaseCooldownSpeedPlusPct, ["life_recovery"] = Stat.LifeRecoveryRatePlusPct, ["es_recovery"] = Stat.EnergyShieldRecoveryRatePlusPct,
    };

    // Strand mods (core-supported map stats): name, stat, value per copy, cap, weight.
    static readonly (string Name, uint Stat, int Per, int Cap, int Weight)[] StackMods =
    [
        ("Hardy", Stat.MapMonstersLifePlusPct, 20, 150, 10),
        ("Brutal", Stat.MapMonstersDamagePlusPct, 15, 100, 10),
        ("Rare packs", Stat.MapContainsXAdditionalRarePacks, 1, 4, 6),
        ("Magic packs", Stat.MapContainsXAdditionalMagicPacks, 2, 8, 6),
        ("Crowded", Stat.MapPackSizePlusPct, 10, 50, 6),
        ("Elite", Stat.MapNumberOfRarePacksPlusPct, 20, 100, 5),
    ];

    sealed record RoguePick(string Boon, string Curse, int Size, string? Curse2 = null);   // Curse2: Greed cards (v0.2); old saves: null

    sealed class RogueData
    {
        public List<RoguePick> Picks = [];
        public ulong StealFrom; public List<ItemMod> Steals = [];   // pending: taken in StealFrom, applies in the next Strand
        public ulong ActiveIn; public List<ItemMod> Active = [];     // applied in the Strand instance ActiveIn
        public int Offers; public ulong LastGranted;
        public Dictionary<string, double> Totals = new(StringComparer.Ordinal);
        public (uint Stat, int Value)[] Stats = [];
        public int Tier = 1;
    }

    sealed record RogueChoice(uint Id, RogueEffect Boon, RogueEffect Curse, int Size, RogueEffect? Curse2 = null);

    sealed class OpenOffer
    {
        public required RogueData Owner;
        public int Taking;
        public List<RogueChoice> Choices = [];
        public bool Open, Card;
        public object? PactRerolled;
        public DateTime ClosedAt;
        public uint SkipId;
        public (string Base, string Name, int N)? Cur;
        public List<PactChoice> Pacts = [];
    }

    // Currency choice: a 4th choice in 1 of 4 windows (rolled with the jewels). Taking it = no pick; the stack drops at your
    // feet on entering the next Strand (hideouts show no ground items). In memory only. Amount = Base0 + tier / PerTiers.
    const double CurrencyChoiceChance = 0.25;
    static readonly (string Base, string Name, int Weight, int Base0, int PerTiers)[] CurrencyChoices =
    [
        ("Metadata/Items/Currency/CurrencyRerollRare", "Chaos Orb", 45, 2, 4),
        ("Metadata/Items/Currency/CurrencyUpgradeMagicToRare", "Regal Orb", 22, 1, 6),
        ("Metadata/Items/Currency/CurrencyGemQuality", "Gemcutter's Prism", 15, 1, 8),
        ("Metadata/Items/Currency/CurrencyRemoveMod", "Orb of Annulment", 12, 1, 0),
        ("Metadata/Items/Currency/CurrencyAddModToRare", "Exalted Orb", 4, 1, 0),
        ("Metadata/Items/Currency/CurrencyModValues", "Divine Orb", 2, 1, 0),
    ];
    readonly Dictionary<string, List<(string Base, string Name, int N)>> _pendingCurrency = new(StringComparer.Ordinal);

    static (string Base, string Name, int N) RollCurrency(int tier)
    {
        double roll = Random.Shared.NextDouble() * CurrencyChoices.Sum(c => c.Weight);
        foreach (var c in CurrencyChoices)
            if ((roll -= c.Weight) < 0) return (c.Base, c.Name, c.Base0 + (c.PerTiers > 0 ? tier / c.PerTiers : 0));
        return (CurrencyChoices[0].Base, CurrencyChoices[0].Name, CurrencyChoices[0].Base0);
    }

    // A waiting pick is kept (Escape, Lilly re-opens it) until you enter a new Strand (not the cleared one): then it is lost.
    void ForfeitWaitingPicks(Player player)
    {
        if (InEndless(player)) return;   // Endless: a waiting pick carries to the next zone (Next/exit asks for it first)
        if (ForgeBankKeeps(player)) return;   // Forge Tribute bank (Phase 12)
        var r = Of(player).Rogue;
        int lost;
        lock (r) { lost = r.Offers; r.Offers = 0; }
        PactForfeit(player);
        if (lost == 0) return;
        lock (_offers) if (_offers.TryGetValue(CharacterKey(player), out var o)) { o.Choices = []; o.Cur = null; o.SkipId = 0; }
        Save();
        _ = PushState(player);
        _mod.Log($"endlessstrand {Name(player)}: {lost} waiting pick(s) lost on entering a new Strand");
    }

    async Task DropPendingCurrency(Player player)
    {
        List<(string Base, string Name, int N)>? list;
        lock (_pendingCurrency) if (!_pendingCurrency.Remove(CharacterKey(player), out list)) return;
        try
        {
            await Task.Delay(1500, _stopping);   // let the area finish entering
            if (Game.ItemsFor(player) is not ItemCatalog items) return;
            var (px, py) = Program.PlayerOf(player).Position;
            int k = 0;
            foreach (var c in list)
                if (items.Find(c.Base) is { Supported: true } type)
                {
                    await DropItem(player, ItemCatalog.Create(type) with { StackSize = (ushort)c.N }, c.Name, (px + 6 + k, py + 6));
                    k += 2;
                    _mod.Log($"endlessstrand {Name(player)}: currency choice dropped: {c.Name} x{c.N}");
                }
        }
        catch (Exception e) { _mod.Log($"endlessstrand: currency choice drop failed: {e.GetBaseException().Message}"); }
    }
    readonly Dictionary<string, OpenOffer> _offers = new(StringComparer.Ordinal);
    readonly HashSet<ulong> _rogueAnnounced = [];
    // Do not recycle old button ids when the mod reloads on a live connection.
    static readonly uint[] ChoiceIds = LeceKept("choice-ids", () => new uint[] { 0x7E5A0000 });
    static uint NextChoiceId() => Interlocked.Increment(ref ChoiceIds[0]);

    // Proof lines: the first time a pick changes something in a Strand instance, one log line (instance, what).
    readonly HashSet<(ulong, string)> _rogueProof = [];
    void Proof(Player player, string what, string line)
    {
        lock (_rogueProof) if (!_rogueProof.Add((player.InstanceNumber, what))) return;
        _mod.Log($"endlessstrand {Name(player)}: rogue {what} applied in {player.InstanceNumber}: {line}");
    }

    // One pick per cleared Strand: from the boss kill, or on the way home (a clear the kill event missed).
    void GrantPick(Player player, string from)
    {
        var p = Of(player);
        ulong cleared = p.ClearedInstance;
        if (cleared == 0) return;
        int waiting;
        lock (p.Rogue)
        {
            if (p.Rogue.LastGranted == cleared) return;
            p.Rogue.LastGranted = cleared;
            waiting = ++p.Rogue.Offers;
        }
        PactOnGrant(player, p.Depth);   // every 5th Depth: a Pact pick (Pacts)
        Save();
        _mod.Log($"endlessstrand {Name(player)}: pick earned for {cleared} ({from}, {waiting} waiting)");
    }

    static RogueEffect? BoonBy(string name) => name == "Greed" ? Greed : Boons.FirstOrDefault(b => b.Name == name);
    static RogueEffect? CurseBy(string name) => Curses.FirstOrDefault(c => c.Name == name);
    static int Value(RogueEffect e, int size, int tier = 1) => (int)Math.Round(e.Fixed ? e.Per
        : e.Per * size * (1 + (Array.IndexOf(Curses, e) >= 0 ? CurseTierStep : LootBoons.Contains(e.Name) ? LootBoonTierStep : BoonTierStep) * (Math.Max(1, tier) - 1)));
    static string Describe(RogueEffect e, int size, int tier = 1) => string.Format(e.Text, e.Text.Contains(" less ") || e.Text.Contains(" reduced ") ? Math.Abs(Value(e, size, tier)) : Value(e, size, tier));
    int TierOf(Player player) => StrandTier(Of(player).Depth + 1);

    // Live tier: totals follow the Strand about to open (WithStacks) and the hideout (tracker, pick window).
    void RogueRetier(Player player, int depth)
    {
        var r = Of(player).Rogue;
        int t = StrandTier(depth); bool changed;
        lock (r) { changed = r.Tier != t; r.Tier = t; }
        if (!changed) return;
        RogueRecompute(r);
        _ = RoguePushStats(player);
    }

    // ---- Saves: fields 9..12 of endlessstrand.txt ----
    static string RogueSave(RogueData r)
    {
        lock (r)
        {
            static string Mods(ulong at, List<ItemMod> mods) => mods.Count == 0 ? "" : at + "/" + string.Join("/", mods.Select(m => m.Hash + ":" + string.Join(";", m.Values)));
            return string.Join("|", string.Join(",", r.Picks.Select(p => p.Curse2 is null ? $"{p.Boon}.{p.Curse}.{p.Size}" : $"{p.Boon}.{p.Curse}.{p.Size}.{p.Curse2}")), Mods(r.StealFrom, r.Steals), Mods(r.ActiveIn, r.Active), $"{r.Offers},{r.LastGranted},{ProcessStamp().Replace(':', '-')}");
        }
    }

    static void RogueLoad(RogueData r, string[] f, int at)
    {
        static (ulong, List<ItemMod>) Mods(string s)
        {
            var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !ulong.TryParse(parts[0], out ulong where)) return (0, []);
            var list = new List<ItemMod>();
            foreach (var m in parts.Skip(1))
            {
                var hv = m.Split(':');
                if (hv.Length == 2 && ushort.TryParse(hv[0], out ushort hash))
                    list.Add(new ItemMod(ModSection.Explicit, hash, hv[1].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => int.TryParse(v, out int n) ? n : 0).ToArray()));
            }
            return (where, list);
        }
        if (f.Length > at)
            foreach (var p in f[at].Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (p.Split('.') is [var b0, var c0, var s, ..] pp && (b0 switch { "Wisdom" => "Vigor", "Executioner" => "Diviner", "Bulwark" => "Swarm", "Culling" => "Teeming", _ => b0 }) is var b && (c0 switch { "Exposed" => "Piercing", "Drained" => "Armoured", "Hexproof" => "Volatile", "Dim" => "Armoured", _ => c0 }) is var c && BoonBy(b) is not null && CurseBy(c) is not null && int.TryParse(s, out int size)
                    && size is >= 1 and <= 3 && (b == "Greed" ? pp.Length == 4 && pp[3] != c && CurseBy(pp[3]) is not null : pp.Length == 3))
                    r.Picks.Add(new RoguePick(b, c, size, pp.Length == 4 ? pp[3] : null));
        if (f.Length > at + 1) (r.StealFrom, r.Steals) = Mods(f[at + 1]);
        if (f.Length > at + 2) (r.ActiveIn, r.Active) = Mods(f[at + 2]);
        if (f.Length > at + 3 && f[at + 3].Split(',') is [var o, var g, ..] parts)
        {
            int.TryParse(o, out r.Offers);
            ulong.TryParse(g, out r.LastGranted);
            // Instance numbers restart with the server: from an earlier run they mean nothing (pending steals apply next Strand).
            if (parts.Length < 3 || parts[2] != ProcessStamp().Replace(':', '-'))
            {
                r.LastGranted = 0; r.StealFrom = 0;
                r.Active.Clear(); r.ActiveIn = 0;
            }
        }
        RogueRecompute(r);
    }

    static void RogueRecompute(RogueData r)
    {
        lock (r)
        {
            var t = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var p in r.Picks)
                foreach (var e in PickEffects(p))
                    if (e is not null) foreach (var k in e.Keys) t[k] = t.GetValueOrDefault(k) + Value(e, p.Size, r.Tier);
            foreach (var k in t.Keys.ToList()) if (RogueCaps.TryGetValue(k, out var cap)) t[k] = Math.Clamp(t[k], cap.Min, cap.Max);
            r.Totals = t;
            r.Stats = [.. t.Where(e => RogueStatIds.ContainsKey(e.Key) && Math.Round(e.Value) != 0).Select(e => (RogueStatIds[e.Key], (int)Math.Round(e.Value)))];
        }
    }

    double RogueTotal(Player player, string key) { var r = Of(player).Rogue; lock (r) return r.Totals.GetValueOrDefault(key); }

    // ---- Strand mods ----
    static int StableHash(string s) { unchecked { int h = (int)2166136261; foreach (char c in s) h = (h ^ c) * 16777619; return h & 0x7fffffff; } }

    // Same character, same order: losing Depth drops the newest Strand mods, regaining it brings the same ones back.
    static List<int> StackRolls(string name, int depth)
    {
        int n = Math.Min(StackMax, Math.Max(0, depth) / StackEvery);
        var rng = new Random(StableHash(name));
        var counts = new int[StackMods.Length];
        var picked = new List<int>();
        for (int i = 0; i < n; i++)
        {
            var options = Enumerable.Range(0, StackMods.Length).Where(j => (counts[j] + 1) * StackMods[j].Per <= StackMods[j].Cap)
                .Select(j => (j, w: StackMods[j].Weight / Math.Pow(2, counts[j]))).ToList();
            if (options.Count == 0) break;
            double roll = rng.NextDouble() * options.Sum(o => o.w);
            int pick = options[^1].j;
            foreach (var o in options) if ((roll -= o.w) < 0) { pick = o.j; break; }
            counts[pick]++;
            picked.Add(pick);
        }
        return picked;
    }

    // The Strand's map mods: the Strand mods for its Depth plus the picks' monster curses (core applies map monster life and
    // damage to every monster, and the map panel lists them).
    MapMods? WithStacks(Player player, MapMods? baseMods, int depth)
    {
        RogueRetier(player, depth);
        var rolls = StackRolls(CharacterKey(player), depth);
        var picked = new List<(string Key, int Value)>();
        var r = Of(player).Rogue;
        lock (r) foreach (var (key, _) in RogueMapStats) if ((key != "greed_pack" || depth >= GreedPackDepth) && Math.Round(r.Totals.GetValueOrDefault(key)) is var v && v != 0) picked.Add((key, (int)v));
        if (rolls.Count == 0 && picked.Count == 0) return baseMods;
        var stats = new Dictionary<uint, int>(baseMods?.Stats ?? new Dictionary<uint, int>());
        foreach (var (key, v) in picked)
            foreach (var name in RogueMapStats[key]) { uint st = Stat.Of(name); stats[st] = stats.GetValueOrDefault(st) + v; }
        bool endless = InEndless(player);   // Endless has its own ramp: the Strand mods' danger on top was double (their quantity/rarity stay)
        if (!endless) foreach (int j in rolls) stats[StackMods[j].Stat] = stats.GetValueOrDefault(StackMods[j].Stat) + StackMods[j].Per;
        stats[Stat.MapItemDropQuantityPlusPct] = stats.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct) + StackQuantity * rolls.Count;
        stats[Stat.MapItemDropRarityPlusPct] = stats.GetValueOrDefault(Stat.MapItemDropRarityPlusPct) + StackRarity * rolls.Count;
        if (!endless) StrandLootRoll(player, depth, stats);   // per-Strand quantity/rarity roll (GearBoost.cs)
        _mod.Log($"endlessstrand {Name(player)}: depth {depth} Strand mods {(endless ? "off (Endless)" : StackLine(rolls))}; rogue map stats T{StrandTier(depth)}: {(picked.Count == 0 ? "none" : string.Join(", ", picked.Select(p => $"{p.Key} {p.Value:+0;-0}")))}");
        return new MapMods(stats, baseMods?.Quality ?? 0);
    }

    static string StackLine(List<int> rolls) => rolls.Count == 0 ? "none" :
        string.Join(", ", rolls.GroupBy(j => j).Select(g => g.Count() > 1 ? $"{StackMods[g.Key].Name} x{g.Count()}" : StackMods[g.Key].Name))
        + $" (+{StackQuantity * rolls.Count}% quantity, +{StackRarity * rolls.Count}% rarity)";

    // Apply only to maps opened by this mod. The device UI uses the MapOpening hook below.
    MapMods? StrandOpeningMods(Player player, MapMods? mods, int depth)
    {
        if (!InEndless(player) && RogueWaiting(player) > 0 && KnownLece(player))
            _ = Lece(player, "EndlessBanner", $"{{\"text\":{J(PickWarnBanner)},\"seconds\":6}}");
        return WithPacts(player, WithStacks(player, mods, depth), depth);
    }

    // ---- Pick 1 of 3 ----

    List<RogueChoice> RollOffer(Player player)
    {
        var r = Of(player).Rogue;
        var rng = Random.Shared;
        var choices = new List<RogueChoice>();
        var usedBoons = new HashSet<string>(); var usedCurses = new HashSet<string>();
        for (int size = 1; size <= 3; size++)
        {
            var boon = RogueRoll(Boons, r, size, rng, usedBoons, true);
            var curse = RogueRoll(Curses, r, size, rng, usedCurses, false);
            usedBoons.Add(boon.Name); usedCurses.Add(curse.Name);
            choices.Add(new RogueChoice(NextChoiceId(), boon, curse, size));
        }
        bool forced; lock (_greedNext) forced = _greedNext.Remove(CharacterKey(player));
        if (GreedEnabled && !InEndless(player) && (forced || rng.NextDouble() < GreedChance))   // Greed card (v0.2): replaces one card, keeps its curse, adds a second
        {
            int gi = rng.Next(choices.Count);
            var g = choices[gi];
            var curse2 = RogueRoll(Curses, r, g.Size, rng, usedCurses, false);
            usedCurses.Add(curse2.Name);
            choices[gi] = g with { Boon = Greed, Curse2 = curse2 };
        }
        if (TreeRank(CharacterKey(player), "keeneye") > 0)   // Keen Eye (Tree): a 4th jewel of a random size
        {
            int size = rng.Next(1, 4);
            choices.Add(new RogueChoice(NextChoiceId(), RogueRoll(Boons, r, size, rng, usedBoons, true), RogueRoll(Curses, r, size, rng, usedCurses, false), size));
        }
        return choices;
    }

    static RogueEffect RogueRoll(RogueEffect[] pool, RogueData r, int size, Random rng, HashSet<string> used, bool boon)
    {
        Dictionary<string, double> totals; List<RoguePick> picks;
        lock (r) { totals = new(r.Totals); picks = [.. r.Picks]; }
        var options = pool.Where(e => size >= e.MinSize && !used.Contains(e.Name)
                && !e.Keys.All(k => RogueCaps.TryGetValue(k, out var cap) && (e.Per > 0 ? totals.GetValueOrDefault(k) >= cap.Max : totals.GetValueOrDefault(k) <= cap.Min)))
            .Select(e => (e, w: e.Weight / Math.Pow(2, picks.Count(p => boon ? p.Boon == e.Name : p.Curse == e.Name || p.Curse2 == e.Name)))).ToList();
        if (options.Count == 0) options = pool.Where(e => size >= e.MinSize && !used.Contains(e.Name)).Select(e => (e, w: 1.0)).ToList();
        if (options.Count == 0) options = pool.Where(e => size >= e.MinSize).Select(e => (e, w: 1.0)).ToList();
        double roll = rng.NextDouble() * options.Sum(o => o.w);
        foreach (var o in options) if ((roll -= o.w) < 0) return o.e;
        return options[^1].e;
    }

    Item? ChoiceItem(Player player, ItemCatalog items, RogueChoice c)
    {
        var type = ChoiceBases.Select(id => items.Find(id)).FirstOrDefault(t => t is { Supported: true });
        if (type is null) return null;
        var mods = new List<ItemMod>();
        // Boon lines in the explicit section (blue), curse lines in the Scourge section (the client's red-orange).
        foreach (var (e, section) in (c.Boon.Name == "Greed" ? GreedShown(Of(player).Depth + 1) : new[] { c.Boon }).Select(b => (b, ModSection.Explicit))
            .Concat(new[] { c.Curse, c.Curse2 }.OfType<RogueEffect>().Select(k => (k, ModSection.Scourge))))
        {
            int v = Value(e, c.Size, TierOf(player));
            string[] slots = e.Slots.Length == 0 ? Array.Empty<string>() : e.Slots.Split(',');
            for (int i = 0; i < e.Rows.Length; i++)
            {
                int[] vals = i < slots.Length ? slots[i].Select(ch => ch == 'v' ? v : 0).ToArray() : new[] { v };
                mods.Add(new ItemMod(section, e.Rows[i], [.. vals]));
            }
        }
        IReadOnlyList<uint> name = [];
        try
        {
            if (Game.RollsFor(player) is ItemRolls rolls) name = rolls.RareName(type, Random.Shared);
        }
        catch { }
        return ItemCatalog.Create(type) with { Rarity = ItemRarity.Rare, Identified = true, Mods = mods, NameWords = name };
    }

    async Task OpenOfferLater(Player player, int delayMs)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, _stopping);
            await OpenRogueOffer(player);
        }
        catch (Exception e) { _mod.Log($"endlessstrand: pick window failed: {e.GetBaseException().Message}"); }
    }

    async Task<string?> OpenRogueOffer(Player player, bool fromLilly = false)
    {
        var r = Of(player).Rogue;
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || !CanPickHere(player)) return "not available here";
        if (r.Offers <= 0) return "no pick waiting";
        if (player.NpcRewardOffer is not null || player.InNpcTalk && !fromLilly) return "another window is open";
        if (fromLilly) player.InNpcTalk = false;   // her dialogue gives way to the window, as a quest reward's does
        OpenOffer o;
        lock (_offers)
        {
            if (!_offers.TryGetValue(CharacterKey(player), out o!) || o.Owner != r)
                _offers[CharacterKey(player)] = o = new OpenOffer { Owner = r };
            if (Volatile.Read(ref o.Taking) != 0) return "already open";
            if (o.Open && !o.Card) return "already open";
            if (o.Choices.Count == 0 && o.Pacts.Count == 0 && PactDue(player)) o.Pacts = RollPacts(player);   // Pact pick (Pacts)
            if (o.Choices.Count == 0 && o.Pacts.Count == 0)
            {
                o.Choices = RollOffer(player);
                o.Cur = Random.Shared.NextDouble() < CurrencyChoiceChance + TreeValue(CharacterKey(player), "charmed") / 100.0 ? RollCurrency(TierOf(player)) : null;   // Charmed (Tree)
            }
        }
        if (o.Open && o.Card) { await Lece(player, "PickOffer", CardOfferJson(player, o)); return null; }
        if (o.Pacts.Count > 0) return await OpenPactOffer(player, o);
        if (Game.ItemsFor(player) is not ItemCatalog items) return "item data not found";
        var built = o.Choices.Select(c => (c.Id, Item: ChoiceItem(player, items, c))).Where(c => c.Item is not null).Select(c => (c.Id, c.Item!)).ToList();
        if (built.Count != o.Choices.Count) return "jewel base not in the item data";
        o.SkipId = 0;
        if (o.Cur is { } cur && items.Find(cur.Base) is { Supported: true } curType)
        {
            o.SkipId = NextChoiceId();
            built.Add((o.SkipId, ItemCatalog.Create(curType) with { StackSize = (ushort)cur.N }));
            _mod.Log($"endlessstrand {Name(player)}: currency choice in the window: {cur.Name} x{cur.N}");
        }
        if (CardWindowEnabled && KnownLece(player)) return await OpenCardOffer(player, o);   // polish job 3: our own card window (Cards)
        var ip = Program.PlayerOf(player);
        o.Open = true;
        await ip.Send(InstanceInventories.AddInventory(0x600, NpcShops.Tab, NpcShops.Manager, QuestRewardCatalog.Arrange(built, items)), $"0x00c0 Endless Strand pick: {built.Count} choices");
        await ip.Send(InstanceNpcs.OpenQuestReward(0x600, PickOfferRow), "0x0087 Endless Strand pick window");
        _mod.Log($"endlessstrand {Name(player)}: pick window opened (league {Program.LeagueFor(player).Id}, {r.Offers} waiting): {string.Join(" | ", o.Choices.Select(c => $"{c.Boon.Name} {Value(c.Boon, c.Size, TierOf(player))} / {c.Curse.Name} {Value(c.Curse, c.Size, TierOf(player))}{(c.Curse2 is { } k2 ? $" + {k2.Name} {Value(k2, c.Size, TierOf(player))}" : "")}"))}");
        return null;
    }

    async Task CloseRogueWindow(Player player, OpenOffer o, string why)
    {
        if (o.Card) { await CloseCardOffer(player, o, why); return; }   // Cards
        o.Open = false;
        o.ClosedAt = DateTime.UtcNow;
        var ip = Program.PlayerOf(player);
        var ids = o.Choices.Select(c => c.Id).ToList();
        if (o.SkipId != 0) ids.Add(o.SkipId);
        ids.AddRange(o.Pacts.Select(p => p.Id));
        await ip.Send(InstanceItems.InventoryChange(0x600, 1, [.. ids], [], NpcShops.Manager), $"0x00bf Endless Strand pick: choices removed ({why})");
        await ip.Send(InstanceNpcs.Talk(0), "0x0084 Endless Strand pick: dialogue ended");
    }

    async Task<bool> TakePick(Player player, uint itemId)
    {
        OpenOffer? o;
        lock (_offers) _offers.TryGetValue(CharacterKey(player), out o);
        if (o is not { Open: true }) return false;
        if (Interlocked.Exchange(ref o.Taking, 1) != 0) return true;
        try
        {
            if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || player.PendingTransfer is not null || !o.Open || Of(player).Rogue != o.Owner
                || o.Owner.Offers <= 0 || !CanPickHere(player)) return true;
            return await TakeOfferedPick(player, o, itemId);
        }
        finally { Volatile.Write(ref o.Taking, 0); }
    }

    async Task<bool> TakeOfferedPick(Player player, OpenOffer o, uint itemId)
    {
        if (o.Pacts.Count > 0) return await TakePact(player, o, itemId);
        var c = o.Choices.FirstOrDefault(x => x.Id == itemId);
        if (c is null && o.SkipId != 0 && itemId == o.SkipId)
        {
            var rs = Of(player).Rogue;
            var cur = o.Cur!.Value;
            if (o.Card) return await CardCurrencyToInventory(player, o, cur);
            int leftS;
            lock (rs) { rs.Offers = Math.Max(0, rs.Offers - 1); leftS = rs.Offers; }
            lock (_pendingCurrency)
            {
                if (!_pendingCurrency.TryGetValue(CharacterKey(player), out var pend)) _pendingCurrency[CharacterKey(player)] = pend = [];
                pend.Add(cur);
            }
            Save();
            await CloseRogueWindow(player, o, "skipped");
            lock (_offers) { o.Choices = []; o.SkipId = 0; o.Cur = null; }
            _mod.Log($"endlessstrand {Name(player)}: took currency {cur.Name} x{cur.N} instead of a pick (drops on entering the next Strand), {leftS} waiting");
            _ = PushState(player);
            if (leftS > 0) _ = OpenOfferLater(player, 800);
            return true;
        }
        if (c is null) return true;   // our window is up: never let a stray id reach the vendor code
        var p = Of(player);
        var r = p.Rogue;
        int held, left;
        lock (r)
        {
            r.Picks.Add(new RoguePick(c.Boon.Name, c.Curse.Name, c.Size, c.Curse2?.Name));
            r.Offers = Math.Max(0, r.Offers - 1);
            held = r.Picks.Count; left = r.Offers;
        }
        RogueRecompute(r);
        Save();
        await CloseRogueWindow(player, o, "picked");
        lock (_offers) { o.Choices = []; o.SkipId = 0; o.Cur = null; }
        _mod.Log($"endlessstrand {Name(player)}: picked {c.Boon.Name} {Value(c.Boon, c.Size, TierOf(player))} / {c.Curse.Name} {Value(c.Curse, c.Size, TierOf(player))}{(c.Curse2 is { } k2 ? $" + {k2.Name} {Value(k2, c.Size, TierOf(player))}" : "")} (size {c.Size}), {held} held, totals {RogueTotalsLine(r)}");
        _ = RoguePushStats(player);
        _ = PushState(player);
        if (left > 0) _ = OpenOfferLater(player, 800);
        return true;
    }

    static string RogueTotalsLine(RogueData r)
    {
        lock (r) return r.Totals.Count == 0 ? "none" : string.Join(", ", r.Totals.Where(t => t.Value != 0).Select(t => $"{t.Key} {t.Value:+0;-0}"));
    }

    // ---- Tracker lines (LECE StrandState "picks"): per-effect totals, b = boon (blue), c = curse (red-orange),
    // s = stolen mods (gold), m = Strand mods (parchment). ----
    static readonly (string Key, string Text)[] TrackerTexts =
    [
        ("damage", "{0}% damage"), ("aoe", "{0}% area of effect"), ("crit", "{0}% critical strike chance"),
        ("move", "{0}% movement speed"), ("damage_taken", "{0}% damage taken"), ("projectiles", "{0} projectile"),
        ("rarity", "{0}% item rarity"), ("quantity", "{0}% item quantity"), ("experience", "{0}% experience"), ("life", "{0}% maximum life"),
        ("monster_taken_more", "Monsters take {0}% more damage"), ("monster_life_less", "Monsters have {0}% less life"),
        ("monster_damage_less", "Monsters deal {0}% less damage"), ("player_aoe", "{0}% area of effect (final)"),
        ("player_flask", "{0}% flask effect (final)"), ("player_cooldown", "{0}% cooldown recovery (final)"),
        ("player_recovery", "{0}% life/ES recovery (final)"), ("player_leech", "{0}% maximum leech rate"),
        ("monster_life_more", "Monsters have {0}% more life"), ("monster_damage_more", "Monsters deal {0}% more damage"),
        ("monster_attack_speed", "Monsters {0}% attack/cast speed"), ("monster_move", "Monsters {0}% movement speed"),
        ("monster_fire", "Monsters {0}% phys as fire"), ("monster_cold", "Monsters {0}% phys as cold"),
        ("monster_lightning", "Monsters {0}% phys as lightning"), ("monster_chaos", "Monsters {0}% phys as chaos"),
        ("monster_projectiles", "Monsters {0} projectile"), ("monster_chains", "Monster skills {0} chain"),
        ("monster_ele_res", "Monsters {0}% elemental/chaos res"), ("monster_es", "Monsters {0}% life as ES"),
        ("monster_unstunnable", "Monsters cannot be stunned"), ("monster_steal", "Monsters steal charges"),
        ("monster_blind", "Monsters {0}% blind on hit"), ("monster_hexproof", "Monsters are hexproof"),
        ("hex_vuln", "Vulnerability level {0}"), ("hex_temporal", "Temporal Chains level {0}"), ("hex_eleweak", "Elemental Weakness level {0}"),
        ("monster_pen", "Monsters penetrate {0}% elemental res"), ("monster_phys_dr", "Monsters {0}% phys damage reduction"),
        ("monster_ailments", "Monsters {0}% ignite/freeze/shock chance"),
        ("monster_taken_inc", "Monsters take {0}% increased damage"), ("monster_damage_red", "Monsters deal {0}% reduced damage"),
        ("monster_life_red", "Monsters have {0}% reduced life"), ("monster_damage_inc", "Monsters deal {0}% increased damage"),
        ("monster_life_inc", "Monsters have {0}% increased life"), ("flask", "{0}% flask effect"), ("cooldown", "{0}% cooldown recovery rate"),
        ("life_recovery", "{0}% life recovery rate"), ("es_recovery", "{0}% ES recovery rate"),
        ("greed_quantity", "Greed: {0}% item quantity"), ("greed_rarity", "Greed: {0}% item rarity"), ("greed_pack", "Greed: {0}% pack size (Depth 68+)"),
    ];

    string RoguePicksJson(Player player)
    {
        var r = Of(player).Rogue;
        int depth = Of(player).Depth + 1;
        var lines = new List<(string T, string C)>();
        var catalog = Game.MonsterModRolls.Mods;
        string ModName(ItemMod a) => catalog.ByHash(a.Hash) is { } row ? (row.Name.Length > 0 ? row.Name : row.Id) : a.Hash.ToString();
        lock (r)
        {
            static bool Bad(string key, double v) => key is not ("monster_taken_more" or "monster_taken_inc") && (key.StartsWith("monster_") || key.StartsWith("hex_")
                || key is "damage_taken" or "no_block" or "no_regen") ? v > 0 : v < 0;
            static string Fmt(string text, double v) => text.Contains(" less ") || text.Contains(" reduced ") ? Math.Abs(v).ToString("0") : text.Contains("level") ? v.ToString("0") : v.ToString("+0;-0");
            double atk = r.Totals.GetValueOrDefault("attack_speed"), cast = r.Totals.GetValueOrDefault("cast_speed");
            if (atk != 0 || cast != 0)
                lines.Add((atk == cast ? $"{atk:+0;-0}% attack and cast speed" : $"{atk:+0;-0}% attack, {cast:+0;-0}% cast speed", Bad("attack_speed", atk + cast) ? "c" : "b"));
            foreach (var (key, text) in TrackerTexts)
                if ((key != "greed_pack" || depth >= GreedPackDepth) && r.Totals.GetValueOrDefault(key) is var v && Math.Round(v) != 0)
                    lines.Add((string.Format(text, Fmt(text, v)), Bad(key, v) ? "c" : "b"));
            lines.Sort((x, y) => string.CompareOrdinal(x.C, y.C));   // boons first, then curses
            if (r.Active.Count > 0) lines.Add(("Stolen: " + string.Join(", ", r.Active.Select(ModName)), "s"));
            // Pending steals ("Next Strand: …") no longer listed (design, Dec 8): they show as "Stolen:" once applied.
        }
        lines.AddRange(PactTrackerLines(player));
        int stacks = StackRolls(CharacterKey(player), Of(player).Depth + 1).Count;
        if (stacks > 0) lines.Add(($"Strand mods: {stacks}  (+{StackQuantity * stacks}% qty, +{StackRarity * stacks}% rarity)", "m"));
        return "[" + string.Join(",", lines.Select(l => $"{{\"t\":{J(l.T)},\"c\":\"{l.C}\"}}")) + "]";
    }

    // ---- Champion steal ----
    void StealFromChampion(Player player, MonsterInfo info)
    {
        SpawnedMonster? m;
        lock (player.Area.Monsters) m = Game.InstanceMonsters(player).FirstOrDefault(x => x.ObjectId == info.ObjectId);
        if (m is null) { _mod.Log($"endlessstrand {Name(player)}: champion {info.ObjectId} not found for the steal"); return; }
        StealAffix(player, m, "champion");
    }

    bool StealAffix(Player player, SpawnedMonster m, string from)
    {
        var catalog = Game.MonsterModRolls.Mods;
        var eligible = StolenMods.EligibleAffixes(m.Mods, catalog).Where(a => catalog.ByHash(a.Hash) is { Stats.Count: > 0 }).ToList();
        if (eligible.Count == 0) { _mod.Log($"endlessstrand {Name(player)}: {from} has no affix to steal"); return false; }
        var r = Of(player).Rogue;
        string name;
        lock (r)
        {
            if (r.StealFrom != player.InstanceNumber) { r.Steals.Clear(); r.StealFrom = player.InstanceNumber; }
            var fresh = eligible.Where(a => r.Steals.All(s => s.Hash != a.Hash)).ToList();
            if (r.Steals.Count >= StealMax + TreeRank(CharacterKey(player), "lodestar") || fresh.Count == 0) return false;   // Lodestar (Tree)
            var a = fresh[Random.Shared.Next(fresh.Count)];
            r.Steals.Add(new ItemMod(ModSection.Explicit, a.Hash, [.. a.Values]));
            name = catalog.ByHash(a.Hash) is { } row ? (row.Name.Length > 0 ? row.Name : row.Id) : a.Hash.ToString();
        }
        Save();
        _ = PushState(player);
        _mod.Log($"endlessstrand {Name(player)}: stole {name} from the {from} (pending, {r.Steals.Count}/{StealMax + TreeRank(CharacterKey(player), "lodestar")})");
        _ = Say(player, $"Stolen: {name}. Yours for the whole next Strand (death takes it).", "Champion steal");
        return true;
    }

    async Task ApplySteals(Player player)
    {
        try
        {
            await Task.Delay(1200, _stopping);
            if (player.Closed || player.LeavingArea || !IsStrand(player)) return;
            var r = Of(player).Rogue;
            ulong here = player.InstanceNumber;
            bool fresh = false, changed = false;
            List<ItemMod> active;
            lock (r)
            {
                if (r.Steals.Count > 0 && r.StealFrom != here) { r.Active = r.Steals; r.ActiveIn = here; r.Steals = []; r.StealFrom = 0; fresh = changed = true; }
                else if (r.Active.Count > 0 && r.ActiveIn != here) { r.Active = []; r.ActiveIn = 0; changed = true; }
                active = r.ActiveIn == here ? [.. r.Active] : [];
            }
            if (changed) { Save(); _ = PushState(player); }
            if (active.Count == 0) return;
            var catalog = Game.MonsterModRolls.Mods;
            player.StolenMods.Steal(new MonsterModSet(active, [], MonsterModEffects.None), catalog, player.Frames.Now(player), StealSeconds);
            string names = string.Join(", ", active.Select(a => catalog.ByHash(a.Hash) is { } row ? (row.Name.Length > 0 ? row.Name : row.Id) : a.Hash.ToString()));
            _mod.Log($"endlessstrand {Name(player)}: steal applied in {here} ({(fresh ? "new" : "re-entry")}): {names}, {StealSeconds:0} s");
            if (fresh) _ = Say(player, $"Champion's gift for this Strand: {names}.", "Champion steal");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: steal apply failed: {e.GetBaseException().Message}"); }
    }

    // ---- Stats ----
    async Task RoguePushStats(Player player)
    {
        RebuildPools(player);   // max life (Vigor) is a pool: rebuilt now, not on the next area (Tree)
        try
        {
            await Game.SendCharacterStats(player, PlayerStatChange.Sources);
        }
        catch (Exception e) { _mod.Log($"endlessstrand: rogue stats push failed: {e.GetBaseException().Message}"); }
    }

    int WipeRogue(Player player, int keep = 0)
    {
        var r = Of(player).Rogue;
        int n;
        lock (r)
        {
            var kept = keep > 0 ? r.Picks.OrderByDescending(p => p.Size).Take(keep).ToList() : [];   // Stubborn Fate (Tree)
            n = r.Picks.Count - kept.Count + r.Steals.Count + r.Active.Count;
            r.Picks.Clear(); r.Picks.AddRange(kept); r.Steals.Clear(); r.Active.Clear(); r.StealFrom = 0; r.ActiveIn = 0;
        }
        lock (_offers) _offers.Remove(CharacterKey(player));
        RogueRecompute(r);
        Save();
        _ = PushState(player);
        return n;
    }

    void HookRogue(string id)
    {

        // The device window path (re-roll, no Strand open): the Loop set the Opening; the Strand mods are added on top.
        GameEvents.MapOpening.Add(id, request =>
        {
            if (request.Campaign || request.Opening is not { } o || o.Area.Name != "Endless Strand") return;
            request.Opening = o with { Mods = WithPacts(request.Player, WithStacks(request.Player, o.Mods, Of(request.Player).Depth + 1), Of(request.Player).Depth + 1) ?? o.Mods };
        });

        // Picks: the window's ordinary buy messages. Vendors passes through buys when it has no shop or reward open.
        foreach (ushort op in new[] { InstanceNpcs.BuyId, InstanceNpcs.CtrlBuyId })
        {
            ushort code = op;
            GameEvents.Packet(code).Add(id, async (player, bytes) =>
            {
                OpenOffer? o;
                lock (_offers) _offers.TryGetValue(CharacterKey(player), out o);
                if (o is not { Open: true } || o.Card) return false;   // the card window never takes vendor buys
                uint item = code == InstanceNpcs.BuyId ? InstanceNpcs.ReadBuy(bytes).ItemId
                    : InstanceNpcs.ReadCtrlBuy(bytes).ItemId;
                return await TakePick(player, item);
            });
        }

        // Escape: the pick stays waiting (Lilly, next hideout entry, /rogue offer) until a new Strand is entered.
        GameEvents.RewardClosing.Add(id, async player =>
        {
            OpenOffer? o;
            lock (_offers) _offers.TryGetValue(CharacterKey(player), out o);
            if (o is not { Open: true }) return false;
            await CloseRogueWindow(player, o, "closed");
            _mod.Log($"endlessstrand {Name(player)}: pick window closed, the pick waits");
            _ = Say(player, "Pick waiting: the Reward button opens it. It is lost once you enter the next Strand.", "Strand pick");
            return true;
        });

        // Lilly re-opens a waiting pick (the Milestones hook runs first: quest rewards and the ascendancy picker come before it).
        GameEvents.NpcTalk.Add(id, async (player, npcId, npc) =>
        {
            if (!LillyOpensPick || !npc.Npc.Id.Equals(LillyHideout, StringComparison.OrdinalIgnoreCase) || Of(player).Rogue.Offers <= 0) return false;
            string? why = await OpenRogueOffer(player, fromLilly: true);
            if (why is not null) _mod.Log($"endlessstrand {Name(player)}: Lilly pick not opened: {why}");
            return why is null;
        });

        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var r = Of(player).Rogue;
            if (Game.OwnHideout(player))
            {
                RogueRetier(player, Of(player).Depth + 1);
                GrantPick(player, "hideout");
                if (r.Offers > 0) _ = OpenOfferLater(player, OfferDelayMs);
                return;
            }
            if (!IsStrand(player)) return;
            RogueRetier(player, Of(player).Depth + 1);
            _ = ApplySteals(player);
            if (player.InstanceNumber != Of(player).ClearedInstance)
            {
                ForfeitWaitingPicks(player);
                _ = DropPendingCurrency(player);
            }
            bool first;
            lock (_rogueAnnounced) first = _rogueAnnounced.Add(player.InstanceNumber);
            if (!first) return;
            List<int> stacks = InEndless(player) ? [] : StackRolls(CharacterKey(player), Of(player).Depth + 1);
            int picks; lock (r) picks = r.Picks.Count;
            if (picks > 0) _mod.Log($"endlessstrand {Name(player)}: rogue totals in {player.InstanceNumber}: {RogueTotalsLine(r)}");
            if (stacks.Count > 0 || picks > 0)
                await Say(player, $"Strand mods: {StackLine(stacks)}.{(picks > 0 ? $" Picks held: {picks}." : "")}", "Strand mods");
        });

        // ClearRun grants the pick before the player can request the next Strand.
        GameEvents.MonsterKilled.Add(id, async kill =>
        {
            if (IsStrand(kill.Player) && IsChampion(kill.Player, kill.Monster)) StealFromChampion(kill.Player, kill.Monster);
        });

        GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            if (InPinnacle(ctx.Player)) return;   // pinnacle arenas: no Endless Strand death penalty (Pinnacles.cs)
            int keep = TreeValue(CharacterKey(ctx.Player), "stubborn");
            int n = WipeRogue(ctx.Player, keep);
            if (keep > 0) _mod.Log($"endlessstrand {Name(ctx.Player)}: tree stubborn fate: death keeps up to {keep} largest pick(s)");
            if (n == 0) return;
            _mod.Log($"endlessstrand {Name(ctx.Player)}: death wiped {n} picks/steals");
            await RoguePushStats(ctx.Player);
            _ = Say(ctx.Player, $"Death took your picks and stolen mods ({n}).", "Strand picks", "Warning");
        });

        GameEvents.PlayerStatSources.Add(id, (player, sources) =>
        {
            var r = Of(player).Rogue;
            (uint Stat, int Value)[] stats;
            lock (r) stats = r.Stats;
            if (stats.Length == 0) return sources;
            var with = new Dictionary<uint, int>(sources);
            foreach (var (stat, value) in stats) with[stat] = with.GetValueOrDefault(stat) + value;
            Proof(player, "stats", string.Join(", ", stats.Select(s => $"{s.Stat}={s.Value:+0;-0}")));
            return with;
        });

        // Pool stats (Vigor's maximum life) never reach the pools through PlayerStatSources: they go here as well.
        GameEvents.PoolSources.Add(id, (player, sources, attributes) =>
        {
            var r = Of(player).Rogue;
            (uint Stat, int Value)[] stats;
            lock (r) stats = r.Stats;
            foreach (var (stat, value) in stats)
                if (stat == Stat.MaximumLifePlusPct) { sources[stat] = sources.GetValueOrDefault(stat) + value; Proof(player, "pool life", $"+{value}%"); }
        });

        // Monster curses (Savage, Stubborn) ride on the Strand's map mods (WithStacks), not on damage hooks.

        GameEvents.Drops.Add(id, drops =>
        {
            if (IsStrand(drops.Player) && IsRunBoss(drops.Player, drops.Monster)) return;   // bosses: feeds the chase roll (Loot)
            double rar = RogueTotal(drops.Player, "rarity") + RogueTotal(drops.Player, "greed_rarity"), qty = RogueTotal(drops.Player, "quantity") + RogueTotal(drops.Player, "greed_quantity");   // + Greed cards (v0.2)
            if (rar != 0) drops.Rarity *= Math.Max(0, 1 + rar / 100);
            if (qty != 0) drops.Quantity *= Math.Max(0, 1 + qty / 100);
            if (rar != 0 || qty != 0) Proof(drops.Player, "drops", $"rarity x{1 + rar / 100:0.00}, quantity x{1 + qty / 100:0.00}");
        });

        GameEvents.Experience.Add(id, gain =>
        {
            double xp = RogueTotal(gain.Player, "experience");
            if (xp == 0) return;
            uint before = gain.Experience;
            gain.Experience = (uint)Math.Clamp(gain.Experience * (1 + xp / 100), 0, uint.MaxValue);
            Proof(gain.Player, "experience", $"{before} -> {gain.Experience}");
        });

        GameEvents.Command(id, "rogue", "/rogue [offer | grant | greed | force <boon> <curse> [size] | steal | random [count] | wipe] (Endless Strand picks: list; offer: open the waiting pick; dev: grant a pick, force a pick (names without spaces), steal from a live magic/rare, wipe as on death)", async (player, args) =>
        {
            if (await DevOnly(player, "rogue", args)) return;   // beta: dev commands off
            var r = Of(player).Rogue;
            string arg = args.FirstOrDefault()?.ToLowerInvariant() ?? "";
            switch (arg)
            {
                case "offer":
                    await player.Commands!.Reply(await OpenRogueOffer(player) is { } why ? $"No pick window: {why}." : "Pick window open.");
                    return;
                case "greed":   // dev: a free pick whose window has a Greed card
                    lock (_greedNext) _greedNext.Add(CharacterKey(player));
                    lock (r) r.Offers++;
                    lock (_offers) if (_offers.TryGetValue(CharacterKey(player), out var go)) { go.Choices = []; go.Cur = null; go.SkipId = 0; }
                    Save();
                    await player.Commands!.Reply(await OpenRogueOffer(player) is { } gw ? $"Greed pick granted ({r.Offers} waiting); window: {gw}." : "Greed pick granted, window open with a Greed card.");
                    return;
                case "grant":
                    lock (r) r.Offers++;
                    Save();
                    await player.Commands!.Reply(await OpenRogueOffer(player) is { } w ? $"Pick granted ({r.Offers} waiting); window: {w}." : "Pick granted, window open.");
                    return;
                case "steal":
                    SpawnedMonster? near;
                    lock (player.Area.Monsters)
                        near = Game.InstanceMonsters(player).Where(m => !m.Dead && m.Life > 0 && m.Mods.Affixes.Any()).FirstOrDefault();
                    await player.Commands!.Reply(near is not null && StealAffix(player, near, "dev target") ? "Stolen (pending for the next Strand)." : "Nothing to steal here.");
                    return;
                case "force":
                    string fbName = args.ElementAtOrDefault(1) ?? "", fcName = args.ElementAtOrDefault(2) ?? "";
                    var fb = Boons.FirstOrDefault(e => string.Equals(e.Name.Replace(" ", ""), fbName, StringComparison.OrdinalIgnoreCase));
                    var fc = Curses.FirstOrDefault(e => string.Equals(e.Name.Replace(" ", ""), fcName, StringComparison.OrdinalIgnoreCase));
                    int fs = int.TryParse(args.ElementAtOrDefault(3), out int fz) ? Math.Clamp(fz, 1, 3) : 3;
                    if (fb is null || fc is null)
                    {
                        await player.Commands!.Reply($"Usage: /rogue force <boon> <curse> [size 1-3]. Boons: {string.Join(", ", Boons.Select(e => e.Name.Replace(" ", "")))}. Curses: {string.Join(", ", Curses.Select(e => e.Name.Replace(" ", "")))}.");
                        return;
                    }
                    lock (r) r.Picks.Add(new RoguePick(fb.Name, fc.Name, fs));
                    RogueRecompute(r);
                    Save();
                    await RoguePushStats(player);
                    _ = PushState(player);
                    _mod.Log($"endlessstrand {Name(player)}: dev forced {fb.Name} / {fc.Name} (size {fs}), totals {RogueTotalsLine(r)}");
                    await player.Commands!.Reply($"Forced {fb.Name} {Describe(fb, fs, TierOf(player))} / {fc.Name} {Describe(fc, fs, TierOf(player))}. Takes effect on the next Strand opened.");
                    return;
                case "random":   // dev: replace the picks with a random set for the next Strand's Depth (test a Depth's power level)
                {
                    int rDepth = Of(player).Depth + 1;
                    var rRng = new Random();
                    int rCount = int.TryParse(args.ElementAtOrDefault(1), out int rAsk) ? Math.Clamp(rAsk, 1, 60)
                        : Math.Max(1, rRng.Next(rDepth / 4, rDepth / 2 + 2));
                    RogueRetier(player, rDepth);
                    lock (r) r.Picks.Clear();
                    RogueRecompute(r);
                    for (int ri = 0; ri < rCount; ri++)
                    {
                        int rSize = rRng.Next(1, 4);
                        var rBoon = RogueRoll(Boons, r, rSize, rRng, [], true);
                        var rCurse = RogueRoll(Curses, r, rSize, rRng, [], false);
                        lock (r) r.Picks.Add(new RoguePick(rBoon.Name, rCurse.Name, rSize));
                        RogueRecompute(r);   // the next roll sees the caps and repeats, as the pick window does
                    }
                    Save();
                    await RoguePushStats(player);
                    _ = PushState(player);
                    _mod.Log($"endlessstrand {Name(player)}: dev random picks: {rCount} for Depth {rDepth} (T{StrandTier(rDepth)}), totals {RogueTotalsLine(r)}");
                    await player.Commands!.Reply($"Rolled {rCount} random picks for Depth {rDepth} (Tier {StrandTier(rDepth)}), replacing your old picks. /rogue lists them. They apply in the next Strand you open.");
                    return;
                }
                case "wipe":
                    int n = WipeRogue(player);
                    await RoguePushStats(player);
                    await player.Commands!.Reply($"Wiped {n} picks/steals.");
                    return;
            }
            List<string> lines;
            lock (r)
            {
                lines = [$"Picks ({r.Picks.Count}), waiting: {r.Offers}. Totals: {RogueTotalsLine(r)}."];
                lines.AddRange(r.Picks.Select(p => BoonBy(p.Boon) is { } b && CurseBy(p.Curse) is { } c ? $"  {b.Name} {(p.Boon == "Greed" ? string.Join(", ", GreedShown(Of(player).Depth + 1).Select(g => Describe(g, p.Size, TierOf(player)))) : Describe(b, p.Size, TierOf(player)))} / {c.Name} {Describe(c, p.Size, TierOf(player))}{(p.Curse2 is { } n2 && CurseBy(n2) is { } c2 ? $" + {c2.Name} {Describe(c2, p.Size, TierOf(player))}" : "")}" : "  ?"));
                lines.Add($"Steals pending: {r.Steals.Count}, active: {r.Active.Count}. Next Strand mods: {StackLine(StackRolls(CharacterKey(player), Of(player).Depth + 1))}.");
            }
            foreach (var l in lines) await player.Commands!.Reply(l);
        });
    }
}
