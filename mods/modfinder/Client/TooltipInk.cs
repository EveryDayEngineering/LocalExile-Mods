using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.ModFinder.Client;

/// <summary>Finds which lines of an item's tooltip belong to which mod, from the text the game itself wrote.
/// The popup holds each mod line twice: plain (<c>&lt;augmented>{+44% to Cold Resistance}</c>, all explicit mods in one label) and,
/// for Alt, one label per mod with its name, tier and roll ranges. With the ranges taken out the two texts are equal, in any language.</summary>
public static partial class TooltipInk
{
    /// <summary>A mod line inside a plain label: its game colour tag, its text, and what is written behind it.</summary>
    public readonly record struct Segment(string Tag, string Text, string After = "");

    /// <summary>An Alt label: the header line, the mod's name (empty for an implicit), its tier (0 = none), its stat lines.</summary>
    public sealed record Detail(string Head, string Name, int Tier, string[] Lines);

    [GeneratedRegex(@"\(-?[\d.,]+(?:[-–—]-?[\d.,]+)?\)")] private static partial Regex Ranges();
    [GeneratedRegex(@"\d+(?:[.,]\d+)*")] private static partial Regex Numbers();
    [GeneratedRegex(@"<[^<>{}]*>\{|\}")] private static partial Regex Markup();
    [GeneratedRegex("[\"“”«»「」„]([^\"“”«»「」„]+)[\"“”«»「」„]")] private static partial Regex Quoted();
    [GeneratedRegex(@"\([^\d()]*(\d+)\)")] private static partial Regex TierNumber();

    public static string Bare(string s) => Markup().Replace(s, "").Trim();
    public static string Plain(string s) => Ranges().Replace(Bare(s), "").Trim();
    /// <summary>The line with every number blanked: equal for a stat that two mods add up to.</summary>
    public static string Shape(string s) => Numbers().Replace(Plain(s), "#");

    /// <summary>The whole numbers in a line, signs left out.</summary>
    public static int[] Values(string s) => [.. Numbers().Matches(Plain(s)).Select(m => int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : -1)];

    /// <summary>Splits a plain mod label into its lines, or null when the label is anything else.</summary>
    public static List<Segment>? Split(string text)
    {
        var found = new List<Segment>();
        int at = 0;
        while (at < text.Length)
        {
            if (text[at] != '<') return null;
            int open = text.IndexOf(">{", at, StringComparison.Ordinal);
            if (open < 0) return null;
            int depth = 1, i = open + 2;
            for (; i < text.Length && depth > 0; i++) depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
            if (depth != 0) return null;
            // Several lines in one tag are taken apart, so each can have its own colour; the game draws them the same.
            string tag = text[at..(open + 1)], body = text[(open + 2)..(i - 1)];
            if (body.Contains('{')) found.Add(new Segment(tag, body));
            else foreach (string line in body.Replace("\r", "").Split('\n')) found.Add(new Segment(tag, line));
            if (i < text.Length && text[i] == '\r') i++;
            if (i < text.Length && text[i] != '\n') return null;
            at = i + 1;
        }
        return found.Count > 0 ? found : null;
    }

    public static string Join(IEnumerable<Segment> lines)
    {
        var text = new StringBuilder();
        foreach (var l in lines) text.Append(text.Length > 0 ? "\n" : "").Append(l.Tag).Append('{').Append(l.Text).Append('}').Append(l.After);
        return text.ToString();
    }

    /// <summary>Reads an Alt label, or null when the label is anything else.</summary>
    public static Detail? Read(string text)
    {
        if (!text.StartsWith("<smaller>{", StringComparison.Ordinal)) return null;
        string[] lines = text.Replace("\r", "").Split('\n');
        if (lines.Length < 2) return null;
        string head = Bare(lines[0]);
        var name = Quoted().Match(head);
        var tier = TierNumber().Match(head);
        return new Detail(lines[0], name.Success ? name.Groups[1].Value : "", int.TryParse(tier.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0, lines[1..]);
    }
}
