using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand Phase 7c: Mechanic Pacts. The pick earned on every 5th Depth is a Pact pick: 3 rare jewels (4 with Keen Eye),
// each a league mechanic rolled into every Strand. Core spawns it from the Strand's map stats (CoreLeagues forced counts and
// the idol/scarab stats core reads). A jewel: fixed tier line + 2 random lines (explicit, blue) + a danger line (Scourge,
// red-orange, a 7d curse row on the RogueMapStats path). Repeat = tier up (max III), max 4 mechanics. Death drops each Pact
// one tier (floor I: they never disappear). Saved in ModSaves/endlessstrand.pacts.txt (own file); prestige wipes them. Delve is out: none of its lines has
// client text. Heist is out (design).
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    static readonly bool PactsEnabled = true;
    const int PactEvery = 5;                  // the pick earned on a Depth that is a multiple of this is a Pact pick
    const int PactMaxMechanics = 4, PactMaxTier = 3;
    const int PactAbsMaxTier = 4;   // Forge Ascend (Phase 12) lifts a Pact to IV; picks still stop at III
    static readonly int[] PactJuiceByTier = [0, 10, 30, 60, 100];      // chase juice per Pact at tier I..III (.Loot); low tiers start low (design)
    static readonly double[] PactLineScale = [0, 0.6, 1.2, 2.0, 2.8];   // random line values by Pact tier (Fixed lines don't scale); tier I weak (design)
    // Flag lines (Fixed: "at least Rare", Abyssal Depths, Harbinger Scroll …) only roll from tier II.

    // A random line: Mods.dat row (HASH16, one stat), the map stat it applies, base roll range, Fixed (flags: no scaling), weight.
    sealed record PactLine(ushort Row, string Stat, int Min, int Max, bool Fixed, int Weight);
    // A mechanic: fixed line (row, stat, value per tier I..III at [1..3], tracker text), hidden stats per tier (no client text),
    // random line pool, danger (RogueMapStats keys, the 7d curse row and its slots, value per tier, tracker text).
    sealed record PactMech(string Name, ushort FixedRow, string FixedStat, int[] FixedValue, string FixedText, (string Stat, int[] Value)[] Hidden,
        PactLine[] Lines, string[] DangerKeys, ushort DangerRow, string DangerSlots, int DangerPer, string DangerText);

    static readonly PactMech[] PactMechs =
    [
        new("Breach", 47675, "map_contains_additional_unstable_breaches", [0, 1, 2, 3], "+{0} Breach", [("map_unstable_breach_spawns_boss", new[] { 0, 0, 0, 1 })],
            [new(17459, "map_breach_chance_to_be_xoph_+%", 80, 120, false, 4),
            new(40959, "map_breach_chance_to_be_tul_+%", 80, 120, false, 4),
            new(46672, "map_breach_chance_to_be_esh_+%", 80, 120, false, 4),
            new(59365, "map_breach_chance_to_be_uul_netol_+%", 70, 100, false, 4),
            new(15544, "map_breach_monster_quantity_+%", 8, 12, false, 10),
            new(27296, "map_breaches_num_additional_chests_to_spawn", 2, 3, false, 8),
            new(25758, "map_breach_time_passed_+%", -30, -20, false, 8),
            new(6248, "map_breach_size_+%", 15, 25, false, 6),
            new(37804, "map_breaches_large_chest_chance_+%", 30, 45, false, 6),
            new(37797, "map_breach_monster_unique_item_drop_chance_+%", 20, 30, false, 6),
            new(32432, "map_breach_number_of_rare_packs_+%", 10, 15, false, 6),
            new(32437, "map_breach_%_chance_for_1_additional_breach", 10, 15, false, 6),
            new(13803, "map_breach_has_large_chest", 1, 1, true, 4),
            new(25401, "map_breach_monster_granted_experience_+%", 10, 15, false, 6)],
            ["monster_life_more"], 4229, "0v", 10, "monsters have {0}% more life"),
        new("Abyss", 56095, "map_num_extra_abysses", [0, 1, 2, 3], "+{0} Abyss", [],
            [new(58518, "map_abyss_monster_spawn_amount_+%", 12, 18, false, 10),
            new(57106, "map_abyss_chasm_monster_quantity_+%", 50, 100, false, 8),
            new(62900, "map_contains_abyss_depths", 1, 1, true, 5),
            new(19273, "map_final_abyss_pit_spawn_abyss_miniboss", 1, 1, true, 5)],
            ["monster_damage_more"], 62024, "", 6, "monsters deal {0}% more damage"),
        new("Ritual", 18035, "map_area_contains_rituals", [0, 1, 1, 1], "Ritual Altars", [("map_ritual_encounter_count_is_four", new[] { 0, 0, 0, 1 })],
            [new(22080, "map_ritual_additional_reward_rerolls", 1, 2, false, 10),
            new(55611, "map_ritual_number_of_free_rerolls", 1, 1, true, 6),
            new(39183, "map_ritual_tribute_+%", 20, 25, false, 10),
            new(25413, "map_ritual_uber_rune_type_weighting_+%", 50, 75, false, 8),
            new(19294, "map_ritual_reward_count_+%", 15, 20, false, 6),
            new(38122, "map_ritual_deferred_rewards_are_offered_again_+%_sooner", 20, 30, false, 6),
            new(32382, "map_ritual_%_chance_to_drop_vessel_from_final_encounter", 10, 15, false, 6)],
            ["monster_attack_speed", "monster_cast_speed"], 9724, "vv", 5, "monsters +{0}% attack and cast speed"),
        new("Essence", 55759, "map_extra_monoliths", [0, 1, 2, 3], "+{0} Essence", [],
            [new(963, "map_essence_monolith_contains_essence_of_corruption_%", 20, 25, false, 8),
            new(20669, "map_essence_monsters_chance_for_3_additional_essences_%", 12, 17, false, 8),
            new(4526, "map_essence_monsters_drop_rare_item_with_random_essence_mod_%_chance", 40, 60, false, 10),
            new(10380, "map_essence_monsters_have_additional_essences", 1, 2, false, 6),
            new(23618, "map_essences_are_1_tier_higher_chance_%", 25, 35, false, 10),
            new(13817, "map_essence_monsters_higher_tier", 1, 1, true, 4),
            new(25082, "map_essence_monsters_have_an_additional_essence_%_chance", 10, 15, false, 6),
            new(37907, "map_essence_X_essences_at_highest_tier", 1, 1, true, 4)],
            ["monster_ele_res", "monster_chaos_res"], 8569, "0vv", 5, "monsters +{0}% elemental and chaos resistance"),
        new("Strongbox", 43977, "map_num_extra_strongboxes", [0, 1, 3, 5], "+{0} Strongboxes", [],
            [new(34259, "map_strongboxes_additional_pack_chance_%", 40, 60, false, 8),
            new(16268, "map_strongboxes_are_corrupted", 1, 1, true, 6),
            new(52795, "map_strongboxes_at_least_rare", 1, 1, true, 8),
            new(7552, "map_strongboxes_chance_to_be_unique_+%", 100, 150, false, 8),
            new(31584, "map_strongboxes_drop_x_additional_rare_items", 2, 3, false, 8),
            new(52802, "map_strongboxes_vaal_orb_drop_chance_%", 30, 50, false, 6),
            new(35567, "map_first_strongbox_contains_x_additional_rare_monsters", 2, 3, false, 4),
            new(38167, "map_strongbox_item_quantity_+%", 15, 20, false, 6),
            new(38172, "map_strongboxes_currency_is_duplicated", 1, 1, true, 4),
            new(13484, "map_strongbox_monsters_item_quantity_+%", 15, 20, false, 6),
            new(25293, "map_strongboxes_chance_to_be_rare_+%", 30, 45, false, 6),
            new(19228, "map_strongbox_mod_effect_+%", 15, 25, false, 6)],
            ["monster_phys_dr"], 4830, "0v", 6, "monsters +{0}% physical damage reduction"),
        new("Beyond", 16130, "map_beyond_rules", [0, 1, 1, 1], "Beyond", [("map_beyond_rules_chance_%", new[] { 0, 100, 100, 100 }), ("map_monster_beyond_portal_chance_+%", new[] { 0, 0, 40, 80 })],
            [new(13962, "map_beyond_basic_currency_quantity_+%_final_from_pale_faction", 20, 25, false, 8),
            new(52758, "map_beyond_divination_card_quantity_+%_final_from_demon_faction", 20, 25, false, 8),
            new(11922, "map_beyond_unique_item_quantity_+%_final_from_flesh_faction", 20, 25, false, 8),
            new(530, "map_beyond_portal_chance_+%", 12, 18, false, 10),
            new(34639, "map_monster_beyond_portal_chance_+%", 40, 60, false, 6),
            new(25296, "map_beyond_monster_item_quantity_+%", 10, 15, false, 6),
            new(25397, "map_beyond_monster_experience_+%", 10, 15, false, 6),
            new(37732, "map_beyond_boss_spawn_chance_+%", 25, 35, false, 6),
            new(21166, "map_beyond_demon_pack_size_+%", 10, 15, false, 6)],
            ["monster_move"], 39617, "0v", 5, "monsters +{0}% movement speed"),
        new("Domination", 1726, "map_num_extra_shrines", [0, 1, 2, 4], "+{0} Shrines", [("map_shrines_have_guaranteed_magic_pack", new[] { 0, 1, 1, 1 }), ("map_shrines_additional_pack_chance_%", new[] { 0, 0, 50, 100 })],
            [new(24555, "map_player_shrine_effect_duration_+%", 40, 60, false, 10),
            new(18714, "map_shrines_grant_a_random_additional_effect", 1, 1, true, 10),
            new(37881, "map_shrine_granted_player_buff_effect_+%", 20, 30, false, 8),
            new(37883, "map_shrines_chance_to_be_greed_shrine_%", 8, 12, false, 6),
            new(6129, "map_unique_monsters_have_X_shrine_effects", 1, 1, true, 4)],
            ["monster_es"], 14851, "0v", 6, "monsters gain {0}% of life as energy shield"),
        new("Torment", 43840, "map_spawn_extra_torment_spirits", [0, 1, 3, 5], "+{0} Tormented Spirits", [],
            [new(30820, "map_boss_chance_to_be_surrounded_by_spirits_%", 15, 25, false, 6),
            new(21499, "map_tormented_spirits_drop_x_additional_rare_items", 1, 2, false, 10),
            new(2270, "map_tormented_spirits_duration_+%", 40, 60, false, 8),
            new(62366, "map_tormented_spirits_movement_speed_+%", 20, 30, false, 6),
            new(19219, "map_tormented_spirits_rare_varieties", 1, 1, true, 4),
            new(21174, "map_contains_additional_tormented_graverobbers", 1, 1, true, 4),
            new(21172, "map_contains_additional_tormented_heretics", 1, 1, true, 4),
            new(21168, "map_contains_additional_tormented_betrayers", 1, 1, true, 4)],
            ["monster_ailments"], 10289, "v0", 5, "monsters have {0}% chance to ignite, freeze and shock"),
        new("Harbinger", 59743, "map_num_extra_harbingers", [0, 1, 2, 3], "+{0} Harbinger", [],
            [new(60851, "map_harbinger_additional_currency_shard_stack_chance_%", 100, 100, true, 8),
            new(39483, "map_harbinger_cooldown_speed_+%", 20, 30, false, 8),
            new(51619, "map_harbinger_portal_drops_additional_fragments", 1, 1, true, 6),
            new(38918, "map_harbingers_%_chance_to_be_replaced_as_atlas_boss", 20, 25, false, 10),
            new(21146, "map_harbingers_drops_additional_currency_shards", 2, 3, false, 6),
            new(25224, "map_harbinger_lucky_shard_drops", 1, 1, true, 4),
            new(37945, "map_harbingers_have_chance_to_drop_full_currency", 1, 1, true, 4),
            new(19237, "map_harbinger_currency_shards_duplicate_chance", 10, 15, false, 6)],
            ["monster_pen"], 6981, "0v", 3, "monster damage penetrates {0}% elemental resistances"),
        // Phase 12 (Forge): Legion and Delirium, so Timeless and Simulacrum splinters drop (core's own Legion and Delirium rewards).
        new("Legion", 13480, "map_legion_additional_number_of_sergeants", [0, 1, 2, 3], "Legion (+{0} Sergeants)", [("map_legion_league", new[] { 0, 1, 1, 1 }), ("map_legion_league_extra_spawns", new[] { 0, 1, 1, 2 })],
            [new(52632, "map_legion_additional_number_of_sergeants", 1, 2, false, 10),
            new(62503, "map_legion_generals_spawn_both_generals", 1, 1, true, 6),
            new(38031, "map_legion_general_chance_+%", 25, 35, false, 6),
            new(32409, "map_legion_duration_+%", 15, 25, false, 6),
            new(38039, "map_legion_chests_contains_an_additional_reward", 1, 1, true, 4),
            new(38022, "map_legion_sergeants_dropped_item_rarity_+%", 50, 75, false, 6),
            new(32415, "map_legion_pack_size_+%", 10, 15, false, 6)],
            ["monster_life_more"], 4229, "0v", 8, "monsters have {0}% more life"),
        new("Delirium", 241, "map_affliction_pack_size_+%", [0, 10, 20, 30], "Mirror, +{0}% packs", [("map_affliction_league", new[] { 0, 1, 1, 1 }), ("map_spawn_affliction_mirror", new[] { 0, 1, 1, 1 })],
            [new(4429, "map_affliction_pack_size_+%", 5, 10, false, 10),
            new(19319, "map_affliction_encounter_reward_types_+", 1, 1, true, 4),
            new(32397, "map_affliction_encounter_boss_chance_+%", 30, 45, false, 6),
            new(32403, "map_affliction_reward_progress_on_kill_+%", 10, 15, false, 6),
            new(32402, "map_affliction_rewards_+%_chance_to_drop_delirium_orbs", 15, 25, false, 6)],
            ["monster_damage_more"], 62024, "", 5, "monsters deal {0}% more damage"),
    ];

    sealed class Pact { public string Mech = ""; public int Tier; public List<(ushort Row, int Base)> Lines = []; }
    sealed class PactData { public List<Pact> Pacts = []; public int Due; }
    sealed record PactChoice(uint Id, string Mech, int Tier, List<(ushort Row, int Base)> Lines);

    readonly Dictionary<string, PactData> _pacts = new(StringComparer.Ordinal);
    string _pactSavePath = "";

    PactData PactsOf(string name) { lock (_pacts) return _pacts.TryGetValue(name, out var d) ? d : _pacts[name] = new PactData(); }
    static PactMech? MechBy(string name) => PactMechs.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    static string Roman(int t) => t switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", _ => t.ToString() };
    static int LineValue(PactLine l, int b, int tier)
    {
        int v = l.Fixed ? b : (int)Math.Round(b * PactLineScale[Math.Clamp(tier, 1, PactAbsMaxTier)]);
        return l.Stat.EndsWith("_%") || l.Stat.EndsWith("_%_chance") ? Math.Min(v, 100) : v;   // chance stats cap at 100
    }
    static int DangerValue(PactMech m, int tier) => m.DangerPer * tier;
    // Tier IV (Forge Ascend): the fixed line steps once more (flags stay 1), hidden stats stay at III.
    static int FixedAt(PactMech m, int tier) => tier <= 3 ? m.FixedValue[Math.Max(0, tier)] : m.FixedValue[3] + (m.FixedValue[3] - m.FixedValue[2]);
    static int HiddenAt(int[] v, int tier) => v[Math.Clamp(tier, 0, v.Length - 1)];

    // ---- Save: name|due|Mech:tier:row.base;row.base,... ----
    void LoadPacts()
    {
        _pactSavePath = Path.Combine(SaveDir(), "endlessstrand.pacts.txt");
        if (!File.Exists(_pactSavePath)) return;
        foreach (var line in File.ReadAllLines(_pactSavePath))
        {
            var f = line.Split('|');
            if (f.Length < 3) continue;
            var d = new PactData();
            int.TryParse(f[1], out d.Due);
            foreach (var p in f[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var q = p.Split(':');
                if (q.Length < 2 || MechBy(q[0]) is not { } m || !int.TryParse(q[1], out int tier) || tier < 1) continue;
                var pact = new Pact { Mech = m.Name, Tier = Math.Min(tier, PactAbsMaxTier) };
                if (q.Length > 2)
                    foreach (var rb in q[2].Split(';', StringSplitOptions.RemoveEmptyEntries))
                        if (rb.Split('.') is [var r, var b] && ushort.TryParse(r, out ushort row) && int.TryParse(b, out int bv) && m.Lines.Any(l => l.Row == row))
                            pact.Lines.Add((row, bv));
                d.Pacts.Add(pact);
            }
            lock (_pacts) _pacts[f[0]] = d;
        }
    }

    void SavePacts()
    {
        lock (_pacts)
            WriteSnapshot(_pactSavePath, _pacts.Where(e => !e.Key.Contains(EndlessPactMark) && (e.Value.Pacts.Count > 0 || e.Value.Due > 0)).Select(e =>
                $"{e.Key}|{e.Value.Due}|{string.Join(",", e.Value.Pacts.Select(p => $"{p.Mech}:{p.Tier}:{string.Join(";", p.Lines.Select(l => $"{l.Row}.{l.Base}"))}"))}"));
    }

    // ---- Offers ----
    // What can be offered: owned Pacts below III at their next tier; new mechanics while fewer than 4 are owned.
    List<(PactMech M, int Tier)> PactCandidates(string name)
    {
        var d = PactsOf(name);
        lock (d)
        {
            var list = new List<(PactMech, int)>();
            foreach (var m in PactMechs)
            {
                var own = d.Pacts.FirstOrDefault(p => p.Mech == m.Name);
                if (own is not null) { if (own.Tier < PactMaxTier) list.Add((m, own.Tier + 1)); }
                else if (d.Pacts.Count < PactMaxMechanics) list.Add((m, 1));
            }
            return list;
        }
    }

    // Called when a pick is earned (Rogue.GrantPick): a clear on a multiple of PactEvery makes that pick a Pact pick.
    void PactOnGrant(Player player, int depth)
    {
        if (!PactsEnabled || depth <= 0 || depth % PactEvery != 0 || PactCandidates(PactKey(player)).Count == 0) return;
        var d = PactsOf(PactKey(player));
        int due; lock (d) due = ++d.Due;
        SavePacts();
        _mod.Log($"endlessstrand {Name(player)}: pact pick earned at depth {depth} ({due} due)");
    }

    bool PactDue(Player player)
    {
        if (!PactsEnabled) return false;
        var d = PactsOf(PactKey(player));
        int due; lock (d) due = d.Due;
        return due > 0 && PactCandidates(PactKey(player)).Count > 0;
    }

    static List<(ushort Row, int Base)> RollPactLines(PactMech m, int tier, Random rng)
    {
        var pool = m.Lines.Where(l => tier > 1 || !l.Fixed).ToList();
        var got = new List<(ushort, int)>();
        while (got.Count < 2 && pool.Count > 0)
        {
            double roll = rng.NextDouble() * pool.Sum(l => l.Weight);
            var pick = pool[^1];
            foreach (var l in pool) if ((roll -= l.Weight) < 0) { pick = l; break; }
            pool.Remove(pick);
            got.Add((pick.Row, rng.Next(Math.Min(pick.Min, pick.Max), Math.Max(pick.Min, pick.Max) + 1)));
        }
        return got;
    }

    List<PactChoice> RollPacts(Player player)
    {
        var rng = Random.Shared;
        var cands = PactCandidates(PactKey(player));
        int n = 3 + (TreeRank(CharacterKey(player), "keeneye") > 0 ? 1 : 0);   // Keen Eye (Tree): a 4th jewel
        var list = new List<PactChoice>();
        while (list.Count < n && cands.Count > 0)
        {
            var (m, tier) = cands[rng.Next(cands.Count)];
            cands.RemoveAll(c => c.M == m);
            list.Add(new PactChoice(Interlocked.Increment(ref _choiceIds), m.Name, tier, RollPactLines(m, tier, rng)));
        }
        return list;
    }

    static string PactLinesText(PactMech m, int tier, List<(ushort Row, int Base)> lines) =>
        string.Join(", ", lines.Select(l => m.Lines.FirstOrDefault(x => x.Row == l.Row) is { } pl ? $"{pl.Stat} {LineValue(pl, l.Base, tier):+0;-0}" : l.Row.ToString()));

    Item? PactItem(Player player, ItemCatalog items, PactChoice c)
    {
        var type = ChoiceBases.Select(id => items.Find(id)).FirstOrDefault(t => t is { Supported: true });
        if (type is null || MechBy(c.Mech) is not { } m) return null;
        var mods = new List<ItemMod> { new(ModSection.Explicit, m.FixedRow, [m.FixedValue[c.Tier]]) };
        foreach (var (row, b) in c.Lines)
            if (m.Lines.FirstOrDefault(l => l.Row == row) is { } pl) mods.Add(new ItemMod(ModSection.Explicit, row, [LineValue(pl, b, c.Tier)]));
        int dv = DangerValue(m, c.Tier);
        int[] dvals = m.DangerSlots.Length == 0 ? new[] { dv } : m.DangerSlots.Select(ch => ch == 'v' ? dv : 0).ToArray();
        mods.Add(new ItemMod(ModSection.Scourge, m.DangerRow, dvals));
        IReadOnlyList<uint> name = [];
        try
        {
            if (Game.RollsFor(player) is ItemRolls rolls) name = rolls.RareName(type, Random.Shared);
        }
        catch { }
        return ItemCatalog.Create(type) with { Rarity = ItemRarity.Rare, Identified = true, Mods = mods, NameWords = name };
    }

    // Rogue.OpenRogueOffer hands over here when the offer is a Pact pick (same window, same Escape/waiting rules).
    async Task<string?> OpenPactOffer(Player player, OpenOffer o)
    {
        if (CardWindowEnabled && KnownLece(player)) { o.SkipId = 0; return await OpenCardOffer(player, o); }   // Cards
        if (Game.ItemsFor(player) is not ItemCatalog items) return "item data not found";
        var built = o.Pacts.Select(c => (c.Id, Item: PactItem(player, items, c))).Where(c => c.Item is not null).Select(c => (c.Id, c.Item!)).ToList();
        if (built.Count != o.Pacts.Count) return "jewel base not in the item data";
        o.SkipId = 0;
        var ip = Program.PlayerOf(player);
        o.Open = true;
        await ip.Send(InstanceInventories.AddInventory(0x600, NpcShops.Tab, NpcShops.Manager, QuestRewardCatalog.Arrange(built, items)), $"0x00c0 Endless Strand pact: {built.Count} choices");
        await ip.Send(InstanceNpcs.OpenQuestReward(0x600, PickOfferRow), "0x0087 Endless Strand pact window");
        _mod.Log($"endlessstrand {Name(player)}: pact window opened: {string.Join(" | ", o.Pacts.Select(c => $"{c.Mech} T{c.Tier} ({PactLinesText(MechBy(c.Mech)!, c.Tier, c.Lines)})"))}");
        return null;
    }

    async Task<bool> TakePact(Player player, OpenOffer o, uint itemId)
    {
        var c = o.Pacts.FirstOrDefault(x => x.Id == itemId);
        if (c is null || MechBy(c.Mech) is not { } m) return true;   // our window is up: never let a stray id reach the vendor code
        var d = PactsOf(PactKey(player));
        var r = Of(player).Rogue;
        int left;
        lock (d)
        {
            var own = d.Pacts.FirstOrDefault(p => p.Mech == m.Name);
            if (own is null) d.Pacts.Add(own = new Pact { Mech = m.Name });
            own.Tier = c.Tier; own.Lines = c.Lines;
            d.Due = Math.Max(0, d.Due - 1);
        }
        lock (r) { r.Offers = Math.Max(0, r.Offers - 1); left = r.Offers; }
        SavePacts(); Save();
        await CloseRogueWindow(player, o, "pact picked");
        lock (_offers) o.Pacts = [];
        _mod.Log($"endlessstrand {Name(player)}: pact pick {m.Name} T{c.Tier}: {m.FixedStat} {m.FixedValue[c.Tier]}, {PactLinesText(m, c.Tier, c.Lines)}; danger {string.Join("/", m.DangerKeys)} +{DangerValue(m, c.Tier)}");
        _ = PushState(player);
        if (left > 0) _ = OpenOfferLater(player, 800);
        return true;
    }

    // ---- Effect: on every Strand opened (Rogue's open wrapper and the device path) ----
    MapMods? WithPacts(Player player, MapMods? mods, int depth)
    {
        mods = ForgeMapStats(player, mods);   // Forge sigils (Phase 12)
        var d = PactsOf(PactKey(player));
        List<Pact> pacts; lock (d) pacts = [.. d.Pacts];
        if (pacts.Count == 0) return mods;
        var stats = new Dictionary<uint, int>(mods?.Stats ?? new Dictionary<uint, int>());
        var log = new List<string>();
        void Add(string name, int v)
        {
            if (v == 0) return;
            uint st = Stat.Of(name);
            stats[st] = stats.GetValueOrDefault(st) + v;
            log.Add($"{name} {v:+0;-0}");
        }
        foreach (var p in pacts)
        {
            if (MechBy(p.Mech) is not { } m) continue;
            Add(m.FixedStat, FixedAt(m, p.Tier));
            foreach (var (st, vals) in m.Hidden) Add(st, HiddenAt(vals, p.Tier));
            foreach (var (row, b) in p.Lines) if (m.Lines.FirstOrDefault(l => l.Row == row) is { } pl) Add(pl.Stat, ForgeLine(CharacterKey(player), p.Mech, pl, LineValue(pl, b, p.Tier)));
            foreach (var k in m.DangerKeys) if (RogueMapStats.TryGetValue(k, out var names)) foreach (var nm in names) Add(nm, DangerValue(m, p.Tier));
        }
        _mod.Log($"endlessstrand {Name(player)}: pact map stats T{StrandTier(depth)} ({string.Join(", ", pacts.Select(p => $"{p.Mech} {Roman(p.Tier)}"))}): {string.Join(", ", log)}");
        return new MapMods(stats, mods?.Quality ?? 0);
    }

    double PactJuice(Player player) { var d = PactsOf(PactKey(player)); lock (d) return d.Pacts.Sum(p => PactJuiceByTier[Math.Clamp(p.Tier, 0, PactAbsMaxTier)]) + ForgeJuice(CharacterKey(player)); }

    // Rogue.ForfeitWaitingPicks: a waiting Pact pick is lost with the other waiting picks.
    void PactForfeit(Player player)
    {
        var d = PactsOf(PactKey(player));
        int lost; lock (d) { lost = d.Due; d.Due = 0; }
        lock (_offers) if (_offers.TryGetValue(CharacterKey(player), out var o)) o.Pacts = [];
        if (lost > 0) { SavePacts(); _mod.Log($"endlessstrand {Name(player)}: {lost} waiting pact pick(s) lost"); }
    }

    // Prestige retire: Pacts belong to one life.
    void PactWipe(string name)
    {
        lock (_pacts) _pacts.Remove(name);
        SavePacts();
        ForgeWipe(name);   // Forge: a retire resets it too (Phase 12)
    }

    // Tracker (Rogue.RoguePicksJson): one parchment line per Pact, its danger red-orange.
    List<(string T, string C)> PactTrackerLines(Player player)
    {
        var d = PactsOf(PactKey(player));
        var lines = new List<(string T, string C)>();
        lock (d)
            foreach (var p in d.Pacts)
                if (MechBy(p.Mech) is { } m)
                {
                    lines.Add(($"{m.Name} Pact {Roman(p.Tier)}: {string.Format(m.FixedText, FixedAt(m, p.Tier))}{ForgeTag(CharacterKey(player), m.Name)}", "m"));
                    lines.Add(($"{m.Name} Pact: {string.Format(m.DangerText, DangerValue(m, p.Tier))}", "c"));
                }
        lines.AddRange(ForgeTrackerLines(player));   // Forge boosts
        return lines;
    }

    void HookPacts(string id)
    {
        LoadPacts();

        // Death: each Pact drops one tier (soft failure), never below I (design: Pacts never disappear until prestige).
        GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            if (InPinnacle(ctx.Player)) return;   // pinnacle arenas: no Endless Strand death penalty (Pinnacles.cs)
            if (InEndless(ctx.Player)) return;   // an Endless run's Pacts end with the run: no tier loss, no Forge seal spent
            var d = PactsOf(PactKey(ctx.Player));
            string before, after;
            lock (d)
            {
                if (d.Pacts.Count == 0) return;
                before = string.Join(", ", d.Pacts.Select(p => $"{p.Mech} {Roman(p.Tier)}"));
                if (d.Pacts.All(p => p.Tier <= 1)) return;
                foreach (var p in d.Pacts) if (p.Tier > 1 && !ForgeSealUse(CharacterKey(ctx.Player), p.Mech)) p.Tier--;   // a Forge seal keeps one (Phase 12)
                after = d.Pacts.Count == 0 ? "none" : string.Join(", ", d.Pacts.Select(p => $"{p.Mech} {Roman(p.Tier)}"));
            }
            SavePacts();
            _mod.Log($"endlessstrand {Name(ctx.Player)}: death dropped pacts a tier: {before} -> {after}");
            await PushState(ctx.Player);
            _ = Say(ctx.Player, $"Death weakened your Pacts: {after}.", "Strand pacts", "Warning");
        });

        GameEvents.Command(id, "pact", "/pact [offer | force <mechanic> [tier] | wipe] (Endless Strand Pacts: list; dev: grant a Pact pick and open it, set a Pact, wipe them)", async (Player player, string[] args) =>
        {
            if (await DevOnly(player, "pact", args)) return;   // beta: dev commands off
            var d = PactsOf(PactKey(player));
            var r = Of(player).Rogue;
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (sub == "offer")
            {
                lock (d) d.Due++;
                lock (r) r.Offers++;
                SavePacts(); Save();
                lock (_offers) if (_offers.TryGetValue(CharacterKey(player), out var o) && !o.Open) { o.Choices = []; o.Cur = null; }
                await player.Commands!.Reply(await OpenRogueOffer(player) is { } w ? $"Pact pick granted; window: {w}." : "Pact pick granted, window open.");
                return;
            }
            if (sub == "force")
            {
                if (args.Length < 2 || MechBy(args[1]) is not { } m)
                {
                    await player.Commands!.Reply($"Usage: /pact force <mechanic> [tier 1-3]. Mechanics: {string.Join(", ", PactMechs.Select(x => x.Name))}.");
                    return;
                }
                int tier = args.Length > 2 && int.TryParse(args[2], out int t) ? Math.Clamp(t, 1, PactMaxTier) : 1;
                lock (d)
                {
                    var own = d.Pacts.FirstOrDefault(p => p.Mech == m.Name);
                    if (own is null) d.Pacts.Add(own = new Pact { Mech = m.Name });
                    own.Tier = tier; own.Lines = RollPactLines(m, tier, Random.Shared);
                }
                SavePacts();
                _ = PushState(player);
                Pact cur; lock (d) cur = d.Pacts.First(p => p.Mech == m.Name);
                _mod.Log($"endlessstrand {Name(player)}: pact forced {m.Name} T{tier}: {PactLinesText(m, tier, cur.Lines)}");
                await player.Commands!.Reply($"Forced {m.Name} Pact {Roman(tier)} ({PactLinesText(m, tier, cur.Lines)}). Takes effect on the next Strand opened.");
                return;
            }
            if (sub == "wipe")
            {
                PactWipe(CharacterKey(player));
                _ = PushState(player);
                await player.Commands!.Reply("Pacts wiped.");
                return;
            }
            string list;
            lock (d) list = d.Pacts.Count == 0 ? "none" : string.Join(", ", d.Pacts.Select(p => $"{p.Mech} {Roman(p.Tier)}"));
            await player.Commands!.Reply($"Pacts: {list}. Pact picks due: {d.Due}.");
        });
    }
}
