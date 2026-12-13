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
    sealed class FocusData { public string Map = ""; public int Left; public ulong ActiveIn; public bool Repeat; public List<string> Offers = []; }

    FocusPool[] _pools = [];
    readonly Dictionary<string, FocusData> _focus = new(StringComparer.Ordinal);
    readonly HashSet<ulong> _focusEntered = [];
    string _focusSavePath = "";

    FocusData FocusOf(string name) { lock (_focus) return _focus.TryGetValue(name, out var f) ? f : _focus[name] = new FocusData(); }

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

    // ---- Save: name|map|left|activeIn|repeat|offer;offer;offer (a missing file = no Focus: v0.1 saves load fine) ----
    void LoadFocus()
    {
        _focusSavePath = Path.Combine(SaveDir(), "endlessstrand.focus.txt");
        if (!File.Exists(_focusSavePath)) return;
        foreach (var line in File.ReadAllLines(_focusSavePath))
        {
            var f = line.Split('|');
            if (f.Length < 6) continue;
            var d = new FocusData { Map = f[1], Repeat = f[4] == "1" };
            int.TryParse(f[2], out d.Left);
            ulong.TryParse(f[3], out d.ActiveIn);
            d.Offers = [.. f[5].Split(';', StringSplitOptions.RemoveEmptyEntries)];
            lock (_focus) _focus[f[0]] = d;
        }
    }
    void SaveFocus()
    {
        if (_focusSavePath.Length == 0) return;
        lock (_focus)
            WriteSnapshot(_focusSavePath, _focus.Select(e =>
            {
                var d = e.Value;
                lock (d) return $"{e.Key}|{d.Map}|{d.Left}|{d.ActiveIn}|{(d.Repeat ? 1 : 0)}|{string.Join(";", d.Offers)}";
            }));
    }
    // Forge.ForgeWipe (retire): the Focus goes with the rest of the Forge.
    void FocusWipe(string name)
    {
        lock (_focus) _focus.Remove(name);
        SaveFocus();
    }

    int FocusNextTier(Player player) => StrandTier(Of(player).Depth + 1);
    FocusPool? PoolOf(string map) => _pools.FirstOrDefault(p => p.M == map);

    // Three maps with at least one card unlocked at the next Strand's Tier, never the one you're Focused on.
    void FocusRollOffers(Player player, FocusData f)
    {
        int tier = FocusNextTier(player);
        var pick = _pools.Where(p => p.M != f.Map && p.C.Any(c => c.T <= tier)).Select(p => p.M).OrderBy(_ => Random.Shared.Next()).Take(3).ToList();
        lock (f) f.Offers = pick;
    }

    bool FocusHere(Player player, out string map)
    {
        map = "";
        if (!FocusEnabled || InEndless(player)) return false;
        var f = FocusOf(CharacterKey(player));
        lock (f) { if (f.Map.Length == 0 || f.ActiveIn != player.InstanceNumber) return false; map = f.Map; }
        return true;
    }

    // ---- Forge actions (ForgeAct, inside the Forge gate): focus:<0..2>, focusroll, focusrepeat:<0|1> ----
    async Task<string> FocusAct(Player player, string kind, string arg)
    {
        if (!FocusEnabled || _pools.Length == 0) return "Focus is off.";
        string name = CharacterKey(player);
        var f = FocusOf(name);
        if (kind == "focusrepeat")
        {
            lock (f) f.Repeat = arg == "1";
            SaveFocus();
            return f.Repeat ? $"Repeat on: when your Focus runs out it renews for {FocusStrands} more Strands, {FocusCost} Fuel from your stash."
                            : "Repeat off: your Focus ends when its Strands run out.";
        }
        int cost = kind == "focusroll" ? FocusRerollCost : FocusCost;
        string map = "";
        if (kind == "focus")
        {
            lock (f) map = int.TryParse(arg, out int i) && i >= 0 && i < f.Offers.Count ? f.Offers[i] : "";
            if (map.Length == 0 || PoolOf(map) is null) return "That map is gone. Pick again.";
        }
        else if (kind != "focusroll") return "unknown action";
        var scan = ScanStash(player);
        int fuel = Have(scan, "fuel");
        if (fuel < cost) return $"Needs {cost} Fuel (your stash has {fuel}).";
        if (!await StashTake(player, scan, [(s => s.Key == "fuel", cost)], kind)) return "The stash changed, try again.";
        string had;
        lock (f) had = f.Map;
        if (kind == "focus")
        {
            lock (f) { f.Map = map; f.Left = FocusStrands; f.ActiveIn = 0; }
            FocusRollOffers(player, f);
            SaveFocus();
            _mod.Log($"endlessstrand {name}: focus set {map} for {FocusStrands} Strands (was '{had}'), paid {cost} Fuel");
            return had.Length > 0 && had != map ? $"Focus: {map} for your next {FocusStrands} Strands (replaces {had})." : $"Focus: {map} for your next {FocusStrands} Strands.";
        }
        FocusRollOffers(player, f);
        SaveFocus();
        _mod.Log($"endlessstrand {name}: focus offers rerolled for {cost} Fuel: {string.Join(", ", f.Offers)}");
        return "Three new maps.";
    }

    // ---- Window data (Forge window, client v36: the Focus tab) ----
    string FocusJson(Player player, int fuel)
    {
        if (!FocusEnabled || _pools.Length == 0) return "null";
        var f = FocusOf(CharacterKey(player));
        int tier = FocusNextTier(player);
        bool empty; lock (f) empty = f.Offers.Count == 0 || f.Offers.Any(o => PoolOf(o) is null);
        if (empty) { FocusRollOffers(player, f); SaveFocus(); }
        static string Card(FocusCard c) => c.R.Length == 0 ? $"{c.N} ({c.S})" : $"{c.N} ({c.S}): {(c.X > 1 ? $"{c.X}x " : "")}{c.R}";
        // v37 card thumbnails: up to 5, the ones you can find at your Tier first.
        string Cards(FocusPool p) => "[" + string.Join(",", p.C.Where(c => c.T <= tier).Concat(p.C.Where(c => c.T > tier)).Take(5).Select(c =>
            $"{{\"n\":{J(c.N)},\"s\":{c.S},\"r\":{J(c.R)},\"k\":{J(c.K)},\"x\":{c.X},\"a\":{J(c.A)},\"f\":{J(c.F)},\"e\":{J(c.E)},\"rc\":{J(c.Rc)},\"t\":{c.T},\"lock\":{(c.T > tier ? "true" : "false")}}}")) + "]";
        string Lines(FocusPool p, out string count)
        {
            var open = p.C.Where(c => c.T <= tier).ToList();
            var later = p.C.Where(c => c.T > tier).ToList();
            count = $"{open.Count} card{(open.Count == 1 ? "" : "s")} at your Tier" + (later.Count > 0 ? $", {later.Count} more from Tier {later.Min(c => c.T)}" : "");
            return string.Join("\u0001", open.Take(2).Select(Card));
        }
        var offers = new List<string>();
        string map; int left; bool rep, here; List<string> list;
        lock (f) { map = f.Map; left = f.Left; rep = f.Repeat; here = f.Map.Length > 0 && f.ActiveIn == player.InstanceNumber && IsStrand(player); list = [.. f.Offers]; }
        foreach (var o in list)
        {
            if (PoolOf(o) is not { } p) continue;
            var two = Lines(p, out string count).Split('\u0001');
            offers.Add($"{{\"m\":{J(o)},\"a\":{J(two.ElementAtOrDefault(0) ?? "")},\"b\":{J(two.ElementAtOrDefault(1) ?? "")},\"k\":{J(count)},\"on\":{(fuel >= FocusCost ? "true" : "false")},\"c\":{Cards(p)}}}");
        }
        string a = "", b = "", k = "", cur = "[]";
        if (map.Length > 0 && PoolOf(map) is { } mp) { cur = Cards(mp); var two = Lines(mp, out k).Split('\u0001'); a = two.ElementAtOrDefault(0) ?? ""; b = two.ElementAtOrDefault(1) ?? ""; }
        return $"{{\"m\":{J(map)},\"l\":{left},\"rep\":{(rep ? "true" : "false")},\"here\":{(here ? "true" : "false")},\"a\":{J(a)},\"b\":{J(b)},\"k\":{J(k)},"
            + $"\"cost\":{FocusCost},\"rc\":{FocusRerollCost},\"pct\":{FocusCardPct},\"n\":{FocusStrands},\"tier\":{tier},\"roll\":{(fuel >= FocusRerollCost ? "true" : "false")},\"c\":{cur},\"o\":[{string.Join(",", offers)}]}}";
    }

    // Up to 5 cards of a pool for the client (the ones you can find at this Tier first).
    string FocusCardsJson(FocusPool p, int tier) => "[" + string.Join(",", p.C.Where(c => c.T <= tier).Concat(p.C.Where(c => c.T > tier)).Take(5).Select(c =>
        $"{{\"n\":{J(c.N)},\"s\":{c.S},\"r\":{J(c.R)},\"k\":{J(c.K)},\"x\":{c.X},\"a\":{J(c.A)},\"f\":{J(c.F)},\"e\":{J(c.E)},\"rc\":{J(c.Rc)},\"t\":{c.T},\"lock\":{(c.T > tier ? "true" : "false")}}}")) + "]";

    // Lece.PushState: the HUD counter above the flasks (client v36.2); null with no Focus.
    string FocusHudJson(Player player)
    {
        if (!FocusEnabled) return "null";
        var f = FocusOf(CharacterKey(player));
        lock (f)
        {
            if (f.Map.Length == 0) return "null";
            bool here = IsStrand(player) && !InEndless(player) && f.ActiveIn == player.InstanceNumber;
            return $"{{\"m\":{J(f.Map)},\"l\":{f.Left},\"rep\":{(f.Repeat ? "true" : "false")},\"here\":{(here ? "true" : "false")},\"pct\":{FocusCardPct},\"n\":{FocusStrands},\"c\":{(PoolOf(f.Map) is { } hp ? FocusCardsJson(hp, FocusNextTier(player)) : "[]")}}}";
        }
    }

    // Forge.ForgeTrackerLines: the Focus in the tracker's LOOT group.
    List<(string T, string C)> FocusTrackerLines(Player player)
    {
        var lines = new List<(string T, string C)>();
        if (!FocusEnabled) return lines;
        var f = FocusOf(CharacterKey(player));
        lock (f)
        {
            if (f.Map.Length == 0) return lines;
            bool here = IsStrand(player) && f.ActiveIn == player.InstanceNumber;
            lines.Add((here ? $"Focus: {f.Map} cards (+{FocusCardPct}% cards), {f.Left} more Strand{(f.Left == 1 ? "" : "s")}"
                            : f.Left > 0 ? $"Focus: {f.Map}, {f.Left} Strand{(f.Left == 1 ? "" : "s")} left" : f.Repeat ? $"Focus: {f.Map}, renews next Strand ({FocusCost} Fuel)" : $"Focus: {f.Map}, used up", "m"));
        }
        return lines;
    }

    void HookFocus(string id)
    {
        if (!CardsEnabled && !FocusEnabled) return;
        LoadPools();
        LoadFocus();

        // A Focused Strand counts on its first entry; out of Strands: Repeat renews (paid from the stash) or the Focus ends.
        if (FocusEnabled) GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (!IsStrand(player) || InEndless(player) || InPinnacle(player) || player.InstanceNumber == Of(player).ClearedInstance) return;
            string name = CharacterKey(player);
            var f = FocusOf(name);
            bool renew;
            lock (f) { if (f.Map.Length == 0 || f.ActiveIn == player.InstanceNumber) return; renew = f.Left <= 0; }
            bool first; lock (_focusEntered) first = _focusEntered.Add(player.InstanceNumber);
            if (!first) return;
            string msg = "";
            if (renew)
            {
                bool paid = false, repeat; lock (f) repeat = f.Repeat;
                if (repeat)
                {
                    await _forgeGate.WaitAsync();
                    try
                    {
                        var scan = ScanStash(player);
                        paid = Have(scan, "fuel") >= FocusCost && await StashTake(player, scan, [(s => s.Key == "fuel", FocusCost)], "focus repeat");
                    }
                    finally { _forgeGate.Release(); }
                }
                string map; lock (f) { map = f.Map; if (paid) f.Left = FocusStrands; else { f.Map = ""; f.Left = 0; f.ActiveIn = 0; } }
                if (!paid)
                {
                    SaveFocus();
                    _mod.Log($"endlessstrand {name}: focus {map} ended{(repeat ? $" (repeat: not {FocusCost} Fuel in the stash)" : "")}");
                    _ = Say(player, repeat ? $"Focus on {map} ended: Repeat needs {FocusCost} Fuel in your stash." : $"Focus on {map} ended.", "Strand Forge", "Warning");
                    await PushState(player);
                    return;
                }
                msg = $"Focus on {map} renewed: {FocusCost} Fuel. ";
            }
            int left; string on;
            lock (f) { f.Left--; f.ActiveIn = player.InstanceNumber; left = f.Left; on = f.Map; }
            SaveFocus();
            _mod.Log($"endlessstrand {name}: focus {on} on in {player.InstanceNumber}, {left} Strand(s) left after this one{(msg.Length > 0 ? " (renewed)" : "")}");
            if (msg.Length > 0) _ = Say(player, msg + $"{left} more after this one.", "Strand Forge");
            await PushState(player);
        });

        // Death in a Focused Strand costs one of its Strands.
        if (FocusEnabled) GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            var player = ctx.Player;
            if (!IsStrand(player) || InPinnacle(player) || !FocusHere(player, out string map)) return;
            var f = FocusOf(CharacterKey(player));
            int left; bool lost;
            lock (f) { lost = f.Left > 0; if (lost) f.Left--; left = f.Left; }
            if (!lost) return;
            SaveFocus();
            _mod.Log($"endlessstrand {Name(player)}: death cost focus {map} a Strand, {left} left");
            _ = Say(player, $"Death cost your {map} Focus a Strand: {left} left after this one.", "Strand Forge", "Warning");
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
            double expected = SystemSettings.Default.Get("drop_card_chance_pct") / 100.0 * rar * Math.Max(0, drops.Quantity) * Math.Max(0, inc);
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
