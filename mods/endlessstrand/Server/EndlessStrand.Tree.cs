using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Prestige tree (replaces Navali's old reward window). Each prestige rank gives points (2 per rank, +1 at ranks 5 and 10);
// Navali's reward window shows up to 8 buyable nodes as rare jewels (tooltip = the node, borrowed Mods.dat rows), an Orb
// of Regret (free respec) and, when eligible, a Prophecy (= Retire: then talk to her again within 2 minutes, 9b's path).
// Click a jewel = buy 1 rank; the window reopens while something is left to click. Spent points are never stored:
// earned - spent. Save: ModSaves/endlessstrand.tree.txt, `name|node:rank,...`.
public sealed partial class EndlessStrandMod
{
    static readonly bool TreeEnabled = true;
    const bool TreeNodesInWindow = false;   // design, Dec 8: nodes are bought on the tracker (client v14); Navali = Retire + Respec only
    // ---- tuning
    const int TreePointsPerRank = 2, TreeCapstoneNeeds = 10, TreeWindowNodes = 8, TreeReopenMs = 350;
    static readonly int[] TreeBonusRanks = [5, 10];   // +1 point each
    const string RegretBase = "Metadata/Items/Currency/CurrencyPassiveRefund";
    const string RetireBase = "Metadata/Items/Currency/CurrencyItemisedProphecy";
    const string RetirePick = "Retire";

    // A node: id, shown name, branch (0 Current, 1 Fate, 2 Hoard; -1 root, 3 capstone), max ranks, cost per rank,
    // per-rank value, toast text ({0} = total), tooltip row (HASH16, borrowed: render-checked against stat-descriptions.txt)
    // and the value printed on it.
    sealed record TreeNode(string Id, string Name, int Branch, int Max, int Cost, int Per, string Text, ushort Row, int RowValue);

    // Tooltip rows (all one stat, checked Dec 8; 20857 and 32755 print value/10: divide_by_ten_1dp_if_required): 56819 "x% increased Experience gain", 35463 "x% increased maximum Life",
    // 43754 "+x to Monster Level of Area" (Depth look-alike), 54661 "Lanes of Blight Encounters have x% chance for an
    // additional Reward Chest" (extra choice look-alike), 20857 "x% chance to drop an additional Divination Card which rewards
    // Currency", 60547 "Lose no Experience when you die because a Linked target died" (keep-on-death look-alike), 23702
    // Headhunter's "gain its Modifiers for 60 seconds" (value 60000 ms), 32755 "x% chance to drop an additional Exalted Orb",
    // 3698 "x% increased Quantity of Items found", 21386 "x% increased Unique Items found in Area", 38580 "Final Boss drops an
    // additional Currency Item", 5718 "Final Boss drops an additional Unique Item".
    static readonly TreeNode[] TreeNodes =
    [
        new("strandborn", "Strandborn", -1, 1, 0, 5, "+{0}% experience", 56819, 5),
        new("vigor", "Vigor", 0, 5, 1, 5, "+{0}% maximum life", 35463, 5),
        new("wisdom", "Wisdom of the Tide", 0, 5, 1, 8, "+{0}% experience", 56819, 8),
        new("headstart", "Head Start", 0, 3, 1, 3, "new lives start at Depth {0}", 43754, 3),
        new("steady", "Steady Footing", 0, 2, 1, 1, "failed runs cost {0} less Depth", 43754, -1),
        new("keeneye", "Keen Eye", 1, 1, 2, 1, "pick window: {0} extra choice (4, not 3)", 54661, 100),
        new("charmed", "Charmed", 1, 2, 1, 10, "+{0}% chance of a currency choice", 20857, 100),
        new("stubborn", "Stubborn Fate", 1, 2, 1, 1, "keep your {0} biggest pick(s) when you die", 60547, 1),
        new("lodestar", "Lodestar", 1, 1, 2, 1, "+{0} stolen champion affix (4, not 3)", 23702, 60000),
        new("glint", "Glint", 2, 3, 1, 2, "+{0}% boss chase drop chance", 32755, 20),
        new("tidal", "Tidal Hoard", 2, 3, 1, 5, "+{0}% boss item quantity", 3698, 5),
        new("collector", "Collector", 2, 2, 1, 10, "+{0}% milestone unique chance", 21386, 10),
        new("prospector", "Prospector", 2, 2, 1, 1, "+{0} boss currency drop(s)", 38580, 1),
        new("deepcurrent", "Deep Current", 3, 1, 3, 1, "every 10th Depth: chase rolls twice", 5718, 1),
    ];

    sealed class TreeOffer { public bool Open; public Dictionary<uint, string> Items = []; public DateTime OpenedAt; }
    readonly Dictionary<string, Dictionary<string, int>> _tree = new(StringComparer.Ordinal);
    readonly Dictionary<string, TreeOffer> _treeOffers = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _treeDevPoints = new(StringComparer.Ordinal);   // /strand tree points n (memory only)
    string _treeSavePath = "";
    readonly HashSet<(ulong, string)> _treeProof = [];   // one proof line per instance and value

    // Max life/mana/ES are cached pools: core rebuilds them on area entry and aura changes, not on a stats push. Same
    // three calls as core's aura path (ReceivedAuras): pools, movement speed, ES maximum. Used by Tree and RoguePushStats.
    void RebuildPools(Player player)
    {
        try
        {
            player.Pools = Game.BuildPoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: pools rebuild failed: {e.GetBaseException().Message}"); }
    }

    // Pushes the stats and logs max life before/after (Vigor buys, respec).
    async Task TreeLifeCheck(Player player, string why)
    {
        uint before = player.PlayerMaxLife;
        RebuildPools(player);
        // "Build" (not "Sources"): only the build step rebuilds the pools, so max life changes at once instead of on the next area.
        try
        {
            await Game.SendCharacterStats(player, PlayerStatChange.Build);
        }
        catch (Exception e) { _mod.Log($"endlessstrand: tree stats push failed: {e.GetBaseException().Message}"); }
        await Task.Delay(1000, _stopping);
        _mod.Log($"endlessstrand {Name(player)}: tree life check ({why}): vigor +{TreeValue(CharacterKey(player), "vigor")}%, max life {before} -> {player.PlayerMaxLife}");
    }

    // ---- save
    void LoadTree()
    {
        _treeSavePath = Path.Combine(SaveDir(), "endlessstrand.tree.txt");
        if (!File.Exists(_treeSavePath)) return;
        foreach (var line in File.ReadAllLines(_treeSavePath))
        {
            var f = line.Split('|');
            if (f.Length < 2) continue;
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in f[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split(':');
                if (p.Length == 2 && int.TryParse(p[1], out int r) && TreeNodes.FirstOrDefault(n => n.Id == p[0]) is { } node) ranks[p[0]] = Math.Clamp(r, 0, node.Max);
            }
            _tree[f[0]] = ranks;
        }
    }

    void SaveTree()
    {
        lock (_tree)
            WriteSnapshot(_treeSavePath, _tree.Select(e => $"{e.Key}|{string.Join(",", e.Value.Where(kv => kv.Value > 0).Select(kv => $"{kv.Key}:{kv.Value}"))}"));
    }

    // Rank of a node for a character (the root is owned from prestige rank 1). Used by Prestige, Loot, Rogue.
    int TreeRank(string name, string node)
    {
        if (!TreeEnabled) return 0;
        if (node == "strandborn")
        {
            PrestigeRec? rec;
            lock (_prestigeSaves) _prestigeSaves.TryGetValue(name, out rec);
            return rec is { Rank: > 0 } ? 1 : 0;
        }
        lock (_tree) return _tree.TryGetValue(name, out var t) ? t.GetValueOrDefault(node) : 0;
    }

    int TreeValue(string name, string node) => TreeRank(name, node) * TreeNodes.First(n => n.Id == node).Per;

    static int TreePointsFor(int rank) => TreePointsPerRank * rank + TreeBonusRanks.Count(r => rank >= r);

    int TreeSpent(string name)
    {
        lock (_tree) return _tree.TryGetValue(name, out var t) ? t.Sum(kv => kv.Value * (TreeNodes.FirstOrDefault(n => n.Id == kv.Key)?.Cost ?? 0)) : 0;
    }

    int TreeEarned(string name)
    {
        PrestigeRec? rec;
        lock (_prestigeSaves) _prestigeSaves.TryGetValue(name, out rec);
        int dev;
        lock (_treeDevPoints) dev = _treeDevPoints.GetValueOrDefault(name);
        return TreePointsFor(rec?.Rank ?? 0) + EndlessMilestonePoints(name) + dev;   // Endless milestones (13b)
    }

    int TreeLeft(string name) => TreeEarned(name) - TreeSpent(name);

    // Null when the node can take another rank now.
    string? TreeBuyError(string name, TreeNode n)
    {
        if (n.Branch < 0) return "owned with rank 1";
        int have = TreeRank(name, n.Id);
        if (have >= n.Max) return "maxed";
        if (TreeRank(name, "strandborn") == 0 && EndlessMilestonePoints(name) == 0) return "reach prestige rank 1 or Endless zone 10";   // Endless points spend at rank 0 (13b)
        if (n.Branch == 3)
        {
            if (TreeSpent(name) < TreeCapstoneNeeds) return $"needs {TreeCapstoneNeeds} points spent";
        }
        else
        {
            var branch = TreeNodes.Where(x => x.Branch == n.Branch).ToList();
            int i = branch.IndexOf(n);
            if (i > 0 && TreeRank(name, branch[i - 1].Id) == 0) return $"needs {branch[i - 1].Name}";
        }
        if (TreeLeft(name) < n.Cost) return "not enough points";
        return null;
    }

    // Buyable nodes in window order: capstone first, then the branches interleaved by depth so every branch shows.
    List<TreeNode> TreeBuyable(string name)
    {
        var list = new List<TreeNode>();
        foreach (var cap in TreeNodes.Where(n => n.Branch == 3)) if (TreeBuyError(name, cap) is null) list.Add(cap);
        var branches = Enumerable.Range(0, 3).Select(b => TreeNodes.Where(n => n.Branch == b).ToList()).ToList();
        for (int depth = 0; depth < branches.Max(b => b.Count); depth++)
            foreach (var b in branches)
                if (depth < b.Count && TreeBuyError(name, b[depth]) is null) list.Add(b[depth]);
        return list.Take(TreeWindowNodes).ToList();
    }

    string TreeSummary(string name)
    {
        var owned = TreeNodes.Where(n => TreeRank(name, n.Id) > 0).Select(n => $"{n.Name} {TreeRank(name, n.Id)}/{n.Max}").ToList();
        return owned.Count == 0 ? "no nodes yet" : string.Join(", ", owned);
    }

    // Tracker lines (gold, the stolen-mod colour "s": no client change): one per branch with what the tree gives.
    static readonly Dictionary<string, string> TreeShort = new()
    {
        ["strandborn"] = "+{0}% XP", ["vigor"] = "+{0}% life", ["wisdom"] = "+{0}% XP", ["headstart"] = "start Depth {0}",
        ["steady"] = "lost run -{0}", ["keeneye"] = "4 jewels", ["charmed"] = "currency choice +{0}%", ["stubborn"] = "death keeps {0} pick(s)",
        ["lodestar"] = "+{0} steal", ["glint"] = "chase +{0}%", ["tidal"] = "boss qty +{0}%", ["collector"] = "milestone unique +{0}%",
        ["prospector"] = "+{0} currency roll(s)", ["deepcurrent"] = "double chase every 10th",
    };
    static readonly string[] TreeBranchNames = ["Current", "Fate", "Hoard"];

    List<string> TreeTrackerLines(string name)
    {
        var lines = new List<string>();
        for (int b = -1; b <= 2; b++)
        {
            var parts = TreeNodes.Where(n => (n.Branch == b || b == 2 && n.Branch == 3 || b == 0 && n.Branch == -1) && b != -1 && TreeRank(name, n.Id) > 0)
                .Select(n => $"{n.Name} {string.Format(TreeShort[n.Id], TreeValue(name, n.Id))}").ToList();
            if (parts.Count > 0) lines.Add($"{TreeBranchNames[b]}: {string.Join(", ", parts)}");
        }
        return lines;
    }

    // The tracker's own folded Prestige section (client v13, StrandState "prestige"): one line per owned node.
    string TreePrestigeJson(string name) => "[" + string.Join(",", TreeNodes.Where(n => TreeRank(name, n.Id) > 0)
        .Select(n => J(n.Max > 1 ? $"{n.Name} {TreeRank(name, n.Id)}/{n.Max}: {string.Format(TreeShort[n.Id], TreeValue(name, n.Id))}"
            : $"{n.Name}: {string.Format(TreeShort[n.Id], TreeValue(name, n.Id))}"))) + "]";

    string TreeApplied(string name) => string.Join(", ", TreeNodes.Where(n => TreeRank(name, n.Id) > 0)
        .Select(n => $"{n.Id} {TreeRank(name, n.Id)} ({TreeFmt(n.Text, TreeValue(name, n.Id))})"));

    // ---- hooks (HookTree runs before HookLoop: the Steady Footing snapshot is taken before the Loop's lost-run check)
    void HookTree(string id)
    {
        LoadTree();

        GameEvents.PlayerEntered.Add(id, async player =>
        {
            string name = CharacterKey(player);
            if (TreeRank(name, "strandborn") > 0 || TreeSpent(name) > 0) _mod.Log($"endlessstrand {name}: tree applied: {TreeApplied(name)}; points left {TreeLeft(name)}; max life {player.PlayerMaxLife}");
            // Steady Footing: the Loop takes LostCost Depth when an uncleared Strand ran out of portals (on hideout entry).
            int steady = TreeValue(name, "steady");
            if (steady <= 0 || !Game.OwnHideout(player)) return;
            Run? run;
            lock (_runs) run = _runs.GetValueOrDefault(name);
            if (run is not { Cleared: false } || run.Entries < MapDevice.PortalCount) return;
            int before = Of(player).Depth;
            _ = SteadyFooting(player, run, before, steady);
        });

        // Vigor: max life comes from the pools, which are built from PoolSources (PlayerStatSources never reaches them:
        // +25% there left max life at 62, Dec 8).
        GameEvents.PoolSources.Add(id, (player, sources, attributes) =>
        {
            int life = TreeValue(CharacterKey(player), "vigor");
            if (life == 0) return;
            uint s = Stat.Of("maximum_life_+%");
            int had = sources.GetValueOrDefault(s);
            sources[s] = had + life;
            lock (_treeProof) if (_treeProof.Add((player.InstanceNumber, "life" + life)))
                _mod.Log($"endlessstrand {Name(player)}: tree pool sources in {player.InstanceNumber}: stat {s} (maximum_life_+%) {had} -> {had + life}");
        });

        GameEvents.Experience.Add(id, gain =>
        {
            string name = CharacterKey(gain.Player);
            int xp = TreeValue(name, "strandborn") + TreeValue(name, "wisdom");
            if (xp == 0) return;
            uint before = gain.Experience;
            gain.Experience = (uint)Math.Clamp(gain.Experience * (1 + xp / 100.0), 0, uint.MaxValue);
            lock (_treeProof) if (_treeProof.Add((gain.Player.InstanceNumber, "xp" + xp)))
                _mod.Log($"endlessstrand {name}: tree xp in {gain.Player.InstanceNumber}: +{xp}%, {before} -> {gain.Experience}");
        });

        foreach (ushort op in new[] { InstanceNpcs.BuyId, InstanceNpcs.CtrlBuyId })
        {
            ushort code = op;
            GameEvents.Packet(code).Add(id, async (player, bytes) =>
            {
                TreeOffer? o;
                lock (_treeOffers) _treeOffers.TryGetValue(CharacterKey(player), out o);
                if (o is not { Open: true }) return false;
                uint item = code == InstanceNpcs.BuyId ? InstanceNpcs.ReadBuy(bytes).ItemId
                    : InstanceNpcs.ReadCtrlBuy(bytes).ItemId;
                if (!o.Items.TryGetValue(item, out string? what)) return false;
                try { await TreeClick(player, o, what); }
                catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: tree click failed: {e.GetBaseException().Message}"); }
                return true;
            });
        }

        GameEvents.RewardClosing.Add(id, async player =>
        {
            TreeOffer? o;
            lock (_treeOffers) _treeOffers.TryGetValue(CharacterKey(player), out o);
            if (o is not { Open: true }) return false;
            await CloseTreeWindow(player, o, "closed");
            return true;
        });
    }

    async Task SteadyFooting(Player player, Run run, int before, int steady)
    {
        string name = CharacterKey(player);
        try
        {
            for (int i = 0; i < 60; i++)   // the Loop's check runs in the same entry; wait for it (up to 15 s)
            {
                await Task.Delay(250, _stopping);
                if (player.Closed) return;
                bool gone;
                lock (_runs) gone = !_runs.TryGetValue(name, out var now) || !ReferenceEquals(now, run);
                if (!gone) continue;
                var p = Of(player);
                int lost = before - p.Depth;
                if (lost <= 0) return;
                int back = Math.Min(steady, lost);
                p.Depth += back;
                Save();
                _ = PushState(player);
                _mod.Log($"endlessstrand {name}: tree steady footing: lost run gave back {back} Depth (lost {lost - back}, depth now {p.Depth})");
                await Say(player, $"Steady Footing: {back} Depth back (now {p.Depth}).", "Prestige tree");
                return;
            }
        }
        catch (Exception e) { _mod.Log($"endlessstrand {name}: tree steady footing failed: {e.GetBaseException().Message}"); }
    }

    // ---- Navali's window (called from PrestigeTalk when no retirement is waiting for its second talk)
    async Task TreeTalk(Player player, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        string? why = PrestigeEligible(player, rec);
        int need = PrestigeLevelFor(rec.Rank + 1);
        _mod.Log($"endlessstrand {name}: prestige talk: rank {rec.Rank}, next at level {need} (level {player.Pools.Level}), {(why is null ? "eligible" : "not eligible")}, tree points left {TreeLeft(name)}");
        if (!await OpenTreeWindow(player, rec))
        {
            await EndPrestigeTalk(player);
            await Say(player, $"Prestige rank {rec.Rank}. Rank {rec.Rank + 1} at level {need}. {why ?? ""} Tree: {TreeSummary(name)}, points left {TreeLeft(name)}.{PrestigeLives(rec)}", "Prestige");
        }
    }

    // False when there is nothing to click (no buyable node, nothing to refund, not eligible to retire).
    async Task<bool> OpenTreeWindow(Player player, PrestigeRec rec)
    {
        string name = CharacterKey(player);
        if (player.NpcRewardOffer is not null) return false;
        lock (_offers) if (_offers.TryGetValue(name, out var ro) && ro.Open) return false;
        if (Game.ItemsFor(player) is not ItemCatalog items) return false;
        var jewel = ChoiceBases.Select(b => items.Find(b)).FirstOrDefault(t => t is { Supported: true });
        var o = new TreeOffer();
        var built = new List<(uint, Item)>();
        var shown = new List<string>();
        if (TreeNodesInWindow && jewel is not null)
            foreach (var n in TreeBuyable(name))
            {
                IReadOnlyList<uint> words = [];
                try
                {
                    if (Game.RollsFor(player) is ItemRolls rolls) words = rolls.RareName(jewel, Random.Shared);
                }
                catch { }
                var it = ItemCatalog.Create(jewel) with { Rarity = ItemRarity.Rare, Identified = true, Mods = [new ItemMod(ModSection.Explicit, n.Row, [n.RowValue])], NameWords = words };
                uint cid = Interlocked.Increment(ref _choiceIds);
                o.Items[cid] = n.Id;
                built.Add((cid, it));
                shown.Add($"{n.Name} {TreeRank(name, n.Id)}/{n.Max}");
            }
        if (TreeSpent(name) > 0 && items.Find(RegretBase) is { Supported: true } regret)
        {
            uint cid = Interlocked.Increment(ref _choiceIds);
            o.Items[cid] = "regret";
            built.Add((cid, ItemCatalog.Create(regret)));
            shown.Add("Orb of Regret = respec");
        }
        if (PrestigeEligible(player, rec) is null)
        {
            if (items.Find(RetireBase) is { Supported: true } prophecy)
            {
                uint cid = Interlocked.Increment(ref _choiceIds);
                o.Items[cid] = RetirePick;
                built.Add((cid, ItemCatalog.Create(prophecy)));
                shown.Add("Prophecy = retire");
            }
            else _mod.Log($"endlessstrand {name}: tree: {RetireBase} not supported, no Retire item");
        }
        if (built.Count == 0) return false;
        player.InNpcTalk = false;   // her dialogue gives way to the window
        o.Open = true;
        o.OpenedAt = DateTime.UtcNow;
        lock (_treeOffers) _treeOffers[name] = o;
        var ip = Program.PlayerOf(player);
        await ip.Send(InstanceInventories.AddInventory(0x600, NpcShops.Tab, NpcShops.Manager, QuestRewardCatalog.Arrange(built, items)), $"0x00c0 Endless Strand tree: {built.Count} items");
        await ip.Send(InstanceNpcs.OpenQuestReward(0x600, PickOfferRow), "0x0087 Endless Strand tree window");
        _mod.Log($"endlessstrand {name}: tree window rank {rec.Rank}, points left {TreeLeft(name)}: {string.Join(" | ", shown)}");
        _ = Say(player, $"Points left {TreeLeft(name)}. In order: {string.Join(", ", shown)}.", "Prestige tree");
        return true;
    }

    async Task CloseTreeWindow(Player player, TreeOffer o, string why)
    {
        o.Open = false;
        var ip = Program.PlayerOf(player);
        await ip.Send(InstanceItems.InventoryChange(0x600, 1, [.. o.Items.Keys], [], NpcShops.Manager), $"0x00bf Endless Strand tree: items removed ({why})");
        player.InNpcTalk = false;
        Program.WorldOf(player).NpcEndTalk();
        await ip.Send(InstanceNpcs.Talk(0), "0x0084 Endless Strand tree: dialogue ended");
    }

    async Task TreeClick(Player player, TreeOffer o, string what)
    {
        string name = CharacterKey(player);
        var rec = PrestigeRecOf(name);
        await CloseTreeWindow(player, o, what);
        if (what == RetirePick)
        {
            if (PrestigeEligible(player, rec) is { } why) { await Say(player, $"Prestige: {why}", "Prestige"); return; }
            var po = OfferOf(name);
            po.Picked = RetirePick; po.Value = 0; po.Rank = rec.Rank; po.PickedAt = DateTime.UtcNow;
            _mod.Log($"endlessstrand {name}: prestige pick rank {rec.Rank + 1}: {RetirePick} (tree)");
            await Say(player, $"Retire to rank {rec.Rank + 1}: talk to Navali again within 2 minutes. Your gear goes to a new stash tab, this life resets to level 1.", "Prestige");
            return;
        }
        if (what == "regret")
        {
            int had = TreeSpent(name);
            lock (_tree) _tree.Remove(name);
            SaveTree();
            _ = PushState(player);
            _mod.Log($"endlessstrand {name}: tree reset (respec): {had} points back, points left {TreeLeft(name)}");
            await Say(player, $"Tree reset: {had} points back ({TreeLeft(name)} to spend).", "Prestige tree");
            _ = TreeLifeCheck(player, "respec");
        }
        else await TreeBuy(player, what, "window");
        // Reopen while something is left to click.
        await Task.Delay(TreeReopenMs, _stopping);
        if (player.Closed || player.LeavingArea || !Game.OwnHideout(player)) return;
        await OpenTreeWindow(player, rec);
    }

    // One rank of a node (tracker button or the old window). Rechecked here: a click can arrive after the state changed.
    readonly object _treeBuyLock = new();
    async Task<bool> TreeBuy(Player player, string id, string from)
    {
        string name = CharacterKey(player);
        var n = TreeNodes.FirstOrDefault(x => x.Id == id);
        if (n is null) { _mod.Log($"endlessstrand {name}: tree buy '{id}' from {from}: unknown node"); return false; }
        string? why;
        lock (_treeBuyLock)
        {
            why = TreeBuyError(name, n);
            if (why is null)
                lock (_tree)
                {
                    if (!_tree.TryGetValue(name, out var t)) _tree[name] = t = new(StringComparer.Ordinal);
                    t[n.Id] = t.GetValueOrDefault(n.Id) + 1;
                }
        }
        if (why is not null)
        {
            _mod.Log($"endlessstrand {name}: tree buy {n.Id} from {from} refused: {why}");
            _ = PushState(player);
            await Say(player, $"{n.Name}: {why}.", "Prestige tree");
            return false;
        }
        SaveTree();
        _ = PushState(player);
        int r = TreeRank(name, n.Id);
        _mod.Log($"endlessstrand {name}: tree buy {n.Id} {r}/{n.Max} ({from}), points left {TreeLeft(name)} ({TreeFmt(n.Text, TreeValue(name, n.Id))})");
        await Say(player, $"{n.Name} {r}/{n.Max}: {TreeFmt(n.Text, TreeValue(name, n.Id))}. Points left {TreeLeft(name)}.", "Prestige tree");
        if (n.Id == "vigor") _ = TreeLifeCheck(player, "vigor buy");
        return true;
    }

    // Tracker (client v14) TreeBuyRequest {"id":"vigor"}: not awaited by the packet hook (it shares the player's queue).
    async Task TreeBuyFromTracker(Player player, string json)
    {
        try
        {
            string id = "";
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (prop.Name.Equals("id", StringComparison.OrdinalIgnoreCase)) id = prop.Value.GetString() ?? "";
            await TreeBuy(player, id, "tracker");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {Name(player)}: tree tracker buy failed: {e.GetBaseException().Message}"); }
    }

    // StrandState "tree" (client v14): points left, owned nodes and the ones buyable now, in tree order.
    string TreeStateJson(string name, Player? player = null)
    {
        var rows = new List<string>();
        foreach (var n in TreeNodes)
        {
            // v15 (Prestige window): every node, with its state. now/next = the effect at this rank / the next one;
            // why = what still blocks it (locked or not enough points), empty when it can be bought or is maxed.
            int r = TreeRank(name, n.Id);
            string? err = n.Branch >= 0 && r < n.Max ? TreeBuyError(name, n) : null;
            bool buy = n.Branch >= 0 && r < n.Max && err is null;
            string now = r > 0 ? TreeFmt(n.Text, TreeValue(name, n.Id)) : "";
            string next = r < n.Max ? TreeFmt(n.Text, (r + 1) * n.Per) : "";
            string why = n.Branch < 0 && r == 0 ? "reach prestige rank 1" : err ?? "";
            string label = n.Max > 1 ? $"{n.Name} {r}/{n.Max}" : n.Name;   // v14.1 fields kept (t, e, owned) for an old client
            rows.Add($"{{\"id\":{J(n.Id)},\"n\":{J(n.Name)},\"b\":{n.Branch},\"r\":{r},\"m\":{n.Max},\"cost\":{n.Cost},\"now\":{J(now)},\"next\":{J(next)},\"why\":{J(why)},"
                + $"\"buy\":{(buy ? "true" : "false")},\"owned\":{(r > 0 ? "true" : "false")},\"t\":{J(label)},\"e\":{J(now.Length > 0 ? now : next)}}}");
        }
        PrestigeRec? rec;
        lock (_prestigeSaves) _prestigeSaves.TryGetValue(name, out rec);
        // v38 window: spent, level, the level the next prestige needs, why retiring is blocked, past prestiges.
        int rank = rec?.Rank ?? 0;
        string elig = player is null ? "" : PrestigeEligible(player, rec ?? new PrestigeRec()) ?? "";
        var hist = new List<string>();
        foreach (var l in rec?.Lives ?? [])
        {
            var f = l.Split(':');
            if (f.Length < 2 || !int.TryParse(f[0], out int hr)) continue;
            int.TryParse(f[1], out int hd);
            var secs = Enumerable.Range(0, RecordLevels.Length).Select(i => f.Length > 2 + i && long.TryParse(f[2 + i], out long v) ? v : 0L);
            hist.Add($"{{\"r\":{hr},\"d\":{hd},\"s\":[{string.Join(",", secs)}]}}");
        }
        return $"{{\"points\":{TreeLeft(name)},\"earned\":{TreeEarned(name)},\"rank\":{rank},\"needs\":{TreeCapstoneNeeds},\"spent\":{TreeSpent(name)},"
            + $"\"lvl\":{player?.Pools.Level ?? 0},\"need\":{PrestigeLevelFor(rank + 1)},\"elig\":{J(elig)},\"hist\":[{string.Join(",", hist)}],\"nodes\":[{string.Join(",", rows)}]}}";
    }

    // v38.3: node text with plurals fixed: "pick(s)" -> "pick"/"picks", "your 1 biggest" -> "your biggest".
    static string TreeFmt(string text, object v)
    {
        bool one = Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) == 1;
        string t = string.Format(text, v);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"(\w+)\(s\)", m => one ? m.Groups[1].Value : m.Groups[1].Value + "s");
        return one ? t.Replace("your 1 ", "your ") : t;
    }

    // v38: Prestige window buttons, PrestigeRequest {"a":"respec"|"retire"}. Rechecked here (hideout, alive, level);
    // Navali keeps her own Respec/Retire path. Not awaited by the packet hook (it shares the player's queue).
    readonly HashSet<string> _retiring = new(StringComparer.Ordinal);
    async Task PrestigeFromTracker(Player player, string json)
    {
        string name = CharacterKey(player);
        try
        {
            string a = "";
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (prop.Name.Equals("a", StringComparison.OrdinalIgnoreCase)) a = prop.Value.GetString() ?? "";
            if (!Game.OwnHideout(player)) { _mod.Log($"endlessstrand {name}: prestige {a} from window refused: not in hideout"); await Say(player, "Only in your hideout.", "Prestige"); return; }
            if (a == "respec")
            {
                int had = TreeSpent(name);
                if (had == 0) { _ = PushState(player); return; }
                lock (_tree) _tree.Remove(name);
                SaveTree();
                _ = PushState(player);
                _mod.Log($"endlessstrand {name}: tree reset (respec, window): {had} points back, points left {TreeLeft(name)}");
                await Say(player, $"Tree reset: {had} points back ({TreeLeft(name)} to spend).", "Prestige tree");
                _ = TreeLifeCheck(player, "respec");
            }
            else if (a == "retire")
            {
                var rec = PrestigeRecOf(name);
                if (PrestigeEligible(player, rec) is { } why)
                {
                    _mod.Log($"endlessstrand {name}: prestige retire from window refused: {why}");
                    _ = PushState(player);
                    await Say(player, $"Prestige: {why}", "Prestige");
                    return;
                }
                lock (_retiring) if (!_retiring.Add(name)) return;
                try
                {
                    var po = OfferOf(name);
                    po.Picked = RetirePick; po.Value = 0; po.Rank = rec.Rank; po.PickedAt = DateTime.UtcNow;
                    _mod.Log($"endlessstrand {name}: prestige pick rank {rec.Rank + 1}: {RetirePick} (window)");
                    await PrestigeRetire(player, po, rec);
                }
                finally { lock (_retiring) _retiring.Remove(name); }
            }
            else _mod.Log($"endlessstrand {name}: prestige window: unknown action '{a}'");
        }
        catch (Exception e) { _mod.Log($"endlessstrand {name}: prestige window request failed: {e.GetBaseException().Message}"); }
    }

    // /strand tree [points n | reset] (dev: points are memory only, never saved)
    async Task TreeDev(Player player, string[] args)
    {
        string name = CharacterKey(player);
        if (args is ["points", var v, ..] && int.TryParse(v, out int pts))
        {
            lock (_treeDevPoints) _treeDevPoints[name] = Math.Max(0, pts);
            _ = PushState(player);
            _mod.Log($"endlessstrand {name}: /strand tree points {pts} (dev), points left {TreeLeft(name)}");
        }
        else if (args is ["reset", ..])
        {
            lock (_tree) _tree.Remove(name);
            SaveTree();
            await RoguePushStats(player);
            _ = PushState(player);
            _mod.Log($"endlessstrand {name}: /strand tree reset (dev)");
        }
        string status = $"earned {TreeEarned(name)}, spent {TreeSpent(name)}, left {TreeLeft(name)}; {TreeSummary(name)}";
        _mod.Log($"endlessstrand {name}: tree status: {status}");
        await Say(player, $"Tree (dev): {status}.", "Prestige tree");
    }
}
