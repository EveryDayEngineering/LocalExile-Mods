// Derived from Exciting Items (excitingitems 1.1.0) by marshmellion, with fixes by evrydayjunglist and Wrathen,
// LocalExile-Mods commit cd5366c, mods/excitingitems/Server/ExcitingItems.cs. Licensed under the Apache License,
// Version 2.0.
// Modified by Gerden for Forbidden Crafting: the pool, placement and weights are Exciting Items'; the orb, its limit and
// replacement, the kinds of item and the extra-implicit rules are new. See docs/PROVENANCE.md.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Orb of Awakening: one unique item's modifier as an extra implicit, from the pool Exciting Items draws its unique
/// implicits from. The pool, its placement rules (wild, thematic, sanity) and its weights (a modifier of a rarer unique
/// comes up less often, by the live drop weights, so NoMoreT0's too) are Exciting Items' own, taken as they are; the
/// pool is built from the game's data, never a list. Explicits, the base's and the unique's own implicits, enchants and
/// Crucible are never touched.
/// An extra implicit is an implicit that is a unique's explicit modifier and not the base's or the unique's own
/// implicit: one Exciting Items or this orb added, or one Siphoning moved here.
/// </summary>
public static class Awakening
{
    public sealed record Rules(string Mode, bool RarityWeights, int Max, bool ReplaceAtLimit, string[] Rarities, string[] Items);

    public sealed record Outcome(Item? Item, string Message);

    public static Outcome Apply(Item item, ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops, Rules rules, Random rng)
    {
        if (!rules.Rarities.Contains(item.Rarity.ToString(), StringComparer.OrdinalIgnoreCase))
            return new(null, "needs a " + string.Join(", ", rules.Rarities.OfType<string>().Select(r => r.ToLowerInvariant())) + " item");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted) return new(null, "the item is corrupted");
        if (catalog.ByHash(item.TypeHash) is not { } type || !Target(type))
            return new(null, "this kind of item cannot be awakened");
        bool jewel = JewelClasses.Contains(type.Class);
        if (!rules.Items.Contains(jewel ? "jewels" : "gear", StringComparer.OrdinalIgnoreCase))
            return new(null, (jewel ? "jewels" : "gear") + " cannot be awakened (settings)");

        var pool = Pool(catalog, uniques, drops);
        var extras = ExtraImplicits(item, type, catalog, uniques, pool);
        var mods = item.Mods.ToList();
        ItemMod? replaced = null;
        int at;
        if (extras.Count >= rules.Max)
        {
            if (!rules.ReplaceAtLimit)
                return new(null, $"the item already has {extras.Count} extra implicit{(extras.Count == 1 ? "" : "s")} (at most {rules.Max})");
            at = extras[rng.Next(extras.Count)];
            replaced = mods[at];
            mods.RemoveAt(at);
        }
        else
        {
            at = mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
            if (at == 0) at = mods.FindIndex(m => m.Section == ModSection.Explicit) is int first and >= 0 ? first : mods.Count;
        }

        var have = item.Mods.Select(m => m.Hash).ToHashSet();
        var families = new HashSet<int>(mods.SelectMany(m => catalog.Mods.ByHash(m.Hash)?.Families ?? []));
        var open = pool.Where(s => !have.Contains(s.Mod.Hash) && !s.Mod.Families.Any(families.Contains) && Fits(s, type, rules.Mode, catalog)).ToList();
        if (open.Count == 0) return new(null, "no unique modifier fits this item");
        var source = Pick(open, rng, rules.RarityWeights);
        var rolled = source.Mod.Roll(ModSection.Implicit, rng, stat => source.Ranges.TryGetValue(stat, out var range) ? range : null);
        mods.Insert(at, rolled);
        string text = $"awakened {ModText.Of(rolled, catalog.Mods)} (from {source.Unique})"
            + (replaced is null ? "" : $", replacing {ModText.Of(replaced, catalog.Mods)}");
        return new(item with { Mods = mods }, text);
    }

    /// <summary>The base's and (on a unique) the unique's own implicits: never extra, never touched.</summary>
    public static HashSet<ushort> NaturalImplicits(Item item, ItemCatalog.BaseType type, ItemCatalog catalog, UniqueCatalog uniques)
    {
        var natural = (type.Implicits ?? []).Select(m => m.Hash).ToHashSet();
        if (item.Rarity == ItemRarity.Unique)
            foreach (var d in uniques.All.Where(d => catalog.Find(d.BaseTypeId)?.Hash == item.TypeHash))
                foreach (string id in d.Implicits ?? [])
                    if (catalog.Mods.ById(id) is { } own) natural.Add(own.Hash);
        return natural;
    }

    /// <summary>The indexes of the item's extra implicits (see the class).</summary>
    public static List<int> ExtraImplicits(Item item, ItemCatalog.BaseType type, ItemCatalog catalog, UniqueCatalog uniques, IReadOnlyList<Source> pool)
    {
        var poolIds = pool.Select(s => s.Mod.Hash).ToHashSet();
        var natural = NaturalImplicits(item, type, catalog, uniques);
        return [.. item.Mods.Select((m, i) => (m, i))
            .Where(p => p.m.Section == ModSection.Implicit && poolIds.Contains(p.m.Hash) && !natural.Contains(p.m.Hash)).Select(p => p.i)];
    }

    // ---- Exciting Items' pool and placement, as it has them (no blacklist) ----

    static readonly string[] SlotWords =
    [
        "local_", "socketed", "ring", "amulet", "belt", "quiver", "shield", "off_hand", "main_hand", "weapon", "boots",
        "gloves", "helmet", "body_armour", "flask", "jewel", "wand", "bow", "staff", "sword", "axe", "mace", "claw",
        "dagger", "sceptre", "one_hand", "two_hand", "dual_wield", "wielding", "while_holding", "unarmed", "this_item",
        "item_", "radius", "passive",
    ];
    public static readonly HashSet<string> JewelClasses = new(StringComparer.OrdinalIgnoreCase) { "Jewel", "AbyssJewel" };
    static readonly HashSet<string> NotGear = new(StringComparer.OrdinalIgnoreCase)
        { "Jewel", "AbyssJewel", "AnimalCharm", "Map", "MapFragment", "Relic", "SanctumRelic", "Tincture" };

    [Flags] public enum Theme { None = 0, Offence = 1, Defence = 2, Speed = 4, Ailment = 8, Scaling = 16, Utility = 32 }

    public sealed class Source(ModCatalog.Mod mod, bool bound, Dictionary<int, (int Min, int Max)> ranges, string unique, Theme theme)
    {
        public ModCatalog.Mod Mod => mod;
        public bool Bound => bound;
        public Dictionary<int, (int Min, int Max)> Ranges => ranges;
        public string Unique => unique;
        public Theme Theme => theme;
        public HashSet<string> Classes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Jewel => Classes.Overlaps(JewelClasses);
        public bool Gear => Classes.Any(c => !NotGear.Contains(c));
        public double Weight;
    }

    public static bool Target(ItemCatalog.BaseType type) => type.Components.Contains("Mods") && !type.Components.Contains("Flask")
        && !type.Components.Contains("Map") && !type.Components.Contains("MapKey")
        && (JewelClasses.Contains(type.Class) ? !type.Id.Contains("PassiveTreeExpansion") && !type.Id.Contains("Timeless") : !NotGear.Contains(type.Class));

    static readonly (Theme Theme, Regex Words)[] Themes =
    [
        (Theme.Speed, new(@"movement_velocity|movement_speed|onslaught|phasing|flask_effect|action_speed")),
        (Theme.Ailment, new(@"ailment|ignite|chill|freez|shock|poison|bleed|stun|curse|elusive|blind|maim|hinder|avoid_|immun|_on_self")),
        (Theme.Scaling, new(@"_per_|per_\d|for_each|_charge|charges|aura|reservation|gem_level|_gems_|socketed|minion|totem|brand")),
        (Theme.Defence, new(@"life|energy_shield|armour|evasion|resist|block|suppress|damage_taken|damage_reduction|regenerat|recoup|fortif|dodge|recover|leech_from")),
        (Theme.Offence, new(@"damage|attack_speed|cast_speed|critical|penetrat|accuracy|projectile|area_of_effect|chain|pierce|impale|skill_effect_duration|added_")),
    ];

    static Theme ThemeOf(ModCatalog.Mod mod)
    {
        string words = string.Join(' ', mod.Stats.Select(s => s.Name)).ToLowerInvariant();
        var theme = Theme.None;
        foreach (var (t, regex) in Themes) if (regex.IsMatch(words)) theme |= t;
        if (theme.HasFlag(Theme.Offence) && Regex.IsMatch(words, "damage_taken|damage_reduction") && !Regex.IsMatch(words, @"damage_\+%|added_|_damage_%")) theme &= ~Theme.Offence;
        return theme == Theme.None ? Theme.Utility : theme;
    }

    static Theme Wants(ItemCatalog.BaseType type) => type.Class switch
    {
        "Gloves" or "Quiver" => Theme.Offence,
        "Body Armour" or "Shield" => Theme.Defence,
        "Boots" => Theme.Speed | Theme.Ailment,
        "Helmet" => Theme.Defence | Theme.Scaling,
        "Amulet" or "Ring" or "Belt" => Theme.Utility,
        _ => type.Tags.Contains("weapon") ? Theme.Offence : Theme.Utility,
    };

    static readonly ConditionalWeakTable<ItemCatalog, List<Source>> Pools = new();

    /// <summary>Every unique's modifiers, once per data set: which kinds of item have each, and how it rolls there. The
    /// weights are read when the pool is first built (by an orb use, when the drop tables are in place).</summary>
    public static List<Source> Pool(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops? drops) => Pools.GetValue(catalog, _ =>
    {
        var byId = new Dictionary<string, Source>(StringComparer.Ordinal);
        foreach (var unique in uniques.All)
        {
            string? baseClass = catalog.Find(unique.BaseTypeId)?.Class;
            var ids = unique.Mods.Concat(unique.Variants?.SelectMany(v => v.Mods) ?? []);
            foreach (string modId in ids.Distinct())
            {
                if (catalog.Mods.ById(modId) is not { Stats.Count: > 0 } mod) continue;
                if (!byId.TryGetValue(modId, out var source))
                {
                    string words = (mod.Id + " " + string.Join(' ', mod.Stats.Select(s => s.Name))).ToLowerInvariant();
                    bool bound = mod.Stats.Any(s => s.Local) || SlotWords.Any(words.Contains);
                    var ranges = (unique.Ranges ?? []).Where(r => r.Mod == modId && !r.Implicit)
                        .GroupBy(r => r.Stat).ToDictionary(g => g.Key, g => (g.First().Min, g.First().Max));
                    byId[modId] = source = new(mod, bound, ranges, unique.Name, ThemeOf(mod));
                }
                if (baseClass is not null) source.Classes.Add(baseClass);
                source.Weight = Math.Max(source.Weight, drops?.UniqueWeight(unique.Name) ?? 0);
            }
        }
        var pool = byId.Values.Where(s => s.Classes.Count > 0).ToList();
        double rarest = pool.Where(s => s.Weight > 0).Select(s => s.Weight).DefaultIfEmpty(1).Min();
        foreach (var source in pool) if (source.Weight <= 0) source.Weight = rarest;
        return pool;
    });

    static bool Fits(Source source, ItemCatalog.BaseType type, string mode, ItemCatalog catalog)
    {
        mode = mode.ToLowerInvariant();
        if (Rule(source, type, mode)) return true;
        if (Placeable(catalog, source, mode)) return false;
        if (mode != "wild" && Rule(source, type, "wild")) return true;
        return !Placeable(catalog, source, "wild") && JewelClasses.Contains(type.Class) == source.Jewel;
    }

    static bool Rule(Source source, ItemCatalog.BaseType type, string mode)
    {
        bool jewel = JewelClasses.Contains(type.Class);
        if (jewel ? !source.Jewel : !source.Gear) return false;
        if (source.Classes.Contains(type.Class)) return true;
        if (source.Bound) return false;
        return mode switch
        {
            "sanity" => false,
            "thematic" => jewel || (source.Theme & Wants(type)) != 0,
            _ => true,
        };
    }

    static readonly ConditionalWeakTable<ItemCatalog, Dictionary<(Source, string), bool>> PlaceableCache = new();
    static readonly ConditionalWeakTable<ItemCatalog, List<ItemCatalog.BaseType>> SlotCache = new();

    static bool Placeable(ItemCatalog catalog, Source source, string mode)
    {
        var known = PlaceableCache.GetValue(catalog, _ => new());
        lock (known)
        {
            if (!known.TryGetValue((source, mode), out bool placeable))
                known[(source, mode)] = placeable = Slots(catalog).Any(t => Rule(source, t, mode));
            return placeable;
        }
    }

    static List<ItemCatalog.BaseType> Slots(ItemCatalog catalog) => SlotCache.GetValue(catalog, c =>
    {
        var slots = new List<ItemCatalog.BaseType>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int row = 0; c.Row(row) is { } t; row++)
            if (Target(t) && (JewelClasses.Contains(t.Class) || ItemDrops.EquipmentClasses.Contains(t.Class) && ItemDrops.Droppable(t)) && seen.Add(t.Class))
                slots.Add(t);
        return slots;
    });

    static Source Pick(List<Source> pool, Random rng, bool weights)
    {
        if (!weights) return pool[rng.Next(pool.Count)];
        double at = rng.NextDouble() * pool.Sum(s => s.Weight);
        foreach (var s in pool) if ((at -= s.Weight) < 0) return s;
        return pool[^1];
    }
}
