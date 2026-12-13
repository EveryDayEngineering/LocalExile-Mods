using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

/// <summary>English card lines from the game's stat variants. Never match debug ids or internal mod names.</summary>
internal sealed class ItemText(StatDescriptions descriptions)
{
    private readonly ILookup<string, StatDescriptions.Description> byStat = descriptions.All
        .SelectMany(d => d.Stats.Select(s => (Stat: s, Description: d)))
        .OrderByDescending(p => p.Description.Stats.Count).ToLookup(p => p.Stat, p => p.Description);
    private static readonly Regex Field = new(@"\{(\d*)(?::(\+?)[^}]*)?\}", RegexOptions.CultureInvariant);

    public IEnumerable<string> Lines(ItemCatalog catalog, Item item)
    {
        yield return catalog.ByHash(item.TypeHash)!.Name;
        yield return $"Rarity: {item.Rarity}";
        yield return $"Item Level: {item.ItemLevel}";
        yield return $"Quality: +{item.Quality}%";
        if (item.Sockets.Count > 0)
        {
            var groups = SocketLayout.Describe(item).Split(' ');
            yield return $"Sockets: {string.Join(' ', groups.Select(group => string.Join('-', group.ToCharArray())))}";
            yield return $"Links: {groups.Max(g => g.Length)}";
        }
        foreach (var mod in item.Mods)
        {
            if (catalog.Mods.ByHash(mod.Hash) is not { } definition) continue;
            var values = new Dictionary<string, int>();
            for (int i = 0; i < definition.Stats.Count; i++)
                values[definition.Stats[i].Name] = i < mod.Values.Count ? mod.Values[i] : definition.RangeAt(i).Min;
            foreach (string stat in values.Keys.ToArray())
            {
                if (!values.ContainsKey(stat)) continue;
                foreach (var description in byStat[stat])
                {
                    if (!description.Stats.All(values.ContainsKey)) continue;
                    var args = description.Stats.Select(s => values[s]).ToArray();
                    var variant = description.Variants.FirstOrDefault(v =>
                        v.Conditions.Select((c, i) => Accepts(c, args[i])).All(ok => ok));
                    if (variant is null) continue;
                    foreach (string s in description.Stats) values.Remove(s);
                    foreach (var line in Format(variant, args).Replace("\\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        yield return line;
                    break;
                }
            }
        }
    }

    private static bool Accepts(string condition, int value)
    {
        if (condition == "#") return true;
        if (condition.StartsWith('!')) return !Accepts(condition[1..], value);
        var bounds = condition.Split('|');
        if (bounds.Length == 1) return int.TryParse(condition, out var exact) && value == exact;
        return (bounds[0] == "#" || int.TryParse(bounds[0], out var min) && value >= min)
            && (bounds[1] == "#" || int.TryParse(bounds[1], out var max) && value <= max);
    }

    internal static string Format(StatDescriptions.Variant variant, int[] args)
    {
        var values = Array.ConvertAll(args, n => (decimal)n);
        foreach (var (handler, index) in variant.Handlers)
        {
            if (index < 1 || index > values.Length) continue;
            ref decimal n = ref values[index - 1];
            n = handler switch
            {
                "negate" => -n,
                "double" => n * 2,
                "per_minute_to_per_second" => n / 60,
                "per_minute_to_per_second_0dp" => Math.Round(n / 60),
                "divide_by_one_hundred_and_negate" => -n / 100,
                "times_twenty" => n * 20,
                "divide_by_two" => n / 2,
                _ when handler.StartsWith("divide_by_one_hundred", StringComparison.Ordinal) => n / 100,
                _ when handler.StartsWith("divide_by_ten", StringComparison.Ordinal) => n / 10,
                _ when handler.StartsWith("milliseconds_to_seconds", StringComparison.Ordinal) => n / 1000,
                _ => n
            };
        }
        return Field.Replace(variant.Text, match =>
        {
            int index = int.TryParse(match.Groups[1].Value, out int i) ? i : 0;
            if (index >= values.Length) return "";
            decimal n = values[index];
            return (match.Groups[2].Value == "+" && n >= 0 ? "+" : "") + n.ToString("0.###", CultureInfo.InvariantCulture);
        });
    }
}
