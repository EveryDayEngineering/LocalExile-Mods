namespace LocalExile.Mods.Mirage;

/// <summary>Client rows, paths and stats the Mirage encounter uses (3.29.3 client data, 3.30 behaviour).</summary>
static class MirageData
{
    // FaridunRules (Rulesets row 168): S→C op 1 opens the wish window, op 2 is "MIRAGE COMPLETE"; C→S `00 <index>` is a choice.
    public const byte RulesetRow = 168;
    public const byte OpOffer = 1, OpComplete = 2;

    // Varashta, the Winter Sekhema (NPCs row 788) and her TextAudio lines.
    public const string VarashtaNpc = "Metadata/NPC/League/Faridun/Kubera/Varashta";
    public const ushort VarashtaRow = 788;
    public const ushort AudioIntro = 25342;          // "You there! Can you see me?"
    public const ushort AudioWishGranted = 25389;    // "Your wish has been granted." (a _Random row: the client picks a take)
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

    public const ushort MirageEnvironment = 1382;   // Environments: the mirage's look
    public const ushort MirageLoadingScreen = 1;    // LoadingScreenOverrides row 0: "Mirage of {0}"

    // Stats (id = Stats row + 1).
    public const uint StatRecreated = 22366;        // map_is_djinn_recreated_area
    public const uint StatMinimapRevealed = 1328;   // map_minimap_revealed
    public const uint StatWishIndex = 22814;        // map_mirage_chosen_wish_index+1_for_logging
    public const uint StatJewelBronze = 22383, StatJewelSilver = 22384, StatJewelGold = 22385;  // map_contains_djinn_cache_*
    public const uint StatZarokhPacks = 22386;      // map_contains_X_additional_zarokh_packs

    public const string JewelCacheBronze = "Metadata/Chests/Faridun/DjinnJewelCacheBronze";
    public const string JewelCacheSilver = "Metadata/Chests/Faridun/DjinnJewelCacheSilver";
    public const string JewelCacheGold = "Metadata/Chests/Faridun/DjinnJewelCacheGold";
    public const string ChainCache = "Metadata/Chests/Faridun/MinorCacheSilverCurrency";
    public static readonly string[] CacheKinds = ["Currency", "Jewellery", "Misc", "Weapons", "Armour"];

    /// <summary>A FaridunWishes row and the map stats it adds to the mirage.</summary>
    public sealed record Wish(int Row, string Name, IReadOnlyDictionary<uint, int> Stats);

    // FaridunWishes rows (0-based) whose stats the server already applies, or this mod does (the caches and packs).
    static readonly Wish[] Pool =
    [
        new(1, "Foes", new Dictionary<uint, int> { [16279] = 2 }),       // map_rare_monster_num_additional_modifiers
        new(4, "Troves", new Dictionary<uint, int> { [5779] = 1 }),      // map_area_contains_unique_strongbox
        new(7, "Wealth", new Dictionary<uint, int> { [22378] = 100 }),   // map_currency_drop_chance_+%_final_from_faridun_wish
        new(9, "Foreknowledge", new Dictionary<uint, int> { [22379] = 100 }), // map_divination_card_drop_chance_+%_final_from_faridun_wish
        new(10, "Scarabs", new Dictionary<uint, int> { [22380] = 80 }),  // map_scarab_drop_chance_+%_final_from_faridun_wish
        new(14, "Hordes", new Dictionary<uint, int> { [1026] = 20 }),    // map_pack_size_+%
        new(15, "Gold", new Dictionary<uint, int> { [20961] = 80 }),     // map_gold_found_+%
        new(24, "Meddling", new Dictionary<uint, int> { [StatZarokhPacks] = 12 }),
        new(40, "Knowledge", new Dictionary<uint, int> { [1370] = 50 }), // map_experience_gain_+%
        new(46, "Souls", new Dictionary<uint, int> { [22397] = 1 }),     // map_player_consume_nearby_souls
    ];

    static readonly Wish[] Jewels =
    [
        new(19, "Jewels", new Dictionary<uint, int> { [StatJewelBronze] = 1 }),
        new(21, "Jewels", new Dictionary<uint, int> { [StatJewelSilver] = 1 }),
        new(23, "Jewels", new Dictionary<uint, int> { [StatJewelGold] = 1 }),
    ];

    public static Wish? ByRow(int row) =>
        Pool.FirstOrDefault(w => w.Row == row) ?? Jewels.FirstOrDefault(w => w.Row == row);

    /// <summary>Three different wishes for one captive, the same for the same seed.</summary>
    public static IReadOnlyList<Wish> Offer(int seed)
    {
        var rng = new Random(seed);
        int tier = rng.Next(100);
        var jewel = Jewels[tier < 60 ? 0 : tier < 90 ? 1 : 2];
        List<Wish> candidates = [.. Pool, jewel];
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        return candidates.GetRange(0, 3);
    }

    /// <summary>The stats the mirage copy adds to its source's: the mirage's own and the wish's.</summary>
    public static Dictionary<uint, int> MirageStats(Wish wish)
    {
        var stats = new Dictionary<uint, int>
        {
            [StatRecreated] = 1,
            [StatMinimapRevealed] = 1,
            [StatWishIndex] = wish.Row + 1,
        };
        foreach (var (stat, value) in wish.Stats) stats[stat] = stats.GetValueOrDefault(stat) + value;
        return stats;
    }

    /// <summary>FaridunRules op 1: the window with these three FaridunWishes rows.</summary>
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
