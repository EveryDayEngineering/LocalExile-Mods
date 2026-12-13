using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand Phase 13: Endless mode, a GGG Endless Ledge style run beside the normal Strand loop. Started from the hideout
// (/strand endless, or the HUD's EndlessStartRequest), it chains zones (GGG's Endless Ledge zones + linear maps) until death
// or leaving. Own Depth: while the run lives, Of() returns the run's own Progress, so loot, picks, Forge sigils and Strand mods
// key off the run's Depth and the saved Strand Depth is never touched. No new Pacts come from a run (Pacts' guards).
// A zone's exit opens once all its rares (and uniques) die, or its boss on every 5th zone. GGG's Ledge zones have a real exit
// (refused and replaced by the next zone here); a map zone has none, so the HUD's Next button (/strand next) goes on.
// Record: deepest zone in one run, per character (ModSaves/endlessstrand.endless.txt). Loop guards: InEndless.
public sealed partial class EndlessStrandMod
{
    // ---- Tuning ----
    static readonly bool EndlessEnabled = true;
    const int EndlessBossEvery = 5;          // every 5th zone's boss also gives the boss rewards (chests)
    const double EndlessBossAt = 0.95;       // Ledge zones: the boss stands this far along the route (the end)
    const int EndlessLevelEvery = 5;         // zone level = character level + 1, +1 per 5 zones cleared (capped at MaxLevel)
    const int EndlessCheckMs = 3000;         // after entry: the population is placed, then count the rares
    const string EndlessFirst = "EndlessLedge1";   // zone 1 is always GGG's first Ledge (the Shield Charge stall seen there is a gem bug, also on the Strand Dec 8)
    static readonly (string Id, int Weight)[] EndlessPool =
    [
        ("EndlessLedge1", 2), ("MapEndlessLedge4", 6),   // GGG's Endless Ledge (4..100 share one 48-layout set over 3 tilesets)
        ("MapWorldsStrand", 2), ("MapWorldsJungleValley", 2), ("MapWorldsToxicSewer", 2), ("MapWorldsGorge", 2),   // Gorge: the 3.29 client calls it Glacier
    ];
    // Danger (design, Dec 9): a steady ramp every zone + a tier every 10 zones. Uncapped: a real test of how far you get.
    const int EndlessRampLifePct = 2, EndlessRampDamagePct = 1;    // monster life / damage per zone cleared
    const int EndlessTierEvery = 10, EndlessTierRares = 1, EndlessTierPackSize = 5;   // per tier: extra rare packs, pack size %
    // Bank (design, Dec 9): grows every zone, paid into its own Quad tab on the way home, all lost on death.
    // 13b (design: thin, "bump but scale it"): the deeper the zone, the more it banks.
    const int EndlessBankRollsBase = 2, EndlessBankRollsEvery = 5;   // currency rolls per zone: 2 + Depth / 5
    const int EndlessBankChaseFrom = 10, EndlessBankChaseEvery = 5, EndlessBankChaseStep = 10;   // chase rolls at zones 10, 15, 20...: Depth / 10 of them
    const double EndlessUniqueChance = 0.10, EndlessUniqueChancePerZone = 0.01, EndlessUniqueChanceMax = 0.60;   // every 5th zone: sure
    const string EndlessHaulTab = "Endless Haul";                  // the tab's name ("Endless Haul 1"); removed once empty
    static readonly string[] EndlessMapPackSources = ["MapWorldsStrand", "MapWorldsJungleValley", "MapWorldsToxicSewer"];
    static readonly string[] EndlessBosses = ["Metadata/Monsters/BanditLeaderDexInt/MapBanditLeaderKraityn", "Metadata/Monsters/Bandits/MapBanditBossHeavyStrike"];

    sealed class EndlessRun
    {
        public Progress P = new();
        public string Area = "";            // the zone open or being entered
        public ulong Instance;              // the zone instance the player is in
        public bool Cleared, Moving, Over, PickAsked;   // PickAsked: Next already opened the waiting pick once this zone
        public uint Boss;                   // boss zone: the boss's object id (0: a rares zone)
        public DateTime OverAt;
        public bool Test;                   // a dev jump (/strand endless zone N): no record, no tree points
        public List<(string Base, string Name, int N)> Bank = [];   // currency, paid out on the way home
        public List<string> BankUniques = [];                        // unique names, made at pay-out
    }

    readonly Dictionary<string, EndlessRun> _endless = new(StringComparer.Ordinal);
    readonly Dictionary<string, PackCatalog.AreaPacks> _endlessPacks = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _endlessBest = new(StringComparer.Ordinal);
    readonly Dictionary<string, (int Level, string Asc)> _endlessWho = new(StringComparer.Ordinal);   // records board: level + ascendancy (or class), from the last run's end
    readonly Dictionary<string, string> _endlessHomeNote = new(StringComparer.Ordinal);   // said once home (a toast sent mid-trip is lost)
    string EndlessPath => Path.Combine(Path.GetDirectoryName(_savePath)!, "endlessstrand.endless.txt");

    EndlessRun? EndlessOf(Player player) { lock (_endless) return _endless.GetValueOrDefault(CharacterKey(player)); }

    // A live run; also after it ended, for as long as the player is still in its last zone (dead on the death screen): hooks there
    // never see the Strand's Progress or Pacts (13b; was 5 s, then a minion's boss kill could have cleared a real Strand Depth).
    // In the hideout only while the first zone is being opened (Instance 0): back home, every hook sees the Strand's Progress.
    bool InEndless(Player player) => EndlessOf(player) is { } r
        && (Game.OwnHideout(player) ? !r.Over && r.Instance == 0
            : !r.Over || player.InstanceNumber == r.Instance);
    Progress? EndlessProgress(Player player) => InEndless(player) ? EndlessOf(player)?.P : null;
    bool InEndlessZone(Player player) => InEndless(player) && IsStrand(player);

    static int EndlessLevel(Player player, int depth) => Math.Clamp(player.Pools.Level + 1 + depth / EndlessLevelEvery, 1, MaxLevel);

    static MapDevice.MapArea? EndlessArea(Player player, string id, int depth) =>
        AreaTransitionCatalog.HashOf(id) is ushort hash
            ? new MapDevice.MapArea(hash, id, "Endless Strand", 0) { Level = EndlessLevel(player, depth) }
            : null;

    static string EndlessTitle(string id) => id switch
    {
        "MapWorldsStrand" => "Strand",
        "MapWorldsJungleValley" => "Jungle Valley",
        "MapWorldsToxicSewer" => "Toxic Sewer",
        "MapWorldsGorge" => "Gorge",
        _ => "The Endless Ledge",
    };

    static bool EndlessIsMap(string id) => id.StartsWith("MapWorlds", StringComparison.Ordinal);

    static string EndlessPick(string last)
    {
        var pool = EndlessPool.Where(e => e.Id != last || !EndlessIsMap(e.Id)).ToArray();   // no map twice in a row; Ledge may repeat (new layout each time)
        int roll = Random.Shared.Next(pool.Sum(e => e.Weight));
        foreach (var (id, w) in pool) { if (roll < w) return id; roll -= w; }
        return pool[^1].Id;
    }

    // Pacts (design, Dec 9): a run has its own, earned every 5th zone and gone when the run ends; the Strand's stay out of it.
    const string EndlessPactMark = "#endless";   // never saved (SavePacts skips it)
    string PactKey(Player player) => InEndless(player) ? CharacterKey(player) + EndlessPactMark : CharacterKey(player);

    static MapMods? EndlessRamp(MapMods? mods, int depth)
    {
        if (depth <= 0) return mods;
        var stats = new Dictionary<uint, int>(mods?.Stats ?? new Dictionary<uint, int>());
        void Add(uint s, int v) { if (v != 0) stats[s] = stats.GetValueOrDefault(s) + v; }
        int tier = depth / EndlessTierEvery;
        Add(Stat.MapMonstersLifePlusPct, depth * EndlessRampLifePct);
        Add(Stat.MapMonstersDamagePlusPct, depth * EndlessRampDamagePct);
        Add(Stat.MapContainsXAdditionalRarePacks, tier * EndlessTierRares);
        Add(Stat.MapPackSizePlusPct, tier * EndlessTierPackSize);
        return new MapMods(stats, mods?.Quality ?? 0);
    }

    static string EndlessDangerLine(int depth) => depth <= 0 ? "Danger: none yet"
        : $"Danger: monsters +{depth * EndlessRampLifePct}% life, +{depth * EndlessRampDamagePct}% damage{(depth >= EndlessTierEvery ? $", tier {depth / EndlessTierEvery}" : "")}";

    static string EndlessBankLine(EndlessRun r)
    {
        lock (r.Bank) return $"Bank: {r.Bank.Sum(c => c.N)} currency, {r.BankUniques.Count} unique{(r.BankUniques.Count == 1 ? "" : "s")}{(r.BankUniques.Count(IsEndlessUnique) is > 0 and var eo ? $", {eo} ENDLESS" : "")} (Portal Home cashes out, death loses it)";
    }

    // HUD lines on top of the picks (no client change): the bank and the danger.
    string EndlessPicks(Player player, string picks)
    {
        if (!InEndless(player) || EndlessOf(player) is not { } r) return picks;
        string lines = $"{{\"t\":{J(EndlessBankLine(r))},\"c\":\"s\"}},{{\"t\":{J(EndlessDangerLine(r.P.Depth))},\"c\":\"c\"}}";
        return picks.Length > 2 ? "[" + lines + "," + picks[1..] : "[" + lines + "]";
    }

    // The zone a bank orb starts at: before it the roll is made again, so quick zone-1 runs home don't farm them.
    static int EndlessBankFrom(string orb) => orb switch { "Orb of Annulment" => 5, "Exalted Orb" => 10, "Divine Orb" => 15, _ => 0 };

    void EndlessBankAdd(Player player, EndlessRun run)
    {
        int d = run.P.Depth;
        var got = new List<string>();
        for (int i = 0; i < EndlessBankRollsBase + d / EndlessBankRollsEvery; i++)
        {
            var c = RollCurrency(1 + d / 3);
            while (d < EndlessBankFrom(c.Name)) c = RollCurrency(1 + d / 3);
            lock (run.Bank) run.Bank.Add(c);
            got.Add($"{c.N} {c.Name}");
        }
        double chance = d % EndlessBossEvery == 0 ? 1 : Math.Min(EndlessUniqueChanceMax, EndlessUniqueChance + EndlessUniqueChancePerZone * d);
        if (Random.Shared.NextDouble() < chance
            && Game.DropsFor(player).UniqueDrop(Math.Min(AreaLevel(player) + ChaseUniqueLevels, 86), Random.Shared, out string name) is not null)
        {
            lock (run.Bank) run.BankUniques.Add(name);
            got.Add(name);
        }
        if (d >= EndlessBankChaseFrom && d % EndlessBankChaseEvery == 0)
        {
            // The boss chase table's items (Loot), straight into the bank.
            (string Base, string Name, int N, double W)[] chase =
            [
                ("Metadata/Items/Currency/CurrencyAddModToRare", "Exalted Orb", 1, 30), ("Metadata/Items/Currency/CurrencyModValues", "Divine Orb", 1, 20),
                ("Metadata/Items/Currency/CurrencyRemoveMod", "Orb of Annulment", 1, 25), ("Metadata/Items/DivinationCards/DivinationCardDeck", "Stacked Deck", 3, 25),
            ];
            for (int i = 0; i < d / EndlessBankChaseStep; i++)
            {
                var pick = WeightedPick(chase, c => c.W);
                lock (run.Bank) run.Bank.Add((pick.Base, pick.Name, pick.N));
                got.Add($"CHASE {pick.N} {pick.Name}");
            }
        }
        if (EndlessOnlyRoll(d) is { } only)   // Endless-only unique (13b)
        {
            lock (run.Bank) run.BankUniques.Add(only);
            got.Add("ENDLESS UNIQUE " + only);
        }
        _mod.Log($"endlessstrand {Name(player)}: endless bank +{string.Join(", ", got)} -> {EndlessBankLine(run)}");
    }

    // Pays the bank into the Endless Haul tab; a new one only when something doesn't fit (design: run after run into one tab). The tab list reaches the client on the next area
    // entry (0x21), so this runs before the trip home. Returns how many stacks/items went in.
    int EndlessCashOut(Player player, EndlessRun run)
    {
        List<(string Base, string Name, int N)> cur; List<string> uniq;
        lock (run.Bank) { cur = [.. run.Bank]; uniq = [.. run.BankUniques]; }
        if (cur.Count == 0 && uniq.Count == 0) return 0;
        var stash = Game.PersonalStashOf(player);
        var tabs = EndlessHaulTabs(stash);
        int made = 0;
        // How many of the stack did not fit: every haul tab in order, then a new one (kept only if it took something).
        int Put(Item item)
        {
            int left = item.StackSize;
            for (int i = 0; left > 0; i++)
            {
                bool fresh = i == tabs.Count;
                if (fresh) { tabs.Add(stash.AddTabs(7, 1, EndlessHaulTab, 0xd4, 0x8a, 0x1e)[0]); made++; }
                var st = stash.AddStacked(tabs[i], item with { StackSize = (ushort)left }, Game.ShapeOf, out _);
                if (st is { Any: true }) left = st.Left;
                else if (fresh) break;   // even an empty tab refuses it: no tab ever will
            }
            return left;
        }
        var items = ForgeCatalog(player);
        int placed = 0, lost = 0;
        foreach (var g in cur.GroupBy(c => c.Base))
        {
            int n = g.Sum(c => c.N);
            if (items?.Find(g.Key) is not { Supported: true } type || type.Id != g.Key) { lost += n; continue; }
            int max = Math.Max(1, (int)type.MaxStack);
            while (n > 0)
            {
                int chunk = Math.Min(max, n);
                int left = Put(ItemCatalog.Create(type) with { StackSize = (ushort)chunk });
                if (left < chunk) placed++;
                n -= chunk - left;
                if (left > 0) { lost += n; break; }
            }
        }
        foreach (var u in uniq)
        {
            if (Game.UniquesFor(player).Create(u, Random.Shared) is not { } item) { lost++; continue; }
            if (Put(item) == 0) placed++; else lost++;
        }
        if (lost > 0) throw new InvalidOperationException("Bank does not fit in the stash");
        _mod.Log($"endlessstrand {Name(player)}: endless cash-out into tab(s) {string.Join(", ", tabs.Select(stash.NameOf))} ({made} new): {cur.Sum(c => c.N)} currency, {uniq.Count} uniques, {placed} placed, {lost} not placed");
        return placed;
    }

    static List<int> EndlessHaulTabs(AccountStash stash) =>
        [.. Enumerable.Range(0, stash.Count).Where(t => stash.IsShownTab(t) && !stash.IsPublic(t) && stash.NameOf(t).StartsWith(EndlessHaulTab, StringComparison.Ordinal))];

    // The tab an item goes home to: the one its affinity is set on, else the first special tab that holds it; -1 = none.
    static int EndlessHomeTab(AccountStash stash, Item item, List<int> hauls)
    {
        bool Ok(int t) => t >= 0 && !stash.IsPublic(t) && !hauls.Contains(t) && stash.Holds(t, item);
        if (stash.FindAffinityTab(item, Game.ShapeOf) is int aff)
        {
            int d = stash.UniqueDestination(aff, item);
            if (Ok(d)) return d;
        }
        for (int t = 0; t < stash.Count; t++)
        {
            if (!stash.IsShownTab(t) || stash.IsPublic(t) || stash.TabType(t) is null or 0 or 1 or 7 or StashRules.Trade or StashRules.Map or StashRules.Folder) continue;
            int d = stash.UniqueDestination(t, item);
            if (Ok(d)) return d;
        }
        return -1;
    }

    int EndlessHaulCount(Player player)
    {
        var stash = Game.PersonalStashOf(player);
        return EndlessHaulTabs(stash).Sum(t => stash.Inventory(t).Items.Count);
    }

    // Collect Haul (design, Dec 9): every haul item goes stash to stash into its own tab; what has no tab or no room stays.
    async Task<string> EndlessCollectHaul(Player player)
    {
        var stash = Game.PersonalStashOf(player);
        var hauls = EndlessHaulTabs(stash);
        int moved = 0, kept = 0;
        foreach (int tab in hauls)
            foreach (var it in stash.Inventory(tab).Items.ToList())
            {
                int dest = EndlessHomeTab(stash, it.Item, hauls);
                if (dest < 0) { kept++; continue; }
                AccountStash.Stacking? transfer = null;
                Saves.Atomically(() =>
                {
                    if (stash.Take(tab, it.Id) is not { } took) return;
                    transfer = stash.AddStacked(dest, took.Item, Game.ShapeOf, out _);
                    if (transfer is not { Left: 0 }) throw new InvalidOperationException("Haul destination is full");
                });
                if (transfer is null) continue;
                moved++;
                await Game.SendTabChange(player, stash, tab, [it.Id], [], "0x00bf Endless haul: collected");
                await Game.SendTabChange(player, stash, dest, [.. transfer.Changed.Select(c => c.Id)], [.. transfer.Changed, .. transfer.Added], "0x00bf Endless haul: into its tab");
            }
        _mod.Log($"endlessstrand {Name(player)}: collect haul: {moved} moved, {kept} kept, from {hauls.Count} tab(s)");
        return moved == 0 ? (kept == 0 ? "Your Endless Haul is empty." : "Nothing in the haul has a tab to go to.")
            : kept == 0 ? $"Haul collected: {moved} stacks sent to their tabs." : $"Haul collected: {moved} stacks sent to their tabs, {kept} left in the haul.";
    }

    static string EndlessAscName(Player player)
    {
        try
        {
            if (player.Character.MainAscendancy.Selection is { } sel)
                foreach (var r in ClientTables.Table("Ascendancy"))
                    if (r.Text("Id") == sel.Id) return r.Text("Name") ?? sel.Id;
            return ClientTables.Table("Characters")[player.Character.ClassRow].Text("Name") ?? "?";
        }
        catch { return "?"; }
    }

    // Records board: the character's level and ascendancy, kept current on every hideout entry (and at a run's end).
    void EndlessRecordWho(Player player)
    {
        string name = CharacterKey(player);
        var now = (player.Pools.Level, EndlessAscName(player));
        lock (_endlessBest)
        {
            if (!_endlessBest.ContainsKey(name) || _endlessWho.TryGetValue(name, out var was) && was == now) return;
            _endlessWho[name] = now;
        }
        SaveEndless();
        _mod.Log($"endlessstrand {name}: records: level {now.Item1}, {now.Item2}");
        _ = PushState(player);
    }

    // Records board (client v17.4, hideout): every league character with an Endless run, best first.
    string EndlessRecordsJson()
    {
        lock (_endlessBest)
            return "[" + string.Join(",", _endlessBest.OrderByDescending(e => e.Value).ThenBy(e => e.Key).Take(30).Select(e =>
            {
                var w = _endlessWho.TryGetValue(e.Key, out var x) ? x : (0, "?");
                return $"{{\"n\":{J(e.Key.Split('#')[0])},\"z\":{e.Value},\"l\":{w.Item1},\"c\":{J(w.Item2)}}}";
            })) + "]";
    }

    int EndlessBestOf(string name) { lock (_endlessBest) return _endlessBest.GetValueOrDefault(name); }

    // HUD (client v17): mode 1 = the Start Endless button (hideout, no open Strand), 2 = in a run (title shows the zone).
    string EndlessStateJson(Player player)
    {
        int mode = 0, zone = 0, pick = 0;   // pick: rewards to take before the next zone (client v22's "Pick Reward")
        if (InEndless(player) && EndlessOf(player) is { } r) { mode = 2; zone = r.P.Depth + (r.Cleared ? 0 : 1); lock (r.P.Rogue) pick = r.P.Rogue.Offers; }
        else if (EndlessEnabled && Game.OwnHideout(player)) mode = 1;   // always shown: with a Strand open, the click says why it can't start
        return $"{{\"mode\":{mode},\"best\":{EndlessBestOf(CharacterKey(player))},\"zone\":{zone},\"pick\":{pick}{(mode == 1 ? $",\"records\":{EndlessRecordsJson()},\"me\":{J(Name(player))},\"cl\":{EndlessClaimsJson(player)}" : "")}}}";
    }

    void LoadEndless()
    {
        try
        {
            if (!File.Exists(EndlessPath)) return;
            foreach (var line in File.ReadAllLines(EndlessPath))
            {
                var f = line.Split('|');
                if (f.Length < 2 || !int.TryParse(f[1], out int best)) continue;
                _endlessBest[f[0]] = best;
                if (f.Length >= 4 && int.TryParse(f[2], out int lvl)) _endlessWho[f[0]] = (lvl, f[3]);
            }
        }
        catch (Exception e) { _mod.Log($"endlessstrand: endless records not read: {e.GetBaseException().Message}"); }
    }

    void SaveEndless()
    {
        try { lock (_endlessBest) WriteSnapshot(EndlessPath, _endlessBest.Select(e => _endlessWho.TryGetValue(e.Key, out var w) ? $"{e.Key}|{e.Value}|{w.Level}|{w.Asc}" : $"{e.Key}|{e.Value}")); }
        catch (Exception e) { _mod.Log($"endlessstrand: endless records not saved: {e.GetBaseException().Message}"); }
    }

    // .State: the live run survives a mod reload (same process only).
    void EndlessStateLines(List<string> lines)
    {
        lock (_endless)
            foreach (var (n, r) in _endless)
            {
                if (r.Over) continue;
                lines.Add($"endless|{n}|{r.P.Depth}|{r.P.Best}|{r.P.ClearedInstance}|{r.Area}|{r.Instance}|{(r.Cleared ? 1 : 0)}|{r.Boss}|{(r.Test ? 1 : 0)}");
                lines.Add($"endlessrogue|{n}|{RogueSave(r.P.Rogue)}");
                lock (r.Bank) lines.Add($"endlessbank|{n}|{string.Join(";", r.Bank.Select(c => $"{c.Base}:{c.Name}:{c.N}"))}|{string.Join(";", r.BankUniques)}");
            }
    }

    bool EndlessStateLine(string[] f)
    {
        if (f is ["endless", var n, var d, var b, var ci, var area, var inst, var cl, var boss, ..]
            && int.TryParse(d, out int depth) && int.TryParse(b, out int best) && ulong.TryParse(ci, out ulong cleared)
            && ulong.TryParse(inst, out ulong instance) && uint.TryParse(boss, out uint bossId))
        {
            var real = _saves.TryGetValue(n, out var s) ? s : new Progress();
            _endless[n] = new EndlessRun
            {
                P = NewRunProgress(real, depth, best, cleared), Area = area, Instance = instance, Cleared = cl == "1", Boss = bossId, Test = f.Length > 9 && f[9] == "1",
            };
            return true;
        }
        if (f is ["endlessbank", var bn, var bc, var bu] && _endless.TryGetValue(bn, out var br))
        {
            foreach (var e in bc.Split(';', StringSplitOptions.RemoveEmptyEntries))
                if (e.Split(':') is [var b0, var b1, var b2] && int.TryParse(b2, out int bnum)) br.Bank.Add((b0, b1, bnum));
            br.BankUniques.AddRange(bu.Split(';', StringSplitOptions.RemoveEmptyEntries));
            return true;
        }
        if (f.Length > 2 && f[0] == "endlessrogue" && _endless.TryGetValue(f[1], out var run))
        {
            run.P.Rogue.Tier = StrandTier(run.P.Depth + 1);
            RogueLoad(run.P.Rogue, f, 2);
            return true;
        }
        return false;
    }

    // The run's own Progress: its Depth, picks and clears; the character's collections (uniques, supports, act bosses, records) shared.
    static Progress NewRunProgress(Progress real, int depth = 0, int best = 0, ulong cleared = 0) => new()
    {
        Depth = depth, Best = best, ClearedInstance = cleared, Kit = true,
        Uniques = real.Uniques, Supports = real.Supports, Acts = real.Acts, Started = real.Started, LevelSeconds = real.LevelSeconds,
    };

    // Dev: what a real run would hold on reaching this zone, rolled fresh: one pick per cleared zone (random size), every 5th a
    // Pact pick (a new mechanic or the next tier), so the difficulty is honest.
    async Task EndlessTestLoad(Player player, EndlessRun run, int zone)
    {
        run.Test = true;
        run.P.Depth = zone - 1;
        string key = CharacterKey(player) + EndlessPactMark;
        lock (_pacts) _pacts.Remove(key);
        var r = run.P.Rogue;
        lock (r) { r.Picks.Clear(); r.Offers = 0; r.Tier = StrandTier(zone); }
        RogueRecompute(r);
        var rng = Random.Shared;
        var d = PactsOf(key);
        for (int z = 1; z < zone; z++)
        {
            var cands = z % PactEvery == 0 ? PactCandidates(key) : [];
            if (cands.Count > 0)
            {
                var (m, tier) = cands[rng.Next(cands.Count)];
                lock (d)
                {
                    var own = d.Pacts.FirstOrDefault(x => x.Mech == m.Name);
                    if (own is null) d.Pacts.Add(own = new Pact { Mech = m.Name });
                    own.Tier = tier; own.Lines = RollPactLines(m, tier, rng);
                }
                continue;
            }
            int size = rng.Next(1, 4);
            var pick = new RoguePick(RogueRoll(Boons, r, size, rng, [], true).Name, RogueRoll(Curses, r, size, rng, [], false).Name, size);
            lock (r) r.Picks.Add(pick);
            RogueRecompute(r);
        }
        await RoguePushStats(player);
        _ = PushState(player);
        string pacts; lock (d) pacts = d.Pacts.Count == 0 ? "none" : string.Join(", ", d.Pacts.Select(x => $"{x.Mech} {Roman(x.Tier)}"));
        _mod.Log($"endlessstrand {Name(player)}: endless TEST zone {zone}: {r.Picks.Count} picks, pacts [{pacts}], totals {RogueTotalsLine(r)}");
        await Say(player, $"Test jump to zone {zone}: {r.Picks.Count} random picks, Pacts: {pacts}. Doesn't count for records.", "Endless");
    }

    // Dev: /strand endless zone N, from the hideout or from inside a test run.
    async Task EndlessTest(Player player, int zone)
    {
        zone = Math.Clamp(zone, 1, 100);
        if (Game.OwnHideout(player)) { await EndlessStart(player, zone); return; }
        if (EndlessOf(player) is not { Over: false } run || !InEndlessZone(player)) { await Say(player, "Endless: type it in your hideout, or inside a test run.", "Endless"); return; }
        if (!run.Test && run.P.Depth > 0) { await Say(player, "Endless: this is a real run. Finish it first.", "Endless"); return; }
        if (run.Moving) return;
        await EndlessTestLoad(player, run, zone);
        lock (_endless) run.Cleared = true;
        run.P.ClearedInstance = player.InstanceNumber;
        await EndlessNext(player);
    }

    async Task EndlessStart(Player player, int testZone = 0)
    {
        if (!EndlessEnabled) return;
        string name = CharacterKey(player);
        if (!Game.OwnHideout(player)) { await Say(player, "Endless: start a run from your hideout.", "Endless"); return; }
        if (InEndless(player)) { await Say(player, "Endless: a run is already going.", "Endless"); return; }
        Run? open;
        lock (_runs) open = _runs.GetValueOrDefault(name);
        if (open is { Cleared: false })
        {
            // design (Dec 9): starting a run replaces the open Strand's portals, free; the next normal Strand opens the same Depth.
            lock (_runs) _runs.Remove(name);
            _mod.Log($"endlessstrand {name}: endless start closed the open Strand {Of(player).Depth + 1} (free, same Depth next time)");
        }
        if (MapDevice.OpenPortalsFromDevice is not { } openPortals) { _mod.Log("endlessstrand: endless start: no map device opener"); return; }
        var run = new EndlessRun { P = NewRunProgress(Of(player)), Moving = true, Area = testZone > 1 ? EndlessPick(EndlessFirst) : EndlessFirst };
        lock (_pacts) _pacts.Remove(name + EndlessPactMark);   // a fresh run: no Pacts
        lock (_endless) _endless[name] = run;
        if (testZone > 0) await EndlessTestLoad(player, run, testZone);   // dev jump
        int at = run.P.Depth + 1;
        MapDevice.OpenMap? map = null;
        if (EndlessArea(player, run.Area, at - 1) is { } area)
            map = await openPortals(player, area, StrandOpeningMods(player, EndlessRamp(StrandMods(area.Level), at - 1), at),
                new Dictionary<string, string> { ["endlessstrand.depth"] = at.ToString(), ["endlessstrand.endless"] = "1" }, 1);
        if (map is null)
        {
            lock (_endless) _endless.Remove(name);
            _mod.Log($"endlessstrand {name}: endless start: zone 1 did not open");
            await Say(player, "Endless: the first zone did not open.", "Endless", "Warning");
            return;
        }
        _mod.Log($"endlessstrand {name}: endless run started{(run.Test ? " (TEST)" : "")}: zone {at} {run.Area} level {map.Area.Level}, best {EndlessBestOf(name)}");
        _mod.Log($"endlessstrand {name}: endless start, the Strand's own: {EndlessStrandSnap(name)}");
        await Say(player, "Endless run started! Kill each zone's boss to go on. Portal Home pays the bank, death loses it.", "Endless", "Success");
        await EndlessEnter(player, run, map);
    }

    async Task EndlessEnter(Player player, EndlessRun run, MapDevice.OpenMap map)
    {
        await Task.Delay(400, _stopping);
        string who = map.Owner is { Length: > 0 } o ? o : Name(player);
        if (player.Closed || map.Left.Count == 0 || MapDevice.TakePortal(who, map.Left[0], map.Run) is not var (taken, _))
        {
            _mod.Log($"endlessstrand {Name(player)}: endless zone portal not taken");
            run.Moving = false;
            return;
        }
        run.Moving = true;
        run.Area = taken.Area.Id;
        await Game.ChangeArea(player, new PendingTransfer(taken.Area.Hash16, taken.Instance, taken.Instance == 0, AtSpawn: true)
        {
            TransitionType = InstanceTransfer.TransitionMapPortal,
            Map = MapDevice.Run.Of(who, taken),
            Done = r => { if (r.Ok) MapDevice.Entered(taken, r.Instance); else run.Moving = false; },
        }, $"Endless: zone {run.P.Depth + 1}");
    }

    async Task EndlessNext(Player player)
    {
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.PendingTransfer is not null
                || EndlessOf(player) is not { Over: false, Moving: false } run || run.Instance != player.InstanceNumber || !IsStrand(player)) return;
            if (!run.Cleared) await EndlessCheck(player, run, "next click");   // a clear the kill hooks missed (a reload, a minion's kill)
            if (!run.Cleared) { await Say(player, EndlessLeftLine(player, run), "Endless"); return; }
            if (await EndlessPickFirst(player, run)) return;
            lock (_endless) { if (run.Moving) return; run.Moving = true; }
            var p = run.P;
            string id = EndlessPick(run.Area);
            if (EndlessArea(player, id, p.Depth) is not { } area) { run.Moving = false; _mod.Log($"endlessstrand: endless area {id} unknown"); return; }
            var prev = MapDevice.OpenOf(Name(player));
            var mods = EndlessRamp(WithPacts(player, WithStacks(player, StrandMods(area.Level), p.Depth + 1), p.Depth + 1), p.Depth);   // danger ramp
            var map = MapDevice.Activate(Name(player), area, mods, 0, prev?.ReturnTo, prev?.Entrance, 0, null, 1,
                new Dictionary<string, string> { ["endlessstrand.depth"] = (p.Depth + 1).ToString(), ["endlessstrand.endless"] = "1" });
            _mod.Log($"endlessstrand {Name(player)}: endless next: zone {p.Depth + 1} {id} level {area.Level}");
            await EndlessEnter(player, run, map);
        }
        catch (Exception e)
        {
            if (EndlessOf(player) is { } r) r.Moving = false;
            _mod.Log($"endlessstrand: endless next failed: {e.GetBaseException().Message}");
        }
    }

    // HUD Portal Home / /strand endless stop: the run ends, home you go.
    async Task EndlessHome(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !InEndlessZone(player)
            || EndlessOf(player) is not { Over: false } run || run.Instance != player.InstanceNumber) return;
        lock (_endless) { if (run.Moving || run.Over) return; run.Moving = true; }
        try
        {
            lock (run.Bank)
            {
                int placed = Saves.Atomically(() => EndlessCashOut(player, run));
                run.Bank.Clear();
                run.BankUniques.Clear();
                if (placed > 0) lock (_endlessHomeNote) _endlessHomeNote[CharacterKey(player)] = "Check Your Stash For Your Endless Loot!";
            }
        }
        catch (Exception e)
        {
            lock (_endless) run.Moving = false;
            _mod.Log($"endlessstrand: could not bank haul: {e.Message}");
            await Say(player, "Your haul could not be stashed. Your bank is intact. Try again.");
            return;
        }
        await EndlessEnd(player, run, "went home");
        await Game.WarpToHideout(player, "Endless: home");
    }

    // Proof (13b): the Strand's own Depth, picks and Pacts, logged at a run's start and end: both lines must match.
    string EndlessStrandSnap(string name)
    {
        string pacts; lock (_pacts) pacts = _pacts.TryGetValue(name, out var d) ? string.Join(", ", d.Pacts.Select(x => $"{x.Mech} {Roman(x.Tier)}")) : "";
        return _saves.TryGetValue(name, out var s) ? $"depth {s.Depth}, best {s.Best}, {s.Rogue.Picks.Count} picks, pacts [{pacts}]" : $"no save, pacts [{pacts}]";
    }

    async Task EndlessEnd(Player player, EndlessRun run, string why)
    {
        lock (_endless) { if (run.Over) return; run.Over = true; run.OverAt = DateTime.UtcNow; }
        string name = CharacterKey(player);
        int zones = run.Test ? 0 : run.P.Depth, best, points = EndlessMilestonePoints(name);
        bool record;
        lock (_endlessBest) { record = zones > _endlessBest.GetValueOrDefault(name); best = Math.Max(_endlessBest.GetValueOrDefault(name), zones); _endlessBest[name] = best; }
        lock (_endlessBest) _endlessWho[name] = (player.Pools.Level, EndlessAscName(player));
        points = EndlessMilestonePoints(name) - points;
        if (points > 0)
        {
            _mod.Log($"endlessstrand {name}: endless milestone: +{points} tree point(s), {EndlessMilestonePoints(name)} from Endless");
            _ = Say(player, $"Endless milestone! +{points} prestige tree point{(points == 1 ? "" : "s")}, kept for good.", "Endless", "Success");
        }
        SaveEndless();   // every run: level and ascendancy stay current on the records board
        lock (_pacts) _pacts.Remove(name + EndlessPactMark);   // the run's Pacts end with it
        int lostCur, lostUni; lock (run.Bank) { lostCur = run.Bank.Sum(c => c.N); lostUni = run.BankUniques.Count; run.Bank.Clear(); run.BankUniques.Clear(); }
        if (lostCur + lostUni > 0) { _mod.Log($"endlessstrand {name}: endless bank lost ({why}): {lostCur} currency, {lostUni} uniques"); _ = Say(player, $"The bank is lost: {lostCur} currency and {lostUni} unique{(lostUni == 1 ? "" : "s")}.", "Endless", "Warning"); }
        _mod.Log($"endlessstrand {name}: endless run over ({why}{(run.Test ? $", TEST at zone {run.P.Depth + 1}" : "")}): {zones} zones cleared, best {best}{(record ? " (new best)" : "")}");
        _mod.Log($"endlessstrand {name}: endless end, the Strand's own: {EndlessStrandSnap(name)}");
        if (run.Test) { await Say(player, $"Test run over ({why}) at zone {run.P.Depth + 1}. Records untouched.", "Endless"); return; }
        await Say(player, $"Endless run over ({why}): {zones} zone{(zones == 1 ? "" : "s")} cleared.{(record ? " New best!" : $" Best: {best}.")}",
            "Endless", record ? "Success" : "Warning");
    }

    // What still blocks the way on: our boss (Ledge), else the map's own boss (its area's boss rows, e.g. the Strand's Kraityn +
    // Massier: one kill clears, as on the Strand; roaming uniques such as a Tormented spirit don't count). 0 = clear.
    // -1 = a map with no boss of its own (ours gets placed).
    int EndlessLeft(Player player, EndlessRun run)
    {
        var rows = run.Boss == 0 && Game.Packs.For(run.Area) is { } a ? a.Bosses.ToHashSet() : [];
        lock (player.Area.Monsters)
        {
            var all = Game.InstanceMonsters(player).ToList();
            if (run.Boss != 0) return all.Any(m => m.ObjectId == run.Boss && !m.Dead && m.Life > 0) ? 1 : 0;
            var bosses = all.Where(m => m.Variety is { } v && rows.Contains(v.Row)).ToList();
            if (bosses.Count == 0) return -1;
            return bosses.Any(m => m.Dead || m.Life <= 0) ? 0 : 1;
        }
    }

    string EndlessLeftLine(Player player, EndlessRun run)
    {
        int left = EndlessLeft(player, run);
        return left == 0 ? "Endless: the boss is down." : "Endless: kill the zone's boss to go on.";
    }

    async Task EndlessCheck(Player player, EndlessRun run, string why)
    {
        if (run.Over || run.Cleared || run.Moving || player.InstanceNumber != run.Instance) return;
        if (EndlessLeft(player, run) != 0) return;
        await EndlessClear(player, run, why);
    }

    async Task EndlessClear(Player player, EndlessRun run, string why)
    {
        var p = run.P;
        lock (_endless) { if (run.Cleared || run.Moving || run.Over || player.PlayerLife == 0) return; run.Cleared = true; }
        p.Depth++;
        p.Best = Math.Max(p.Best, p.Depth);
        p.ClearedInstance = player.InstanceNumber;
        _mod.Log($"endlessstrand {Name(player)}: endless zone {p.Depth} cleared ({why}{(run.Boss != 0 ? ", boss" : "")}), run depth {p.Depth}");
        if (p.Depth % EndlessBossEvery == 0) _ = BossRewards(player, p, newHeight: false);   // every 5th zone: the boss chests
        EndlessBankAdd(player, run);
        GrantPick(player, "endless zone");   // opened by the first Next/exit click: mid-fight the game closes the window at once (Dec 9)
        _ = PushState(player);
        if (KnownLece(player)) _ = Lece(player, "StrandCleared", $"{{\"depth\":{p.Depth},\"home\":true}}");   // HUD: Portal to Next / Portal Home
        await Say(player, EndlessIsMap(run.Area)
            ? $"Zone {p.Depth} cleared! {EndlessBankLine(run)}. Next (or /strand next) for zone {p.Depth + 1}."
            : $"Zone {p.Depth} cleared! {EndlessBankLine(run)}. The exit leads to zone {p.Depth + 1}.", "Endless", "Success");
    }

    // A waiting pick must be taken before moving on (design, Dec 9): every Next/exit click (re)opens the window; no skip
    // (an exit click arrives twice, the second skipped the pick). If the window cannot open at all, go on: the pick carries.
    readonly Dictionary<string, DateTime> _endlessPickAt = new(StringComparer.Ordinal);
    async Task<bool> EndlessPickFirst(Player player, EndlessRun run)
    {
        int waiting; lock (run.P.Rogue) waiting = run.P.Rogue.Offers;
        if (waiting <= 0) return false;
        OpenOffer? o; bool open, stale;
        lock (_offers)
        {
            open = _offers.TryGetValue(CharacterKey(player), out o) && o.Open;
            // The game can drop the window without telling us: a click 2 s later opens it again (an exit click arrives twice at once).
            stale = open && DateTime.UtcNow - _endlessPickAt.GetValueOrDefault(CharacterKey(player)) > TimeSpan.FromSeconds(2);
            if (!open || stale) _endlessPickAt[CharacterKey(player)] = DateTime.UtcNow;
        }
        if (stale) { await CloseRogueWindow(player, o!, "opened again"); open = false; }
        string? why = open ? null : await OpenRogueOffer(player);
        if (why is not null && why != "already open")
        {
            _mod.Log($"endlessstrand {Name(player)}: endless pick not opened ({why}): moving on, the pick carries to zone {run.P.Depth + 1}");
            return false;
        }
        _mod.Log($"endlessstrand {Name(player)}: endless pick before zone {run.P.Depth + 1}: {(open ? "window already open" : "window opened")}");
        if (KnownLece(player)) _ = Lece(player, "StrandCleared", $"{{\"depth\":{run.P.Depth},\"home\":true}}");   // the panel again for after the pick
        if (!open) await Say(player, "Take your pick, then Portal to Next (or the exit) to go on.", "Endless");
        return true;
    }

    async Task EndlessPlaceBoss(Player player, EndlessRun run)
    {
        try
        {
            if (await EndlessPlaceExile(player, run)) return;   // a Rogue Exile (Exiles)
            int level = AreaLevel(player);
            if (RouteSpots(player, EndlessBossAt) is not { } route) { _mod.Log("endlessstrand: endless boss: no walkable route, rares rule instead"); return; }
            var (w, _, _, spots) = route;
            int spot = spots[Random.Shared.Next(spots.Count)];
            string bossId = EndlessBosses[Random.Shared.Next(EndlessBosses.Length)];
            uint? made = await Program.WorldOf(player).SpawnMonsterAsync(bossId, spot % w, spot / w,
                new MonsterSpawnOptions(Level: (byte)level, Rarity: MonsterRarity.Unique,
                    ExtraMods: new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int> { [Stat.BaseActorScalePlusPct] = EarlyBossScale })),
                    ExtraStats: [(Stat.MonsterMinimapIcon, EarlyBossIcon)]));
            run.Boss = made ?? 0;
            _mod.Log($"endlessstrand {Name(player)}: endless boss {bossId} level {level} at ({spot % w}, {spot / w}): {(made is { } m ? $"object 0x{m:x}" : "not placed, rares rule instead")}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: endless boss failed: {e.GetBaseException().Message}"); }
    }

    async Task EndlessArrived(Player player, EndlessRun run, bool boss)
    {
        try
        {
            ulong here = run.Instance;
            if (ExileZone(player) || !EndlessIsMap(run.Area)) await EndlessPlaceBoss(player, run);   // a Ledge zone: our boss at the end
            await Task.Delay(EndlessCheckMs, _stopping);
            if (player.Closed || run.Over || player.InstanceNumber != here) return;
            if (run.Boss == 0 && EndlessLeft(player, run) < 0) await EndlessPlaceBoss(player, run);   // a map with no boss of its own (or the spawn failed): ours
            int left = EndlessLeft(player, run);
            _mod.Log($"endlessstrand {Name(player)}: endless zone {run.P.Depth + 1} {run.Area}: {(run.Boss != 0 ? "our boss alive" : $"{left} map boss(es)")}");
            await EndlessCheck(player, run, "entry");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: endless arrival failed: {e.GetBaseException().Message}"); }
    }

    void HookZones(string id)
    {
        LoadEndless();

        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (Game.OwnHideout(player))
            {
                EndlessRecordWho(player);
                string? note; lock (_endlessHomeNote) { _endlessHomeNote.Remove(CharacterKey(player), out note); }
                if (note is not null) _ = Task.Run(async () =>
                {
                    await Task.Delay(3000, _stopping);   // after the HUD's handshake on arrival
                    if (player.Closed) return;
                    if (KnownLece(player)) await Lece(player, "EndlessBanner", $"{{\"text\":{J(note)},\"seconds\":5}}");   // client v17.2: big 5 s banner
                    else await (player.Commands?.Reply(note) ?? Task.CompletedTask);
                    _mod.Log($"endlessstrand {Name(player)}: endless loot banner sent");
                });
            }
            if (EndlessOf(player) is not { } run) return;
            if (run.Over) { if (Game.OwnHideout(player)) lock (_endless) _endless.Remove(CharacterKey(player)); return; }
            if (!IsStrand(player)) { await EndlessEnd(player, run, "left the run"); if (Game.OwnHideout(player)) lock (_endless) _endless.Remove(CharacterKey(player)); return; }
            bool fresh = player.InstanceNumber != run.Instance;
            run.Moving = false;
            _ = EndlessNoStartPortal(player);
            if (!fresh) { _ = PushState(player); return; }   // back in the same zone (a login)
            run.Instance = player.InstanceNumber;
            run.Cleared = false;
            run.PickAsked = false;
            run.Boss = 0;
            run.Area = Game.MapRunOf(player)?.Area.Id ?? run.Area;
            int zone = run.P.Depth + 1;
            bool boss = zone % EndlessBossEvery == 0;
            _mod.Log($"endlessstrand {Name(player)}: endless zone {zone} entered: {run.Area} level {AreaLevel(player)} in {player.InstanceNumber}{(boss ? ", boss zone" : "")}");
            await Say(player, $"Endless zone {zone}: {EndlessTitle(run.Area)} (level {AreaLevel(player)}). Kill the boss at the end to go on.{(boss ? " Boss chests on this one." : "")} Best run: {EndlessBestOf(CharacterKey(player))} zones.", "Endless");
            _ = PushState(player);
            _ = EndlessArrived(player, run, boss);
        });

        // A rare, unique or the boss died (any killer): is the zone clear?
        GameEvents.Drops.Add(id, drops =>
        {
            var player = drops.Player;
            if (drops.Monster.Rarity is not MonsterRarity.Unique && !IsOurExile(player, drops.Monster)) return;   // or our Boss Rare (Exiles)
            if (EndlessOf(player) is not { Over: false, Cleared: false } run || !IsStrand(player)) return;
            _ = Task.Run(async () =>
            {
                await Task.Delay(500, _stopping);
                try { await EndlessCheck(player, run, $"{drops.Monster.Name} died"); }
                catch (Exception e) { _mod.Log($"endlessstrand: endless check failed: {e.GetBaseException().Message}"); }
            });
        });

        // A Ledge zone's exit: closed until the zone is clear, then it leads to the next Endless zone. A portal home passes (and ends the run).
        GameEvents.TravelRefusal.Add(id, (player, t) =>
        {
            if (t.Map is null && HideoutCatalog.ByArea(t.Area) is not null && InEndlessZone(player) && EndlessOf(player) is { Over: false } home)
            {
                EndlessCashOut(player, home);   // the haul line is said on arrival
                return null;   // home: the run ends on arrival
            }
            if (t.Map is not null || HideoutCatalog.ByArea(t.Area) is not null || !InEndlessZone(player)) return null;
            if (EndlessOf(player) is not { Over: false } run) return null;
            if (!run.Cleared) return EndlessLeftLine(player, run);
            int waiting; lock (run.P.Rogue) waiting = run.P.Rogue.Offers;
            _ = EndlessNext(player);
            return waiting > 0 ? "Endless: take your pick first." : $"Endless: on to zone {run.P.Depth + 1}.";
        });

        // Not PlayerLeaving: the old zone's leaving fires after the next zone's arrival (Dec 9, ended a live run). Arriving anywhere
        // that is not an Endless zone (PlayerEntered above) ends the run; death ends it at once.

        GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            if (EndlessOf(ctx.Player) is { Over: false } run) await EndlessEnd(ctx.Player, run, "died");
        });

        // Monsters: below 68 the campaign act's packs for the zone level (as the Strand); from 68 a Ledge zone (no packs in the
        // data) draws a linear map's packs. The Strand keeps the Loop's rule; a map zone from 68 keeps its own packs.
        // Core asks twice for an area the data leaves empty: cached per area and seed.
        GameEvents.InstancePacks.Add(id, (player, area) =>
        {
            if (area.AreaId == StrandMap || !InEndlessZone(player)) return area;
            string key = $"{area.AreaId}|{player.Seed}";
            lock (_endlessPacks) if (_endlessPacks.TryGetValue(key, out var done)) return done;
            int level = Game.MapRunOf(player)?.Area.Level ?? area.AreaLevel;
            var result = area;
            string from = "own";
            if (level < 68)
            {
                var acts = Acts();
                int i = Array.FindIndex(acts, a => level <= a.Top);
                if (i >= 0 && acts[i].Packs.Count > 0) { result = area with { Scattered = acts[i].Packs, Pool = [], MapRarity = false }; from = $"act {i + 1}"; }
            }
            else if (area.Scattered.Count == 0 && area.Pool.Count == 0)
            {
                string src = EndlessMapPackSources[Random.Shared.Next(EndlessMapPackSources.Length)];
                if (Game.Packs.For(src) is { } m) { result = area with { Scattered = m.Scattered, Pool = m.Pool, MapRarity = true }; from = src; }
            }
            lock (_endlessPacks) { if (_endlessPacks.Count > 200) _endlessPacks.Clear(); _endlessPacks[key] = result; }
            _mod.Log($"endlessstrand {Name(player)}: endless packs for {area.AreaId} level {level}: {from} ({result.Scattered.Count} scattered, {result.Pool.Count} pool)");
            return result;
        });
    }

    // Dec 13 (design): an Endless zone has no portal home at its start: only your own portal or the cleared card (Portal Home).
    // Core's SpawnMapReturnPortal places one on entry (modules' hooks run before mods'); close it, as a replaced portal closes.
    async Task EndlessNoStartPortal(Player player)
    {
        try
        {
            // Core has already spawned the entry portal. Never wait for a player-created replacement.
            if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea || !InEndlessZone(player) || player.ReturnPortal is not { } rp || player.ReturnPortalTo != 0 || (rp.X, rp.Y) != player.Layout.Near(player.Layout.Anchor)) return;
            player.ReturnPortal = null;
            player.ReturnPortalTo = 0;
            await Program.PlayerOf(player).Send(InstanceMapDevice.Portals(0, [new InstanceMapDevice.Portal(rp.Id, 0)]), $"0x008f Endless: close the start portal 0x{rp.Id:x}");
            Game.RemoveAfterDelay(player, rp.Id, 0.5, $"remove the Endless start portal 0x{rp.Id:x}");
            _mod.Log($"endlessstrand {Name(player)}: endless start portal 0x{rp.Id:x} closed");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: endless start portal not closed: {e.GetBaseException().Message}"); }
    }
}
