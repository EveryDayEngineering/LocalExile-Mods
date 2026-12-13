using System.Text.Json;
using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand polish job 3: picks and Pacts in our own card window (client DrawPicks) instead of the quest-reward window
// with rare jewels. Same rules as before (Rogue/Pacts): the offer, TakePick/TakePact, waiting picks and Lilly are unchanged.
// Later = the old Escape (the pick waits). An area change closes the window; the pick waits. Off: CardWindowEnabled = false.
public sealed partial class EndlessStrandMod
{
    const bool CardWindowEnabled = true;
    // Reroll all Pact choices: once per Pact offer, paid in Fuel. TEST: unlocked for everyone; later a prestige tree node.
    const int PactRerollFuel = 100;
    const bool PactRerollTest = false;   // beta: reroll-all waits for its prestige node
    bool PactRerollUnlocked(Player player) => PactRerollTest;
    const bool LillyOpensPick = false;   // v32 (design): the HUD Reward square reopens a waiting pick, not Lilly
    const string PickWarnBanner = "Unclaimed reward! Pick it before you enter, or it is lost";

    int RogueWaiting(Player p)
    {
        if (InEndless(p)) return 0;
        var r = Of(p).Rogue;
        lock (r) return r.Offers;
    }

    static readonly string[] CardSizes = ["", "Small", "Medium", "Large"];
    // Hidden Pact stats (no tooltip line before): words, "" = don't show.
    static readonly Dictionary<string, string> PactHiddenWords = new(StringComparer.Ordinal)
    {
        ["map_unstable_breach_spawns_boss"] = "An unstable Breach boss appears",
        ["map_ritual_encounter_count_is_four"] = "4 Ritual Altars",
        ["map_monster_beyond_portal_chance_+%"] = "+{0}% Beyond portals",
        ["map_shrines_have_guaranteed_magic_pack"] = "Each Shrine is guarded by a Magic pack",
        ["map_shrines_additional_pack_chance_%"] = "{0}% chance: 2nd Shrine pack",
        ["map_legion_league"] = "A Legion encounter",
    };

    static string CapFirst(string t) => t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t[1..];
    static string JArr(IEnumerable<string> xs) => "[" + string.Join(",", xs.Select(J)) + "]";

    // Words for the Atlas-style Pact bonuses (Dec 10), added to the Forge's PactWords at load.
    static readonly (string Stat, string Words)[] MorePactWords =
    [
        ("map_affliction_pack_size_+%", "+{0}% pack size"),
        ("map_breach_size_+%", "Breaches are {0}% larger"),
        ("map_breaches_large_chest_chance_+%", "+{0}% large Breach chests"),
        ("map_breach_monster_unique_item_drop_chance_+%", "+{0}% Breach unique drops"),
        ("map_breach_number_of_rare_packs_+%", "+{0}% rare Breach packs"),
        ("map_breach_%_chance_for_1_additional_breach", "{0}% chance: 1 more Breach"),
        ("map_breach_has_large_chest", "Breaches hold a large chest"),
        ("map_breach_monster_granted_experience_+%", "+{0}% Breach experience"),
        ("map_final_abyss_pit_spawn_abyss_miniboss", "Last Abyss pit has a boss"),
        ("map_ritual_reward_count_+%", "+{0}% Ritual rewards"),
        ("map_ritual_deferred_rewards_are_offered_again_+%_sooner", "Deferred rewards {0}% sooner"),
        ("map_ritual_%_chance_to_drop_vessel_from_final_encounter", "{0}% Ritual Vessel chance"),
        ("map_essence_monsters_higher_tier", "Essences are one tier higher"),
        ("map_essence_monsters_have_an_additional_essence_%_chance", "{0}% chance: extra Essence"),
        ("map_essence_X_essences_at_highest_tier", "+{0} top-tier Essence"),
        ("map_strongbox_item_quantity_+%", "+{0}% Strongbox items"),
        ("map_strongboxes_currency_is_duplicated", "Strongbox currency is doubled"),
        ("map_strongbox_monsters_item_quantity_+%", "+{0}% Strongbox pack loot"),
        ("map_strongboxes_chance_to_be_rare_+%", "+{0}% rare Strongboxes"),
        ("map_strongbox_mod_effect_+%", "Strongbox mods {0}% stronger"),
        ("map_beyond_monster_item_quantity_+%", "+{0}% Beyond monster loot"),
        ("map_beyond_monster_experience_+%", "+{0}% Beyond experience"),
        ("map_beyond_boss_spawn_chance_+%", "+{0}% Beyond boss chance"),
        ("map_beyond_demon_pack_size_+%", "Beyond packs are {0}% bigger"),
        ("map_shrine_granted_player_buff_effect_+%", "Shrine buffs {0}% stronger"),
        ("map_shrines_chance_to_be_greed_shrine_%", "{0}% Greed Shrine chance"),
        ("map_unique_monsters_have_X_shrine_effects", "Uniques carry a Shrine buff"),
        ("map_tormented_spirits_rare_varieties", "Tormented spirits are rare kinds"),
        ("map_contains_additional_tormented_graverobbers", "+{0} Graverobber spirit"),
        ("map_contains_additional_tormented_heretics", "+{0} Heretic spirit"),
        ("map_contains_additional_tormented_betrayers", "+{0} Betrayer spirit"),
        ("map_harbingers_drops_additional_currency_shards", "+{0} shards per Harbinger"),
        ("map_harbinger_lucky_shard_drops", "Lucky Harbinger shards"),
        ("map_harbingers_have_chance_to_drop_full_currency", "Harbingers can drop full orbs"),
        ("map_harbinger_currency_shards_duplicate_chance", "{0}% double Harbinger shards"),
        ("map_legion_general_chance_+%", "+{0}% Legion General chance"),
        ("map_legion_duration_+%", "+{0}% Legion time"),
        ("map_legion_chests_contains_an_additional_reward", "Legion chests: +1 reward"),
        ("map_legion_sergeants_dropped_item_rarity_+%", "+{0}% Sergeant item rarity"),
        ("map_legion_pack_size_+%", "Legion packs are {0}% bigger"),
        ("map_affliction_encounter_reward_types_+", "+{0} Delirium reward type"),
        ("map_affliction_encounter_boss_chance_+%", "+{0}% Delirium boss chance"),
        ("map_affliction_reward_progress_on_kill_+%", "Delirium rewards {0}% faster"),
        ("map_affliction_rewards_+%_chance_to_drop_delirium_orbs", "+{0}% Delirium Orb chance"),
    ];

    void HookCards(string id)
    {
        foreach (var (st, w) in MorePactWords) PactWords[st] = w;
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            OpenOffer? o;
            lock (_offers) _offers.TryGetValue(CharacterKey(player), out o);
            if (o is { Open: true, Card: true })
            {
                o.Open = false; o.Card = false; o.ClosedAt = DateTime.UtcNow;
                _mod.Log($"endlessstrand {Name(player)}: card window closed by the area change, the pick waits");
            }
            await Task.CompletedTask;
        });
    }

    async Task<string?> OpenCardOffer(Player player, OpenOffer o)
    {
        string json;
        try { json = CardOfferJson(player, o); }
        catch (Exception e) { return $"card window failed: {e.GetBaseException().Message}"; }
        o.Open = true; o.Card = true;
        try { await Program.PlayerOf(player).Send(InstanceNpcs.Talk(0), "0x0084 Endless Strand cards: dialogue ended"); } catch { }
        _mod.Log($"endlessstrand {Name(player)}: card window opened ({(o.Pacts.Count > 0 ? "pact" : "pick")}, {o.Choices.Count + o.Pacts.Count + (o.SkipId != 0 ? 1 : 0)} cards){(o.Choices.FirstOrDefault(c => c.Curse2 is not null) is { } gc ? $", Greed size {gc.Size}: {gc.Curse.Name} + {gc.Curse2!.Name}" : "")}: {string.Join(" | ", o.Choices.Select(c => c.Boon.Name + " " + c.Size))}");
        await Lece(player, "PickOffer", json);
        return null;
    }

    // The HUD square: picks waiting (hideout), and a click opens the window (Lilly does the same).
    int PickWaiting(Player player) { var r = Of(player).Rogue; lock (r) return r.Offers; }

    async Task CardOpenFromTracker(Player player)
    {
        try
        {
            string? why = await OpenRogueOffer(player);
            _mod.Log($"endlessstrand {Name(player)}: pick square: {why ?? "opened"}");
            if (why is not null and not "already open") _ = Say(player, $"No pick window: {why}.", "Strand pick");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: pick square failed: {e.GetBaseException().Message}"); }
    }

    async Task CloseCardOffer(Player player, OpenOffer o, string why)
    {
        o.Open = false; o.Card = false; o.ClosedAt = DateTime.UtcNow;
        _mod.Log($"endlessstrand {Name(player)}: card window closed ({why})");
        await Lece(player, "PickClose", "{}");
        _ = PushState(player);
    }

    async Task CardFromTracker(Player player, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool later = root.TryGetProperty("later", out var l) && l.ValueKind == JsonValueKind.True;
            bool reroll = root.TryGetProperty("reroll", out var rr) && rr.ValueKind == JsonValueKind.True;
            uint id = root.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetUInt32(out var u) ? u : 0;
            OpenOffer? o;
            lock (_offers) _offers.TryGetValue(CharacterKey(player), out o);
            if (o is not { Open: true, Card: true }) { _mod.Log($"endlessstrand {Name(player)}: card request with no window open"); await Lece(player, "PickClose", "{}"); return; }
            if (Of(player).Rogue.Offers <= 0 || !Game.OwnHideout(player) && !InEndlessZone(player)) return;
            if (reroll)
            {
                string? why = await CardReroll(player, o);
                if (why is not null) { _mod.Log($"endlessstrand {Name(player)}: pact reroll refused: {why}"); _ = Say(player, why, "Pact reroll"); await Lece(player, "PickOffer", CardOfferJson(player, o)); }
                return;
            }
            if (later)
            {
                await CloseRogueWindow(player, o, "later");
                if (!InEndless(player)) _ = Say(player, "Pick waiting: the Reward button opens it. It is lost once you enter the next Strand.", "Strand pick");
                return;
            }
            if (player.Closed || player.LeavingArea) return;
            bool known = o.Choices.Any(c => c.Id == id) || o.Pacts.Any(p => p.Id == id) || o.SkipId != 0 && o.SkipId == id;
            if (!known) { _mod.Log($"endlessstrand {Name(player)}: card take {id} refused: not in the offer"); return; }
            _mod.Log($"endlessstrand {Name(player)}: card take {id}");
            if (o.SkipId != 0 && id == o.SkipId && o.Cur is { } cur && await CardCurrencyToInventory(player, o, cur)) return;
            await TakePick(player, id);
            _ = PushState(player);
        }
        catch (Exception e) { _mod.Log($"endlessstrand: card request failed: {e.GetBaseException().Message}"); }
    }

    async Task<string?> CardReroll(Player player, OpenOffer o)
    {
        if (o.Pacts.Count == 0) return "Only a Pact pick can be rerolled.";
        if (!PactRerollUnlocked(player)) return "Rerolling Pacts is locked.";
        if (ReferenceEquals(o.PactRerolled, o.Pacts)) return "You already rerolled this offer.";
        var stash = ScanStash(player);
        int fuel = Have(stash, "fuel");
        if (fuel < PactRerollFuel) return $"That needs {PactRerollFuel} Fuel, your stash has {fuel}.";
        if (!await StashTake(player, stash, [(s => s.Key == "fuel", PactRerollFuel)], "pact reroll")) return "The stash changed, try again.";
        var fresh = RollPacts(player);
        lock (_offers) { o.Pacts = fresh; o.PactRerolled = fresh; }
        _mod.Log($"endlessstrand {Name(player)}: pact offer rerolled for {PactRerollFuel} Fuel: {string.Join(" | ", fresh.Select(c => $"{c.Mech} T{c.Tier}"))}");
        await Lece(player, "PickOffer", CardOfferJson(player, o));
        return null;
    }

    // The currency choice's icon: the base's art (Annulment's file has its own name).
    static string CurrencyArt(string baseId)
    {
        string last = baseId[(baseId.LastIndexOf('/') + 1)..];
        return "Art/2DItems/Currency/" + (last == "CurrencyRemoveMod" ? "AnnullOrb" : last) + ".dds";
    }

    // Taking the currency choice in the card window: straight into the main inventory, as a quest reward goes.
    // False (nothing changed) when it doesn't fit: TakePick then queues it to drop at your feet as before.
    async Task<bool> CardCurrencyToInventory(Player player, OpenOffer o, (string Base, string Name, int N) cur)
    {
        if (Game.ItemsFor(player) is not ItemCatalog catalog || catalog.Find(cur.Base) is not { Supported: true } type) return false;
        var item = ItemCatalog.Create(type) with { StackSize = (ushort)cur.N };
        var inv = Game.ItemsOf(player);
        const byte row = PlayerInventories.MainInventory;
        if (!inv.Fits(row, item, Game.ShapeOf)) { _mod.Log($"endlessstrand {Name(player)}: currency choice doesn't fit the inventory, it drops instead"); return false; }
        var added = Saves.Atomically(() =>
        {
            var result = inv.AddStacked(row, item, Game.ShapeOf);
            if (result.Left != 0) throw new InvalidOperationException("Inventory changed during reward delivery");
            return result;
        });
        o.Open = false;
        var rs = Of(player).Rogue;
        int left;
        lock (rs) { rs.Offers = Math.Max(0, rs.Offers - 1); left = rs.Offers; }
        Save();
        await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), added.RemovedIds, added.AddedItems),
            $"0x00bf Endless Strand currency choice: {cur.Name} x{cur.N}");
        await CloseRogueWindow(player, o, "currency taken");
        lock (_offers) { o.Choices = []; o.SkipId = 0; o.Cur = null; }
        _mod.Log($"endlessstrand {Name(player)}: took currency {cur.Name} x{cur.N} into the inventory instead of a pick, {left} waiting");
        _ = PushState(player);
        if (left > 0) _ = OpenOfferLater(player, 800);
        return true;
    }

    // Remove a Pact (design, Dec 10: reverses the Dec 8 "never remove" rule): Forge Pact tab, paid in Fuel by tier, hideout only.
    // Frees the slot; the Pact's Empower ranks, seal and upgrade counts go with it.
    static readonly int[] PactRemoveFuel = [0, 500, 1000, 1800, 3000];   // by tier I..IV

    async Task PactRemoveFromTracker(Player player, string json)
    {
        try
        {
            string act = "";
            using (var doc = JsonDocument.Parse(json))
                if (doc.RootElement.TryGetProperty("a", out var a)) act = a.GetString() ?? "";
            string mech = act.StartsWith("remove:", StringComparison.Ordinal) ? act[7..] : "";
            string? why = await PactRemove(player, mech);
            if (why is not null) { _mod.Log($"endlessstrand {Name(player)}: pact remove {mech} refused: {why}"); _ = Say(player, why, "Strand Forge"); }
            await PushState(player);
        }
        catch (Exception e) { _mod.Log($"endlessstrand: pact remove failed: {e.GetBaseException().Message}"); }
    }

    async Task<string?> PactRemove(Player player, string mech)
    {
        if (InEndless(player) || !Game.OwnHideout(player)) return "Remove a Pact from your hideout.";
        var d = PactsOf(PactKey(player));
        int tier;
        lock (d) tier = d.Pacts.FirstOrDefault(p => p.Mech == mech)?.Tier ?? 0;
        if (tier <= 0) return $"You have no {mech} Pact.";
        int cost = PactRemoveFuel[Math.Clamp(tier, 1, PactRemoveFuel.Length - 1)];
        var stash = ScanStash(player);
        int fuel = Have(stash, "fuel");
        if (fuel < cost) return $"Removing {mech} {Roman(tier)} needs {cost} Fuel. Your stash has {fuel}.";
        if (!await StashTake(player, stash, [(s => s.Key == "fuel", cost)], $"remove {mech}")) return "The stash changed, try again.";
        lock (d) d.Pacts.RemoveAll(p => p.Mech == mech);
        var f = ForgeOf(CharacterKey(player));
        lock (f)
        {
            f.Mastery.Remove(mech);
            f.Seals.Remove(mech);
            foreach (var k in f.Uses.Keys.Where(k => k.EndsWith("." + mech, StringComparison.Ordinal)).ToList()) f.Uses.Remove(k);
        }
        SavePacts(); SaveForge();
        _mod.Log($"endlessstrand {Name(player)}: pact removed: {mech} {Roman(tier)} for {cost} Fuel");
        _ = Say(player, $"{mech} Pact removed for {cost} Fuel. Its slot is free.", "Strand Forge");
        return null;
    }

    // {k,title,sub,where,endless,cards:[{id,n,size,tag,up,cur,b:[],cn,c,notes:[]}],slots:[{t,on}]}
    string CardOfferJson(Player player, OpenOffer o)
    {
        int tier = TierOf(player);
        bool endless = InEndless(player), pact = o.Pacts.Count > 0;
        var r = Of(player).Rogue;
        int waiting; List<RoguePick> held;
        lock (r) { waiting = r.Offers; held = r.Picks.ToList(); }
        var cards = new List<string>();
        string Card(uint id, string n, int size, string tag, bool up, bool cur, IEnumerable<string> b, string cn, string c, IEnumerable<string> notes, string icon = "") =>
            $"{{\"id\":{id},\"icon\":{J(icon)},\"n\":{J(n)},\"size\":{size},\"tag\":{J(tag)},\"up\":{(up ? "true" : "false")},\"cur\":{(cur ? "true" : "false")},\"b\":{JArr(b)},\"cn\":{J(cn)},\"c\":{J(c)},\"notes\":{JArr(notes.Where(x => x.Length > 0))}}}";
        var slots = new List<string>();
        if (pact)
        {
            var d = PactsOf(PactKey(player));
            List<(string Mech, int Tier)> own;
            lock (d) own = d.Pacts.Select(p => (p.Mech, p.Tier)).ToList();
            foreach (var c in o.Pacts)
            {
                if (MechBy(c.Mech) is not { } m) continue;
                var mine = own.FirstOrDefault(p => p.Mech == m.Name);
                bool up = mine.Mech is not null;
                var lines = new List<string> { string.Format(m.FixedText, FixedAt(m, c.Tier)) };
                foreach (var (st, vals) in m.Hidden)
                {
                    int hv = HiddenAt(vals, c.Tier);
                    if (hv != 0 && PactHiddenWords.TryGetValue(st, out var w) && w.Length > 0) lines.Add(string.Format(w, hv));
                }
                foreach (var (row, bv) in c.Lines)
                    if (m.Lines.FirstOrDefault(x => x.Row == row) is { } pl) lines.Add(CapFirst(PactLineText(pl, LineValue(pl, bv, c.Tier))));
                int juice = PactJuiceByTier[Math.Clamp(c.Tier, 0, PactAbsMaxTier)];
                var notes = up
                    ? new[] { $"You have {m.Name} {Roman(mine.Tier)}. Its bonus lines are rerolled.", $"Chase juice {PactJuiceByTier[Math.Clamp(mine.Tier, 0, PactAbsMaxTier)]} -> {juice}" }
                    : new[] { $"Takes slot {own.Count + 1} of {PactMaxMechanics}.", $"Chase juice +{juice}" };
                cards.Add(Card(c.Id, $"{m.Name} Pact {Roman(c.Tier)}", Math.Min(c.Tier, 3), up ? $"Upgrade from {Roman(mine.Tier)}" : "New", up, false,
                    lines, "Danger", CapFirst(string.Format(m.DangerText, DangerValue(m, c.Tier))), notes));
            }
            foreach (var p in own) slots.Add($"{{\"t\":{J($"{p.Mech} {Roman(p.Tier)}")},\"on\":true}}");
            for (int s = own.Count; s < PactMaxMechanics; s++) slots.Add("{\"t\":\"Empty\",\"on\":false}");
        }
        else
        {
            foreach (var c in o.Choices)
            {
                if (c.Curse2 is { } c2)   // Greed card (v0.2): loot lines for you, two curses (one per line: client v37.4)
                {
                    int gHeld = held.Count(h => h.Boon == "Greed");
                    var gLines = GreedShown(Of(player).Depth + 1).Select(g => CapFirst(Describe(g, c.Size, tier))).ToList();
                    cards.Add(Card(c.Id, "Greed", c.Size, CardSizes[Math.Clamp(c.Size, 0, 3)], false, false, gLines,
                        $"{c.Curse.Name} + {c2.Name}", $"{CapFirst(Describe(c.Curse, c.Size, tier))}\n{CapFirst(Describe(c2, c.Size, tier))}",
                        [gHeld > 0 ? $"You hold {gHeld} Greed already." : "No boon for you: more loot for two curses.",
                         Of(player).Depth + 1 < GreedPackDepth ? $"Pack size joins at Depth {GreedPackDepth}." : ""]));
                    continue;
                }
                var same = held.Where(h => h.Boon == c.Boon.Name).ToList();
                int have = same.Sum(h => BoonBy(h.Boon) is { } e ? Value(e, h.Size, tier) : 0), v = Value(c.Boon, c.Size, tier);
                string note = c.Boon.Fixed ? (same.Count > 0 ? $"You hold {same.Count} already." : "")
                    : same.Count > 0 ? $"You hold {same.Count}. With this: {CapFirst(string.Format(c.Boon.Text, Math.Abs(have + v)))}" : $"Your first {c.Boon.Name}.";
                cards.Add(Card(c.Id, c.Boon.Name, c.Size, CardSizes[Math.Clamp(c.Size, 0, 3)], false, false,
                    [CapFirst(Describe(c.Boon, c.Size, tier))], c.Curse.Name, CapFirst(Describe(c.Curse, c.Size, tier)), [note]));
            }
            if (o.SkipId != 0 && o.Cur is { } cur)
                cards.Add(Card(o.SkipId, $"{cur.Name} x{cur.N}", 0, "instead of a pick", false, true,
                    ["Goes straight into your inventory"], "", "", ["No boon and no curse. A full inventory drops it at your feet in the next Strand."], CurrencyArt(cur.Base)));
        }
        string rerollJson = "null";
        if (pact && PactRerollUnlocked(player))
        {
            int fuel = Have(ScanStash(player), "fuel");
            bool done = ReferenceEquals(o.PactRerolled, o.Pacts);
            string why = done ? "Already rerolled: once per offer." : fuel < PactRerollFuel ? $"Needs {PactRerollFuel} Fuel. Your stash has {fuel}." : $"Reroll all {o.Pacts.Count} Pacts for {PactRerollFuel} Fuel. Once per offer.";
            rerollJson = $"{{\"on\":{(!done && fuel >= PactRerollFuel ? "true" : "false")},\"cost\":{PactRerollFuel},\"why\":{J(why)}}}";
        }
        string where = endless ? "Endless run" : $"Next Strand: Depth {Of(player).Depth + 1}";
        if (waiting > 1) where += $"  ·  {waiting} picks waiting";
        string sub = pact ? "A Pact stays until you prestige. A death drops it one tier, never below I."
            : endless ? "Every boon comes with a curse. They last until this run ends." : "Every boon comes with a curse. A death wipes them all.";
        return $"{{\"k\":{J(pact ? "pact" : "pick")},\"title\":{J(pact ? "Choose a Pact" : "Choose a Boon")},\"sub\":{J(sub)},\"where\":{J(where)},\"endless\":{(endless ? "true" : "false")},\"cards\":[{string.Join(",", cards)}],\"slots\":[{string.Join(",", slots)}],\"reroll\":{rerollJson}}}";
    }
}
