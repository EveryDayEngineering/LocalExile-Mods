using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace Necropolis;

/// <summary>
/// Formats <see cref="ItemMod"/> entries on crafted <c>RewardTray</c> items into human-readable PoE stat text
/// with <c>[P]</c>/<c>[S]</c>/<c>[I]</c>/<c>[E]</c>, <c>T1..T8</c> tier, and <c>[Fractured]</c> tags.
/// </summary>
internal static partial class NecropolisModFormatter
{
    static readonly Lazy<StatDescriptions> Descriptions = new(StatDescriptions.Load);

    public static string FormatItemMod(ItemMod itemMod, ModCatalog mods, bool isFractured = false)
    {
        var mod = mods.ByHash(itemMod.Hash);
        if (mod is null)
            return $"[{itemMod.Section}] Unknown Mod #{itemMod.Hash}";

        string baseTag = itemMod.Section switch
        {
            ModSection.Implicit => "[I]",
            ModSection.Enchant => "[E]",
            ModSection.Explicit => mod.GenerationType == 1 ? "[P]" : (mod.GenerationType == 2 ? "[S]" : "[Explicit]"),
            _ => $"[{itemMod.Section}]",
        };
        string sectionTag = isFractured ? $"{baseTag}[Fractured]" : baseTag;

        string tierTag = ComputeTierTag(mod, mods);
        string text = FormatStats(mod, itemMod.Values);
        if (string.IsNullOrWhiteSpace(text))
            text = !string.IsNullOrWhiteSpace(mod.Name) ? mod.Name : mod.Id;

        return string.IsNullOrEmpty(tierTag)
            ? $"{sectionTag} {text}"
            : $"{sectionTag} {tierTag} {text}";
    }

    static string ComputeTierTag(ModCatalog.Mod mod, ModCatalog mods)
    {
        if (mod.GenerationType is not (1 or 2) || mod.Families.Count == 0)
            return "";

        var familySet = new HashSet<int>(mod.Families);
        var levels = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
        foreach (var candidate in mods.All)
        {
            if (candidate.Domain == mod.Domain &&
                candidate.GenerationType == mod.GenerationType &&
                candidate.Families.Any(familySet.Contains))
            {
                levels.Add(candidate.Level);
            }
        }

        int rank = 1;
        foreach (int lvl in levels)
        {
            if (lvl == mod.Level)
                return $"T{rank}";
            rank++;
        }
        return "";
    }

    static string FormatStats(ModCatalog.Mod mod, IReadOnlyList<int> values)
    {
        if (mod.Stats.Count == 0)
            return !string.IsNullOrWhiteSpace(mod.Name) ? mod.Name : mod.Id;

        var descs = Descriptions.Value;
        var rendered = new List<string>(mod.Stats.Count);
        var consumed = new bool[mod.Stats.Count];

        for (int i = 0; i < mod.Stats.Count; i++)
        {
            if (consumed[i])
                continue;

            string statName = mod.Stats[i].Name;
            var desc = descs.For(statName);
            if (desc is null)
            {
                int val = i < values.Count ? values[i] : 0;
                rendered.Add(HumanizeFallbackStat(statName, val));
                consumed[i] = true;
                continue;
            }

            // Collect values for all stats in this description block (1 or 2 stats).
            var descValues = new int[desc.Stats.Count];
            for (int dIdx = 0; dIdx < desc.Stats.Count; dIdx++)
            {
                string targetStat = desc.Stats[dIdx];
                int modStatIdx = -1;
                for (int j = 0; j < mod.Stats.Count; j++)
                {
                    if (string.Equals(mod.Stats[j].Name, targetStat, StringComparison.Ordinal))
                    {
                        modStatIdx = j;
                        consumed[j] = true;
                        break;
                    }
                }
                descValues[dIdx] = modStatIdx >= 0 && modStatIdx < values.Count ? values[modStatIdx] : 0;
            }

            string? line = RenderDescription(desc, descValues);
            if (!string.IsNullOrWhiteSpace(line))
                rendered.Add(line);
        }

        return string.Join(", ", rendered);
    }

    static string? RenderDescription(StatDescriptions.Description desc, int[] rawValues)
    {
        foreach (var variant in desc.Variants)
        {
            if (!MatchesConditions(variant.Conditions, rawValues))
                continue;

            var formattedArgs = new double[rawValues.Length];
            for (int i = 0; i < rawValues.Length; i++)
                formattedArgs[i] = rawValues[i];

            foreach (var (handler, statOneBased) in variant.Handlers)
            {
                int idx = statOneBased - 1;
                if ((uint)idx >= (uint)formattedArgs.Length)
                    continue;

                switch (handler)
                {
                    case "negate":
                        formattedArgs[idx] = -formattedArgs[idx];
                        break;
                    case "per_minute_to_per_second":
                    case "per_minute_to_per_second_2dp_if_required":
                    case "per_minute_to_per_second_0dp":
                    case "per_minute_to_per_second_1dp":
                        formattedArgs[idx] /= 60.0;
                        break;
                    case "divide_by_one_hundred":
                    case "divide_by_one_hundred_2dp":
                    case "divide_by_one_hundred_and_negate":
                        formattedArgs[idx] /= 100.0;
                        if (handler.EndsWith("negate", StringComparison.Ordinal))
                            formattedArgs[idx] = -formattedArgs[idx];
                        break;
                    case "divide_by_ten_0dp":
                    case "divide_by_ten_1dp":
                    case "divide_by_ten_1dp_if_required":
                        formattedArgs[idx] /= 10.0;
                        break;
                    case "milliseconds_to_seconds":
                    case "milliseconds_to_seconds_0dp":
                    case "milliseconds_to_seconds_1dp":
                    case "milliseconds_to_seconds_2dp":
                    case "milliseconds_to_seconds_2dp_if_required":
                        formattedArgs[idx] /= 1000.0;
                        break;
                    case "multiplicative_damage_modifier":
                        formattedArgs[idx] += 100.0;
                        break;
                }
            }

            string result = PlaceholderRegex().Replace(variant.Text, m =>
            {
                int argIdx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if ((uint)argIdx >= (uint)formattedArgs.Length)
                    return m.Value;

                double val = formattedArgs[argIdx];
                string fmt = m.Groups[2].Success ? m.Groups[2].Value : "";
                bool showPlus = fmt.Contains('+');

                if (Math.Abs(val - Math.Round(val)) < 0.0001)
                {
                    long iv = (long)Math.Round(val);
                    return showPlus && iv >= 0 ? $"+{iv}" : iv.ToString(CultureInfo.InvariantCulture);
                }

                string s = val.ToString("0.##", CultureInfo.InvariantCulture);
                return showPlus && val >= 0 ? $"+{s}" : s;
            });

            return result.Replace("\\n", " ", StringComparison.Ordinal).Trim();
        }

        return null;
    }

    static bool MatchesConditions(IReadOnlyList<string> conditions, int[] values)
    {
        for (int i = 0; i < conditions.Count && i < values.Length; i++)
        {
            string cond = conditions[i];
            int val = values[i];
            if (cond == "#")
                continue;

            if (cond.StartsWith('!') && int.TryParse(cond[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int notVal))
            {
                if (val == notVal)
                    return false;
                continue;
            }

            int pipe = cond.IndexOf('|');
            if (pipe >= 0)
            {
                string left = cond[..pipe];
                string right = cond[(pipe + 1)..];
                if (left != "#" && int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minVal) && val < minVal)
                    return false;
                if (right != "#" && int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxVal) && val > maxVal)
                    return false;
                continue;
            }

            if (int.TryParse(cond, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exact) && val != exact)
                return false;
        }
        return true;
    }

    static string HumanizeFallbackStat(string statId, int value)
    {
        bool isPct = statId.EndsWith("+%", StringComparison.Ordinal) || statId.EndsWith("_%");
        string clean = statId.Replace("+%", "").Replace("_%", "").Replace('_', ' ').Trim();
        if (clean.Length > 0)
            clean = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(clean);
        string sign = value >= 0 ? "+" : "";
        return isPct ? $"{sign}{value}% {clean}" : $"{sign}{value} {clean}";
    }

    [GeneratedRegex(@"\{(\d+)(?::([^}]+))?\}")]
    private static partial Regex PlaceholderRegex();
}
