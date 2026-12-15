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

    /// <summary>A FaridunWishes row and the map stats it adds to the mirage; <paramref name="Scales"/>: its values are
    /// percentages that the wishes' increased effect scales (not a flag or a count).</summary>
    /// <param name="Line">Varashta's NPCTextAudio line for it (Varashta_Wish_&lt;wish&gt;; the generic ones when it has none).</param>
    public sealed record Wish(int Row, string Name, IReadOnlyDictionary<uint, int> Stats, bool Scales = false,
        ushort Line = AudioWishGranted);

    // FaridunWishes rows (0-based) whose stats the server already applies, or this mod does (the caches and packs).
    static readonly Wish[] Pool =
    [
        new(1, "Foes", new Dictionary<uint, int> { [16279] = 2 }, Line: 25422),       // map_rare_monster_num_additional_modifiers
        // map_area_contains_unique_strongbox only makes the map's first random strongbox unique; map_num_extra_strongboxes
        // (MapStrongboxes.Count: never fewer boxes than it) makes sure there is one, also in a map that rolled none.
        new(4, "Troves", new Dictionary<uint, int> { [5779] = 1, [2506] = 1 }, Line: 25424),
        new(7, "Wealth", new Dictionary<uint, int> { [22378] = 100 }, Scales: true, Line: 25425),   // map_currency_drop_chance_+%_final_from_faridun_wish
        new(9, "Foreknowledge", new Dictionary<uint, int> { [22379] = 100 }, Scales: true, Line: 25426), // map_divination_card_drop_chance_+%_final_from_faridun_wish
        new(10, "Scarabs", new Dictionary<uint, int> { [22380] = 80 }, Scales: true, Line: 25427),  // map_scarab_drop_chance_+%_final_from_faridun_wish
        new(14, "Hordes", new Dictionary<uint, int> { [1026] = 20 }, Scales: true),    // map_pack_size_+% (no line of its own)
        new(15, "Gold", new Dictionary<uint, int> { [20961] = 80 }, Scales: true, Line: 25430),     // map_gold_found_+%
        new(24, "Meddling", new Dictionary<uint, int> { [StatZarokhPacks] = 12 }, Line: 25437),
        new(40, "Knowledge", new Dictionary<uint, int> { [1370] = 50 }, Scales: true, Line: 25449), // map_experience_gain_+%
        new(46, "Souls", new Dictionary<uint, int> { [22397] = 1 }, Line: 25452),     // map_player_consume_nearby_souls
    ];

    static readonly Wish[] Jewels =
    [
        new(19, "Jewels", new Dictionary<uint, int> { [StatJewelBronze] = 1 }, Line: 25432),
        new(21, "Jewels", new Dictionary<uint, int> { [StatJewelSilver] = 1 }, Line: 25433),
        new(23, "Jewels", new Dictionary<uint, int> { [StatJewelGold] = 1 }, Line: 25434),
    ];

    public static Wish? ByRow(int row) =>
        Pool.FirstOrDefault(w => w.Row == row) ?? Jewels.FirstOrDefault(w => w.Row == row);

    /// <summary>
    /// One wish window: <paramref name="count"/> different wishes, the same for the same seed. A later window (another
    /// wish of the same captive) offers none of the wishes already chosen, and new cards before ones shown already.
    /// </summary>
    public static IReadOnlyList<Wish> Offer(int seed, int count, IReadOnlyCollection<int> chosen, IReadOnlyCollection<int> shown)
    {
        var rng = new Random(seed);
        int tier = rng.Next(100);
        var jewel = Jewels[tier < 60 ? 0 : tier < 90 ? 1 : 2];
        // A wish is chosen once (by name: one Jewels card of any tier).
        var taken = chosen.Select(ByRow).OfType<Wish>().Select(w => w.Name).ToHashSet();
        List<Wish> candidates = [.. Pool.Append(jewel).Where(w => !taken.Contains(w.Name))];
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        var seen = shown.Select(ByRow).OfType<Wish>().Select(w => w.Name).ToHashSet();
        return [.. candidates.OrderBy(w => seen.Contains(w.Name) ? 1 : 0).Take(Math.Clamp(count, 1, MirageTuning.MaxChoices))];
    }

    /// <summary>The stats the mirage copy adds to its source's: the mirage's own and the chosen wishes', their percentages
    /// scaled by the wishes' increased effect.</summary>
    public static Dictionary<uint, int> MirageStats(IReadOnlyList<Wish> wishes, MirageTuning tuning)
    {
        var stats = new Dictionary<uint, int>
        {
            [StatRecreated] = 1,
            [StatMinimapRevealed] = 1,
            // The first wish, as the client logs it (one row only).
            [StatWishIndex] = wishes.Count > 0 ? wishes[0].Row + 1 : 0,
        };
        foreach (var wish in wishes)
            foreach (var (stat, value) in wish.Stats)
                stats[stat] = stats.GetValueOrDefault(stat) + (wish.Scales ? tuning.Scaled(value) : value);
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
