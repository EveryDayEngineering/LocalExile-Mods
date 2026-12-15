using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: divination cards and the Forge's Focus (v0.2).
// Cards: a Strand opens as map tier 0, and core rolls map cards only above tier 0 (ItemDrops.Roll), so Strands dropped none and the
// Diviner boon did nothing. Every kill in a Strand (normal, picked map or Endless zone) rolls cards here on core's formula:
// drop_card_chance_pct x the monster's no-rarity share x the drop's quantity x (1 + Diviner % + Focus %), drawn from the area's own
// map pool at the Strand's Tier (core's ItemDrops.Card: area cards unlocked at that tier + the generic cards).
// Focus (design, Dec 12): the Forge offers 3 random map card pools (reroll for Fuel). A Focus swaps the area pool in normal Strands
// for that map's, plus more card chance, for 5 Strands (a Strand counts on its first entry). Death in a Focused Strand costs 1 of
// them. Repeat renews the same map for 5 more when it runs out, paid from the stash. Endless runs keep their own pool, never tick.
// A retire wipes it with the rest of the Forge. Pools: cardpools.json (from LocalExile's world.db, PoEDB / PoE Wiki data).
public sealed partial class EndlessStrandMod
{
    // ---- Tuning (chosen Dec 12, first guesses) ----
    static readonly bool CardsEnabled = true, FocusEnabled = true;
    const int FocusStrands = 5;        // design
    const int FocusCost = 40;          // Fuel per Focus and per Repeat renewal
    const int FocusRerollCost = 5;     // Fuel for 3 new maps
    const int FocusCardPct = 50;       // increased card chance while Focused
    const double CardMagic = 3.5, CardRare = 3.0, CardUnique = 5.9;   // core's no-rarity share per monster rarity

    sealed record FocusCard(string N, int T, int S, string K, string R, int X, string A = "", string F = "", string E = "", string Rc = "");   // A art sheet .dds, Rc its rectangle "x0,y0,x1,y1", F flavour, E reward extras
    sealed record FocusPool(string M, FocusCard[] C);
    sealed record FocusData(string Map, int Left, ulong ActiveIn, bool Repeat, string[] Offers, ulong Seen, string? Receipt);
    FocusPool[] _pools = [];
    readonly Dictionary<(string? Account, string? League, Guid? Character), FocusData> _focus = [];
    static readonly FocusData UnavailableFocus = new("", 0, 0, false, [], 0, null);
    static readonly string FocusStamp = ProcessStamp();

    void LoadPools()
    {
        string? path = new[] { Path.Combine(_mod.Folder, "cardpools.json"), Path.Combine(_mod.Folder, "..", "cardpools.json") }.FirstOrDefault(File.Exists);
        if (path is null) { _mod.Log("endlessstrand: cardpools.json missing: Focus offers off"); return; }
        static string Opt(System.Text.Json.JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.GetString() ?? "" : "";
        var list = new List<FocusPool>();
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            foreach (var m in doc.RootElement.GetProperty("maps").EnumerateArray())
            {
                var cards = new List<FocusCard>();
                foreach (var c in m.GetProperty("c").EnumerateArray())
                    cards.Add(new FocusCard(c.GetProperty("n").GetString() ?? "", c.GetProperty("t").GetInt32(), c.GetProperty("s").GetInt32(),
                        c.GetProperty("k").GetString() ?? "", c.GetProperty("r").GetString() ?? "", c.GetProperty("x").GetInt32(), Opt(c, "a"), Opt(c, "f"), Opt(c, "e"), Opt(c, "rc")));
                if (cards.Count > 0) list.Add(new FocusPool(m.GetProperty("m").GetString() ?? "", [.. cards]));
            }
        _pools = [.. list];
        _mod.Log($"endlessstrand: card pools loaded: {_pools.Length} maps, {_pools.Sum(p => p.C.Length)} cards");
    }

    FocusData DecodeFocus(string? value, string? receipt)
    {
        if (value is null) return new("", 0, 0, false, [], 0, receipt);
        var f = value.Split('|');
        if (f.Length is not (5 or 7) || !int.TryParse(f[1], out int left) || left is < 0 or > FocusStrands
            || f[3] is not ("0" or "1") || f[0].Length > 0 && PoolOf(f[0]) is null)
            throw new InvalidDataException("Invalid Focus save");
        ulong active = 0, seen = 0;
        if (f.Length == 7 && f[6] == FocusStamp)
        {
            ulong.TryParse(f[2], out active);
            ulong.TryParse(f[5], out seen);
        }
        var offers = f[4].Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (offers.Length != 3 || offers.Distinct().Count() != 3 || offers.Any(m => m == f[0] || PoolOf(m) is null)) offers = [];
        return new(f[0], left, active, f[3] == "1", offers, seen, receipt);
    }

    FocusData FocusOf(Player player)
    {
        var key = (player.Character.Account, player.Character.League, player.Character.Id);
        lock (_focus) if (_focus.TryGetValue(key, out var cached)) return cached;
        return Saves.Atomically(() =>
        {
            lock (_focus) if (_focus.TryGetValue(key, out var ready)) return ready;
            FocusData loaded;
            try
            {
                string? receipt = Receipt(player, "focus");
                string? value = ReadSlot(player, "focus", receipt);
                if (value is null)
                {
                    string path = Path.Combine(Path.GetDirectoryName(_savePath)!, "endlessstrand.focus.txt");
                    string prefix = CharacterKey(player) + "|";
                    try { value = File.ReadLines(path).SingleOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..]; }
                    catch (FileNotFoundException) { }
                }
                loaded = DecodeFocus(value, receipt);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                // Keep the HUD and ordinary card drops working without spending or overwriting unreadable state.
                _mod.Log($"endlessstrand {Name(player)}: Focus unavailable until reload: {e.Message}");
                loaded = UnavailableFocus;
            }
            lock (_focus) return _focus[key] = loaded;
        });
    }

    // Only publish a paid change after its stash debit and save have succeeded.
    FocusData SaveFocus(Player player, FocusData next)
    {
        var key = (player.Character.Account, player.Character.League, player.Character.Id);
        string value = $"{next.Map}|{next.Left}|{next.ActiveIn}|{(next.Repeat ? 1 : 0)}|{string.Join(";", next.Offers)}|{next.Seen}|{FocusStamp}";
        string receipt = CommitSlot(player, "focus", next.Receipt, value);
        Saves.Db.OnRollback(() => { lock (_focus) _focus.Remove(key); });
        lock (_focus) return _focus[key] = next with { Receipt = receipt };
    }

    void FocusWipe(Player player) => Saves.Atomically(() =>
        SaveFocus(player, new("", 0, 0, false, [], 0, Receipt(player, "focus"))));

    int FocusNextTier(Player player) => StrandTier(Of(player).Depth + 1);
    FocusPool? PoolOf(string map) => _pools.FirstOrDefault(p => p.M == map);
    bool FocusAvailable(string map, int tier) => PoolOf(map)?.C.Any(c => c.T <= tier) == true;
    string[] FocusRollOffers(string map, int tier) =>
        [.. _pools.Where(p => p.M != map && p.C.Any(c => c.T <= tier)).Select(p => p.M).OrderBy(_ => Random.Shared.Next()).Take(3)];

    bool FocusHere(Player player, out string map)
    {
        map = "";
        if (!FocusEnabled || _pools.Length == 0 || !IsStrand(player) || InEndless(player)) return false;
        var f = FocusOf(player);
        if (f.Map.Length == 0 || f.ActiveIn == 0 || f.ActiveIn != player.InstanceNumber) return false;
        map = f.Map;
        return true;
    }

    // A click names the displayed revision. A delayed second click cannot buy a different map in the same slot.
    async Task<string> FocusAct(Player player, string[] action)
    {
        if (!FocusEnabled || _pools.Length == 0) return "Focus is off.";
        var changes = new List<TabDiff>();
        string result = CommitFocusAction(player, action, changes);
        if (changes.Count > 0) await SendForgeChanges(player, changes, action[0]);
        return result;
    }

    string CommitFocusAction(Player player, string[] action, List<TabDiff> changes) =>
        Saves.Atomically(() =>
        {
            var f = FocusOf(player);
            if (f.Receipt is null || action[^1] != f.Receipt) return "Focus changed. Pick again.";
            if (action is ["focusrepeat", "0" or "1", _])
            {
                SaveFocus(player, f with { Repeat = action[1] == "1" });
                return action[1] == "1" ? $"Repeat on. Renewing costs {FocusCost} Fuel." : "Repeat off.";
            }
            int tier = FocusNextTier(player);
            int cost;
            if (action is ["focus", "0" or "1" or "2", _])
            {
                int i = action[1][0] - '0';
                if (i >= f.Offers.Length || !FocusAvailable(f.Offers[i], tier)) return "That map is unavailable.";
                f = f with { Map = f.Offers[i], Left = FocusStrands, ActiveIn = 0 };
                cost = FocusCost;
            }
            else if (action is ["focusroll", _]) cost = FocusRerollCost;
            else return "Unknown Focus action.";
            var offers = FocusRollOffers(f.Map, tier);
            if (offers.Length != 3) return "No Focus offers available.";
            if (!TakeMaterials(player, ScanStash(player), [(s => s.Key == "fuel", cost)], changes))
                return $"Needs {cost} Fuel in your stash.";
            SaveFocus(player, f with { Offers = offers });
            return action[0] == "focus" ? $"Focus on {f.Map} for your next {FocusStrands} Strands." : "Three new maps.";
        });

    // ---- Window data (Forge window, client v36: the Focus tab) ----
    string FocusJson(Player player, int fuel)
    {
        if (!FocusEnabled || _pools.Length == 0) return "null";
        var f = FocusOf(player);
        if (ReferenceEquals(f, UnavailableFocus)) return "null";
        int tier = FocusNextTier(player);
        if (f.Receipt is null || f.Offers.Length != 3 || f.Offers.Any(o => !FocusAvailable(o, tier)))
        {
            f = Saves.Atomically(() =>
            {
                var current = FocusOf(player);
                if (current.Receipt is not null && current.Offers.Length == 3 && current.Offers.All(o => FocusAvailable(o, tier))) return current;
                return SaveFocus(player, current with { Offers = FocusRollOffers(current.Map, tier) });
            });
        }
        static string Card(FocusCard c) => c.R.Length == 0 ? $"{c.N} ({c.S})" : $"{c.N} ({c.S}): {(c.X > 1 ? $"{c.X}x " : "")}{c.R}";
        string Cards(FocusPool p) => FocusCardsJson(p, tier);
        string Lines(FocusPool p, out string count)
        {
            var open = p.C.Where(c => c.T <= tier).ToList();
            var later = p.C.Where(c => c.T > tier).ToList();
            count = $"{open.Count} card{(open.Count == 1 ? "" : "s")} at your Tier" + (later.Count > 0 ? $", {later.Count} more from Tier {later.Min(c => c.T)}" : "");
            return string.Join("\u0001", open.Take(2).Select(Card));
        }
        var offers = new List<string>();
        string map = f.Map;
        int left = f.Left;
        bool rep = f.Repeat, here = FocusHere(player, out _);
        var list = f.Offers;
        foreach (var o in list)
        {
            if (PoolOf(o) is not { } p) continue;
            var two = Lines(p, out string count).Split('\u0001');
            offers.Add($"{{\"m\":{J(o)},\"a\":{J(two.ElementAtOrDefault(0) ?? "")},\"b\":{J(two.ElementAtOrDefault(1) ?? "")},\"k\":{J(count)},\"on\":{(fuel >= FocusCost ? "true" : "false")},\"c\":{Cards(p)}}}");
        }
        string a = "", b = "", k = "", cur = "[]";
        if (map.Length > 0 && PoolOf(map) is { } mp) { cur = Cards(mp); var two = Lines(mp, out k).Split('\u0001'); a = two.ElementAtOrDefault(0) ?? ""; b = two.ElementAtOrDefault(1) ?? ""; }
        return $"{{\"rev\":{J(f.Receipt!)},\"m\":{J(map)},\"l\":{left},\"rep\":{(rep ? "true" : "false")},\"here\":{(here ? "true" : "false")},\"a\":{J(a)},\"b\":{J(b)},\"k\":{J(k)},"
            + $"\"cost\":{FocusCost},\"rc\":{FocusRerollCost},\"pct\":{FocusCardPct},\"n\":{FocusStrands},\"tier\":{tier},\"roll\":{(fuel >= FocusRerollCost ? "true" : "false")},\"c\":{cur},\"o\":[{string.Join(",", offers)}]}}";
    }

    // Up to 5 cards of a pool for the client (the ones you can find at this Tier first).
    string FocusCardsJson(FocusPool p, int tier) => "[" + string.Join(",", p.C.Where(c => c.T <= tier).Concat(p.C.Where(c => c.T > tier)).Take(5).Select(c =>
        $"{{\"n\":{J(c.N)},\"s\":{c.S},\"r\":{J(c.R)},\"k\":{J(c.K)},\"x\":{c.X},\"a\":{J(c.A)},\"f\":{J(c.F)},\"e\":{J(c.E)},\"rc\":{J(c.Rc)},\"t\":{c.T},\"lock\":{(c.T > tier ? "true" : "false")}}}")) + "]";

    // Lece.PushState: the HUD counter above the flasks (client v36.2); null with no Focus.
    string FocusHudJson(Player player)
    {
        if (!FocusEnabled || _pools.Length == 0 || InEndless(player)) return "null";
        var f = FocusOf(player);
        if (f.Map.Length == 0) return "null";
        bool here = IsStrand(player) && !InEndless(player) && f.ActiveIn == player.InstanceNumber;
        return $"{{\"m\":{J(f.Map)},\"l\":{f.Left},\"rep\":{(f.Repeat ? "true" : "false")},\"here\":{(here ? "true" : "false")},\"pct\":{FocusCardPct},\"n\":{FocusStrands},\"c\":{(PoolOf(f.Map) is { } hp ? FocusCardsJson(hp, FocusNextTier(player)) : "[]")}}}";
    }

    // Forge.ForgeTrackerLines: the Focus in the tracker's LOOT group.
    List<(string T, string C)> FocusTrackerLines(Player player)
    {
        var lines = new List<(string T, string C)>();
        if (!FocusEnabled || _pools.Length == 0) return lines;
        var f = FocusOf(player);
        if (f.Map.Length == 0) return lines;
        bool here = IsStrand(player) && f.ActiveIn == player.InstanceNumber;
        lines.Add((here ? $"Focus: {f.Map} cards (+{FocusCardPct}% cards), {f.Left} more Strand{(f.Left == 1 ? "" : "s")}"
                        : f.Left > 0 ? $"Focus: {f.Map}, {f.Left} Strand{(f.Left == 1 ? "" : "s")} left" : f.Repeat ? $"Focus: {f.Map}, renews next Strand ({FocusCost} Fuel)" : $"Focus: {f.Map}, used up", "m"));
        return lines;
    }

    static FocusData EnterFocus(FocusData f, ulong instance, Func<bool> pay)
    {
        if (ReferenceEquals(f, UnavailableFocus) || instance == 0 || f.Seen == instance) return f;
        if (f.Map.Length == 0 || f.Left == 0 && !(f.Repeat && pay()))
            return f with { Seen = instance, ActiveIn = 0, Map = "", Left = 0 };
        return f with { Seen = instance, ActiveIn = instance, Left = (f.Left == 0 ? FocusStrands : f.Left) - 1 };
    }

    void HookFocus(string id)
    {
        if (!CardsEnabled && !FocusEnabled) return;
        LoadPools();
        if (FocusEnabled && _pools.Length > 0) GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (!IsStrand(player) || InEndless(player) || InPinnacle(player) || InClearedStrand(player)) return;
            var changes = new List<TabDiff>();
            await _forgeGate.WaitAsync(_stopping);
            FocusData before, after;
            try
            {
                before = FocusOf(player);
                after = Saves.Atomically(() =>
                {
                    var next = EnterFocus(before, player.InstanceNumber, () =>
                        TakeMaterials(player, ScanStash(player), [(s => s.Key == "fuel", FocusCost)], changes));
                    return next == before ? before : SaveFocus(player, next);
                });
            }
            finally { _forgeGate.Release(); }
            if (after == before || before.Map.Length == 0) return;
            if (after.Map.Length == 0)
                await Say(player, $"Focus on {before.Map} ended." + (before.Repeat ? $" Repeat needs {FocusCost} Fuel." : ""), "Strand Forge", "Warning");
            if (changes.Count > 0)
            {
                await SendForgeChanges(player, changes, "focus repeat");
                await Say(player, $"Focus on {after.Map} renewed for {FocusCost} Fuel.", "Strand Forge");
            }
            await PushState(player);
        });

        if (FocusEnabled) GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            var player = ctx.Player;
            if (InPinnacle(player) || !FocusHere(player, out string map)) return;
            var f = FocusOf(player);
            if (f.Left <= 0) return;
            Saves.Atomically(() => SaveFocus(player, f with { Left = f.Left - 1 }));
            await Say(player, $"Death cost your {map} Focus a Strand. {f.Left - 1} left after this one.", "Strand Forge", "Warning");
            await PushState(player);
        });

        if (CardsEnabled) GameEvents.Drops.Add(id, drops =>
        {
            var player = drops.Player;
            if (!IsStrand(player) || InPinnacle(player)) return;
            var m = drops.Monster;
            bool focus = FocusHere(player, out string fmap);
            string? area = focus ? fmap : Game.MapRunOf(player)?.Area.Id;
            if (string.IsNullOrEmpty(area)) return;
            var r = Of(player).Rogue;
            int tier; lock (r) tier = Math.Max(1, r.Tier);
            double rar = m.Rarity switch { MonsterRarity.Magic => CardMagic, MonsterRarity.Rare => CardRare, MonsterRarity.Unique => CardUnique, _ => 1.0 };
            double inc = 1 + (RogueTotal(player, "div_cards") + (focus ? FocusCardPct : 0)) / 100.0;
            double expected = Math.Clamp(SystemSettings.Default.Get("drop_card_chance_pct"), 0, 100) / 100.0 * rar * Math.Max(0, drops.Quantity) * Math.Max(0, inc);
            int count = (int)Math.Floor(expected) + (Random.Shared.NextDouble() < expected - Math.Floor(expected) ? 1 : 0);
            for (int i = 0; i < count; i++)
            {
                if (Game.DropsFor(player).Card(Random.Shared, m.Level, area, tier) is not { } d) continue;
                drops.Made.Add(d.Item);
                _mod.Log($"endlessstrand {Name(player)}: card {d.Type.Name} from {(focus ? "focus " : "")}{area} T{tier} ({m.Name}@{m.Level} {m.Rarity}, chance {expected * 100:0.###}%)");
            }
        });
    }
}
