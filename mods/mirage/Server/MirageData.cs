namespace LocalExile.Mods.Mirage;

/// <summary>Client rows, paths and stats the Mirage encounter uses (3.29.3 client data, 3.30 behaviour).</summary>
static class MirageData
{
    // FaridunRules (Rulesets row 168): S→C op 1 opens the wish window, op 2 is "MIRAGE COMPLETE"; C→S `00 <index>` is a choice.
    public const byte RulesetRow = 168;
    public const byte OpRegion = 0, OpOffer = 1, OpComplete = 2;

    // Varashta, the Winter Sekhema (NPCs row 788) and her TextAudio lines.
    public const string VarashtaNpc = "Metadata/NPC/League/Faridun/Kubera/Varashta";
    public const ushort VarashtaRow = 788;
    public const uint VarashtaEmergeClip = 0;         // Kubera rig.amd: 0 emerge_01, 1 idle_01
    public const uint VarashtaIdleClip = 1;
    public const uint VarashtaPortalClip = 3;         // the clips the 3.30 server plays around a wish (portal loop,
    public const uint VarashtaPortalEndClip = 4;      // its end, its start)
    public const uint VarashtaPortalStartClip = 5;
    public const ushort AudioIntro = 25342;          // "You there! Can you see me?"
    public const ushort AudioWishGranted = 25389;    // Varashta_Wish_Generic_Random: "Your wish has been granted." and others
    public const ushort AudioBreakTheChain = 25344;  // Varashta_Tutorial_02 (NPCTalk 3866 "Breaking the Chain"): after a first wish
    public const string FirstWishFlag = "VarashtaFirstInteractionComplete";  // QuestFlags 3540
    public const ushort AudioDjinnFreed = 25458;     // Varashta_DjinnFreed_Random: "The Astral Chain is broken." and others
    public const string WishesEvent = "wishes";      // NPCTalk 3864/3865 DispatchRulesetEvent( wishes )
    public const string WishSelectedFlag = "WishSelectedThisInstance";  // QuestFlags 3546 (character flag, reset per map)

    public const string Initiator = "Metadata/MiscellaneousObjects/Faridun/FaridunInitiatorTEMP";
    public const string Portal = "Metadata/MiscellaneousObjects/Faridun/DjinnPortal";
    public const string Chain = "Metadata/MiscellaneousObjects/Faridun/FaridunAstralChain";
    public const string Anchor = "Metadata/MiscellaneousObjects/Faridun/FaridunAstralChainAnchor";

    // MonsterVarieties rows: the captive's Rotheld Wardens and the chain's Astral Wardens.
    public const int CaptiveGuard = 10506;
    public const int ChainGuard = 10507;
    public const int CaptiveGuards = 2;
    public const string CaptivePack = "FaridunOverworldHumanShieldPack";
    public static readonly string[] ZarokhPacks = ["FaridunWishZarokhMonsters1", "FaridunWishZarokhMonsters2", "FaridunWishZarokhMonsters3"];

    // Zarokh's anomalies (MiscObjects 1684): the client idles them (activated 1) and plays their burst on activated 2.
    public const string ZarokhSpawner = "Metadata/MiscellaneousObjects/Faridun/ZarokhSpawner";
    public const ushort ZarokhRow = 800;                // NPCs: Zarokh, The Temporal
    public const ushort AudioZarokhAnomaly = 25537;     // Zarokh_Mirage_Rescue_Random: "You are nothing but a pawn!" and others
    public const int AnomalyRadius = 25;                // cells: a player this close wakes an anomaly

    // The chain's beams, anchor to chain (3.30: SleepableServerBeamEffect "astralChain_large" to the chain's bone).
    public const string ChainBeam = "FaridunAstralChainLarge";   // MiscBeams row 649
    // astralChain_large/rig.amd: "break" (once, 1 s) is clip 0, "idle_01" clip 1. FaridunAstralChain.ot adds the
    // chain_dissolve effect pack on broken 0.
    public const uint ChainBreakClip = 0;
    public const string ChainBone = "phys_tri_astralChain_large_01_jntBnd";

    // The way out of a mirage: a portal labelled with the map's name in 3.30's Sekhema look
    // (MicrotransactionPortalVariations Index 256: SekhemaPortal.ao).
    public const ushort ExitPortalVariation = 256;

    // The F7 skill "Return to Mirage Portal" (GrantedEffects 768, ActiveSkills 106, ActionTypes 1331): the client shows
    // its HUD button and key in an area with FaridunRules when the player's skill list holds it. The id is 3.30's.
    public const ushort ReturnSkill = 0x8f54;
    public const string ReturnEffect = "MiragePortalReturn";
    // GrantedEffects CastTime is 1000, but the 3.30 server teleports 0.56 s after the press (R15: 317.416 → 317.975).
    public const double ReturnCastSeconds = 0.5;

    public const ushort MirageEnvironment = 1382;   // Environments: the mirage's look
    public const ushort MirageLoadingScreen = 1;    // LoadingScreenOverrides row 0: "Mirage of {0}"

    // Stats (id = Stats row + 1).
    public const uint StatRecreated = 22366;        // map_is_djinn_recreated_area
    public const uint StatMinimapRevealed = 1328;   // map_minimap_revealed
    public const uint StatWishIndex = 22814;        // map_mirage_chosen_wish_index+1_for_logging
    public const uint StatJewelBronze = 22383, StatJewelSilver = 22384, StatJewelGold = 22385;  // map_contains_djinn_cache_*
    public const uint StatZarokhPacks = 22386;      // map_contains_X_additional_zarokh_packs
    public const uint StatOverrun = 22400;          // map_is_overrun_by_faridun (an Empowered Mirage map)
    /// <summary>The map enchantment of an Empowered Mirage map (Mods row 39517, stat map_is_overrun_by_faridun 1).</summary>
    public const string EmpoweredEnchant = "MapEnchantmentFaridunOverrun";

    public const string JewelCacheBronze = "Metadata/Chests/Faridun/DjinnJewelCacheBronze";
    public const string JewelCacheSilver = "Metadata/Chests/Faridun/DjinnJewelCacheSilver";
    public const string JewelCacheGold = "Metadata/Chests/Faridun/DjinnJewelCacheGold";
    public static readonly string[] CacheKinds = ["Currency", "Jewellery", "Misc", "Weapons", "Armour"];

    /// <summary>The djinn of a wish (FaridunWishes column 13) and so its sigil: 3.30's extra effect on the mirage.</summary>
    public const int Kelari = 1, Navira = 2, Ruzhan = 3;

    /// <summary>A FaridunWishes row and the map stats it adds to the mirage; <paramref name="Scales"/>: its values are
    /// percentages that the wishes' increased effect scales (not a flag or a count).</summary>
    /// <param name="Djinn">The wish's djinn: <see cref="Kelari"/>, <see cref="Navira"/> or <see cref="Ruzhan"/>.</param>
    /// <param name="Line">Varashta's NPCTextAudio line for it (Varashta_Wish_&lt;wish&gt;; the generic ones when it has none).</param>
    /// <param name="MinLevel">The lowest area level it is offered at (3.28.0c: Rust and Terror need a high enough area).</param>
    public sealed record Wish(int Row, string Name, int Djinn, IReadOnlyDictionary<uint, int> Stats, bool Scales = false,
        ushort Line = AudioWishGranted, int MinLevel = 0);

    /// <summary>The area level of a tier 14 map: Rust's and Terror's "sufficient area level".</summary>
    public const int HighLevel = 81;

    // FaridunWishes rows (0-based) whose stats the server already applies, or this mod does (the caches and packs).
    static readonly Wish[] Pool =
    [
        new(1, "Foes", Kelari, new Dictionary<uint, int> { [16279] = 2 }, Line: 25422),       // map_rare_monster_num_additional_modifiers
        // map_area_contains_unique_strongbox only makes the map's first random strongbox unique; map_num_extra_strongboxes
        // (MapStrongboxes.Count: never fewer boxes than it) makes sure there is one, also in a map that rolled none.
        new(4, "Troves", Kelari, new Dictionary<uint, int> { [5779] = 1, [2506] = 1 }, Line: 25424),
        new(7, "Wealth", Kelari, new Dictionary<uint, int> { [22378] = 100 }, Scales: true, Line: 25425),   // map_currency_drop_chance_+%_final_from_faridun_wish
        new(9, "Foreknowledge", Navira, new Dictionary<uint, int> { [22379] = 100 }, Scales: true, Line: 25426), // map_divination_card_drop_chance_+%_final_from_faridun_wish
        new(10, "Scarabs", Ruzhan, new Dictionary<uint, int> { [22380] = 80 }, Scales: true, Line: 25427),  // map_scarab_drop_chance_+%_final_from_faridun_wish
        new(14, "Hordes", Navira, new Dictionary<uint, int> { [1026] = 20 }, Scales: true),    // map_pack_size_+% (no line of its own)
        new(15, "Gold", Ruzhan, new Dictionary<uint, int> { [20961] = 80 }, Scales: true, Line: 25430),     // map_gold_found_+%
        new(24, "Meddling", Navira, new Dictionary<uint, int> { [StatZarokhPacks] = 12 }, Line: 25437),
        new(40, "Knowledge", Kelari, new Dictionary<uint, int> { [1370] = 50 }, Scales: true, Line: 25449), // map_experience_gain_+%
        new(46, "Souls", Ruzhan, new Dictionary<uint, int> { [22397] = 1 }, Line: 25452),     // map_player_consume_nearby_souls

        // The wishes MirageWishes applies (their stats are what the client lists; the values 3.30 does not show are
        // estimates). The allflame packs, wisps and rarity are the server's own map stats.
        new(0, "Fishes", 0, new Dictionary<uint, int>(), Line: 25455),                      // a Fishing Rod at the chain
        new(2, "Rebirth", Kelari, new Dictionary<uint, int> { [22377] = 20 }, Scales: true, Line: 25423), // map_monster_chance_%_to_revive_on_death
        new(6, "Glittering", Ruzhan, new Dictionary<uint, int> { [22807] = 1, [22808] = 1 }), // gems drop with quality
        new(11, "Horizons", Navira, new Dictionary<uint, int> { [22381] = 100 }, Scales: true, Line: 25428), // map_map_drop_chance_+%_final_from_faridun_wish
        new(12, "Treasures", Kelari, new Dictionary<uint, int> { [20648] = 80 }, Scales: true, Line: 25429), // map_unscaled_item_drop_rarity_+%
        new(17, "Titans", Navira, new Dictionary<uint, int> { [22837] = 1 }, Line: 25431),   // map_mirage_contains_additional_atlas_bosses
        new(26, "Risk", Ruzhan, new Dictionary<uint, int> { [22836] = 12 }, Line: 25438),    // map_mirage_contains_x_additional_atlas_packs
        new(27, "Prosperity", Navira, new Dictionary<uint, int> { [22387] = 1 }, Line: 25440), // map_contains_gold_fountain
        new(28, "Uncertainty", Ruzhan, new Dictionary<uint, int> { [20314] = 10 }, Line: 25441), // map_num_additional_random_scarab_effects
        new(29, "Hindrance", Navira, new Dictionary<uint, int> { [22388] = 1, [22389] = 1 }, Line: 25442), // chilled, hindered
        new(31, "Pursuit", Ruzhan, new Dictionary<uint, int> { [22468] = 4 }, Scales: true, Line: 25443), // golden volatile on death %
        new(33, "Oases", Navira, new Dictionary<uint, int> { [22469] = 10 }, Line: 25444),   // map_ground_oasis_base_magnitude
        new(35, "Rust", Kelari, new Dictionary<uint, int> { [22391] = 1 }, Line: 25445, MinLevel: HighLevel), // Ridan at the chain
        new(36, "Providence", Navira, new Dictionary<uint, int> { [MirageProvidence.Stat] = 1 }, Line: 25446), // the Nameless Seer at the chain
        new(37, "Reflection", Navira, new Dictionary<uint, int> { [MirageReflection.Stat] = 1 }, Line: 25447), // the Reflecting Mist at the chain
        new(38, "Godhood", Navira, new Dictionary<uint, int> { [22731] = 1, [22730] = 1 }, Line: 25448), // echoing + divine shrine
        new(42, "Power", Ruzhan, new Dictionary<uint, int> { [22394] = 100 }, Line: 25450),  // explode on kill %
        new(44, "Momentum", Ruzhan, new Dictionary<uint, int> { [22395] = 1, [22396] = 1 }, Line: 25451), // adrenaline, onslaught
        new(48, "Elements", Kelari, new Dictionary<uint, int> { [22806] = 1 }),               // map_faridun_proliferation_buff
        new(50, "Wisps", Navira, new Dictionary<uint, int> { [20619] = 2000 }),               // the wildwood wisps scarab's value
        new(52, "Croaks", Ruzhan, new Dictionary<uint, int> { [22772] = 5 }, Line: 25453),   // map_contains_x_additional_toad_packs
        new(54, "Glyphs", Ruzhan, new Dictionary<uint, int> { [22574] = 1, [22575] = 1 }, Line: 25456), // scrolls drop as currency
        new(56, "Trinkets", Ruzhan, new Dictionary<uint, int> { [22576] = 1 }, Line: 25457), // jewellery drops as jewels
        new(58, "Terror", Kelari, new Dictionary<uint, int> { [22733] = 1 }, Line: 25439, MinLevel: HighLevel), // a pinnacle at the chain
        new(59, "Eminence", Ruzhan, new Dictionary<uint, int> { [22804] = 1 }),               // a unique jewel at the chain
        new(60, "Avarice", Ruzhan, new Dictionary<uint, int> { [21464] = 12 }, Line: 25491), // map_num_allflame_gold_packs
        new(61, "Betrayal", Kelari, new Dictionary<uint, int> { [21274] = 7 }, Line: 25490), // map_num_allflame_betrayal_packs
        new(62, "Phantoms", Navira, new Dictionary<uint, int> { [21463] = 11 }),              // map_num_allflame_cleansed_packs
        new(63, "Fortune", Ruzhan, new Dictionary<uint, int> { [22724] = 1 }),                // a cache of currency at the chain
        new(64, "Skittering", Kelari, new Dictionary<uint, int> { [22725] = 1 }),             // scarabs
        new(65, "Augury", Navira, new Dictionary<uint, int> { [22726] = 1 }),                 // stacked decks
        new(66, "Distant Horizons", Ruzhan, new Dictionary<uint, int> { [22727] = 1 }),       // maps
        new(67, "Strange Horizons", Kelari, new Dictionary<uint, int> { [22805] = 1 }),       // a unique map
        new(68, "Flame", Ruzhan, new Dictionary<uint, int> { [22833] = 1 }),                  // Coin of Power
        new(69, "Tides", Navira, new Dictionary<uint, int> { [22834] = 1 }),                  // Coin of Knowledge
        new(70, "Sands", Kelari, new Dictionary<uint, int> { [22835] = 1 }),                  // Coin of Skill
    ];

    static readonly Wish[] Jewels =
    [
        new(19, "Jewels", Kelari, new Dictionary<uint, int> { [StatJewelBronze] = 1 }, Line: 25432),
        new(21, "Jewels", Kelari, new Dictionary<uint, int> { [StatJewelSilver] = 1 }, Line: 25433),
        new(23, "Jewels", Kelari, new Dictionary<uint, int> { [StatJewelGold] = 1 }, Line: 25434),
    ];

    /// <summary>
    /// The stats every 3.30 mirage carries whatever the wish (the 3.30.0 capture's area stats, R4 §3): the Faridun
    /// versions of the league mechanics the mirage copies (Afarud Legion, Afarud rogue exiles, the Ultimatum, Expedition
    /// and Breach modifiers, and the mechanics' small bonuses). The modules apply the ones they read; the others are
    /// carried for the client's map-mod list and for whatever reads them later. Not 3.30's map_fixed_seed: the copy has
    /// its source's seed already.
    /// </summary>
    static readonly Dictionary<uint, int> Fixed = new()
    {
        [2530] = ExitPortalVariation,   // map_area_portal_variation: the Sekhema portals
        [22584] = 1,      // map_enable_faridun_daemon
        [22661] = 1,      // map_cannot_contain_abyss_depths
        [5880] = 20,      // map_tormented_spirits_duration_+%
        [22365] = 25,     // map_faridun_tormented_spirit_%_chance_to_be_deserter
        [9502] = 15,      // map_beyond_portal_spawn_additional_demon_%_chance
        [13713] = 30,     // map_beyond_portal_search_radius_+%
        [16708] = 25,     // map_beyond_portal_chance_+%
        [22368] = 1,      // map_beyond_faridun_recreate_enabled
        [10555] = 10,     // map_blight_chest_%_chance_for_additional_drop
        [22421] = 1,      // map_blight_faridun_additional_special_lane
        [13603] = 10,     // map_strongbox_item_quantity_+%
        [22354] = 1,      // map_strongboxes_contain_x_faridun_packs
        [22355] = 10,     // map_strongboxes_chance_to_be_opalescent_%
        [13786] = 15,     // map_essence_monsters_have_an_additional_essence_%_chance
        [22353] = 4,      // map_essence_%_chance_to_have_additional_faridun_essence
        [13834] = 15,     // map_heist_blueprint_drop_chance_+%
        [13849] = 2000,   // map_delirium_monster_cluster_jewel_drop_chance_permyriad
        [13901] = 25,     // map_affliction_encounter_boss_chance_+%
        [22419] = 1,      // map_delirium_faridun_additional_monster_spawners
        [22420] = 10,     // map_delirium_%_chance_for_hybrid_cluster_jewels
        [13945] = 10,     // map_abyss_monster_spawn_amount_+%
        [22441] = 1,      // map_abyss_faridun_surprise_enabled
        [13951] = 6,      // map_legion_sergeants_reward_additional_chance_%
        [22459] = 1,      // map_legion_faridun_replace_maraketh_faction
        [14255] = 10,     // map_ritual_tribute_+%
        [14257] = 25,     // map_ritual_uber_rune_type_weighting_+%
        [22440] = 1,      // map_ritual_all_rewards_revealed
        [22453] = 1,      // map_ritual_faridun_%_chance_faridun_reward
        [15725] = 5,      // map_rogue_exiles_chance_to_drop_additional_currency_%
        [22367] = 15,     // map_rogue_exile_%_chance_to_be_faridun
        [17652] = 10,     // map_harvest_t3_chance_+%
        [21191] = 10,     // map_settlers_ore_found_+%
        [22363] = 15,     // map_shrines_%_chance_to_be_faridun
        [22406] = 1,      // map_ultimatum_faridun_special_modifiers_enabled
        [22429] = 100,    // map_expedition_%_chance_logbooks_drop_with_faridun_implicit
        [22430] = 8,      // map_expedition_faridun_monster_marker_count_+
        [22439] = 1,      // map_breach_faridun_special_modifiers_enabled
        [22460] = 1,      // map_breach_faridun_empowered_monsters
        [22587] = 10,     // map_breach_hiveblood_quantity_+%
        [22451] = 25,     // map_faridun_village_encounter_chance_%
        // Not in 3.30's list (the wiki's Mirage page names the effect, not the chance): estimates.
        [22454] = 30,     // map_abyss_faridun_spire_%_chance_to_drop_special_abyss_belt
        [22376] = 25,     // map_blueprints_drop_with_additional_special_implicit_%_chance
    };

    public static Wish? ByRow(int row) =>
        Pool.FirstOrDefault(w => w.Row == row) ?? Jewels.FirstOrDefault(w => w.Row == row);

    /// <summary>
    /// One wish window: <paramref name="count"/> different wishes, the same for the same seed. A later window (another
    /// wish of the same captive) offers none of the wishes already chosen, and new cards before ones shown already.
    /// </summary>
    public static IReadOnlyList<Wish> Offer(int seed, int count, IReadOnlyCollection<int> chosen, IReadOnlyCollection<int> shown,
        int level = int.MaxValue)
    {
        var rng = new Random(seed);
        int tier = rng.Next(100);
        var jewel = Jewels[tier < 60 ? 0 : tier < 90 ? 1 : 2];
        // A wish is chosen once (by name: one Jewels card of any tier).
        var taken = chosen.Select(ByRow).OfType<Wish>().Select(w => w.Name).ToHashSet();
        // Testing (wish_offer): the listed wishes not chosen yet come first, in the list's order, at any level. The window
        // always gets its full count: the client keeps its places and shows a stale card in one left empty.
        List<Wish> listed = [.. Listed(MirageMod.Settings.wish_offer, jewel).Where(w => !taken.Contains(w.Name)).DistinctBy(w => w.Name)];
        var names = listed.Select(w => w.Name).ToHashSet();
        List<Wish> candidates = [.. Pool.Append(jewel).Where(w => !taken.Contains(w.Name) && !names.Contains(w.Name) && level >= w.MinLevel)];
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        var seen = shown.Select(ByRow).OfType<Wish>().Select(w => w.Name).ToHashSet();
        return [.. listed.Concat(candidates.OrderBy(w => seen.Contains(w.Name) ? 1 : 0)).Take(Math.Clamp(count, 1, MirageTuning.MaxChoices))];
    }

    static IEnumerable<Wish> Listed(string? list, Wish jewel)
    {
        if (string.IsNullOrWhiteSpace(list)) yield break;
        foreach (string name in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Pool.Append(jewel).FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)) is { } wish)
                yield return wish;
    }

    /// <summary>The stats the mirage copy adds to its source's: the mirage's own (<see cref="Fixed"/>) and the chosen
    /// wishes', their percentages scaled by the wishes' increased effect, and each wish's sigil.</summary>
    public static Dictionary<uint, int> MirageStats(IReadOnlyList<Wish> wishes, MirageTuning tuning)
    {
        var stats = new Dictionary<uint, int>
        {
            [StatRecreated] = 1,
            [StatMinimapRevealed] = 1,
            // The first wish, as the client logs it (one row only).
            [StatWishIndex] = wishes.Count > 0 ? wishes[0].Row + 1 : 0,
        };
        foreach (var (stat, value) in Fixed) stats[stat] = value;
        foreach (var wish in wishes)
        {
            foreach (var (stat, value) in wish.Stats)
                stats[stat] = stats.GetValueOrDefault(stat) + (wish.Scales ? tuning.Scaled(value) : value);
            // 3.30's sigil of the wish's djinn (the hand-over stats MirageTuning reads in the mirage).
            if (MirageTuning.Sigil(wish.Djinn) is { } sigil)
                stats[sigil.Stat] = stats.GetValueOrDefault(sigil.Stat) + sigil.Value;
        }
        return stats;
    }

    /// <summary>FaridunRules op 1: the window with these FaridunWishes rows.</summary>
    public static byte[] OfferPayload(IReadOnlyList<int> rows)
    {
        var payload = new byte[2 + rows.Count * 2];
        payload[0] = OpOffer;
        payload[1] = (byte)rows.Count;
        for (int i = 0; i < rows.Count; i++)
        {
            payload[2 + i * 2] = (byte)rows[i];
            payload[3 + i * 2] = (byte)(rows[i] >> 8);
        }
        return payload;
    }
}
