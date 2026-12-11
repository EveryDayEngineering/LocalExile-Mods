using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// A reader for the client's loot filters, enough to tell whether an item lying on the ground is shown or hidden: Show,
/// Hide and Minimal blocks, Continue, and the conditions that name what an item is (class, base type, rarity, levels,
/// stack size, sockets and links, influence, modifiers by name, the usual flags). A condition the reader does not know
/// is never met, so a block that needs one is passed over (an unknown condition counted as met made the first block of
/// most filters match every item).
/// </summary>
public sealed class LootFilter
{
    public sealed record Facts(string Class, string BaseType, ItemRarity Rarity, int ItemLevel, int DropLevel, int AreaLevel,
        int StackSize, int Quality, bool Identified, bool Corrupted, bool Mirrored, bool Fractured, bool Synthesised,
        bool Vestigial, int Sockets, int Links, IReadOnlyList<string> Groups, int Width, int Height, int MapTier,
        ItemInfluence Influences, IReadOnlyList<string> ExplicitMods, bool AnyEnchantment, int MemoryStrands,
        IReadOnlyList<string>? ImplicitMods = null, IReadOnlyList<string>? Enchantments = null,
        bool Foulborn = false, bool BlightedMap = false, int EaterImplicitTier = 0, int ExarchImplicitTier = 0);

    sealed record Condition(string Key, string Op, string[] Values);
    sealed record Block(bool Show, bool Continue, List<Condition> Conditions);

    readonly List<Block> _blocks = [];
    public string Path { get; }
    public DateTime Written { get; }

    LootFilter(string path, DateTime written) { Path = path; Written = written; }

    static readonly Regex Token = new("\"[^\"]*\"|\\S+", RegexOptions.Compiled);
    static readonly string[] Ops = ["==", "!=", "<=", ">=", "=", "<", ">", "!"];

    public static LootFilter Read(string path)
    {
        var filter = new LootFilter(path, File.GetLastWriteTimeUtc(path));
        Block? block = null;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw;
            int hash = IndexOutsideQuotes(line, '#');
            if (hash >= 0) line = line[..hash];
            line = line.Trim();
            if (line.Length == 0) continue;
            var tokens = Token.Matches(line).Select(m => m.Value).ToList();
            string key = tokens[0];
            if (key is "Show" or "Hide" or "Minimal")
            {
                block = new(key != "Hide", false, []);
                filter._blocks.Add(block);
                continue;
            }
            if (block is null) continue;
            if (key == "Continue") { filter._blocks[^1] = block = block with { Continue = true }; continue; }
            if (key.StartsWith("Set", StringComparison.Ordinal) || key.StartsWith("Play", StringComparison.Ordinal)
                || key is "MinimapIcon" or "CustomAlertSound" or "CustomAlertSoundOptional" or "DisableDropSound" or "EnableDropSound"
                    or "DisableDropSoundIfAlertSound" or "EnableDropSoundIfAlertSound") continue;
            string op = "";
            int next = 1;
            if (tokens.Count > 1 && Ops.Contains(tokens[1])) { op = tokens[1]; next = 2; }
            else if (tokens.Count > 1 && Ops.FirstOrDefault(o => tokens[1].StartsWith(o, StringComparison.Ordinal) && tokens[1].Length > o.Length) is { } glued)
            {
                op = glued;
                tokens[1] = tokens[1][glued.Length..];
            }
            block.Conditions.Add(new(key, op, [.. tokens.Skip(next).Select(t => t.Trim('"'))]));
        }
        return filter;
    }

    static int IndexOutsideQuotes(string s, char c)
    {
        bool quoted = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') quoted = !quoted;
            else if (s[i] == c && !quoted) return i;
        }
        return -1;
    }

    /// <summary>Whether the filter shows the item: the last matching block's verdict, a block without Continue ending
    /// the search; an item no block matches is shown.</summary>
    public bool Shows(Facts item) => Decide(item).Shown;

    /// <summary>The verdict and the number (from 1) of the block that gave it; 0 when no block matched.</summary>
    public (bool Shown, int Block) Decide(Facts item)
    {
        bool shown = true;
        int deciding = 0;
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            var conds = block.Conditions;
            bool matched = true;
            for (int j = 0; j < conds.Count; j++)
            {
                if (!Meets(conds[j], item)) { matched = false; break; }
            }
            if (!matched) continue;
            shown = block.Show;
            deciding = i + 1;
            if (!block.Continue) return (shown, deciding);
        }
        return (shown, deciding);
    }

    public string DescribeBlock(int number) => number < 1 || number > _blocks.Count ? "no block"
        : $"{(_blocks[number - 1].Show ? "Show" : "Hide")} block {number}: " +
          string.Join("; ", _blocks[number - 1].Conditions.Select(c => $"{c.Key} {c.Op} {string.Join(" ", c.Values.Take(4))}"));

    static bool Compare(int have, string op, int want) => op switch
    {
        "<" => have < want, "<=" => have <= want, ">" => have > want, ">=" => have >= want,
        "!=" or "!" => have != want, _ => have == want,
    };

    static bool Number(int have, Condition c)
    {
        var vals = c.Values;
        if (vals.Length == 0) return true;
        if (c.Op is "" or "=" or "==")
        {
            for (int i = 0; i < vals.Length; i++)
                if (int.TryParse(vals[i], out int n) && n == have) return true;
            return false;
        }
        return int.TryParse(vals[0], out int want) && Compare(have, c.Op, want);
    }

    static bool Flag(bool have, Condition c) =>
        c.Values.Length == 0 || (bool.TryParse(c.Values[0], out bool want) ? (c.Op is "!" or "!=" ? have != want : have == want) : true);

    static readonly Dictionary<string, string[]> ClassAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Stackable Currency"] = ["Stackable Currency", "Currency"],
        ["Currency"] = ["Currency", "Stackable Currency"],
        ["Gold"] = ["Gold", "Currency"],
        ["Skill Gems"] = ["Skill Gems", "Active Skill Gems"],
        ["Active Skill Gems"] = ["Active Skill Gems", "Skill Gems"],
        ["Support Gems"] = ["Support Gems", "Support Skill Gems"],
        ["Support Skill Gems"] = ["Support Skill Gems", "Support Gems"],
    };

    static bool ClassMatches(string have, Condition c)
    {
        bool exact = c.Op == "==";
        bool any = false;
        var vals = c.Values;
        if (ClassAliases.TryGetValue(have, out var aliases))
        {
            for (int i = 0; i < vals.Length && !any; i++)
            {
                string v = vals[i];
                for (int j = 0; j < aliases.Length; j++)
                    if (exact ? aliases[j].Equals(v, StringComparison.OrdinalIgnoreCase) : aliases[j].Contains(v, StringComparison.OrdinalIgnoreCase))
                    { any = true; break; }
            }
        }
        else
        {
            for (int i = 0; i < vals.Length; i++)
                if (exact ? have.Equals(vals[i], StringComparison.OrdinalIgnoreCase) : have.Contains(vals[i], StringComparison.OrdinalIgnoreCase))
                { any = true; break; }
        }
        return c.Op is "!" or "!=" ? !any : any;
    }

    static bool Names(string have, Condition c)
    {
        bool exact = c.Op == "==";
        bool any = false;
        var vals = c.Values;
        for (int i = 0; i < vals.Length; i++)
            if (exact ? have.Equals(vals[i], StringComparison.OrdinalIgnoreCase) : have.Contains(vals[i], StringComparison.OrdinalIgnoreCase))
            { any = true; break; }
        return c.Op is "!" or "!=" ? !any : any;
    }

    static readonly string[] RarityOrder = ["Normal", "Magic", "Rare", "Unique"];

    static int RarityIndex(string value)
    {
        for (int i = 0; i < RarityOrder.Length; i++)
            if (RarityOrder[i].Equals(value, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    static bool Meets(Condition c, Facts item)
    {
        switch (c.Key)
        {
            case "Class": return ClassMatches(item.Class, c);
            case "BaseType": return Names(item.BaseType, c);
            case "Rarity":
            {
                int have = (int)item.Rarity;
                var vals = c.Values;
                if (c.Op is "" or "=" or "==")
                {
                    for (int i = 0; i < vals.Length; i++)
                        if (RarityIndex(vals[i]) == have) return true;
                    return false;
                }
                return vals.Length > 0 && RarityIndex(vals[0]) is int want and >= 0 && Compare(have, c.Op, want);
            }
            case "ItemLevel": return Number(item.ItemLevel, c);
            case "DropLevel": return Number(item.DropLevel, c);
            case "AreaLevel": return Number(item.AreaLevel, c);
            case "StackSize": return Number(item.StackSize, c);
            case "Quality": return Number(item.Quality, c);
            case "Width": return Number(item.Width, c);
            case "Height": return Number(item.Height, c);
            case "MapTier": return item.MapTier > 0 && Number(item.MapTier, c);
            case "MemoryStrands": return Number(item.MemoryStrands, c);
            case "LinkedSockets": return Number(item.Links, c);
            case "Sockets":
            {
                var vals = c.Values;
                bool allNumeric = true;
                for (int i = 0; i < vals.Length; i++)
                    if (!int.TryParse(vals[i], out _)) { allNumeric = false; break; }
                return allNumeric ? Number(item.Sockets, c)
                    : SocketsLike(c, item.Groups.Count == 0 ? Array.Empty<string>() : [string.Concat(item.Groups)], item.Sockets);
            }
            case "SocketGroup": return SocketsLike(c, item.Groups, item.Links);
            case "Identified": return Flag(item.Identified, c);
            case "Corrupted": return Flag(item.Corrupted, c);
            case "Mirrored": return Flag(item.Mirrored, c);
            case "FracturedItem": return Flag(item.Fractured, c);
            case "SynthesisedItem": return Flag(item.Synthesised, c);
            case "Vestigial": return Flag(item.Vestigial, c);
            case "AnyEnchantment": return Flag(item.AnyEnchantment, c);
            case "Foulborn": return Flag(item.Foulborn, c);
            case "BlightedMap": return Flag(item.BlightedMap, c);
            case "HasEaterOfWorldsImplicit": return Number(item.EaterImplicitTier, c);
            case "HasSearingExarchImplicit": return Number(item.ExarchImplicitTier, c);
            case "ElderMap" or "ShapedMap" or "UberBlightedMap" or "Replica" or "TransfiguredGem" or "Scourged"
                or "HasCruciblePassiveTree" or "ZanaMemory" or "Imbued" or "TwiceCorrupted" or "AlternateQuality":
                return Flag(false, c);
            case "UnidentifiedItemTier":
                return Number(0, c);
            case "HasInfluence":
            {
                var vals = c.Values;
                for (int i = 0; i < vals.Length; i++)
                    if (vals[i].Equals("None", StringComparison.OrdinalIgnoreCase)) return item.Influences == ItemInfluence.None;
                if (item.Influences == ItemInfluence.None) return false;
                bool exact = c.Op == "==";
                bool any = false;
                for (int i = 0; i < vals.Length; i++)
                {
                    if (!Enum.TryParse<ItemInfluence>(vals[i], true, out var inf) || inf == ItemInfluence.None) continue;
                    bool has = item.Influences.HasFlag(inf);
                    if (exact) { if (!has) return false; any = true; }
                    else if (has) return true;
                }
                return exact && any;
            }
            case "HasExplicitMod": return HasMods(c, item.ExplicitMods);
            case "HasImplicitMod": return HasMods(c, item.ImplicitMods ?? Array.Empty<string>());
            case "HasEnchantment": return HasMods(c, item.Enchantments ?? Array.Empty<string>());
            case "CorruptedMods": return Number(0, c);
            default: return false;
        }
    }

    // HasExplicitMod [op count] "name" ...: the count, when given, is the first value.
    static bool HasMods(Condition c, IReadOnlyList<string> mods)
    {
        var vals = c.Values;
        string op = c.Op;
        int start = 0;
        int count = 1;
        if (vals.Length > 0 && int.TryParse(vals[0], out int n)) { count = n; start = 1; if (op == "") op = ">="; }
        else if (op is "" or "=" or "==") op = ">=";
        if (mods.Count == 0) return Compare(0, op, count);
        bool exact = c.Op == "==";
        int found = 0;
        for (int i = 0; i < mods.Count; i++)
        {
            string mod = mods[i];
            for (int j = start; j < vals.Length; j++)
            {
                if (exact ? mod.Equals(vals[j], StringComparison.OrdinalIgnoreCase) : mod.Contains(vals[j], StringComparison.OrdinalIgnoreCase))
                { found++; break; }
            }
        }
        return Compare(found, op, count);
    }

    static readonly Regex SocketPattern = new("^(\\d*)([RGBWAD]*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // "5RGB", ">= 2GG", "RRR": a group (or the whole item) with at least that many sockets holding those colours.
    static bool SocketsLike(Condition c, IReadOnlyList<string> groups, int size)
    {
        if (groups.Count == 0) return false;
        var vals = c.Values;
        string op = c.Op == "" ? ">=" : c.Op;
        for (int vi = 0; vi < vals.Length; vi++)
        {
            var m = SocketPattern.Match(vals[vi]);
            if (!m.Success) continue;
            int want = 0;
            if (m.Groups[1].Length > 0 && !int.TryParse(m.Groups[1].ValueSpan, out want)) continue;
            string colours = m.Groups[2].Value;
            for (int gi = 0; gi < groups.Count; gi++)
            {
                string g = groups[gi];
                if (want > 0 && !Compare(g.Length, op, want)) continue;
                bool ok = true;
                for (int ci = 0; ci < colours.Length; ci++)
                {
                    char ch = char.ToUpperInvariant(colours[ci]);
                    int need = 0, have = 0;
                    for (int k = 0; k < colours.Length; k++) if (char.ToUpperInvariant(colours[k]) == ch) need++;
                    for (int k = 0; k < g.Length; k++) if (g[k] == ch) have++;
                    if (have < need) { ok = false; break; }
                }
                if (ok) return true;
            }
        }
        return false;
    }
}
