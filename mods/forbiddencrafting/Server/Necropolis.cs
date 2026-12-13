using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Necropolis Orb: an Exalted Orb whose new modifier is one of the Necropolis league's haunted modifiers. The pool is
/// read from the game's data: every item modifier (prefix or suffix) with a spawn weight on a <c>necropolis_*</c> tag.
/// Only the kinds of item the league gave them (helmets, body armours, gloves, boots), by their own weights, values,
/// levels and families; a magic or rare item with a free prefix or suffix, like the Exalted Orb (a magic one holds
/// one of each). Modifiers the server cannot run yet are left out by the settings' list.
/// </summary>
public static class Necropolis
{
    public sealed record Rules(string[] Excluded);

    /// <summary>The kind of item each haunted tag belongs to.</summary>
    public static readonly IReadOnlyDictionary<string, string> TagOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Helmet"] = "necropolis_helmet",
        ["Body Armour"] = "necropolis_body_armour",
        ["Gloves"] = "necropolis_gloves",
        ["Boots"] = "necropolis_boots",
    };

    static readonly ConditionalWeakTable<ModCatalog, List<ModCatalog.Mod>> Pools = new();

    /// <summary>Every haunted modifier in the data, the excluded ones included.</summary>
    public static List<ModCatalog.Mod> Pool(ModCatalog mods) => Pools.GetValue(mods, m => [.. m.All.Where(mod =>
        mod.Domain == 1 && mod.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix && mod.Stats.Count > 0
        && mod.SpawnWeights.Any(w => w.Weight > 0 && w.Tag.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase)))]);

    public static Awakening.Outcome Apply(Item item, ItemCatalog catalog, ItemRolls rolls, Rules rules, Random rng)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) return new(null, "needs a magic or rare item");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted || item.Mirrored) return new(null, "the item cannot be modified");
        if (catalog.ByHash(item.TypeHash) is not { Unmodifiable: false } type || !TagOf.TryGetValue(type.Class, out string? tag))
            return new(null, "only helmets, body armours, gloves and boots can be haunted");

        var explicits = item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => catalog.Mods.ByHash(m.Hash)).ToList();
        var (maxPrefix, maxSuffix) = item.Rarity == ItemRarity.Rare ? rolls.RareMaxAffixes(item) : (1, 1);
        bool prefixOpen = explicits.Count(m => m?.GenerationType == ItemRolls.Prefix) < maxPrefix;
        bool suffixOpen = explicits.Count(m => m?.GenerationType == ItemRolls.Suffix) < maxSuffix;
        if (!prefixOpen && !suffixOpen) return new(null, "the item has no free prefix or suffix");

        var have = item.Mods.Select(m => m.Hash).ToHashSet();
        var families = explicits.SelectMany(m => m?.Families ?? []).ToHashSet();
        var excluded = rules.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tags = new HashSet<string> { tag };
        var open = Pool(catalog.Mods)
            .Where(m => !excluded.Contains(m.Id) && !have.Contains(m.Hash) && !m.Families.Any(families.Contains) && m.Level <= item.ItemLevel
                && (m.GenerationType == ItemRolls.Prefix ? prefixOpen : suffixOpen))
            .Select(m => (Mod: m, Weight: m.WeightFor(tags))).Where(p => p.Weight > 0).ToList();
        if (open.Count == 0) return new(null, "no haunted modifier fits this item");

        int at = rng.Next(open.Sum(p => p.Weight));
        var pick = open.First(p => (at -= p.Weight) < 0).Mod;
        var rolled = pick.Roll(ModSection.Explicit, rng);
        return new(item with { Mods = [.. item.Mods, rolled] }, $"haunted the item with {ModText.Of(rolled, catalog.Mods)}");
    }
}
