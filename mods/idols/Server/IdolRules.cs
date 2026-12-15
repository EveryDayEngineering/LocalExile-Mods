using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Idols;

/// <summary>What an Idol is, where the placed ones are, what they add to a map and how they drop.</summary>
public static class IdolRules
{
    /// <summary>The ItemClasses Id of the Idols (row 94, "Idols").</summary>
    public const string ItemClass = "AtlasRelic";

    /// <summary>league_enable_atlas_relics: the area stat of a league with Idols (Mods row LeagueAtlasRelics).</summary>
    public const string LeagueStat = "league_enable_atlas_relics";

    /// <summary>The vanilla fallback Idol inventory: Inventories row 62, MapDeviceStorage1, the 4×5 grid of the Atlas
    /// screen's side panel. Used by vanilla 3.29.3 clients that have no Idol panel.</summary>
    public const byte Row = 62;

    /// <summary>The 32-cell Phrecia Idol Board inventory: Inventories row 89, MapRelics1 (6×6 with 4 locked corners,
    /// persisted automatically in characters.db by PlayerInventories). Used by the optional LECE client half.</summary>
    public const byte BoardRow = 89;

    /// <summary>The inventory kind row 62 is registered with. Under its own kind (0x3d) the client refuses an Idol,
    /// and under the Idols' (0x3b) it allows only the cells of MapRelicInventoryLayout, 11 of the panel's 20. Kind 0x0f
    /// (the generic one of the crafting slots) takes any item in any cell, so the server refuses what is not an Idol.</summary>
    public const byte PanelKind = 0x0f;

    public static bool IsIdolRow(byte row) => row is Row or BoardRow;

    public static bool IsIdol(ItemCatalog.BaseType? type) => type?.Class == ItemClass;

    public static PlayerInventories.Shape? ShapeOf(Item item, ItemCatalog catalog) =>
        catalog.ByHash(item.TypeHash) is { } t ? new(t.Width, t.Height, t.Class, t.MaxStack) : null;

    /// <summary>The identified Idols in both the vanilla side panel (row 62) and the 32-cell Idol Board (row 89):
    /// an unidentified one has no effect, as its modifiers are not known.</summary>
    public static IReadOnlyList<Item> Placed(PlayerInventories items, ItemCatalog catalog) =>
        [.. items.Items(Row).Concat(items.Items(BoardRow)).Select(i => i.Item).Where(i => i.Identified && IsIdol(catalog.ByHash(i.TypeHash)))];

    // UniqueMapRelicLimits: how many of a unique Idol may lie in the Idol inventories, by the name's Words HASH32, which
    // is what a unique item carries as its name.
    static Dictionary<uint, int> UniqueLimits = new();
    static Dictionary<ushort, string> VisualIcons = new();
    static Dictionary<uint, string> WordTexts = new();
    static StatDescriptions? StatDescriptionCatalog;

    public static void LoadGameData()
    {
        var limits = new Dictionary<uint, int>();
        var wordTexts = new Dictionary<uint, string>();
        if (ClientTables.Has("Words"))
        {
            var words = ClientTables.Table("Words");
            foreach (var row in words)
                if (row.Text("Text") is { Length: > 0 } text)
                    wordTexts.TryAdd(row.UInt("HASH32"), text);
            if (ClientTables.Has("UniqueMapRelicLimits"))
            {
                foreach (var row in ClientTables.Table("UniqueMapRelicLimits"))
                    if (row.Int("Idol") is int word && word >= 0 && word < words.Count)
                        limits[words[word].UInt("HASH32")] = row.Int("Limit");
            }
        }
        UniqueLimits = limits;
        WordTexts = wordTexts;

        var mults = new Dictionary<string, double>(StringComparer.Ordinal);
        if (ClientTables.Has("GoldPriceMultiFromTag") && ClientTables.Has("Tags"))
        {
            var tags = ClientTables.Table("Tags");
            foreach (var row in ClientTables.Table("GoldPriceMultiFromTag"))
                if (row.IntOrNull("Tag") is int tag && tags.Row(tag)?.Text("Id") is { } id) mults[id] = row.Real("Multiplier");
        }
        GoldMultipliers = mults;

        var visuals = new Dictionary<ushort, string>();
        if (ClientTables.Has("ItemVisualIdentity"))
        {
            foreach (var row in ClientTables.Table("ItemVisualIdentity"))
                if (row.IntOrNull("HASH16") is int h && row.Text("DDSFile") is { Length: > 0 } dds
                    && dds.StartsWith("Art/2DItems/Relics/", StringComparison.OrdinalIgnoreCase))
                    visuals[(ushort)h] = dds;
        }
        VisualIcons = visuals;

        StatDescriptionCatalog = ClientTables.Has("stat_descriptions") ? StatDescriptions.Load() : null;
    }

    /// <summary>Why this Idol may not join the ones placed, or null: a unique Idol is limited to its
    /// UniqueMapRelicLimits count (one of each) across both row 62 and row 89. When <paramref name="replaced"/> is the
    /// item being swapped out (or migrated between rows), it is not counted toward the limit.</summary>
    public static string? LimitRefusal(PlayerInventories items, Item idol, InventoryItem? replaced = null)
    {
        if (idol.Rarity != ItemRarity.Unique || idol.NameWords.Count == 0
            || !UniqueLimits.TryGetValue(idol.NameWords[0], out int limit)) return null;
        int placed = items.Items(Row).Concat(items.Items(BoardRow)).Count(i =>
            (replaced is null || i.Id != replaced.Id)
            && i.Item.Rarity == ItemRarity.Unique && i.Item.NameWords.Contains(idol.NameWords[0]));
        return placed >= limit ? $"this unique Idol is limited to {limit}" : null;
    }

    /// <summary>Resolves the real 2D DDS icon path of an Idol from <c>ItemVisualIdentity</c> (handling unique art too).</summary>
    public static string IconPathOf(Item item, ItemCatalog.BaseType baseType)
    {
        if (item.VisualIdentity != 0 && VisualIcons.TryGetValue(item.VisualIdentity, out string? itemIcon))
            return itemIcon;
        if (baseType.VisualIdentity != 0 && VisualIcons.TryGetValue(baseType.VisualIdentity, out string? baseIcon))
            return baseIcon;
        return $"Art/2DItems/Relics/AtlasRelic{baseType.Width}x{baseType.Height}.dds";
    }

    /// <summary>Resolves the display name of an Idol (unique name, rare words, magic affixes, or base name).</summary>
    public static string DisplayNameOf(Item item, ItemCatalog.BaseType baseType, ModCatalog mods)
    {
        if (!item.Identified) return $"{baseType.Name} (Unidentified)";

        if (item.Rarity is ItemRarity.Unique or ItemRarity.Rare && item.NameWords.Count > 0)
        {
            var words = new List<string>(item.NameWords.Count);
            foreach (uint wordHash in item.NameWords)
                if (WordTexts.TryGetValue(wordHash, out string? text) && !string.IsNullOrWhiteSpace(text))
                    words.Add(text);
            if (words.Count > 0) return string.Join(" ", words);
        }

        if (item.Rarity == ItemRarity.Magic)
        {
            string? prefix = null;
            string? suffix = null;
            foreach (var mod in item.Mods)
            {
                if (mod.Section != ModSection.Explicit || mods.ByHash(mod.Hash) is not { Name.Length: > 0 } def) continue;
                if (def.GenerationType == ItemRolls.Prefix) prefix ??= def.Name;
                else if (def.GenerationType == ItemRolls.Suffix) suffix ??= def.Name;
            }
            if (prefix is not null || suffix is not null)
                return string.Join(" ", new[] { prefix, baseType.Name, suffix }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        return baseType.Name;
    }

    /// <summary>Formats all visible modifier lines of a single Idol via <see cref="StatDescriptions"/>.</summary>
    public static string[] FormatItemModLines(Item item, ItemCatalog catalog)
    {
        var lines = new List<string>();
        if (item.Identified && item.Rarity == ItemRarity.Unique && item.NameWords.Count > 0
            && UniqueLimits.TryGetValue(item.NameWords[0], out int limit))
            lines.Add($"Limited to {limit}");
        var implicitStats = SumSectionStats(item, catalog.Mods, ModSection.Enchant, ModSection.Implicit);
        if (implicitStats.Count > 0)
            lines.AddRange(FormatStatLines(implicitStats));

        if (!item.Identified)
        {
            lines.Add("Unidentified — identify to activate modifiers on maps.");
            return [.. lines];
        }

        var explicitStats = SumSectionStats(item, catalog.Mods, ModSection.Explicit, ModSection.Scourge);
        if (explicitStats.Count > 0)
            lines.AddRange(FormatStatLines(explicitStats));

        return [.. lines];
    }

    static Dictionary<uint, int> SumSectionStats(Item item, ModCatalog mods, params ModSection[] sections)
    {
        var result = new Dictionary<uint, int>();
        foreach (var mod in ItemModStats.AllMods(item))
        {
            if (Array.IndexOf(sections, mod.Section) < 0) continue;
            if (mods.ByHash(mod.Hash) is not { } def) continue;
            for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
            {
                uint statId = def.Stats[i].Id;
                result[statId] = (int)Math.Clamp((long)result.GetValueOrDefault(statId) + mod.Values[i], int.MinValue, int.MaxValue);
            }
        }
        return result;
    }

    static readonly Regex StatPlaceholderRegex = new(@"\{(\d+)(?::([^}]*))?\}", RegexOptions.Compiled);

    /// <summary>Formats summed stat values into human-readable PoE stat description lines.</summary>
    public static string[] FormatStatLines(IReadOnlyDictionary<uint, int> stats, int maxLines = 0)
    {
        if (stats.Count == 0) return [];
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, value) in stats)
        {
            if (value == 0) continue;
            string name = Program.Stats.Name(id);
            if (string.IsNullOrWhiteSpace(name)) name = $"stat_{id}";
            byName[name] = value;
        }

        var lines = new List<string>();
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        var descriptions = StatDescriptionCatalog;

        if (descriptions is not null)
        {
            foreach (var (statName, _) in byName)
            {
                if (consumed.Contains(statName)) continue;
                if (descriptions.For(statName) is not { } desc) continue;

                int[] rawValues = new int[desc.Stats.Count];
                bool anyNonZero = false;
                for (int i = 0; i < desc.Stats.Count; i++)
                {
                    int val = byName.GetValueOrDefault(desc.Stats[i]);
                    rawValues[i] = val;
                    if (val != 0) anyNonZero = true;
                }
                if (!anyNonZero) continue;

                StatDescriptions.Variant? matched = null;
                foreach (var variant in desc.Variants)
                {
                    if (MatchesVariant(variant, rawValues))
                    {
                        matched = variant;
                        break;
                    }
                }
                if (matched is null) continue;

                foreach (string s in desc.Stats) consumed.Add(s);
                string formatted = RenderVariant(matched, rawValues);
                foreach (string part in formatted.Replace("\\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = part.Trim();
                    if (trimmed.Length > 0) lines.Add(trimmed);
                }
                if (maxLines > 0 && lines.Count >= maxLines) break;
            }
        }

        if (maxLines <= 0 || lines.Count < maxLines)
        {
            foreach (var (statName, value) in byName)
            {
                if (consumed.Contains(statName)) continue;
                lines.Add(FallbackFormatStat(statName, value));
                if (maxLines > 0 && lines.Count >= maxLines) break;
            }
        }

        return maxLines > 0 && lines.Count > maxLines ? [.. lines.Take(maxLines)] : [.. lines];
    }

    static bool MatchesVariant(StatDescriptions.Variant variant, int[] values)
    {
        for (int i = 0; i < values.Length && i < variant.Conditions.Count; i++)
        {
            if (!MatchesCondition(variant.Conditions[i], values[i])) return false;
        }
        return true;
    }

    static bool MatchesCondition(string cond, int value)
    {
        if (string.IsNullOrEmpty(cond) || cond == "#") return true;
        if (cond.StartsWith('!'))
            return int.TryParse(cond[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int forbidden) && value != forbidden;

        int bar = cond.IndexOf('|');
        if (bar >= 0)
        {
            string lo = cond[..bar];
            string hi = cond[(bar + 1)..];
            if (lo != "#" && int.TryParse(lo, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min) && value < min) return false;
            if (hi != "#" && int.TryParse(hi, NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) && value > max) return false;
            return true;
        }

        return int.TryParse(cond, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exact) && value == exact;
    }

    static string RenderVariant(StatDescriptions.Variant variant, int[] rawValues)
    {
        double[] values = new double[rawValues.Length];
        bool[] isFloat = new bool[rawValues.Length];
        for (int i = 0; i < rawValues.Length; i++) values[i] = rawValues[i];

        foreach (var (handler, statIndex) in variant.Handlers)
        {
            int idx = statIndex - 1;
            if (idx < 0 || idx >= values.Length) continue;
            switch (handler)
            {
                case "negate":
                case "negate_and_double":
                    values[idx] = handler == "negate_and_double" ? -values[idx] * 2.0 : -values[idx];
                    break;
                case "divide_by_one_hundred":
                case "divide_by_one_hundred_2dp":
                case "divide_by_one_hundred_2dp_if_required":
                case "divide_by_one_hundred_and_negate":
                    values[idx] = handler == "divide_by_one_hundred_and_negate" ? -values[idx] / 100.0 : values[idx] / 100.0;
                    isFloat[idx] = true;
                    break;
                case "divide_by_ten_1dp_if_required":
                case "divide_by_ten_0dp":
                case "divide_by_ten":
                    values[idx] /= 10.0;
                    isFloat[idx] = handler != "divide_by_ten_0dp";
                    break;
                case "divide_by_thousand_2dp_if_required":
                case "milliseconds_to_seconds":
                case "milliseconds_to_seconds_2dp":
                case "milliseconds_to_seconds_2dp_if_required":
                case "milliseconds_to_seconds_0dp":
                    values[idx] /= 1000.0;
                    isFloat[idx] = handler != "milliseconds_to_seconds_0dp";
                    break;
                case "per_minute_to_per_second":
                case "per_minute_to_per_second_2dp":
                case "per_minute_to_per_second_2dp_if_required":
                case "per_minute_to_per_second_0dp":
                    values[idx] /= 60.0;
                    isFloat[idx] = handler != "per_minute_to_per_second_0dp";
                    break;
                case "multiply_by_four":
                    values[idx] *= 4.0;
                    break;
                case "times_twenty":
                    values[idx] *= 20.0;
                    break;
                case "add_one_hundred":
                    values[idx] += 100.0;
                    break;
                case "plus_two_hundred":
                    values[idx] += 200.0;
                    break;
                case "60%_of_value":
                    values[idx] = Math.Floor(values[idx] * 0.6);
                    break;
                case "30%_of_value":
                    values[idx] = Math.Floor(values[idx] * 0.3);
                    break;
            }
        }

        string rendered = StatPlaceholderRegex.Replace(variant.Text, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                || idx < 0 || idx >= values.Length)
                return match.Value;
            string spec = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
            bool signed = spec.Contains('+', StringComparison.Ordinal);
            double v = values[idx];
            string sign = signed && v > 0 ? "+" : string.Empty;
            if (!isFloat[idx] || Math.Abs(v - Math.Round(v)) < 1e-6)
                return sign + ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return sign + v.ToString("0.##", CultureInfo.InvariantCulture);
        });
        return rendered.Replace("%%", "%", StringComparison.Ordinal);
    }

    static string FallbackFormatStat(string statName, int value)
    {
        bool pct = statName.EndsWith("_+%", StringComparison.Ordinal) || statName.EndsWith("_pct", StringComparison.Ordinal);
        string clean = statName
            .Replace("_+%", string.Empty, StringComparison.Ordinal)
            .Replace("_pct", string.Empty, StringComparison.Ordinal)
            .Replace("_", " ", StringComparison.Ordinal)
            .Trim();
        string sign = value > 0 ? "+" : string.Empty;
        return pct ? $"{sign}{value}% {clean}" : $"{sign}{value} {clean}";
    }

    /// <summary>The stats only Idols give, at the game's hand-overs. Endless Tide (a unique Idol): "#% less Beyond
    /// Portal merging radius", the rolled value.</summary>
    public static int BeyondMergeRadiusFinal(Player player, Func<uint, int> get) => get(Stat.MapBeyondPortalSearchRadiusPlusPctFinal);

    /// <summary>"#% chance for 20 additional Rogue Exiles" (an Idol prefix): rolled with the encounter's own draws.</summary>
    public static int AdditionalRogueExiles(Player player, Func<uint, int> get, Random rng) =>
        get(Stat.MapSpawn20AdditionalExilesChancePct) is int chance and > 0 && rng.Next(100) < chance ? 20 : 0;

    // One reference, so a reader never sees the catalogues of one build with the families of another.
    sealed record FamilyStats(AtlasPassives? Normal, AtlasPassives? HardMode, Dictionary<uint, string> Families);
    static FamilyStats familyStats = new(null, null, []);

    /// <summary>The Atlas passive families these stats belong to, of the families with a league block: Idols carry the
    /// Atlas passives' stats, so a map that holds one gets the block a node of that family gives. [inferred] A stat
    /// counts for a family when a node of it grants the stat (both catalogues), not when nodes of two families do or a
    /// MapFragmentMods row's mod does (a scarab's own stats turn on no block).</summary>
    public static IReadOnlySet<string> AtlasFamilies(IReadOnlyDictionary<uint, int> stats)
    {
        var known = familyStats;
        var (normal, hardMode) = (AtlasPassiveNodes, HardModeAtlasPassives);
        if (!ReferenceEquals(known.Normal, normal) || !ReferenceEquals(known.HardMode, hardMode))
        {
            var fragmentMods = new HashSet<int>();
            foreach (var row in ClientTables.TableOrEmpty("MapFragmentMods"))
                foreach (int mod in row.Ints("ModsKeys")) fragmentMods.Add(mod);
            var fragmentStats = new HashSet<uint>();
            if (fragmentMods.Count > 0)
                foreach (var row in ClientTables.TableOrEmpty("Mods"))
                    if (fragmentMods.Contains(row.Index))
                        for (int i = 1; i <= 8 && row.IntOrNull($"StatsKey{i}") is int stat; i++) fragmentStats.Add((uint)stat + 1);
            var families = new Dictionary<uint, string>();
            var shared = new HashSet<uint>();
            foreach (var node in (normal?.Nodes ?? []).Concat(hardMode?.Nodes ?? []))
            {
                string family = global::AtlasStats.Family(node);
                if (!MapLeagueBlockFamilies.Contains(family)) continue;
                foreach (var (key, _) in node.Stats)
                {
                    if (fragmentStats.Contains(key)) continue;
                    if (!families.TryAdd(key, family) && families[key] != family) shared.Add(key);
                }
            }
            foreach (uint key in shared) families.Remove(key);
            familyStats = known = new(normal, hardMode, families);
        }
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, value) in stats)
            if (value != 0 && known.Families.TryGetValue(id, out string? family)) held.Add(family);
        return held;
    }

    /// <summary>The map's modifiers with the Idols' stats added: unscaled, as the device's fragments are, so the map's
    /// modifier effect does not multiply them. The map names the Atlas families its stats belong to.</summary>
    public static MapMods With(MapMods mods, IReadOnlyDictionary<uint, int> idols)
    {
        static Dictionary<uint, int> Added(IReadOnlyDictionary<uint, int> to, IReadOnlyDictionary<uint, int> more)
        {
            var sum = new Dictionary<uint, int>(to);
            foreach (var (stat, value) in more)
                sum[stat] = (int)Math.Clamp((long)sum.GetValueOrDefault(stat) + value, int.MinValue, int.MaxValue);
            return sum;
        }
        // A map without a breakdown is composed from its flat stats alone: it stays without one.
        bool flat = mods.ExplicitMods.Count == 0 && mods.Implicit.Count == 0 && mods.Fragments.Count == 0;
        var stats = Added(mods.Stats, idols);
        return new MapMods(stats, mods.Quality)
        {
            AtlasFamilies = mods.AtlasFamilies.Union(AtlasFamilies(stats)).ToHashSet(StringComparer.Ordinal),
            ExplicitMods = mods.ExplicitMods, ExplicitModKinds = mods.ExplicitModKinds, Implicit = mods.Implicit,
            Fragments = flat ? mods.Fragments : Added(mods.Fragments, idols),
            FragmentCount = mods.FragmentCount, ScarabCount = mods.ScarabCount, ScarabKinds = mods.ScarabKinds,
            MapRarity = mods.MapRarity, Corrupted = mods.Corrupted, ContentFlags = mods.ContentFlags,
        };
    }

    // GGG does not publish the Idols' drop rates: these are the server's own. A kill in a map drops an Idol with this
    // chance in 10,000 by the monster's rarity, three in four magic and the rest rare, the small bases more often.
    // One Idol in UniqueShare is a unique one instead, each as likely as the next.
    const int UniqueShare = 50;
    static int Chance(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Unique => 3000, MonsterRarity.Rare => 500, MonsterRarity.Magic => 120, _ => 40,
    };

    static readonly (string Id, int Weight)[] Bases =
    [
        ("Metadata/Items/Relics/AtlasRelic1x1", 40), ("Metadata/Items/Relics/AtlasRelic1x2", 20),
        ("Metadata/Items/Relics/AtlasRelic2x1", 20), ("Metadata/Items/Relics/AtlasRelic1x3", 8),
        ("Metadata/Items/Relics/AtlasRelic3x1", 8), ("Metadata/Items/Relics/AtlasRelic2x2", 4),
    ];

    /// <summary>The Idol a kill drops, unidentified, or null: a base whose drop level the monster has reached, at the
    /// monster's level.</summary>
    public static Item? Drop(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, int level, MonsterRarity rarity, double rate, Random random)
    {
        if (random.NextDouble() * 10_000 >= Chance(rarity) * rate) return null;
        if (random.Next(UniqueShare) == 0 && Unique(catalog, uniques, level, random) is { } unique) return unique;
        var bases = Bases.Select(b => (Type: catalog.Find(b.Id), b.Weight))
            .Where(b => b.Type is { Supported: true } type && type.DropLevel <= level).ToList();
        int total = bases.Sum(b => b.Weight);
        if (total == 0) return null;
        int pick = random.Next(total);
        var chosen = bases.First(b => (pick -= b.Weight) < 0).Type!;
        var item = ItemCatalog.Create(chosen, random: random) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
        return rolls.Roll(item, random.Next(4) == 0 ? ItemRarity.Rare : ItemRarity.Magic, random) with { Identified = false };
    }

    /// <summary>A unique Idol, unidentified: one of the uniques on an Idol base whose drop level the monster has reached.</summary>
    public static Item? Unique(ItemCatalog catalog, UniqueCatalog uniques, int level, Random random)
    {
        var pool = uniques.All.Where(d => catalog.Find(d.BaseTypeId) is { Supported: true } type && IsIdol(type) && type.DropLevel <= level).ToList();
        if (pool.Count == 0 || uniques.Create(pool[random.Next(pool.Count)], random) is not { } made) return null;
        return made with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false };
    }

    // ---- Gambling ------------------------------------------------------------------------------------------------------

    /// <summary>Faustus, in Kingsmarch and in the hideout: the Idols are gambled at the Kingsmarch black market only.</summary>
    public static bool GamblesIdols(string npc) => npc.StartsWith("Metadata/NPC/League/Kalguur/VillageFaustus", StringComparison.Ordinal);

    // The client's "Random … Idol" rows (HiddenItem, BaseItemTypes 5236 to 5241) and the Idol each gives.
    static readonly (string Shown, string Idol)[] GambleBases =
    [
        ("Metadata/Items/Relics/AtlasRelic1x1Gamble", "Metadata/Items/Relics/AtlasRelic1x1"),
        ("Metadata/Items/Relics/AtlasRelic1x2Gamble", "Metadata/Items/Relics/AtlasRelic1x2"),
        ("Metadata/Items/Relics/AtlasRelic2x1Gamble", "Metadata/Items/Relics/AtlasRelic2x1"),
        ("Metadata/Items/Relics/AtlasRelic1x3Gamble", "Metadata/Items/Relics/AtlasRelic1x3"),
        ("Metadata/Items/Relics/AtlasRelic3x1Gamble", "Metadata/Items/Relics/AtlasRelic3x1"),
        ("Metadata/Items/Relics/AtlasRelic2x2Gamble", "Metadata/Items/Relics/AtlasRelic2x2"),
    ];

    // GoldPriceMultiFromTag: the client's gold value multiplier of each Idol size (atlas_relic_small 1.2 to
    // atlas_relic_very_large 2.5), by Tags Id.
    static Dictionary<string, double> GoldMultipliers = new(StringComparer.Ordinal);

    /// <summary>
    /// The gold price of gambling for an Idol. GGG's is not published: ours is the 3.29 ring price at the window's
    /// pricing level (poewiki's formula, 90.74 × 1.047^L, L from 4 to 83) times the Idol size's GoldPriceMultiFromTag
    /// multiplier.
    /// </summary>
    public static uint GamblePrice(ItemCatalog.BaseType idol, int priceLevel)
    {
        double multiplier = idol.Tags.Select(t => GoldMultipliers.GetValueOrDefault(t)).DefaultIfEmpty(0).Max();
        double ring = 90.74 * Math.Pow(1.047, Math.Clamp(priceLevel, 4, 83));
        return (uint)Math.Max(1, Math.Truncate(ring * (multiplier > 0 ? multiplier : 1)));
    }

    /// <summary>The Idol offers of a gamble window: the sizes whose drop level the character has reached, priced at
    /// <paramref name="priceLevel"/> (defaulting to <paramref name="characterLevel"/>).</summary>
    public static IEnumerable<(ItemCatalog.BaseType Shown, ItemCatalog.BaseType Idol, uint Gold)> GambleOffers(
        ItemCatalog catalog, int characterLevel, int? priceLevel = null)
    {
        int pricing = Math.Max(characterLevel, priceLevel ?? characterLevel);
        foreach (var (shown, idol) in GambleBases)
            if (catalog.Find(shown) is { Supported: true } s && s.Id == shown && catalog.Find(idol) is { Supported: true } i && i.Id == idol
                && i.DropLevel <= characterLevel)
                yield return (s, i, GamblePrice(i, pricing));
    }

    /// <summary>
    /// A gambled Idol of this base, identified: one in <see cref="UniqueShare"/> a unique of the base when it has one, else
    /// two in three rare (gambling gives rares more often than drops do) and the rest magic, at the character's level
    /// (68 at least, 83 at most) plus 0 to 2.
    /// </summary>
    public static Item? Gamble(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, ItemCatalog.BaseType idol, int characterLevel, Random random)
    {
        int itemLevel = Math.Clamp(characterLevel, idol.DropLevel, 83) + random.Next(3);
        if (random.Next(UniqueShare) == 0)
        {
            var pool = uniques.All.Where(d => d.BaseTypeId == idol.Id).ToList();
            if (pool.Count > 0 && uniques.Create(pool[random.Next(pool.Count)], random) is { } made)
                return made with { ItemLevel = (byte)itemLevel, Identified = true };
        }
        var item = ItemCatalog.Create(idol, random: random) with { ItemLevel = (byte)itemLevel };
        return rolls.Roll(item, random.Next(3) == 0 ? ItemRarity.Magic : ItemRarity.Rare, random) with { Identified = true };
    }
}
