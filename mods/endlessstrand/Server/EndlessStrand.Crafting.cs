using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the Forge's Crafting tab, gear target farming (design, Dec 14).
// Ranks bought with ordinary currency steer the Strand's non-unique gear drops toward what you want. Every node is an
// additive chance per gear drop (no "more" multipliers), and nothing extra drops: the same items, shaped. Filters (one
// equipment slot, up to three broad mod tags) are free to change. Normal Strands and Endless zones; pinnacles are left alone.
// Everything here survives Prestige and retire (design pick): its own save slot ("craft"), never touched by ForgeWipe.
// How: a DropRoll transform rewrites the kill's rolled gear drops with core's own ItemRolls (shape = mod count, requiredTag
// = one mod of a tag, allow = top-half tiers per mod family), so the mod pools, weights and influences stay core's.
public sealed partial class EndlessStrandMod
{
    // ---- Tuning (Claude's first guesses, Dec 14) ----
    static readonly bool CraftEnabled = true;

    sealed record CraftNode(string Id, string Name, string About, string Icon, double PerRank, string Effect, (string Cur, int N)[][] Costs)
    {
        public int Max => Costs.Length;
    }

    static readonly CraftNode[] CraftNodes =
    [
        new("slot", "Equip Slot Focus", "Gear drops come as the slot you pick above.", "es:craft_slot", 2,   // Dec 17: 8 -> 2 (40% max made 129 rings of 370 gear)
            "{0}% chance gear drops as your slot",
            [[("alt", 60)], [("alch", 30)], [("chaos", 25)], [("chaos", 45), ("regal", 12)], [("chaos", 75), ("exalt", 1)]]),
        new("tag", "Tag Focus", "Rolls a mod of your tags. Ranks 1, 3 and 5 open tag slots.", "es:craft_tag", 10,
            "{0}% chance of a mod with your tags",
            [[("aug", 60)], [("alt", 90)], [("alch", 45)], [("chaos", 30)], [("chaos", 45), ("regal", 18)], [("chaos", 75), ("divine", 1)]]),
        new("tiers", "Affix Tiers", "Mods roll from the better half of their tiers.", "es:craft_tiers", 6,
            "{0}% chance of top-half mod tiers",
            [[("alch", 30)], [("alch", 60), ("scour", 15)], [("chaos", 36)], [("chaos", 60), ("vaal", 12)], [("chaos", 90), ("divine", 1)]]),
        new("count", "Affix Count", "Rare gear rolls one more mod, up to six.", "es:craft_count", 5,
            "{0}% chance a rare rolls one more mod",
            [[("alch", 30)], [("fuse", 75)], [("chaos", 36), ("fuse", 30)], [("chaos", 60), ("regal", 18)], [("chaos", 90), ("exalt", 1)]]),
        new("infl", "Influenced Bases", "Gear from item level 68 drops with the influence you pick above.", "es:craft_infl", 0.5,   // Dec 17: 1 -> 0.5 (2.5% max)
            "{0}% chance gear drops influenced",
            [[("chaos", 40)], [("chaos", 60), ("regal", 10)], [("chaos", 80), ("exalt", 1)], [("chaos", 100), ("divine", 1)], [("chaos", 120), ("exalt", 2)]]),
    ];
    // Influenced Bases (design, Dec 17): all six, one picked in the 5th filter box (Any = random), item level 68+ (map drops,
    // influence mods start at 60), and an influenced rare always carries at least one influence mod. Magic: normal odds.
    const int CraftInflMinLevel = 68;
    static readonly (string Name, ItemInfluence Flag)[] CraftInfluences = [("Shaper", ItemInfluence.Shaper), ("Elder", ItemInfluence.Elder),
        ("Crusader", ItemInfluence.Crusader), ("Redeemer", ItemInfluence.Redeemer), ("Hunter", ItemInfluence.Hunter), ("Warlord", ItemInfluence.Warlord)];
    static readonly int[] CraftTagRanks = [1, 3, 5];
    // Picking a target costs Chaos (design, Dec 14: one-time ranks, a small steady sink on retargeting); clearing one is free.
    const int CraftRetargetSlot = 5, CraftRetargetTag = 3;
    const string CraftRetargetCur = "chaos";
    // Top ranks cost Exalted / Divine: our own lookup beside the Forge's currency table (CraftBase / CraftCurName).
    static readonly (string Key, string Base, string Name)[] CraftExtraCurrency =
        [("exalt", "CurrencyAddModToRare", "Exalted Orb"), ("divine", "CurrencyModValues", "Divine Orb")];   // Tag Focus rank that opens tag slot 1, 2, 3

    // Equipment slots you can target (core's ItemDrops.EquipmentClasses minus jewels), shown by these names.
    static readonly string[] CraftSlots = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield", "Quiver", "Ring", "Amulet", "Belt",
        "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre", "Dagger", "Rune Dagger", "Claw", "Wand",
        "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Staff", "Warstaff", "Bow"];
    // Broad mod groups = Mods.dat tags (the Harvest reforge tags): name shown, tag.
    static readonly (string Name, string Tag)[] CraftTags = [("Life", "life"), ("Defences", "defences"), ("Spell", "caster"), ("Attack", "attack"),
        ("Critical", "critical"), ("Elemental", "elemental"), ("Physical", "physical"), ("Chaos", "chaos"), ("Resistances", "resistance"),
        ("Speed", "speed"), ("Attributes", "attribute"), ("Mana", "mana"), ("Minion", "minion")];

    sealed record CraftData(int Slot, int[] Tags, int[] Ranks, int Infl, string? Receipt);
    static readonly CraftData UnavailableCraft = new(-1, [-1, -1, -1], new int[CraftNodes.Length], -1, null);
    readonly Dictionary<(string? Account, string? League, Guid? Character), CraftData> _craft = [];
    readonly HashSet<string> _craftForce = new(StringComparer.Ordinal);   // dev: every node at 100% (not saved)

    static CraftData DecodeCraft(string? value, string? receipt)
    {
        var d = new CraftData(-1, [-1, -1, -1], new int[CraftNodes.Length], -1, receipt);
        if (string.IsNullOrEmpty(value)) return d;
        var f = value.Split('|');
        if (f.Length < 4) throw new InvalidDataException("Invalid craft data");
        int slot = int.TryParse(f[0], out int s) && s >= -1 && s < CraftSlots.Length ? s : -1;
        var t = f[1].Split(';');
        for (int i = 0; i < 3 && i < t.Length; i++) if (int.TryParse(t[i], out int v) && v >= -1 && v < CraftTags.Length) d.Tags[i] = v;
        var r = f[2].Split(',');
        for (int i = 0; i < CraftNodes.Length && i < r.Length; i++) if (int.TryParse(r[i], out int v)) d.Ranks[i] = Math.Clamp(v, 0, CraftNodes[i].Max);
        int infl = int.TryParse(f[3], out int inf) && inf >= -1 && inf < CraftInfluences.Length ? inf : -1;
        return d with { Slot = slot, Infl = infl };
    }

    CraftData CraftOf(Player player)
    {
        var key = (player.Character.Account, player.Character.League, player.Character.Id);
        lock (_craft) if (_craft.TryGetValue(key, out var cached)) return cached;
        return Saves.Atomically(() =>
        {
            lock (_craft) if (_craft.TryGetValue(key, out var ready)) return ready;
            CraftData loaded;
            try
            {
                string? receipt = Receipt(player, "craft");
                loaded = DecodeCraft(ReadSlot(player, "craft", receipt), receipt);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                // Drops stay unshaped and nothing can be bought until a reload reads the save again.
                _mod.Log($"endlessstrand {Name(player)}: Crafting unavailable until reload: {e.Message}");
                loaded = UnavailableCraft;
            }
            lock (_craft) return _craft[key] = loaded;
        });
    }

    // Inside Saves.Atomically: publish a change only after its stash debit and save went through.
    CraftData SaveCraft(Player player, CraftData next)
    {
        var key = (player.Character.Account, player.Character.League, player.Character.Id);
        string value = $"{next.Slot}|{string.Join(";", next.Tags)}|{string.Join(",", next.Ranks)}|{next.Infl}";
        string receipt = CommitSlot(player, "craft", next.Receipt, value);
        Saves.Db.OnRollback(() => { lock (_craft) _craft.Remove(key); });
        lock (_craft) return _craft[key] = next with { Receipt = receipt };
    }

    // GearBoost: an extra weapon stops leaning to your equipped weapon type once Equip Slot Focus is bought and a slot picked
    // (the two stacked: ~25 wands a leveling Strand at rank 3, Dec 15).
    bool CraftSlotFocused(Player p) { var d = CraftOf(p); return d.Slot >= 0 && d.Ranks[CraftNodeIndex("slot")] > 0; }
    static int CraftNodeIndex(string id) => Array.FindIndex(CraftNodes, n => n.Id == id);
    // Safe lookups: a currency missing from the Forge's list never breaks the Forge window (its rank just can't be bought).
    static (string Base, string Name)? CraftExtra(string key) => CraftExtraCurrency.FirstOrDefault(c => c.Key == key) is { Key: not null } x ? (x.Base, x.Name) : null;
    static string CraftCurName(string key) => BoostCurrency.TryGetValue(key, out var c) ? c.Name : CraftExtra(key)?.Name ?? key;
    static string CraftCurArt(string key) => BoostCurrency.TryGetValue(key, out var c) ? c.Art : CraftExtra(key)?.Base ?? "";
    static string CraftBase(string key) => BoostCurrency.ContainsKey(key) ? BoostBase(key) : CraftExtra(key) is { } x ? "Metadata/Items/Currency/" + x.Base : "";
    static int CraftHave(List<StashStack> scan, string cur) => scan.Where(s => s.Base == CraftBase(cur)).Sum(s => s.N);   // currency by base id
    static int CraftTagSlots(int tagRank) => CraftTagRanks.Count(r => tagRank >= r);

    // A node's chance in % for this character (0 when its filter is empty).
    static string CraftFmt(CraftNode n, double v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, n.Effect, v);
    double CraftPct(string name, CraftData d, int node)
    {
        bool force = _craftForce.Contains(name);
        double pct = force ? 100 : d.Ranks[node] * CraftNodes[node].PerRank;
        string id = CraftNodes[node].Id;
        if (id == "slot" && d.Slot < 0) return 0;
        if (id == "tag" && !CraftActiveTags(d, force).Any()) return 0;
        return pct;
    }
    static IEnumerable<int> CraftActiveTags(CraftData d, bool force)
    {
        int open = force ? 3 : CraftTagSlots(d.Ranks[CraftNodeIndex("tag")]);
        return d.Tags.Take(open).Where(t => t >= 0).Distinct();
    }

    // ---- Forge actions (ForgeAct, inside the Forge gate): craft:<node>, craftslot:<-1..n>, crafttag:<slot 0..2 | inf>:<-1..n> ----
    async Task<string> CraftAct(Player player, string kind, string[] a)
    {
        if (!CraftEnabled) return "Crafting is off.";
        var changes = new List<TabDiff>();
        string result = Saves.Atomically(() => CommitCraftAction(player, kind, a, changes));
        if (changes.Count > 0) await SendForgeChanges(player, changes, "craft");
        return result;
    }

    // Inside Saves.Atomically: the debit and the save commit together or not at all.
    string CommitCraftAction(Player player, string kind, string[] a, List<TabDiff> changes)
    {
        string name = Name(player);
        var d = CraftOf(player);
        if (ReferenceEquals(d, UnavailableCraft)) return "Crafting is unavailable until the mod reloads.";
        bool force = _craftForce.Contains(CharacterKey(player));
        string arg = a.Length > 1 ? a[1] : "";
        bool Pay(int cost) => TakeMaterials(player, ScanStash(player), [(s => s.Base == CraftBase(CraftRetargetCur), cost)], changes);
        string Broke(int cost) => $"Needs {cost} {CraftCurName(CraftRetargetCur)} (your stash has {CraftHave(ScanStash(player), CraftRetargetCur)})";
        if (kind == "craftslot")
        {
            if (!int.TryParse(arg, out int s) || s < -1 || s >= CraftSlots.Length) return "No such slot.";
            if (s >= 0 && s == d.Slot) return $"{CraftSlots[s]} is your pick";
            if (s >= 0 && !Pay(CraftRetargetSlot)) return Broke(CraftRetargetSlot);
            SaveCraft(player, d with { Slot = s });
            _mod.Log($"endlessstrand {name}: craft slot {(s < 0 ? "any" : CraftSlots[s])}{(s >= 0 ? $", paid {CraftRetargetSlot} Chaos" : "")}");
            return s < 0 ? "Equip slot cleared" : $"Equip slot: {CraftSlots[s]}, paid {CraftRetargetSlot} Chaos Orb";
        }
        if (kind == "crafttag" && arg == "inf")   // the Influence box
        {
            if (a.Length < 3 || !int.TryParse(a[2], out int v) || v < -1 || v >= CraftInfluences.Length) return "No such influence.";
            if (d.Ranks[CraftNodeIndex("infl")] <= 0 && !force) return "Influence opens at Influenced Bases rank 1";
            if (v >= 0 && v == d.Infl) return $"{CraftInfluences[v].Name} is your pick";
            if (v >= 0 && !Pay(CraftRetargetTag)) return Broke(CraftRetargetTag);
            SaveCraft(player, d with { Infl = v });
            _mod.Log($"endlessstrand {name}: craft influence {(v < 0 ? "any" : CraftInfluences[v].Name)}{(v >= 0 ? $", paid {CraftRetargetTag} Chaos" : "")}");
            return v < 0 ? "Influence: Any" : $"Influence: {CraftInfluences[v].Name}, paid {CraftRetargetTag} Chaos Orb";
        }
        if (kind == "crafttag")
        {
            if (!int.TryParse(arg, out int slot) || slot < 0 || slot > 2 || a.Length < 3 || !int.TryParse(a[2], out int t) || t < -1 || t >= CraftTags.Length) return "No such tag.";
            if (slot >= (force ? 3 : CraftTagSlots(d.Ranks[CraftNodeIndex("tag")]))) return $"Tag {slot + 1} opens at Tag Focus rank {CraftTagRanks[slot]}";
            if (t >= 0 && d.Tags.Where((v, i) => i != slot).Contains(t)) return $"{CraftTags[t].Name} is already one of your tags";
            if (t >= 0 && d.Tags[slot] == t) return $"{CraftTags[t].Name} is your pick";
            if (t >= 0 && !Pay(CraftRetargetTag)) return Broke(CraftRetargetTag);
            int[] tags = [.. d.Tags];
            tags[slot] = t;
            SaveCraft(player, d with { Tags = tags });
            _mod.Log($"endlessstrand {name}: craft tag {slot + 1} {(t < 0 ? "any" : CraftTags[t].Tag)}{(t >= 0 ? $", paid {CraftRetargetTag} Chaos" : "")}");
            return t < 0 ? $"Tag {slot + 1} cleared" : $"Tag {slot + 1}: {CraftTags[t].Name}, paid {CraftRetargetTag} Chaos Orb";
        }
        if (kind != "craft") return "unknown action";
        int node = CraftNodeIndex(arg);
        if (node < 0) return "No such upgrade.";
        var n = CraftNodes[node];
        int rank = d.Ranks[node];
        if (rank >= n.Max) return $"{n.Name} is maxed";
        var cost = n.Costs[rank];
        var scan = ScanStash(player);
        foreach (var (cur, c) in cost)
            if (CraftHave(scan, cur) < c) return $"Needs {c} {CraftCurName(cur)} (your stash has {CraftHave(scan, cur)})";
        if (!TakeMaterials(player, scan, [.. cost.Select(x => ((Func<StashStack, bool>)(s => s.Base == CraftBase(x.Cur)), x.N))], changes)) return "The stash changed, try again.";
        int[] ranks = [.. d.Ranks];
        ranks[node] = rank + 1;
        SaveCraft(player, d with { Ranks = ranks });
        string paid = string.Join(" + ", cost.Select(x => $"{x.N} {CraftCurName(x.Cur)}"));
        _mod.Log($"endlessstrand {name}: craft {n.Id} rank {rank + 1}/{n.Max}, paid {paid}");
        string extra = n.Id == "tag" && CraftTagRanks.Contains(rank + 1) ? $". Tag {Array.IndexOf(CraftTagRanks, rank + 1) + 1} is open" : "";
        return $"{n.Name} rank {rank + 1}: {CraftFmt(n, (rank + 1) * n.PerRank)}{extra}";
    }

    // ---- Window data (Forge window, client v43: the Crafting tab) ----
    string CraftJson(Player player, List<StashStack> scan)
    {
        if (!CraftEnabled) return "null";
        string name = CharacterKey(player);
        var d = CraftOf(player);
        if (ReferenceEquals(d, UnavailableCraft)) return "null";
        int slot = d.Slot; int[] tags = d.Tags, ranks = d.Ranks;
        var counts = scan.GroupBy(s => s.Base).ToDictionary(g => g.Key, g => g.Sum(s => s.N));   // by base id, as the Boosts tab
        static string B(bool b) => b ? "true" : "false";
        var nodes = new List<string>();
        for (int i = 0; i < CraftNodes.Length; i++)
        {
            var n = CraftNodes[i];
            int r = ranks[i]; double pct = CraftPct(name, d, i);
            string now = r == 0 ? "Not bought yet"
                : n.Id == "slot" && slot < 0 ? $"{CraftFmt(n, r * n.PerRank)} (pick a slot above)"
                : n.Id == "tag" && pct == 0 ? $"{CraftFmt(n, r * n.PerRank)} (pick a tag above)"
                : CraftFmt(n, r * n.PerRank);
            string next = r >= n.Max ? "Maxed" : CraftFmt(n, (r + 1) * n.PerRank);
            if (r < n.Max && n.Id == "tag" && CraftTagRanks.Contains(r + 1)) next += $", opens tag {Array.IndexOf(CraftTagRanks, r + 1) + 1}";
            var costs = r >= n.Max ? new List<(string Cur, int N)>() : n.Costs[r].ToList();
            bool afford = costs.All(x => counts.GetValueOrDefault(CraftBase(x.Cur)) >= x.N);
            string cj = string.Join(",", costs.Select(x => $"{{\"m\":{J(CraftCurName(x.Cur))},\"a\":{J("Art/2DItems/Currency/" + CraftCurArt(x.Cur) + ".dds")},\"c\":{x.N},\"h\":{counts.GetValueOrDefault(CraftBase(x.Cur))}}}"));
            nodes.Add($"{{\"id\":{J(n.Id)},\"nm\":{J(n.Name)},\"d\":{J(n.About)},\"i\":{J(n.Icon.StartsWith("es:", StringComparison.Ordinal) ? n.Icon : "Art/2DItems/Currency/" + n.Icon + ".dds")},\"r\":{r},\"max\":{n.Max},"
                + $"\"now\":{J(now)},\"next\":{J(next)},\"live\":{B(r > 0 && pct > 0)},\"c\":[{cj}],\"on\":{B(r < n.Max && afford)}}}");
        }
        int open = _craftForce.Contains(name) ? 3 : CraftTagSlots(ranks[CraftNodeIndex("tag")]);
        int infl = d.Infl;
        bool iu = _craftForce.Contains(name) || ranks[CraftNodeIndex("infl")] > 0;
        return $"{{\"s\":{slot},\"t\":[{string.Join(",", tags)}],\"u\":{open},\"slots\":[{string.Join(",", CraftSlots.Select(J))}],"
            + $"\"tags\":[{string.Join(",", CraftTags.Select(t => J(t.Name)))}],\"lk\":[{string.Join(",", CraftTagRanks)}],\"n\":[{string.Join(",", nodes)}],"
            + $"\"rs\":{CraftRetargetSlot},\"rt\":{CraftRetargetTag},\"rh\":{counts.GetValueOrDefault(CraftBase(CraftRetargetCur))},"
            + $"\"inf\":{infl},\"infs\":[{string.Join(",", CraftInfluences.Select(x => J(x.Name)))}],\"iu\":{B(iu)},\"ri\":{CraftRetargetTag},\"iml\":{CraftInflMinLevel}}}";
    }

    // ---- The drop shaping ----
    // Core's public rolls only (no private internals): Roll(item, rarity, rng, shape, guaranteed) gives the mod count and one
    // sure mod (an influence or a tag mod we pick ourselves); top-half tiers are applied after the roll, mod by mod, within
    // each family (ModCatalog.Mod.Roll).
    static ItemRolls CraftRolls(Player player) => Game.RollsFor(player);
    static int CraftFamily(ModCatalog.Mod m) => m.Families.Count > 0 ? m.Families[0] : -m.Row;
    static ModCatalog.Mod? CraftPick(IEnumerable<(ModCatalog.Mod Mod, int Weight)> pool, Random rng)
    {
        var l = pool.Where(p => p.Weight > 0).ToList();
        if (l.Count == 0) return null;
        long x = rng.NextInt64(l.Sum(p => (long)p.Weight));
        foreach (var p in l) if ((x -= p.Weight) < 0) return p.Mod;
        return l[^1].Mod;
    }
    static Item CraftExplicitless(Item item) => item with { Mods = [.. item.Mods.Where(m => m.Section != ModSection.Explicit)] };
    // Every explicit outside the top half of its family's tiers becomes a top-half tier of that family (weighted as core rolls them).
    static Item CraftLiftTiers(ItemRolls rolls, ItemCatalog.BaseType type, Item item, HashSet<ushort> top, Random rng)
    {
        var pool = rolls.Pool(type, CraftExplicitless(item));
        var mods = item.Mods.ToList();
        for (int i = 0; i < mods.Count; i++)
        {
            if (mods[i].Section != ModSection.Explicit || top.Contains(mods[i].Hash)) continue;
            var row = pool.FirstOrDefault(p => p.Mod.Hash == mods[i].Hash).Mod;
            if (row is null) continue;
            if (CraftPick(pool.Where(p => CraftFamily(p.Mod) == CraftFamily(row) && top.Contains(p.Mod.Hash)), rng) is { } better)
                mods[i] = better.Roll(ModSection.Explicit, rng);
        }
        return item with { Mods = mods };
    }

    // The top half of each mod family's tiers this item can roll (a one-tier family keeps its tier).
    static HashSet<ushort> CraftTopTiers(ItemRolls rolls, ItemCatalog.BaseType type, Item item)
    {
        var keep = new HashSet<ushort>();
        foreach (var g in rolls.Pool(type, CraftExplicitless(item)).GroupBy(p => CraftFamily(p.Mod)))
        {
            var tiers = g.Select(p => p.Mod).OrderByDescending(m => m.Level).ToList();
            foreach (var m in tiers.Take((tiers.Count + 1) / 2)) keep.Add(m.Hash);
        }
        return keep;
    }

    // Proof for the log: each explicit mod with its tier rank in its family at this item level (t1 = best of n), and whether a
    // mod carries the asked tag. Only for drops a tag or the tier filter touched.
    static bool CraftHasTag(ItemRolls rolls, ItemCatalog.BaseType type, Item item, string tag)
    {
        var tagged = rolls.Pool(type, CraftExplicitless(item))
            .Where(p => p.Mod.Tags.Contains(tag)).Select(p => p.Mod.Hash).ToHashSet();
        return item.Mods.Any(im => im.Section == ModSection.Explicit && tagged.Contains(im.Hash));
    }

    static string CraftModNote(ItemRolls rolls, ItemCatalog.BaseType type, Item item, string? tag)
    {
        var pool = rolls.Pool(type, CraftExplicitless(item));
        var plain = item.Influences == ItemInfluence.None ? null
            : rolls.Pool(type, CraftExplicitless(item) with { Influences = ItemInfluence.None }).Select(p => p.Mod.Hash).ToHashSet();
        var parts = new List<string>();
        bool tagged = false, influenced = false;
        foreach (var im in item.Mods.Where(m => m.Section == ModSection.Explicit))
        {
            var row = pool.Select(p => p.Mod).FirstOrDefault(m => m.Hash == im.Hash);
            if (row is null) { parts.Add($"#{im.Hash}"); continue; }
            int fam = row.Families.Count > 0 ? row.Families[0] : -row.Row;
            var tiers = pool.Select(p => p.Mod).Where(m => (m.Families.Count > 0 ? m.Families[0] : -m.Row) == fam).OrderByDescending(m => m.Level).ToList();
            bool hasTag = tag is not null && row.Tags.Contains(tag);
            tagged |= hasTag;
            bool inf = plain is not null && !plain.Contains(row.Hash);
            influenced |= inf;
            parts.Add($"{row.Id} t{tiers.FindIndex(m => m.Hash == row.Hash) + 1}/{tiers.Count}{(hasTag ? "*" : "")}{(inf ? "^" : "")}");
        }
        return $"; mods: {string.Join(", ", parts)}{(tag is not null ? $"; {tag} mod {(tagged ? "yes" : "NO")}" : "")}"
            + (plain is not null ? $"; {item.Influences} mod {(influenced ? "yes" : "NO")}" : "");
    }

    void CraftShape(Player player, List<ItemDrops.Drop> list)
    {
        string name = Name(player);
        var d = CraftOf(player);
        double[] pct = new double[CraftNodes.Length];
        int slot, infl; int[] tags;
        string key = CharacterKey(player);
        bool force = _craftForce.Contains(key);
        for (int i = 0; i < pct.Length; i++) pct[i] = CraftPct(key, d, i);
        slot = d.Slot; tags = [.. CraftActiveTags(d, force)]; infl = d.Infl;
        if (pct.All(p => p <= 0)) return;
        int iSlot = CraftNodeIndex("slot"), iTag = CraftNodeIndex("tag"), iTier = CraftNodeIndex("tiers"), iCount = CraftNodeIndex("count"), iInfl = CraftNodeIndex("infl");
        var rng = Random.Shared;
        var rolls = CraftRolls(player);
        bool Hit(int i) => pct[i] > 0 && rng.NextDouble() * 100 < pct[i];
        for (int k = 0; k < list.Count; k++)
        {
            var drop = list[k];
            var item = drop.Item;
            var type = drop.Type;
            if (item.Rarity == ItemRarity.Unique || item.Corrupted || !CraftSlots.Contains(type.Class)) continue;
            try
            {
                var notes = new List<string>();
                // 1. Slot: the drop becomes a base of your slot at the same item level and rarity.
                bool reroll = false;
                if (slot >= 0 && type.Class != CraftSlots[slot] && Hit(iSlot)
                    && GearBase(player, [CraftSlots[slot]], Math.Max(1, (int)item.ItemLevel), rng) is { } nb)
                {
                    notes.Add($"slot {type.Name} -> {nb.Name}");
                    type = nb;
                    item = ItemCatalog.Create(nb, random: rng) with { ItemLevel = drop.Item.ItemLevel, Identified = drop.Item.Identified };
                    reroll = true;
                }
                // 2. Mods: tag, tiers, count, all in one roll of core's pools.
                bool modded = drop.Item.Rarity is ItemRarity.Magic or ItemRarity.Rare;
                string? tag = null; Func<ModCatalog.Mod, bool>? allow = null; (int, int)? shape = null; HashSet<ushort>? top = null;
                ItemInfluence infFlag = ItemInfluence.None;
                if (modded)
                {
                    // Influence first, so the tier and tag pools below include its mods.
                    if (item.Influences == ItemInfluence.None && drop.Item.ItemLevel >= CraftInflMinLevel && Hit(iInfl))
                    {
                        var pick = CraftInfluences[infl >= 0 ? infl : rng.Next(CraftInfluences.Length)];
                        infFlag = pick.Flag;
                        item = item with { Influences = pick.Flag };
                        notes.Add("influence " + pick.Name);
                    }
                    if (Hit(iTier)) { top = CraftTopTiers(rolls, type, item); var tt = top; allow = m => tt.Contains(m.Hash); notes.Add("top tiers"); }
                    if (tags.Length > 0 && Hit(iTag))
                    {
                        // Only tags this base can roll (within the tier filter): boots have no attack mods, a ring no "spell" ones.
                        var pool = rolls.Pool(type, CraftExplicitless(item)).Select(p => p.Mod).Where(m => allow is null || allow(m)).ToList();
                        var fit = tags.Select(t => CraftTags[t].Tag).Where(t => pool.Any(m => m.Tags.Contains(t))).ToList();
                        if (fit.Count > 0) { tag = fit[rng.Next(fit.Count)]; notes.Add("tag " + tag); }
                        else notes.Add("tag: none fits this base");
                    }
                    if (drop.Item.Rarity == ItemRarity.Rare && Hit(iCount))
                    {
                        var (mp, ms) = rolls.RareMaxAffixes(item);
                        int now = Math.Max(4, drop.Item.Mods.Count(m => m.Section == ModSection.Explicit));
                        int want = Math.Min(Math.Min(6, mp + ms), now + 1);
                        if (want > now) { shape = (want, Math.Max(mp, ms)); notes.Add($"count {now} -> {want}"); }
                    }
                }
                if (!reroll && tag is null && allow is null && shape is null && infFlag == ItemInfluence.None) continue;
                // One sure mod: an influenced rare gets an influence mod (one with your tag when there is one), else a tag
                // mod; both weighted as core rolls them, within the tier filter when it hit.
                ModCatalog.Mod? sure = null; bool tagSure = false;
                bool InTier(ModCatalog.Mod m) => allow is null || allow(m);
                var basePool = rolls.Pool(type, CraftExplicitless(item));
                if (infFlag != ItemInfluence.None && drop.Item.Rarity == ItemRarity.Rare)
                {
                    var plain = rolls.Pool(type, CraftExplicitless(item) with { Influences = ItemInfluence.None }).Select(p => p.Mod.Hash).ToHashSet();
                    var opened = basePool.Where(p => !plain.Contains(p.Mod.Hash)).ToList();
                    string? tg = tag;
                    sure = (tg is not null ? CraftPick(opened.Where(p => InTier(p.Mod) && p.Mod.Tags.Contains(tg)), rng) : null)
                        ?? CraftPick(opened.Where(p => InTier(p.Mod)), rng) ?? CraftPick(opened, rng);
                    tagSure = sure is not null && tg is not null && sure.Tags.Contains(tg);
                    notes.Add(sure is null ? "no influence mods for this base" : "sure " + sure.Id);
                }
                if (tag is not null && sure is null)
                {
                    string tg = tag;
                    sure = CraftPick(basePool.Where(p => InTier(p.Mod) && p.Mod.Tags.Contains(tg)), rng);
                    tagSure = sure is not null;
                }
                Item? got;
                if (drop.Item.Rarity == ItemRarity.Normal) got = item with { Rarity = ItemRarity.Normal };
                else
                {
                    var sh = drop.Item.Rarity == ItemRarity.Rare ? shape : null;
                    got = rolls.Roll(item, drop.Item.Rarity, rng, sh, sure);
                    for (int tries = 0; tag is not null && !tagSure && tries < 3 && !CraftHasTag(rolls, type, got, tag); tries++)
                        got = rolls.Roll(item, drop.Item.Rarity, rng, sh, sure);
                    if (top is not null) got = CraftLiftTiers(rolls, type, got, top, rng);
                }
                if (got is null)
                {
                    _mod.Log($"endlessstrand {name}: craft roll gave nothing for {type.Name} {drop.Item.Rarity} il{drop.Item.ItemLevel} ({string.Join(", ", notes)}): drop kept as it was");
                    continue;
                }
                list[k] = new ItemDrops.Drop(got with { Identified = drop.Item.Identified, ItemLevel = drop.Item.ItemLevel }, type);
                _mod.Log($"endlessstrand {name}: craft shaped {type.Name} {drop.Item.Rarity} il{drop.Item.ItemLevel}: {string.Join(", ", notes)} ({got.Mods.Count(m => m.Section == ModSection.Explicit)} mods){(tag is not null || allow is not null || infFlag != ItemInfluence.None ? CraftModNote(rolls, type, got, tag) : "")}");
            }
            catch (Exception e)
            {
                _mod.Log($"endlessstrand {name}: craft shape failed on {drop.Type.Name}: {e.GetBaseException().Message}");
            }
        }
    }

    void HookCrafting(string id)
    {
        if (!CraftEnabled) return;
        if (CraftNodes.SelectMany(x => x.Costs).SelectMany(c => c).FirstOrDefault(c => CraftBase(c.Cur).Length == 0) is { Cur: { } miss })
            _mod.Log($"endlessstrand: crafting: currency '{miss}' not found, its ranks can't be bought");
        _mod.Log($"endlessstrand: crafting hooked: {CraftNodes.Length} nodes, {CraftSlots.Length} slots, {CraftTags.Length} tags");
        GameEvents.Drops.Add(id, drops =>
        {
            var player = drops.Player;
            if (!IsStrand(player) || InPinnacle(player)) return;
            drops.AddTransform(list => CraftShape(player, list));
        });
        // Dev: /forgecraft force (every node at 100%, toggles, not saved) | max | reset | status
        GameEvents.Command(id, "forgecraft", "/forgecraft [force | max | reset] (Endless Strand dev: Crafting tab)", async (Player player, string[] args) =>
        {
            if (await DevOnly(player, "forgecraft", args)) return;
            string key = CharacterKey(player);
            string msg;
            switch (args.FirstOrDefault())
            {
                case "force":
                    bool on; lock (_craftForce) { on = _craftForce.Add(key); if (!on) _craftForce.Remove(key); }
                    msg = on ? "Crafting forced: every node at 100%, all 3 tag slots open." : "Crafting force off.";
                    break;
                case "max":
                    msg = Saves.Atomically(() => { var d = CraftOf(player); if (ReferenceEquals(d, UnavailableCraft)) return "Crafting is unavailable."; SaveCraft(player, d with { Ranks = [.. CraftNodes.Select(n => n.Max)] }); return "Crafting: every node maxed."; });
                    break;
                case "reset":
                    msg = Saves.Atomically(() => { var d = CraftOf(player); if (ReferenceEquals(d, UnavailableCraft)) return "Crafting is unavailable."; SaveCraft(player, new CraftData(-1, [-1, -1, -1], new int[CraftNodes.Length], -1, d.Receipt)); return "Crafting reset: no ranks, no filters."; });
                    break;
                default:
                    var c = CraftOf(player);
                    msg = $"Crafting: slot {(c.Slot < 0 ? "any" : CraftSlots[c.Slot])}, tags {string.Join("/", c.Tags.Select(t => t < 0 ? "-" : CraftTags[t].Tag))}, ranks "
                        + string.Join(" ", CraftNodes.Select((n, i) => $"{n.Id} {c.Ranks[i]}/{n.Max}")) + (_craftForce.Contains(key) ? ", FORCED" : "");
                    break;
            }
            _mod.Log($"endlessstrand {Name(player)}: forgecraft {string.Join(" ", args)}: {msg}");
            await Say(player, msg, "Strand Forge");
            await PushState(player);
        });
    }
}
