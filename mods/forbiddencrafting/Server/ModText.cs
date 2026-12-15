// Derived from Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/Server/SiphonAffixService.cs. Licensed under the Apache License, Version 2.0.
// Modified by Gerden for Forbidden Crafting: the formatting and the item's name (ResolveDisplayName) as they are, as a
// helper of its own. See docs/SIPHON_ORIGIN.md.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>A modifier as the game writes it ("Adds 16 to 57 Cold Damage"), from the client's stat descriptions.
/// The formatting is Siphon Orb 1.1.1's (SiphonAffixService), taken as it is.</summary>
public static class ModText
{
    static readonly Lazy<StatDescriptions?> Descriptions = new(LoadPreferredDescriptions);
    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?::([^}]+))?\}", RegexOptions.Compiled);

    static StatDescriptions? LoadPreferredDescriptions()
    {
        try
        {
            string loosePath = Path.Combine("Client", "Metadata", "StatDescriptions", "stat_descriptions.txt");
            if (File.Exists(loosePath))
            {
                string text = DecodeText(File.ReadAllBytes(loosePath));
                var rawLines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                if (DefaultBlockContainsNonAscii(rawLines))
                {
                    var parsed = StatDescriptions.Parse(rawLines);
                    if (parsed.All.Count > 0) return parsed;
                }
            }
        }
        catch
        {
            // Fall back to server client.db stat descriptions.
        }
        try { return StatDescriptions.Load(); } catch { return null; }
    }

    static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\uFEFF');
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2).TrimStart('\uFEFF');
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).TrimStart('\uFEFF');
        if (bytes.Length >= 4 && (bytes[1] == 0 || bytes[3] == 0))
            return Encoding.Unicode.GetString(bytes).TrimStart('\uFEFF');
        if (bytes.Length >= 4 && (bytes[0] == 0 || bytes[2] == 0))
            return Encoding.BigEndianUnicode.GetString(bytes).TrimStart('\uFEFF');
        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    static bool DefaultBlockContainsNonAscii(List<string> lines)
    {
        bool inLang = false;
        int checkedLines = 0;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (line.Length > 0 && !char.IsWhiteSpace(line[0])) inLang = false;
            else if (trimmed.StartsWith("lang ", StringComparison.Ordinal)) inLang = true;
            if (inLang) continue;
            if (trimmed.Contains('"'))
            {
                if (ContainsNonAscii(trimmed)) return true;
                if (++checkedLines >= 40) break;
            }
        }
        return false;
    }

    static bool ContainsNonAscii(string s)
    {
        foreach (char ch in s)
        {
            if (ch > 0x7F) return true;
        }
        return false;
    }

    public static string Of(ItemMod m, ModCatalog mods)
    {
        if (mods.ByHash(m.Hash) is not { } mod) return $"modifier 0x{m.Hash:x4}";
        var stats = mod.Stats.Select((s, i) => (s.Name, i < m.Values.Count ? m.Values[i] : 0)).ToList();
        string text = FormatStats(Descriptions.Value, stats);
        return string.IsNullOrWhiteSpace(text) ? mod.Id : text;
    }

    private static string FormatStats(StatDescriptions? descriptions, List<(string StatName, int Value)> stats)
    {
        if (stats.Count == 0)
            return string.Empty;

        var lines = new List<string>();
        var consumed = new bool[stats.Count];

        for (int i = 0; i < stats.Count; i++)
        {
            if (consumed[i])
                continue;

            StatDescriptions.Description? desc = descriptions?.For(stats[i].StatName);
            if (desc is not null && TryFormatDescription(desc, stats, consumed, out string? line) && !string.IsNullOrWhiteSpace(line))
            {
                lines.Add(line);
                continue;
            }

            consumed[i] = true;
            lines.Add(HumanizeFallbackStat(stats[i].StatName, stats[i].Value));
        }

        return string.Join(" / ", lines);
    }

    private static bool TryFormatDescription(
        StatDescriptions.Description desc,
        List<(string StatName, int Value)> stats,
        bool[] consumed,
        out string? formatted)
    {
        formatted = null;
        if (desc.Stats.Count == 0)
            return false;

        int[] matchedValues = new int[desc.Stats.Count];
        var matchedIndices = new List<int>(desc.Stats.Count);

        for (int d = 0; d < desc.Stats.Count; d++)
        {
            for (int s = 0; s < stats.Count; s++)
            {
                if (!consumed[s] && string.Equals(stats[s].StatName, desc.Stats[d], StringComparison.Ordinal))
                {
                    matchedValues[d] = stats[s].Value;
                    matchedIndices.Add(s);
                    break;
                }
            }
        }

        if (matchedIndices.Count == 0)
            return false;

        foreach (StatDescriptions.Variant variant in desc.Variants)
        {
            bool allMatch = true;
            for (int d = 0; d < matchedValues.Length && d < variant.Conditions.Count; d++)
            {
                if (!MatchesStatCondition(variant.Conditions[d], matchedValues[d]))
                {
                    allMatch = false;
                    break;
                }
            }

            if (!allMatch)
                continue;

            formatted = FormatStatTemplate(variant.Text, matchedValues, variant.Handlers);
            foreach (int idx in matchedIndices)
                consumed[idx] = true;
            return true;
        }

        return false;
    }

    private static string FormatStatTemplate(
        string template,
        IReadOnlyList<int> values,
        IReadOnlyList<(string Name, int Stat)> handlers)
    {
        double[] effective = new double[values.Count];
        bool[] isFloat = new bool[values.Count];
        for (int i = 0; i < values.Count; i++)
            effective[i] = values[i];

        foreach (var (name, statIndex1Based) in handlers)
        {
            int idx = statIndex1Based - 1;
            if (idx < 0 || idx >= effective.Length)
                continue;

            switch (name)
            {
                case "negate":
                    effective[idx] = -effective[idx];
                    break;
                case "divide_by_ten":
                case "divide_by_ten_0dp":
                case "divide_by_ten_1dp_if_required":
                    effective[idx] /= 10.0;
                    isFloat[idx] = true;
                    break;
                case "divide_by_one_hundred":
                case "divide_by_one_hundred_2dp":
                case "divide_by_one_hundred_2dp_if_required":
                case "divide_by_one_hundred_and_negate":
                    effective[idx] = name.EndsWith("negate", StringComparison.Ordinal)
                        ? -effective[idx] / 100.0
                        : effective[idx] / 100.0;
                    isFloat[idx] = true;
                    break;
                case "per_minute_to_per_second":
                case "per_minute_to_per_second_0dp":
                case "per_minute_to_per_second_1dp":
                case "per_minute_to_per_second_2dp":
                case "per_minute_to_per_second_2dp_if_required":
                    effective[idx] /= 60.0;
                    isFloat[idx] = true;
                    break;
                case "milliseconds_to_seconds":
                case "milliseconds_to_seconds_0dp":
                case "milliseconds_to_seconds_1dp":
                case "milliseconds_to_seconds_2dp":
                case "milliseconds_to_seconds_2dp_if_required":
                    effective[idx] /= 1000.0;
                    isFloat[idx] = true;
                    break;
                case "times_twenty":
                    effective[idx] *= 20.0;
                    break;
                case "double":
                    effective[idx] *= 2.0;
                    break;
            }
        }

        string formatted = PlaceholderRegex.Replace(template, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                || idx < 0 || idx >= effective.Length)
            {
                return match.Value;
            }

            string spec = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
            double v = effective[idx];
            bool signed = spec.Contains('+', StringComparison.Ordinal);

            if (isFloat[idx] && Math.Abs(v - Math.Round(v)) > 0.0005)
            {
                string sign = signed && v >= 0 ? "+" : string.Empty;
                return sign + v.ToString("0.##", CultureInfo.InvariantCulture);
            }

            long rounded = (long)Math.Round(v);
            if (signed && rounded >= 0)
                return "+" + rounded.ToString(CultureInfo.InvariantCulture);

            return rounded.ToString(CultureInfo.InvariantCulture);
        });

        return formatted.Replace("\\n", " / ", StringComparison.Ordinal).Trim();
    }

    private static bool MatchesStatCondition(string condition, int value)
    {
        if (string.IsNullOrEmpty(condition) || condition == "#")
            return true;

        if (condition.StartsWith('!'))
            return int.TryParse(condition[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int excluded) && value != excluded;

        int bar = condition.IndexOf('|');
        if (bar < 0)
            return int.TryParse(condition, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exact) && value == exact;

        string lo = condition[..bar];
        string hi = condition[(bar + 1)..];
        bool loOk = lo == "#" || (int.TryParse(lo, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minVal) && value >= minVal);
        bool hiOk = hi == "#" || (int.TryParse(hi, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxVal) && value <= maxVal);
        return loOk && hiOk;
    }

    private static string HumanizeFallbackStat(string statName, int value)
    {
        string clean = statName
            .Replace("_+%", "%", StringComparison.Ordinal)
            .Replace("_+", string.Empty, StringComparison.Ordinal)
            .Replace('_', ' ');
        string sign = value >= 0 ? "+" : string.Empty;
        return $"{sign}{value} {clean}".Trim();
    }

    /// <summary>The item's name as the game shows it: the base for an unidentified or plain item, the magic affixes'
    /// names around the base, the rare or unique name from its name words (Siphon Orb's ResolveDisplayName).</summary>
    public static string ItemName(Item item, string baseName, ModCatalog mods, ItemRolls? rolls)
    {
        if (!item.Identified) return baseName;
        if (!string.IsNullOrWhiteSpace(item.CustomName)) return item.CustomName;
        if (item.Rarity == ItemRarity.Magic)
        {
            var explicits = item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => mods.ByHash(m.Hash)).ToList();
            string? prefix = explicits.FirstOrDefault(m => m?.GenerationType == 1 && !string.IsNullOrWhiteSpace(m.Name))?.Name;
            string? suffix = explicits.FirstOrDefault(m => m?.GenerationType == 2 && !string.IsNullOrWhiteSpace(m.Name))?.Name;
            return string.Join(' ', new[] { prefix, baseName, suffix }.Where(w => !string.IsNullOrWhiteSpace(w)));
        }
        if (item.Rarity is ItemRarity.Rare or ItemRarity.Unique && rolls is not null && item.NameWords.Count > 0)
        {
            var words = WordsOf.GetValue(rolls, r => new Words(r));
            var parts = new List<string>(item.NameWords.Count);
            for (int i = 0; i < item.NameWords.Count; i++)
            {
                uint key = item.NameWords[i];
                string? word = null;
                if (item.Rarity == ItemRarity.Rare && i < 2 && (i == 0 ? words.Prefixes : words.Suffixes).TryGetValue(key, out var listed)) word = listed;
                if (word is null) words.All.TryGetValue(key, out word);
                if (!string.IsNullOrWhiteSpace(word)) parts.Add(word.Trim());
            }
            if (parts.Count > 0) return string.Join(' ', parts);
        }
        return baseName;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemRolls, Words> WordsOf = new();

    sealed class Words
    {
        public readonly Dictionary<uint, string> Prefixes = [], Suffixes = [], All = [];
        public Words(ItemRolls rolls)
        {
            foreach (var w in rolls.Words)
            {
                if (string.IsNullOrWhiteSpace(w.Text)) continue;
                if (w.List == 1) Prefixes.TryAdd(w.Key, w.Text);
                else if (w.List == 2) Suffixes.TryAdd(w.Key, w.Text);
                All.TryAdd(w.Key, w.Text);
            }
        }
    }
}
