using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the Strand Forge (reworked Dec 9, design). Spend the ordinary currency piling up in the stash on BOOSTS for the
// next Strand: seven kinds, three sizes each, every size paid in its own currency. A buy rolls inside its range; buying again
// rolls again, up or down. Boosts go on when a normal Strand opens and are used up when it is first entered (never in an Endless run).
// Every boost also buffs the monsters of that Strand (Danger, by the size bought; same map stats as the pick jewels' curses).
// Pact tab: Empower, Reroll, Vaal, Ascend and Seal, all paid in Fuel (Rogue's Marker). Fuel also pays for Jackpot; Melt turns the
// old materials and dead drops into Fuel. Gone for good: Imbue, Sigils, Stoke, Tribute.
// Saved in ModSaves/endlessstrand.forge.txt; a prestige retire wipes it (PactWipe).
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    static readonly bool ForgeEnabled = true, ForgeDropsOn = true;
    const int ForgeMasteryMax = 3, ForgeMasteryLinePct = 15, ForgeMasteryJuice = 15;   // Empower
    const double ForgeVaalHigh = 1.25;
    // Pact upgrades: Fuel for the 1st, 2nd, 3rd+ use on that Pact (back to the first on a retire).
    static readonly Dictionary<string, int[]> PactFuel = new(StringComparer.Ordinal)
    {
        ["empower"] = [30, 60, 120], ["reroll"] = [15, 30, 60], ["vaal"] = [20, 40, 80], ["ascend"] = [100, 200, 300], ["seal"] = [30, 60, 120],
    };
    const int ForgeGoldPerFuel = 500, ForgeGoldBuySmall = 10, ForgeGoldBuyBig = 50;
    const int ForgeMeltScarab = 10, ForgeMeltGland = 15, ForgeMeltPerFuel = 4;         // 4 shards, splinters or scrap = 1 Fuel
    const double ForgeBeyondFuelChance = 0.30;   // x1.5 magic, x3 rare, x8 unique; +25% per Beyond Pact tier past I
    const int ForgeBeyondFuelMax = 3, ForgeBossFuelPerPact = 2;
    const int ForgeStrongboxFuelMin = 4, ForgeStrongboxFuelMax = 8;   // corrupted x2
    const double BoostRelicRareShare = 0.1;      // Relics: a rare's chance is this share of the boss's
    const int BoostCoinPctPerRoll = 40;          // Coin: the boss rolls 1 more currency, +1 per this many %
    const int BoostHordePctPerPack = 6;          // Horde: +1 normal pack per this many % pack size

    // Currency the boosts are paid in: key -> base id, name, icon.
    static readonly Dictionary<string, (string Base, string Name, string Art)> BoostCurrency = new(StringComparer.Ordinal)
    {
        ["alt"] = ("CurrencyRerollMagic", "Orb of Alteration", "CurrencyRerollMagic"),
        ["alch"] = ("CurrencyUpgradeToRare", "Orb of Alchemy", "CurrencyUpgradeToRare"),
        ["chaos"] = ("CurrencyRerollRare", "Chaos Orb", "CurrencyRerollRare"),
        ["aug"] = ("CurrencyAddModToMagic", "Orb of Augmentation", "CurrencyAddModToMagic"),
        ["jew"] = ("CurrencyRerollSocketNumbers", "Jeweller's Orb", "CurrencyRerollSocketNumbers"),
        ["regal"] = ("CurrencyUpgradeMagicToRare", "Regal Orb", "CurrencyUpgradeMagicToRare"),
        ["trans"] = ("CurrencyUpgradeToMagic", "Orb of Transmutation", "CurrencyUpgradeToMagic"),
        ["chrom"] = ("CurrencyRerollSocketColours", "Chromatic Orb", "CurrencyRerollSocketColours"),
        ["fuse"] = ("CurrencyRerollSocketLinks", "Orb of Fusing", "CurrencyRerollSocketLinks"),
        ["chance"] = ("CurrencyUpgradeRandomly", "Orb of Chance", "CurrencyUpgradeRandomly"),
        ["gcp"] = ("CurrencyGemQuality", "Gemcutter's Prism", "CurrencyGemQuality"),
        ["annul"] = ("CurrencyRemoveMod", "Orb of Annulment", "AnnullOrb"),
        ["wis"] = ("CurrencyIdentification", "Scroll of Wisdom", "CurrencyIdentification"),
        ["scour"] = ("CurrencyConvertToNormal", "Orb of Scouring", "CurrencyConvertToNormal"),
        ["vaal"] = ("CurrencyCorrupt", "Vaal Orb", "CurrencyVaal"),
        ["chisel"] = ("CurrencyMapQuality", "Cartographer's Chisel", "CurrencyMapQuality"),
        ["bauble"] = ("CurrencyFlaskQuality", "Glassblower's Bauble", "CurrencyFlaskQuality"),
        ["regret"] = ("CurrencyPassiveRefund", "Orb of Regret", "CurrencyPassiveSkillRefund"),
        ["fuel"] = (FuelBase, "Fuel", "Heist/HeistCoinCurrency"),
    };
    static string BoostBase(string key) { var b = BoostCurrency[key].Base; return b.StartsWith("Metadata/", StringComparison.Ordinal) ? b : "Metadata/Items/Currency/" + b; }

    // Sizes: small, medium, large = currency, how many, and the range it rolls in.
    sealed record BoostSize(string Cur, int Cost, int Lo, int Hi);
    sealed record Boost(string Id, string Name, string About, string Icon, string Unit, string Text, string[] DangerKeys, int[] Danger, string DangerText, BoostSize[] Sizes);
    static readonly Boost[] Boosts =
    [
        new("plenty", "Plenty", "More of everything drops", "CurrencyMapQuality", "%", "+{0}% item quantity", ["monster_life_more"], [6, 12, 20], "monsters have {0}% more life",
            [new("alt", 10, 8, 14), new("alch", 8, 18, 28), new("chaos", 8, 35, 50)]),
        new("riches", "Riches", "Better odds of rares and uniques", "CurrencyUpgradeMagicToRare", "%", "+{0}% item rarity", ["monster_ele_res", "monster_chaos_res"], [5, 10, 16], "monsters +{0}% resistances",
            [new("aug", 10, 15, 25), new("jew", 5, 35, 50), new("regal", 4, 70, 100)]),
        new("coin", "Coin", "More currency, extra from the boss", "CurrencyRerollRare", "%", "+{0}% currency", ["monster_move"], [5, 10, 16], "monsters move {0}% faster",
            [new("trans", 12, 20, 35), new("chrom", 8, 50, 80), new("fuse", 6, 100, 150)]),
        new("relics", "Relics", "Boss unique (rares: a tenth of it)", "CurrencyUpgradeRandomly", "%", "{0}% chance of a boss unique", ["monster_damage_more"], [5, 9, 15], "monsters deal {0}% more damage",
            [new("chance", 4, 10, 18), new("gcp", 2, 25, 40), new("annul", 1, 55, 80)]),
        new("horde", "Horde", "Bigger packs and more of them", "Ritual/RitualSplinter", "%", "+{0}% pack size", ["monster_attack_speed", "monster_cast_speed"], [4, 8, 14], "monsters attack and cast {0}% faster",
            [new("wis", 20, 8, 12), new("scour", 3, 18, 26), new("vaal", 3, 36, 48)]),
        new("elites", "Elites", "Extra packs led by a rare", "CurrencyVaal", "", "+{0} rare packs", ["monster_pen"], [3, 6, 10], "monsters penetrate {0}% resistances",
            [new("chisel", 3, 1, 2), new("bauble", 2, 3, 4), new("regret", 3, 5, 8)]),
        new("jackpot", "Jackpot", "Boss roll: Exalted, Divine, unique", "CurrencyAddModToRare", "%", "+{0}% jackpot chance", ["monster_chaos"], [5, 10, 16], "monsters deal {0}% extra chaos damage",
            [new("fuel", 25, 2, 4), new("fuel", 75, 5, 8), new("fuel", 200, 10, 15)]),
    ];

    // ---- Materials ----
    const string FuelBase = "Metadata/Items/Heist/HeistCoin";
    static readonly string[] BreachSplinterBases = ["Metadata/Items/Currency/CurrencyBreachFireShard", "Metadata/Items/Currency/CurrencyBreachColdShard",
        "Metadata/Items/Currency/CurrencyBreachLightningShard", "Metadata/Items/Currency/CurrencyBreachPhysicalShard", "Metadata/Items/Currency/CurrencyBreachChaosShard"];
    static readonly string[] BreachstoneBases = ["Metadata/Items/MapFragments/CurrencyBreachFragmentFire", "Metadata/Items/MapFragments/CurrencyBreachFragmentCold",
        "Metadata/Items/MapFragments/CurrencyBreachFragmentLightning", "Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical", "Metadata/Items/MapFragments/CurrencyBreachFragmentChaos"];
    static readonly string[] TimelessBases = ["Metadata/Items/Currency/CurrencyLegionKaruiShard", "Metadata/Items/Currency/CurrencyLegionMarakethShard",
        "Metadata/Items/Currency/CurrencyLegionEternalEmpireShard", "Metadata/Items/Currency/CurrencyLegionTemplarShard"];
    const string ScrapBase = "Metadata/Items/Currency/CurrencyRefreshDealer";   // Scrap Metal = Sigils (Expedition is out of the Strand)
    const string GlandBase = "Metadata/Items/MapFragments/CurrencyBrequelBossKey";   // Hivebrain Gland = Seal (Breach bosses drop it; dead in the Strand)
    const string VaalTimelessBase = "Metadata/Items/Currency/CurrencyLegionVaalShard";
    const string SimulacrumBase = "Metadata/Items/Currency/CurrencyAfflictionShard";
    const string RitualSplinterBase = "Metadata/Items/Currency/CurrencyRitualSplinter";
    static readonly string[] HarbingerShardBases = ["Metadata/Items/Currency/CurrencyUpgradeToMagicShard", "Metadata/Items/Currency/CurrencyRerollMagicShard",
        "Metadata/Items/Currency/CurrencyUpgradeToRareShard", "Metadata/Items/Currency/CurrencyRerollRareShard", "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSocketsShard",
        "Metadata/Items/Currency/CurrencyUpgradeMagicToRareShard", "Metadata/Items/Currency/CurrencyRemoveModShard", "Metadata/Items/Currency/CurrencyRerollUniqueShard",
        "Metadata/Items/Currency/CurrencyAddModToRareShard", "Metadata/Items/Currency/CurrencyFractureRareShard", "Metadata/Items/Currency/CurrencyDuplicateShard"];
    static readonly (string Base, int Fuel)[] MeltFixed = [("Metadata/Items/MapFragments/RitualFragment", 15), ("Metadata/Items/Currency/CurrencyRitualStone", 5)];
    static string? ForgeMatKey(string id, string cls, ItemRarity rarity) =>
        id == FuelBase ? "fuel"
        : BreachSplinterBases.Contains(id) ? "breach"
        : id.Contains("/MapFragments/", StringComparison.Ordinal) && id.Contains("BreachFragment", StringComparison.Ordinal) ? "breachstone"
        : id == GlandBase ? "gland"
        : id == ScrapBase ? "scrap"
        : TimelessBases.Contains(id) ? "timeless"
        : id == VaalTimelessBase ? "vaal"
        : id == SimulacrumBase ? "simulacrum"
        : id == RitualSplinterBase ? "ritual"
        : HarbingerShardBases.Contains(id) ? "shard"
        : id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal) ? "essence"
        : id.Contains("/Scarabs/", StringComparison.Ordinal) || MeltFixed.Any(m => m.Base == id) ? "melt"
        : null;

    sealed class ForgeData
    {
        public Dictionary<string, int> Mastery = new(StringComparer.Ordinal);   // Pact -> rank 1..3 (Empower; survives death)
        public HashSet<string> Seals = new(StringComparer.Ordinal);             // Pacts kept from the next death drop (Seal)
        public Dictionary<string, (int Size, int Val)> Next = new(StringComparer.Ordinal);     // boosts bought for the next Strand
        public Dictionary<string, (int Size, int Val)> Active = new(StringComparer.Ordinal);   // boosts working in ActiveIn
        public ulong ActiveIn;
        public Dictionary<string, int> Uses = new(StringComparer.Ordinal);       // "upgrade.Pact" -> times bought this life
    }
    sealed record StashStack(int Tab, uint Id, string Base, string Name, string? Key, int N);

    readonly Dictionary<string, ForgeData> _forge = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, (int Size, int Val)>> _boostsOpened = new(StringComparer.Ordinal);   // what the last opening put on
    readonly HashSet<ulong> _forgeEntered = [], _boostBossPaid = [];
    readonly SemaphoreSlim _forgeGate = new(1, 1);
    string _forgeSavePath = "";

    ForgeData ForgeOf(string name) { lock (_forge) return _forge.TryGetValue(name, out var f) ? f : _forge[name] = new ForgeData(); }

    // ---- Save: name|mastery (Mech:n;…)|seals (Mech;…)|uses (upgrade.Mech:n;…)|boosts (id:size:val;…)||0|instance@id:size:val;… ----
    void LoadForge()
    {
        _forgeSavePath = Path.Combine(SaveDir(), "endlessstrand.forge.txt");
        if (!File.Exists(_forgeSavePath)) return;
        static IEnumerable<string> Items(string s) => s.Split(';', StringSplitOptions.RemoveEmptyEntries);
        static void Read(string s, Dictionary<string, (int, int)> to)
        {
            foreach (var kv in Items(s))
                if (kv.Split(':') is [var k, var sz, var v] && int.TryParse(sz, out int size) && int.TryParse(v, out int val) && Boosts.Any(b => b.Id == k)) to[k] = (size, val);
        }
        foreach (var line in File.ReadAllLines(_forgeSavePath))
        {
            var f = line.Split('|');
            if (f.Length < 7) continue;
            var d = new ForgeData();
            foreach (var kv in Items(f[1])) if (kv.Split(':') is [var k, var v] && int.TryParse(v, out int n)) d.Mastery[k] = n;
            foreach (var k in Items(f[2])) d.Seals.Add(k);
            foreach (var kv in Items(f[3])) if (kv.Split(':') is [var k, var v] && int.TryParse(v, out int n)) d.Uses[k] = Math.Max(0, n);
            Read(f[4], d.Next);
            if (f.Length > 7 && f[7].Split('@') is [var at, var act] && ulong.TryParse(at, out ulong inst)) { d.ActiveIn = inst; Read(act, d.Active); }
            lock (_forge) _forge[f[0]] = d;
        }
    }
    void SaveForge()
    {
        static string W(Dictionary<string, (int Size, int Val)> b) => string.Join(";", b.Select(kv => $"{kv.Key}:{kv.Value.Size}:{kv.Value.Val}"));
        lock (_forge)
            WriteSnapshot(_forgeSavePath, _forge.Select(e =>
            {
                var d = e.Value;
                lock (d) return $"{e.Key}|{string.Join(";", d.Mastery.Select(kv => $"{kv.Key}:{kv.Value}"))}|{string.Join(";", d.Seals)}|{string.Join(";", d.Uses.Select(kv => $"{kv.Key}:{kv.Value}"))}|{W(d.Next)}||0|{d.ActiveIn}@{W(d.Active)}";
            }));
    }
    // Prestige retire (via PactWipe): everything here resets.
    void ForgeWipe(Player player)
    {
        string name = CharacterKey(player);
        lock (_forge) _forge.Remove(name);
        FocusWipe(player);   // Focus.cs
        SaveForge();
        _mod.Log($"endlessstrand {name}: forge wiped (retire)");
    }

    // ---- Hooks called from other files (one line each) ----
    // Pacts.WithPacts: a Pact's random line value with its mastery (flags and chance caps kept).
    int ForgeLine(string name, string mech, PactLine pl, int v)
    {
        if (!ForgeEnabled || pl.Fixed) return v;
        var f = ForgeOf(name);
        int m; lock (f) m = f.Mastery.GetValueOrDefault(mech);
        if (m <= 0) return v;
        int s = (int)Math.Round(v * (1 + ForgeMasteryLinePct * m / 100.0));
        return pl.Stat.EndsWith("_%") || pl.Stat.EndsWith("_%_chance") ? Math.Min(s, 100) : s;
    }
    // Pacts.PactJuice: mastery adds chase juice.
    double ForgeJuice(string name) { var f = ForgeOf(name); lock (f) return f.Mastery.Values.Sum() * ForgeMasteryJuice; }
    // Pacts death: a sealed Pact keeps its tier once (the seal is used up).
    bool ForgeSealUse(string name, string mech)
    {
        if (!ForgeEnabled) return false;
        var f = ForgeOf(name);
        lock (f) if (!f.Seals.Remove(mech)) return false;
        SaveForge();
        _mod.Log($"endlessstrand {name}: forge seal held {mech} on death");
        return true;
    }
    // Pacts tracker line suffix.
    string ForgeTag(string name, string mech)
    {
        var f = ForgeOf(name);
        lock (f)
        {
            int m = f.Mastery.GetValueOrDefault(mech);
            return (m > 0 ? $"  M{m}" : "") + (f.Seals.Contains(mech) ? "  sealed" : "");
        }
    }
    // Pacts tracker (its LOOT group): boosts working here, else the ones waiting for the next Strand.
    List<(string T, string C)> ForgeTrackerLines(Player player)
    {
        var lines = new List<(string T, string C)>();
        if (!ForgeEnabled || InEndless(player)) return lines;
        var f = ForgeOf(CharacterKey(player));
        lock (f)
        {
            if (IsStrand(player) && f.ActiveIn == player.InstanceNumber)
                foreach (var (b, v) in f.Active) if (Boosts.FirstOrDefault(x => x.Id == b) is { } bo) { lines.Add(($"Forge: {string.Format(bo.Text, v.Val)}", "m")); lines.Add(($"{char.ToUpperInvariant(bo.DangerText[0])}{string.Format(bo.DangerText[1..], BoostDanger(bo, v.Size))}  (Forge)", "c")); }
            foreach (var (b, v) in f.Next) if (Boosts.FirstOrDefault(x => x.Id == b) is { } bo) lines.Add(($"Next Strand: {string.Format(bo.Text, v.Val)}", "m"));
        }
        lines.AddRange(FocusTrackerLines(player));   // Focus.cs
        return lines;
    }
    // Rogue.ForfeitWaitingPicks: the old Tribute bank is gone.
    bool ForgeBankKeeps(Player player) => false;

    static int BoostDanger(Boost b, int size) => b.Danger[Math.Clamp(size, 1, b.Danger.Length) - 1];

    // A boost's value in the Strand the player stands in (0: none).
    int BoostHere(Player player, string id)
    {
        if (!ForgeEnabled) return 0;
        var f = ForgeOf(CharacterKey(player));
        lock (f) return f.ActiveIn == player.InstanceNumber && f.Active.TryGetValue(id, out var v) ? v.Val : 0;
    }

    // Pacts.WithPacts (first line): the boosts' map stats on the Strand being opened. Endless runs never take them.
    MapMods? ForgeMapStats(Player player, MapMods? mods)
    {
        if (!ForgeEnabled || InEndless(player)) return mods;
        var f = ForgeOf(CharacterKey(player));
        Dictionary<string, (int Size, int Val)> on; lock (f) on = new(f.Next);
        lock (_boostsOpened) _boostsOpened[CharacterKey(player)] = on;
        if (on.Count == 0) return mods;
        var stats = new Dictionary<uint, int>(mods?.Stats ?? new Dictionary<uint, int>());
        var log = new List<string>();
        void Add(string stat, int v) { uint st = Stat.Of(stat); stats[st] = stats.GetValueOrDefault(st) + v; log.Add($"{stat} +{v}"); }
        foreach (var (id, (size, v)) in on)
        {
            switch (id)
            {
                case "plenty": Add("map_item_drop_quantity_+%", v); break;
                case "riches": Add("map_item_drop_rarity_+%", v); break;
                case "horde": Add("map_pack_size_+%", v); Add("map_contains_x_additional_normal_packs", Math.Max(1, v / BoostHordePctPerPack)); break;
                case "elites": Add("map_contains_x_additional_rare_packs", v); break;
                default: log.Add($"{id} {v}"); break;   // coin, relics, jackpot: on the drops
            }
            if (Boosts.FirstOrDefault(b => b.Id == id) is { } bo)
                foreach (var k in bo.DangerKeys) foreach (var st in RogueMapStats[k]) Add(st, BoostDanger(bo, size));
        }
        _mod.Log($"endlessstrand {Name(player)}: forge boosts on the Strand opening: {string.Join(", ", log)}");
        return new MapMods(stats, mods?.Quality ?? 0);
    }

    // ---- Stash ----
    ItemCatalog? ForgeCatalog(Player player)
    {
        return Game.ItemsFor(player) as ItemCatalog;
    }
    static bool ForgeTab(AccountStash stash, int tab) => stash.IsShownTab(tab) && !stash.IsPublic(tab)
        && stash.TabType(tab) is not (StashRules.Trade or StashRules.Folder);

    List<StashStack> ScanStash(Player player)
    {
        var list = new List<StashStack>();
        if (ForgeCatalog(player) is not { } items) return list;
        var stash = Game.PersonalStashOf(player);
        for (int tab = 0; tab < stash.Count; tab++)
        {
            if (!ForgeTab(stash, tab)) continue;
            IReadOnlyList<InventoryItem> inv;
            try { inv = stash.Inventory(tab).Items; } catch { continue; }
            foreach (var it in inv)
                if (items.ByHash(it.Item.TypeHash) is { Supported: true } t && it.Item.StackSize > 0)
                    list.Add(new StashStack(tab, it.Id, t.Id, t.Name, ForgeMatKey(t.Id, t.Class, it.Item.Rarity), Math.Max(1, (int)it.Item.StackSize)));
        }
        return list;
    }
    static int Have(List<StashStack> stash, string key) => stash.Where(s => s.Key == key).Sum(s => s.N);

    sealed record TabDiff(int Tab, uint[] Removed, InventoryItem[] Updated);

    async Task SendForgeChanges(Player player, List<TabDiff> changes, string label)
    {
        // The spend has already committed. A disconnected client must not cancel the purchased effect.
        try
        {
            var stash = Game.PersonalStashOf(player);
            foreach (var change in changes)
                await Game.SendTabChange(player, stash, change.Tab, change.Removed, change.Updated, $"0x00bf Endless Strand forge: {label}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: {label} stash refresh failed: {e.GetBaseException().Message}"); }
    }

    async Task<bool> StashTake(Player player, List<StashStack> scan, List<(Func<StashStack, bool> Match, int N)> wants, string label,
        int fuel = 0, int preferredTab = 0)
    {
        var changes = new List<TabDiff>();
        bool paid = Saves.Atomically(() =>
        {
            if (!TakeMaterials(player, scan, wants, changes)) return false;
            if (fuel > 0 && GiveMaterials(player, FuelBase, fuel, preferredTab, changes) != fuel)
                throw new InvalidOperationException("Not enough room for the fuel. Nothing was melted.");
            return true;
        });
        if (paid) await SendForgeChanges(player, changes, label);
        return paid;
    }

    bool TakeMaterials(Player player, List<StashStack> scan, List<(Func<StashStack, bool> Match, int N)> wants, List<TabDiff> changes)
    {
        var plan = new List<(StashStack S, int Take)>();
        foreach (var (match, n) in wants)
        {
            int left = n;
            foreach (var s in scan.Where(match).OrderBy(s => s.N))
            {
                if (left <= 0) break;
                if (plan.Any(p => p.S.Id == s.Id && p.S.Tab == s.Tab)) continue;
                int t = Math.Min(left, s.N);
                plan.Add((s, t));
                left -= t;
            }
            if (left > 0) return false;
        }
        var stash = Game.PersonalStashOf(player);
        var items = Game.ItemsFor(player);
        foreach (var (s, _) in plan)
            if (!ForgeTab(stash, s.Tab) || !stash.Inventory(s.Tab).Items.Any(i => i.Id == s.Id
                && i.Item.StackSize == s.N && items.ByHash(i.Item.TypeHash)?.Id == s.Base)) return false;
        foreach (var g in plan.GroupBy(p => p.S.Tab))
        {
            var gone = new List<uint>();
            var now = new List<InventoryItem>();
            foreach (var (s, t) in g)
            {
                if (t == s.N)
                {
                    if (stash.Take(s.Tab, s.Id) is null) throw new InvalidOperationException("Stash item moved");
                }
                else if (stash.Shrink(s.Tab, s.Id, t) is { } rest) now.Add(rest);
                else throw new InvalidOperationException("Stash stack changed");
                gone.Add(s.Id);
            }
            changes.Add(new(g.Key, [.. gone], [.. now]));
        }
        return true;
    }
    // Puts n of a base into the stash (preferred tab first, then any tab with room). Returns how many went in.
    async Task<int> StashGive(Player player, string baseId, int n, int prefTab, string label)
    {
        var changes = new List<TabDiff>();
        int given = Saves.Atomically(() => GiveMaterials(player, baseId, n, prefTab, changes));
        await SendForgeChanges(player, changes, label);
        return given;
    }

    int GiveMaterials(Player player, string baseId, int n, int prefTab, List<TabDiff> changes)
    {
        if (ForgeCatalog(player) is not { } items || items.Find(baseId) is not { Supported: true } type || type.Id != baseId) return 0;
        var stash = Game.PersonalStashOf(player);
        int max = Math.Max(1, (int)type.MaxStack), given = 0;
        var tabs = new List<int>();
        if (prefTab >= 0 && prefTab < stash.Count) tabs.Add(prefTab);
        for (int t = 0; t < stash.Count; t++) if (!tabs.Contains(t)) tabs.Add(t);
        foreach (int tab in tabs)
        {
            if (!ForgeTab(stash, tab)) continue;
            while (given < n)
            {
                int chunk = Math.Min(max, n - given);
                var st = stash.AddStacked(tab, ItemCatalog.Create(type) with { StackSize = (ushort)chunk }, Game.ShapeOf, out _);
                if (st is null || !st.Any || st.Left >= chunk) break;
                given += chunk - st.Left;
                changes.Add(new(tab, [.. st.Changed.Select(c => c.Id)], [.. st.Changed, .. st.Added]));
                if (st.Left > 0) break;
            }
            if (given >= n) break;
        }
        return given;
    }

    // ---- What the window buys ----
    async Task<string> ForgeAct(Player player, string action)
    {
        if (!ForgeEnabled) return "the Forge is off";
        string name = CharacterKey(player);
        var a = action.Split(':');
        string kind = a[0], arg = a.Length > 1 ? a[1] : "";
        switch (kind)
        {
            case "remove": return await PactRemove(player, arg) ?? $"Removed {arg}.";
            case "collecthaul": return await EndlessCollectHaul(player);
            case "boost":   // boost:<id>:<size 1..3>
            {
                if (Boosts.FirstOrDefault(b => b.Id == arg) is not { } bo || a.Length < 3 || !int.TryParse(a[2], out int size) || size < 1 || size > bo.Sizes.Length) return "no such boost";
                var sz = BoostScaled(player, bo.Sizes[size - 1]);
                var f = ForgeOf(name);
                (int Size, int Val) had; lock (f) had = f.Next.GetValueOrDefault(bo.Id);
                if (had.Val >= sz.Hi) return $"{bo.Name} is already at {had.Val}{bo.Unit}.";
                var cur = BoostCurrency[sz.Cur];
                string baseId = BoostBase(sz.Cur);
                var stash = ScanStash(player);
                int have = stash.Where(s => s.Base == baseId).Sum(s => s.N);
                if (have < sz.Cost) return $"{bo.Name} needs {sz.Cost} {cur.Name}, your stash has {have}.";
                if (!await StashTake(player, stash, [(s => s.Base == baseId, sz.Cost)], $"{bo.Id} {size}")) return "The stash changed, try again.";
                int roll = Random.Shared.Next(sz.Lo, sz.Hi + 1);
                lock (f) f.Next[bo.Id] = (size, roll);   // always the new roll, up or down (design: a currency sink)
                SaveForge();
                _mod.Log($"endlessstrand {name}: forge boost {bo.Id} {size}: rolled {roll} ({sz.Lo}-{sz.Hi}), had {had.Val}; paid {sz.Cost} {cur.Name} (had {have})");
                return $"{bo.Name}: {string.Format(bo.Text, roll)} in the next Strand{(had.Val > 0 ? $" (was {had.Val}{bo.Unit})" : "")}.";
            }
            case "empower":   // empower|ascend|seal:<Pact>, reroll|vaal:<Pact>:<line>
            case "ascend":
            case "seal":
            case "reroll":
            case "vaal":
            {
                if (MechBy(arg) is not { } mech) return "no such Pact";
                var f = ForgeOf(name);
                var pd = PactsOf(name);
                Pact? pact; lock (pd) pact = pd.Pacts.FirstOrDefault(p => p.Mech == mech.Name);
                if (pact is null) return "no such Pact";
                int tier; List<(ushort Row, int Base)> lines; lock (pd) { tier = pact.Tier; lines = [.. pact.Lines]; }
                int rank; bool isSealed; lock (f) { rank = f.Mastery.GetValueOrDefault(mech.Name); isSealed = f.Seals.Contains(mech.Name); }
                int idx = a.Length > 2 && int.TryParse(a[2], out int ix) ? ix : -1;
                if (kind == "empower" && rank >= ForgeMasteryMax) return $"{mech.Name} is already fully empowered.";
                if (kind == "ascend" && tier != PactMaxTier) return tier > PactMaxTier ? $"{mech.Name} is already IV." : $"{mech.Name} must be at III first.";
                if (kind == "seal" && isSealed) return $"{mech.Name} is already sealed.";
                if (kind is "reroll" or "vaal" && (idx < 0 || idx >= lines.Count)) return "no such line";
                int cost = PactCost(f, kind, mech.Name);
                var stash = ScanStash(player);
                int fuel = Have(stash, "fuel");
                if (fuel < cost) return $"That needs {cost} Fuel, your stash has {fuel}.";
                if (!await StashTake(player, stash, [(s => s.Key == "fuel", cost)], $"{kind} {mech.Name}")) return "The stash changed, try again.";
                string result;
                switch (kind)
                {
                    case "empower":
                        lock (f) f.Mastery[mech.Name] = ++rank;
                        result = $"{mech.Name} empowered to {rank}/{ForgeMasteryMax}: +{ForgeMasteryLinePct * rank}% to its bonuses.";
                        break;
                    case "ascend":
                        lock (pd) pact.Tier = PactAbsMaxTier;
                        result = $"{mech.Name} Pact is now IV. A death drops it back to III.";
                        break;
                    case "seal":
                        lock (f) f.Seals.Add(mech.Name);
                        result = $"{mech.Name} sealed: it keeps its tier on your next death.";
                        break;
                    default:
                    {
                        var rng = Random.Shared;
                        var pool = mech.Lines.Where(l => (tier > 1 || !l.Fixed) && !lines.Any(x => x.Row == l.Row)).ToList();
                        if (pool.Count == 0) pool = mech.Lines.Where(l => l.Row == lines[idx].Row).ToList();
                        if (pool.Count == 0) pool = [.. mech.Lines.Where(l => tier > 1 || !l.Fixed)];
                        var pick = WeightedPick(pool, l => l.Weight);
                        int lo = Math.Min(pick.Min, pick.Max), hi = Math.Max(pick.Min, pick.Max);
                        // Vaal: all or nothing. The best roll is the one furthest from 0 (a slower Breach timer is negative), pushed past its range.
                        int weak = Math.Abs(lo) <= Math.Abs(hi) ? lo : hi, strong = weak == lo ? hi : lo;
                        bool high = rng.Next(2) == 0;
                        int b = kind == "reroll" ? rng.Next(lo, hi + 1) : pick.Fixed ? hi : high ? (int)Math.Round(strong * ForgeVaalHigh) : weak;
                        lock (pd) if (idx < pact.Lines.Count) pact.Lines[idx] = (pick.Row, b);
                        result = $"{mech.Name}: {PactLineText(pick, ForgeLine(name, mech.Name, pick, LineValue(pick, b, tier)))}{(kind == "vaal" && !pick.Fixed ? high ? " (Vaal: strong)" : " (Vaal: weak)" : "")}";
                        break;
                    }
                }
                lock (f) f.Uses[$"{kind}.{mech.Name}"] = f.Uses.GetValueOrDefault($"{kind}.{mech.Name}") + 1;
                SavePacts(); SaveForge();
                _mod.Log($"endlessstrand {name}: forge pact {action}: {result}; paid {cost} Fuel (had {fuel})");
                return result;
            }
            case "buyfuel":
            {
                if (!int.TryParse(arg, out int want) || want is not (ForgeGoldBuySmall or ForgeGoldBuyBig)) return "no such amount";
                var purse = Game.PersonalStashOf(player);
                long price = (long)want * ForgeGoldPerFuel;
                var changes = new List<TabDiff>();
                int gotFuel = Saves.Atomically(() =>
                {
                    if (purse.Gold < price) return -1;
                    int got = GiveMaterials(player, FuelBase, want, ScanStash(player).FirstOrDefault(s => s.Key == "fuel")?.Tab ?? 0, changes);
                    if (got > 0 && purse.TrySpendGold((long)got * ForgeGoldPerFuel) is null)
                        throw new InvalidOperationException("Gold balance changed");
                    return got;
                });
                if (gotFuel < 0) return $"needs {price:N0} gold (have {purse.Gold:N0})";
                await SendForgeChanges(player, changes, "gold fuel");
                uint goldLeft = await Program.WorldOf(player).AddGoldAsync(0, "forge fuel");
                _mod.Log($"endlessstrand {name}: forge buy fuel: {gotFuel}/{want} Fuel for {(long)gotFuel * ForgeGoldPerFuel} gold, {goldLeft} gold left");
                return gotFuel == 0 ? "No room in your stash. No gold spent."
                    : gotFuel < want ? $"Only {gotFuel} Fuel fit in your stash: {(long)gotFuel * ForgeGoldPerFuel:N0} gold spent."
                    : $"Bought {want} Fuel for {price:N0} gold.";
            }
            case "melt":
            {
                var all = ScanStash(player);
                var plan = MeltPlan(all);
                if (plan.Fuel <= 0) return "Nothing to melt.";
                if (!await StashTake(player, all, plan.Wants, "melt", plan.Fuel, plan.Tab)) return "The stash changed, try again.";
                return $"Melted {plan.Items} items into {plan.Fuel} Fuel.";
            }
        }
        if (kind is "focus" or "focusroll" or "focusrepeat") return await FocusAct(player, a);   // Focus.cs
        if (kind is "craft" or "craftslot" or "crafttag") return await CraftAct(player, kind, a);   // Crafting.cs
        return "unknown action";
    }

    // What Melt takes: scarabs, vessels and glands whole; shards, splinters and scrap in fours.
    (List<(Func<StashStack, bool> Match, int N)> Wants, int Fuel, int Items, int Tab) MeltPlan(List<StashStack> scan)
    {
        var wants = new List<(Func<StashStack, bool> Match, int N)>();
        int fuel = 0, items = 0, tab = 0;
        void Take(string key, int n, int f)
        {
            if (n <= 0 || f <= 0) return;
            if (wants.Count == 0) tab = scan.First(s => s.Key == key).Tab;
            wants.Add((s => s.Key == key, n)); fuel += f; items += n;
        }
        var melt = scan.Where(s => s.Key == "melt").ToList();
        Take("melt", melt.Sum(s => s.N), melt.Sum(s => s.N * (MeltFixed.FirstOrDefault(m => m.Base == s.Base).Fuel is int fx && fx > 0 ? fx : ForgeMeltScarab)));
        int glands = Have(scan, "gland");
        Take("gland", glands, glands * ForgeMeltGland);
        foreach (var key in new[] { "shard", "timeless", "vaal", "simulacrum", "ritual", "scrap" })
        {
            int f = Have(scan, key) / ForgeMeltPerFuel;
            Take(key, f * ForgeMeltPerFuel, f);
        }
        return (wants, fuel, items, tab);
    }

    async Task ForgeRun(Player player, string action, string from)
    {
        await _forgeGate.WaitAsync(_stopping);
        string result;
        try
        {
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || !Game.OwnHideout(player) || InEndless(player)) return;
            result = await ForgeAct(player, action);
        }
        catch (Exception e) { result = "failed: " + e.GetBaseException().Message; _mod.Log($"endlessstrand {Name(player)}: forge {action} failed: {e.GetBaseException()}"); }
        finally { _forgeGate.Release(); }
        _mod.Log($"endlessstrand {Name(player)}: forge {action} ({from}): {result}");
        _ = Say(player, result, "Strand Forge");
        await PushState(player);
    }
    Task ForgeFromTracker(Player player, string action) =>
        action == "refresh" ? PushState(player) : ForgeRun(player, action, "window");

    // ---- Pact tab ----
    static int PactCost(ForgeData f, string kind, string mech)
    {
        int uses; lock (f) uses = f.Uses.GetValueOrDefault($"{kind}.{mech}");
        var steps = PactFuel[kind];
        return steps[Math.Min(uses, steps.Length - 1)];
    }

    // A Pact line in words ({0} = its value); one not listed shows its stat name tidied up.
    static readonly Dictionary<string, string> PactWords = new(StringComparer.Ordinal)
    {
        ["map_breach_chance_to_be_xoph_+%"] = "+{0}% Xoph Breaches", ["map_breach_chance_to_be_tul_+%"] = "+{0}% Tul Breaches",
        ["map_breach_chance_to_be_esh_+%"] = "+{0}% Esh Breaches", ["map_breach_chance_to_be_uul_netol_+%"] = "+{0}% Uul-Netol Breaches",
        ["map_breach_monster_quantity_+%"] = "+{0}% Breach monsters", ["map_breaches_num_additional_chests_to_spawn"] = "+{0} Breach hands",
        ["map_breach_time_passed_+%"] = "Breach timer {0}% speed", ["map_abyss_monster_spawn_amount_+%"] = "+{0}% Abyss monsters",
        ["map_abyss_chasm_monster_quantity_+%"] = "+{0}% monsters from pits", ["map_contains_abyss_depths"] = "Leads to Abyssal Depths",
        ["map_ritual_additional_reward_rerolls"] = "+{0} reward rerolls", ["map_ritual_number_of_free_rerolls"] = "{0} free reroll",
        ["map_ritual_tribute_+%"] = "+{0}% tribute", ["map_ritual_uber_rune_type_weighting_+%"] = "+{0}% special Rituals",
        ["map_essence_monolith_contains_essence_of_corruption_%"] = "{0}% Remnant of Corruption", ["map_essence_monsters_chance_for_3_additional_essences_%"] = "{0}% chance of 3 more essences",
        ["map_essence_monsters_drop_rare_item_with_random_essence_mod_%_chance"] = "{0}% drop an essence rare", ["map_essence_monsters_have_additional_essences"] = "+{0} essences per monster",
        ["map_essences_are_1_tier_higher_chance_%"] = "{0}% essences a tier higher", ["map_strongboxes_additional_pack_chance_%"] = "{0}% extra pack per box",
        ["map_strongboxes_are_corrupted"] = "Boxes are corrupted", ["map_strongboxes_at_least_rare"] = "Boxes at least rare",
        ["map_strongboxes_chance_to_be_unique_+%"] = "+{0}% unique boxes", ["map_strongboxes_drop_x_additional_rare_items"] = "+{0} rares per box",
        ["map_strongboxes_vaal_orb_drop_chance_%"] = "{0}% Vaal Orb per box", ["map_first_strongbox_contains_x_additional_rare_monsters"] = "First box: +{0} rare monsters",
        ["map_beyond_basic_currency_quantity_+%_final_from_pale_faction"] = "{0}% more Beyond currency", ["map_beyond_divination_card_quantity_+%_final_from_demon_faction"] = "{0}% more Beyond cards",
        ["map_beyond_unique_item_quantity_+%_final_from_flesh_faction"] = "{0}% more Beyond uniques", ["map_beyond_portal_chance_+%"] = "+{0}% Beyond portals",
        ["map_monster_beyond_portal_chance_+%"] = "+{0}% portals from kills", ["map_player_shrine_effect_duration_+%"] = "+{0}% shrine duration",
        ["map_shrines_grant_a_random_additional_effect"] = "Shrines give a bonus effect", ["map_boss_chance_to_be_surrounded_by_spirits_%"] = "{0}% spirits at the boss",
        ["map_tormented_spirits_drop_x_additional_rare_items"] = "+{0} rares per spirit", ["map_tormented_spirits_duration_+%"] = "+{0}% spirit duration",
        ["map_tormented_spirits_movement_speed_+%"] = "+{0}% spirit speed", ["map_harbinger_additional_currency_shard_stack_chance_%"] = "{0}% extra shard stack",
        ["map_harbinger_cooldown_speed_+%"] = "+{0}% Harbinger cooldowns", ["map_harbinger_portal_drops_additional_fragments"] = "+{0} Harbinger fragment",
        ["map_harbingers_%_chance_to_be_replaced_as_atlas_boss"] = "{0}% Harbinger boss", ["map_legion_additional_number_of_sergeants"] = "+{0} Sergeants",
        ["map_legion_generals_spawn_both_generals"] = "Both Generals appear", ["map_affliction_pack_size_+%"] = "+{0}% fog pack size",
    };
    static string PactLineText(PactLine l, int v)
    {
        if (!PactWords.TryGetValue(l.Stat, out var words)) return $"{l.Stat.Replace("map_", "").Replace('_', ' ')} {v}";
        return string.Format(words, l.Stat == "map_breach_time_passed_+%" ? v.ToString("+0;-0") : v.ToString());
    }

    // A button: label, cost line, action, buyable, hover text. "x": done, nothing left to buy.
    static string PactBtn(string label, string sub, string action, bool on, string hover, bool done = false) =>
        $"{{\"l\":{J(label)},\"s\":{J(sub)},\"a\":{J(action)},\"on\":{(on ? "true" : "false")},\"h\":{J(hover)},\"x\":{(done ? "true" : "false")}}}";

    string PactTabJson(Player player, List<StashStack> scan)
    {
        string name = CharacterKey(player);
        var f = ForgeOf(name);
        var pd = PactsOf(name);
        List<Pact> pacts; lock (pd) pacts = [.. pd.Pacts.Select(p => new Pact { Mech = p.Mech, Tier = p.Tier, Lines = [.. p.Lines] })];
        Dictionary<string, int> mastery; HashSet<string> seals; lock (f) { mastery = new(f.Mastery); seals = [.. f.Seals]; }
        int fuel = Have(scan, "fuel");
        var cards = new List<string>();
        foreach (var p in pacts)
        {
            if (MechBy(p.Mech) is not { } m) continue;
            int rank = mastery.GetValueOrDefault(m.Name);
            string art = m.Name is "Strongbox" ? "Strongboxes" : m.Name is "Harbinger" ? "Harbingers" : m.Name;
            string Btn(string kind, string label, string hover, string extra = "")
            {
                int c = PactCost(f, kind, m.Name);
                return PactBtn(label, $"{c} Fuel", $"{kind}:{m.Name}{extra}", fuel >= c, fuel >= c ? hover : $"Needs {c} Fuel, your stash has {fuel:N0}");
            }
            var rows = new List<string>();
            for (int i = 0; i < p.Lines.Count; i++)
                if (m.Lines.FirstOrDefault(x => x.Row == p.Lines[i].Row) is { } pl)
                    rows.Add($"{{\"t\":{J(PactLineText(pl, ForgeLine(name, m.Name, pl, LineValue(pl, p.Lines[i].Base, p.Tier))))},\"o\":["
                        + Btn("reroll", "Reroll", "Swap this for a different random bonus", $":{i}") + ","
                        + Btn("vaal", "Vaal", $"Swap this for a different bonus: half the time the best roll x{ForgeVaalHigh}, half the time the worst", $":{i}") + "]}");
            string ascend = p.Tier > PactMaxTier ? PactBtn("Ascended", "Tier IV", "", false, "As high as a Pact goes. A death drops it back to III", true)
                : p.Tier < PactMaxTier ? PactBtn("Ascend", "Needs tier III", "", false, "Pick this Pact again after a Strand to raise its tier. At III it can ascend to IV")
                : Btn("ascend", "Ascend to IV", $"{string.Format(m.FixedText, FixedAt(m, PactAbsMaxTier))} and stronger bonuses, but {string.Format(m.DangerText, DangerValue(m, PactAbsMaxTier))}");
            var up = new[]
            {
                rank >= ForgeMasteryMax ? PactBtn("Empowered", $"{rank} of {ForgeMasteryMax}", "", false, $"+{ForgeMasteryLinePct * rank}% to this Pact's bonuses", true)
                    : Btn("empower", $"Empower {rank + 1}/{ForgeMasteryMax}", $"+{ForgeMasteryLinePct * (rank + 1)}% to this Pact's bonuses and a better boss jackpot. Survives death"),
                ascend,
                seals.Contains(m.Name) ? PactBtn("Sealed", "Safe from one death", "", false, "Your next death won't drop this Pact's tier", true)
                    : Btn("seal", "Seal", "Your next death won't drop this Pact's tier"),
            };
            cards.Add($"{{\"n\":{J(m.Name)},\"t\":{J(Roman(p.Tier))},\"f\":{J(string.Format(m.FixedText, FixedAt(m, p.Tier)))},\"d\":{J(string.Format(m.DangerText, DangerValue(m, p.Tier)))},"
                + $"\"i\":{J("Art/2DItems/Currency/Scarabs/LesserScarab" + art + ".dds")},"
                + $"\"r\":[{string.Join(",", rows)}],\"o\":[{string.Join(",", up)}]}}");
        }
        return $"[{string.Join(",", cards)}]";
    }

    // ---- Window data (Lece.PushState "forge", client v28): every boost with its three sizes ----
    string ForgeStateJson(Player player)
    {
        if (!ForgeEnabled || !Game.OwnHideout(player) || InEndless(player)) return "null";
        try
        {
            var scan = ScanStash(player);
            var f = ForgeOf(CharacterKey(player));
            Dictionary<string, (int Size, int Val)> next; lock (f) next = new(f.Next);
            static string B(bool b) => b ? "true" : "false";
            static string Art(string a) => J("Art/2DItems/Currency/" + a + ".dds");
            var counts = scan.GroupBy(s => s.Base).ToDictionary(g => g.Key, g => g.Sum(s => s.N));
            var rows = new List<string>();
            foreach (var bo in Boosts)
            {
                var got = next.GetValueOrDefault(bo.Id);
                var opts = new List<string>();
                for (int i = 0; i < bo.Sizes.Length; i++)
                {
                    var sz = BoostScaled(player, bo.Sizes[i]);
                    var cur = BoostCurrency[sz.Cur];
                    int have = counts.GetValueOrDefault(BoostBase(sz.Cur));
                    bool done = got.Val >= sz.Hi;
                    opts.Add($"{{\"r\":{J($"+{sz.Lo}-{sz.Hi}{bo.Unit}")},\"c\":{sz.Cost},\"h\":{have},\"m\":{J(cur.Name)},\"a\":{Art(cur.Art)},\"on\":{B(!done && have >= sz.Cost)},\"w\":{J(string.Format(bo.DangerText, bo.Danger[i]))},\"done\":{B(done)}}}");
                }
                rows.Add($"{{\"id\":{J(bo.Id)},\"n\":{J(bo.Name)},\"d\":{J(bo.About)},\"i\":{Art(bo.Icon)},\"t\":{got.Size},\"v\":{got.Val},\"u\":{J(bo.Unit)},\"s\":{J(got.Size > 0 ? string.Format(bo.Text, got.Val) : "")},\"w\":{J(string.Format(bo.DangerText, got.Size > 0 ? BoostDanger(bo, got.Size).ToString() : string.Join(" / ", bo.Danger)))},\"o\":[{string.Join(",", opts)}]}}");
            }
            return $"{{\"fuel\":{Have(scan, "fuel")},\"rows\":[],\"boosts\":[{string.Join(",", rows)}],\"pacts\":{PactTabJson(player, scan)},\"focus\":{FocusJson(player, Have(scan, "fuel"))},\"craft\":{CraftJson(player, scan)},\"gold\":{Game.PersonalStashOf(player).Gold},\"melt\":{MeltPlan(scan).Fuel},"
                + $"\"buyA\":{ForgeGoldBuySmall},\"buyB\":{ForgeGoldBuyBig},\"price\":{ForgeGoldPerFuel}}}";
        }
        catch (Exception e)
        {
            _mod.Log($"endlessstrand {Name(player)}: forge state failed: {e.GetBaseException().Message}");
            return "null";
        }
    }

    // ---- Fuel drops (in the Strand) ----
    int PactTierOf(string name, string mech) { var d = PactsOf(name); lock (d) return d.Pacts.FirstOrDefault(p => p.Mech == mech)?.Tier ?? 0; }

    static int Units(double expected, Random rng) => (int)expected + (rng.NextDouble() < expected - Math.Floor(expected) ? 1 : 0);

    void ForgeAdd(DropRoll drops, ItemCatalog items, string baseId, int n, List<string> log)
    {
        if (n <= 0 || items.Find(baseId) is not { Supported: true } type || type.Id != baseId) return;
        int max = Math.Max(1, (int)type.MaxStack);
        for (int left = n; left > 0; left -= max) drops.Made.Add(ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(max, left) });
        log.Add($"{type.Name} x{n}");
    }

    void HookForge(string id)
    {
        if (!ForgeEnabled) return;
        LoadForge();
        // Boosts the opening put on are used up on the Strand's first entry, and work in that instance from then on.
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (!IsStrand(player) || InEndless(player) || player.InstanceNumber == Of(player).ClearedInstance) return;
            string name = CharacterKey(player);
            var f = ForgeOf(name);
            lock (f) if (f.ActiveIn == player.InstanceNumber) return;   // a re-entry (or one after a mod reload)
            bool first; lock (_forgeEntered) first = _forgeEntered.Add(player.InstanceNumber);
            if (!first) return;
            Dictionary<string, (int Size, int Val)>? opened; lock (_boostsOpened) _boostsOpened.Remove(name, out opened);
            lock (f)
            {
                f.ActiveIn = player.InstanceNumber;
                f.Active = opened ?? new(StringComparer.Ordinal);
                foreach (var (b, v) in f.Active) if (f.Next.TryGetValue(b, out var n) && n == v) f.Next.Remove(b);
            }
            SaveForge();
            if (opened is { Count: > 0 }) _mod.Log($"endlessstrand {name}: forge boosts used in {player.InstanceNumber}: {string.Join(", ", opened.Select(o => $"{o.Key} {o.Value.Val}"))}");
            await PushState(player);
        });

        GameEvents.Drops.Add(id, drops =>
        {
            if (!IsStrand(drops.Player)) return;
            string name = CharacterKey(drops.Player);
            string v = drops.Monster.VarietyId ?? "";
            var rng = Random.Shared;
            bool unique = drops.Monster.Rarity == MonsterRarity.Unique, boss = IsRunBoss(drops.Player, drops.Monster);

            // Boosts: Coin (currency share of every roll, more orbs from the boss), Relics (extra unique).
            bool pays = false;
            if (boss) lock (_boostBossPaid) pays = _boostBossPaid.Add(drops.Player.InstanceNumber);   // the first boss only
            if (BoostHere(drops.Player, "coin") is int coin and > 0)
            {
                drops.Weights.Currency *= 1 + coin / 100.0;
                if (pays)
                {
                    int tier = StrandTier(Of(drops.Player).Depth + 1), n = 1 + coin / BoostCoinPctPerRoll;
                    var pool = BossCurrency.Where(c => c.Tier <= tier).ToList();
                    var got = new List<string>();
                    for (int i = 0; i < n; i++) { string c = WeightedPick(pool, x => x.Weight).Item; drops.Stacks.Add((c, 1)); got.Add(c); }
                    _mod.Log($"endlessstrand {name}: forge coin: boss +{string.Join(", ", got)}");
                }
            }
            if (BoostHere(drops.Player, "relics") is int relics and > 0)
            {
                double chance = pays ? relics : drops.Monster.Rarity == MonsterRarity.Rare ? relics * BoostRelicRareShare : 0;
                bool hit = chance > 0 && rng.NextDouble() * 100 < chance;
                string what = "none";
                if (hit && Game.DropsFor(drops.Player).UniqueDrop(drops.Monster.Level, rng, out string un) is { } u) { drops.Made.Add(u.Item); what = un; }
                if (pays || hit) _mod.Log($"endlessstrand {name}: forge relics: {drops.Monster.Name} {chance:0.#}% -> {what}");
            }

            // Fuel: Beyond demons and the Strand boss.
            if (!ForgeDropsOn || ForgeCatalog(drops.Player) is not { } items) return;
            var log = new List<string>();
            if (v.StartsWith("Metadata/Monsters/LeagueHellscape/", StringComparison.Ordinal) || v.StartsWith("Metadata/Monsters/BeyondDemons", StringComparison.Ordinal))   // Beyond demons are LeagueHellscape (BeyondCatalog.MonsterPrefix)
            {
                double mult = drops.Monster.Rarity switch { MonsterRarity.Magic => 1.5, MonsterRarity.Rare => 3, MonsterRarity.Unique => 8, _ => 1 };
                int units = Units(ForgeBeyondFuelChance * mult * (1 + 0.25 * Math.Max(0, PactTierOf(name, "Beyond") - 1)), rng), n = 0;
                for (int i = 0; i < units; i++) n += rng.Next(1, ForgeBeyondFuelMax + 1);
                ForgeAdd(drops, items, FuelBase, n, log);
            }
            else if (boss)
            {
                int pacts; var pd = PactsOf(name); lock (pd) pacts = pd.Pacts.Count;
                ForgeAdd(drops, items, FuelBase, ForgeBossFuelPerPact * pacts, log);
            }
            if (log.Count > 0) _mod.Log($"endlessstrand {name}: forge drops from {(boss ? "Strand boss" : "Beyond")} {drops.Monster.Name} ({drops.Monster.Rarity}): {string.Join(", ", log)}");
        });

        // Strongboxes: Fuel in the box (x2 corrupted; more with a Strongbox Pact).
        GameEvents.ChestDrops.Add(id, (player, kind, box, list) =>
        {
            if (!ForgeDropsOn || !IsStrand(player) || !kind.Contains("strongbox", StringComparison.Ordinal) || ForgeCatalog(player) is not { } items) return;
            if (items.Find(FuelBase) is not { Supported: true } type) return;
            double tm = 1 + 0.25 * Math.Max(0, PactTierOf(CharacterKey(player), "Strongbox") - 1);
            int n = (int)Math.Round(Random.Shared.Next(ForgeStrongboxFuelMin, ForgeStrongboxFuelMax + 1) * tm * (kind.StartsWith("corrupted", StringComparison.Ordinal) ? 2 : 1));
            list.Add(new ItemDrops.Drop(ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(n, Math.Max(1, (int)type.MaxStack)) }, type));
            _mod.Log($"endlessstrand {Name(player)}: forge drops from {kind} {box}: Fuel x{n}");
        });

        GameEvents.Command(id, "forge", "/forge [give [n] | do boost:<plenty|riches|coin|relics|horde|elites|jackpot>:<1-3> | do <empower|ascend|seal>:<Pact> | do <reroll|vaal>:<Pact>:<line from 0> | purge | reset] (Endless Strand Forge: next Strand's boosts; dev: give every boost currency to the stash, buy a boost, reset)", async (Player player, string[] args) =>
        {
            if (await DevOnly(player, "forge", args)) return;   // beta: dev commands off
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            string name = CharacterKey(player);
            if (sub == "give")
            {
                int n = args.Length > 1 && int.TryParse(args[1], out int nn) ? Math.Clamp(nn, 1, 500) : 20;
                int kinds = 0;
                foreach (var key in BoostCurrency.Keys) if (await StashGive(player, BoostBase(key), n, -1, "dev give") > 0) kinds++;
                _mod.Log($"endlessstrand {name}: forge dev give: {n} of {kinds}/{BoostCurrency.Count} currencies");
                await PushState(player);
                await player.Commands!.Reply($"Given to your stash: {n} of each boost currency.");
                return;
            }
            if (sub == "do" && args.Length > 1)
            {
                await ForgeRun(player, args[1], "command");
                await player.Commands!.Reply("Done (see the Forge toast).");
                return;
            }
            if (sub == "purge")
            {
                // Takes every Breach Splinter and Breachstone out of the stash without anyone hovering them (they crash the client).
                var scanP = ScanStash(player);
                var bad = scanP.Where(s => s.Key is "breach" or "breachstone").ToList();
                int nP = bad.Sum(s => s.N);
                bool okP = bad.Count == 0 || await StashTake(player, scanP, [(s => s.Key is "breach" or "breachstone", nP)], "purge breach items");
                _mod.Log($"endlessstrand {name}: forge purge: {bad.Count} stack(s), {nP} Breach splinter(s)/Breachstone(s) removed ({okP})");
                await PushState(player);
                await player.Commands!.Reply($"Removed {nP} Breach splinters/Breachstones ({bad.Count} stacks) from your stash.");
                return;
            }
            if (sub == "reset")
            {
                ForgeWipe(player);
                await PushState(player);
                await player.Commands!.Reply("Forge reset (boosts, old mastery and seals).");
                return;
            }
            var f = ForgeOf(name);
            string Show(Dictionary<string, (int Size, int Val)> b) => b.Count == 0 ? "none" : string.Join(", ", b.Select(kv => $"{kv.Key} {kv.Value.Val}"));
            string state; lock (f) state = $"next Strand: {Show(f.Next)}; here: {(f.ActiveIn == player.InstanceNumber ? Show(f.Active) : "none")}";
            _mod.Log($"endlessstrand {name}: forge status: {state}");
            await player.Commands!.Reply($"Forge: {state}.");
        });

        // Load proof: every currency resolves in the item data under the name shown.
        var missing = new List<string>();
        try
        {
            foreach (var key in BoostCurrency.Keys)
                if (Program.Items.Find(BoostBase(key)) is not { Supported: true } t || t.Id != BoostBase(key) || (key != "fuel" && t.Name != BoostCurrency[key].Name)) missing.Add(key);
        }
        catch (Exception e) { missing.Add("check failed: " + e.GetBaseException().Message); }
        _mod.Log($"endlessstrand: forge hooked: {_forge.Count} save(s), {Boosts.Length} boosts, currencies {(missing.Count == 0 ? "all found" : "MISSING " + string.Join(", ", missing))}");
    }
}
