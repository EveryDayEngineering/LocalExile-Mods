using System.Globalization;

namespace LocalExile.Mods.ModFinder.Client;

/// <summary>What each mod counts as, and its tier on each item class. Data: mods.tsv (generated, embedded).</summary>
public sealed class ModTable
{
    /// <summary>A mod with no known tier on this item: passes only a pick without a minimum tier.</summary>
    public const int NoTier = 99;

    /// <summary>Pick groups in mods.tsv order (the index is the group number).</summary>
    public static readonly string[] Keys =
    [
        "life", "liferec", "es", "armour", "evasion", "block", "suppress", "mana", "attr", "move",
        "anyres", "fireres", "coldres", "lightres", "chaosres", "aspd", "cspd", "crit", "acc", "rarity",
        "phys", "fire", "cold", "light", "anyele", "chaos", "spell", "dot", "minion", "gems",
        "spellflat",
        "physpct", "physflat", "firepct", "fireflat", "coldpct", "coldflat", "lightpct", "lightflat", "chaospct", "chaosflat",
        "elepct", "eleflat", "critchance", "critmulti",
    ];

    /// <summary>The categories of the Add Stat list, with their stats in the order shown. The first one holds everything.</summary>
    public static readonly (string Key, int[] Groups)[] Categories = WithAll(
        ("catLife", ["life", "liferec", "mana"]),
        ("catDefence", ["es", "armour", "evasion", "block", "suppress"]),
        ("catRes", ["anyres", "fireres", "coldres", "lightres", "chaosres"]),
        ("catPct", ["spell", "physpct", "firepct", "coldpct", "lightpct", "chaospct", "elepct", "dot", "phys", "fire", "cold", "light", "chaos", "anyele"]),
        ("catFlat", ["spellflat", "physflat", "fireflat", "coldflat", "lightflat", "chaosflat", "eleflat", "phys", "fire", "cold", "light", "chaos", "anyele"]),
        ("catSpeed", ["aspd", "cspd", "move"]),
        ("catCrit", ["critchance", "critmulti", "crit"]),
        ("catMinion", ["minion", "gems"]),
        ("catOther", ["attr", "acc", "rarity"]));

    static (string, int[])[] WithAll(params (string Key, string[] Names)[] rest)
    {
        (string Key, int[] Groups)[] some = [.. rest.Select(c => (c.Key, c.Names.Select(n => Array.IndexOf(Keys, n)).ToArray()))];
        return [("catAll", [.. some.SelectMany(c => c.Groups).Distinct()]), .. some];
    }

    sealed record Entry(byte[] Groups, (int Tier, int[] Classes)[] Tiers, int Ladder, byte[][] ByStat, float Top);
    sealed record Ladder(int Stats, Dictionary<int, float[]> Classes);

    readonly Dictionary<string, Entry> _mods = new(StringComparer.Ordinal);
    readonly Dictionary<int, Ladder> _ladders = [];
    readonly Dictionary<(string, int), int> _learned = [];

    // LECE gives at most 63 characters of a mod's id: the longer ones by what is left of them.
    const int IdLength = 63;
    readonly Dictionary<string, List<string>> _cut = new(StringComparer.Ordinal);

    /// <summary>Item classes that count as equipment (1-based ItemClasses row).</summary>
    readonly HashSet<int> _equipment = [5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 21, 22, 23, 24, 25, 26, 27, 33, 38, 42, 51, 57, 58, 72];

    public int Count => _mods.Count;
    public bool IsEquipment(uint itemClass) => _equipment.Contains((int)itemClass);

    public ModTable(TextReader data)
    {
        while (data.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = line.Split('\t');
            if (f[0] == "V")
            {
                var classes = new Dictionary<int, float[]>();
                foreach (string part in f[3].Split(';'))
                {
                    int colon = part.IndexOf(':');
                    classes[Int(part[..colon])] = [.. part[(colon + 1)..].Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture))];
                }
                _ladders[Int(f[1])] = new Ladder(Int(f[2]), classes);
            }
            else if (f[0] == "M")
            {
                (int, int[])[] tiers = f[3].Length == 0 ? [] : [.. f[3].Split(';').Select(part =>
                {
                    int colon = part.IndexOf(':');
                    return (Int(part[..colon]), part[(colon + 1)..].Split(',').Select(Int).ToArray());
                })];
                if (f[1].Length > IdLength)
                {
                    string cut = f[1][..IdLength];
                    if (!_cut.TryGetValue(cut, out var full)) _cut[cut] = full = [];
                    full.Add(f[1]);
                }
                _mods[f[1]] = new Entry(Groups(f[2]), tiers, f[4].Length == 0 ? -1 : Int(f[4]), f.Length > 5 && f[5].Length > 0 ? [.. f[5].Split('|').Select(Groups)] : [],
                    f.Length > 6 ? float.Parse(f[6], CultureInfo.InvariantCulture) : float.MaxValue);
            }
        }
    }

    /// <summary>The groups a mod counts for and how good its roll is on an item class (1 = best), or false when it counts for nothing.
    /// A roll pushed past its own tier's top (the Exciting Items mod does that) counts as the tier it reaches.</summary>
    public bool TryGet(string id, uint itemClass, IReadOnlyList<int> values, out byte[] groups, out int tier) => TryGet(id, itemClass, values, out groups, out tier, out _);

    public bool TryGet(string id, uint itemClass, IReadOnlyList<int> values, out byte[] groups, out int tier, out int own)
    {
        id = Whole(id, values);
        bool known = Own(id, itemClass, values, out groups, out own);
        tier = own;
        if (known && own != NoTier && own > 1 && _mods[id] is { Ladder: >= 0 } mod && _ladders[mod.Ladder] is { } ladder
            && values.Count >= ladder.Stats && values.Take(ladder.Stats).Average() > mod.Top + 0.01f)
            tier = Math.Min(own, Reached(ladder, itemClass, values));
        return known;
    }

    // The whole id of a mod whose id came cut: of those that begin the same, the lowest whose rolls reach this one.
    string Whole(string id, IReadOnlyList<int> values)
    {
        if (id.Length < IdLength || _mods.ContainsKey(id) || !_cut.TryGetValue(id, out var all)) return id;
        if (all.Count == 1 || values.Count == 0) return all[0];
        string best = all[0];
        float top = float.MaxValue;
        bool fits = false;
        foreach (string one in all)
        {
            var mod = _mods[one];
            int stats = mod.ByStat.Length > 0 ? mod.ByStat.Length : _ladders.TryGetValue(mod.Ladder, out var ladder) ? ladder.Stats : values.Count;
            bool reaches = mod.Top >= values.Take(stats).Average() - 0.01;
            if (reaches ? !fits || mod.Top < top : !fits && (top == float.MaxValue || mod.Top > top)) (best, top, fits) = (one, mod.Top, reaches);
        }
        return best;
    }

    static int Reached(Ladder ladder, uint itemClass, IReadOnlyList<int> values)
    {
        if (!ladder.Classes.TryGetValue((int)itemClass, out var from) || values.Count == 0) return NoTier;
        float roll = (float)values.Take(ladder.Stats).Average();
        for (int i = 0; i < from.Length; i++)
            if (roll >= from[i] - 0.01f) return i + 1;
        return NoTier;
    }

    bool Own(string id, uint itemClass, IReadOnlyList<int> values, out byte[] groups, out int tier)
    {
        groups = [];
        tier = NoTier;
        if (!_mods.TryGetValue(id, out var mod)) return false;
        groups = mod.Groups;
        if (_learned.TryGetValue((id, (int)itemClass), out int own)) { tier = own; return true; }
        foreach (var (t, classes) in mod.Tiers)
            if (classes[0] == 0 || Array.IndexOf(classes, (int)itemClass) >= 0) { tier = t; return true; }
        // Crafted, essence and other special mods: the tier whose normal rolls this roll reaches.
        if (mod.Tiers.Length == 0 && _ladders.TryGetValue(mod.Ladder, out var ladder)) tier = Reached(ladder, itemClass, values);
        return true;
    }

    /// <summary>Takes the tier the game's own tooltip shows for a mod. True when it differs from what was known.</summary>
    public bool Learn(string id, uint itemClass, IReadOnlyList<int> values, int tier, int was)
    {
        id = Whole(id, values);
        if (tier <= 0 || was == tier) return false;
        _learned[(id, (int)itemClass)] = tier;
        return true;
    }

    /// <summary>The groups one stat line of a mod counts for. Told apart by the rolled value, then by order; a mod whose lines
    /// all count the same gives its groups for every line.</summary>
    public byte[] GroupsOf(string id, IReadOnlyList<int> rolled, int line, int lines, int[] shown)
    {
        if (!_mods.TryGetValue(Whole(id, rolled), out var mod)) return [];
        if (mod.ByStat.Length == 0 || lines < 2) return mod.Groups;
        int hits = 0, hit = -1;
        for (int i = 0; i < mod.ByStat.Length && i < rolled.Count; i++)
            if (Array.IndexOf(shown, Math.Abs(rolled[i])) >= 0 && rolled.Take(mod.ByStat.Length).Count(v => v == rolled[i]) == 1) { hits++; hit = i; }
        if (hits == 1) return mod.ByStat[hit];
        return lines == mod.ByStat.Length ? mod.ByStat[line] : mod.Groups;
    }

    static byte[] Groups(string s) => s.Length == 0 ? [] : [.. s.Split(',').Select(g => (byte)Int(g))];
    static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
}
