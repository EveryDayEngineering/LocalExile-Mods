using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Scourge Orb: one of the Scourge league's beneficial modifiers (the <c>HellscapeUpside*</c> item modifiers, Scourge
/// Benefit, which the game's data still has) in the item's own Scourge list, the league's separate layer the client shows
/// as orange lines. Nothing else on the item changes and it is not corrupted. Up to <see cref="Rules.MaxMods"/> of them;
/// at the limit one of them is rerolled (or the orb refuses). The tiers are the league's: a modifier needs its level
/// (tier 1 from item level 1, tier 2 from 45, tiers 3 and 4 from 68). Classic rolls by the league's weights for the
/// item's tags; NoLimit takes any modifier, by its own weight, on any equipment where it does something: a modifier with
/// a local stat stays on the kind of item (weapon, armour, shield …) it was made for. Modifiers the server cannot run
/// yet are left out by the settings' list.
/// </summary>
public static class Scourge
{
    public sealed record Rules(string Mode, int MaxMods, bool Replace, string[] Excluded);

    const string Prefix = "HellscapeUpside";
    const int Benefit = 24;

    /// <summary>A beneficial modifier, its weight in NoLimit (its largest weight), and the kinds of item it belongs to.</summary>
    public sealed record Source(ModCatalog.Mod Mod, int AnyWeight, bool Local, IReadOnlySet<string> Kinds);

    static readonly ConditionalWeakTable<ItemCatalog, List<Source>> Pools = new();

    /// <summary>Equipment the league scourged: a base with one of the beneficial modifiers' own tags (not "default", which
    /// jewels and flasks have too, nor maps'), fishing rods aside.</summary>
    public static bool IsGear(ItemCatalog.BaseType t, ModCatalog mods) => ItemDrops.EquipmentClasses.Contains(t.Class) && t.Class != "FishingRod"
        && t.Tags.Overlaps(GearTags.GetValue(mods, m => [.. m.All.Where(IsBenefit).SelectMany(x => x.SpawnWeights)
            .Where(w => w.Weight > 0 && w.Tag is not ("default" or "map" or "fishing_rod")).Select(w => w.Tag)]));

    static readonly ConditionalWeakTable<ModCatalog, HashSet<string>> GearTags = new();

    static bool IsBenefit(ModCatalog.Mod m) => m.Domain == 1 && m.GenerationType == Benefit && m.Id.StartsWith(Prefix, StringComparison.Ordinal) && m.Stats.Count > 0;

    /// <summary>The kinds of item a base counts as for local stats: weapon, armour (shields too) or shield, else its class.</summary>
    static IEnumerable<string> KindsOf(ItemCatalog.BaseType t) =>
        t.Tags.Contains("weapon") ? ["weapon"]
        : t.Class == "Shield" ? ["shield", "armour"]
        : t.Tags.Contains("armour") ? ["armour"]
        : [t.Class];

    /// <summary>Every beneficial Scourge modifier an item could get (maps' ones left out), the excluded ones included.</summary>
    public static List<Source> Pool(ItemCatalog items) => Pools.GetValue(items, catalog =>
    {
        // A spawn tag's kinds: the kinds of the gear bases that have it (a shield counts as a shield only here).
        var gear = catalog.All.Where(t => IsGear(t, catalog.Mods)).ToList();
        var tagKinds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var t in gear)
            foreach (string tag in t.Tags)
                (tagKinds.TryGetValue(tag, out var set) ? set : tagKinds[tag] = []).Add(KindsOf(t).First());
        var list = new List<Source>();
        foreach (var mod in catalog.Mods.All.Where(IsBenefit))
        {
            var weights = mod.SpawnWeights.Where(w => w.Weight > 0 && w.Tag != "map").ToList();
            if (weights.Count == 0) continue;
            var kinds = weights.SelectMany(w => w.Tag == "default" ? tagKinds.Values.SelectMany(k => k)
                : tagKinds.GetValueOrDefault(w.Tag) ?? []).ToHashSet(StringComparer.Ordinal);
            list.Add(new(mod, weights.Max(w => w.Weight), mod.Stats.Any(s => s.Local), kinds));
        }
        return list;
    });

    public static bool IsScourge(ItemMod m, ModCatalog mods) =>
        m.Section == ModSection.Scourge && mods.ByHash(m.Hash) is { } row && row.Id.StartsWith(Prefix, StringComparison.Ordinal);

    public static Awakening.Outcome Apply(Item item, ItemCatalog catalog, Rules rules, Random rng)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare or ItemRarity.Unique)) return new(null, "needs a magic, rare or unique item");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted || item.Mirrored) return new(null, "the item cannot be modified");
        if (catalog.ByHash(item.TypeHash) is not { } type || type.Unmodifiable || !IsGear(type, catalog.Mods)) return new(null, "only equipment can be scourged");

        int max = Math.Clamp(rules.MaxMods, 1, 3);
        var mods = item.Mods.ToList();
        var ours = mods.Select((m, i) => (m, i)).Where(p => IsScourge(p.m, catalog.Mods)).ToList();
        int? replaced = null;
        if (ours.Count >= max)
        {
            if (!rules.Replace) return new(null, $"the item already has {ours.Count} scourge modifier{(ours.Count == 1 ? "" : "s")} (at most {max})");
            replaced = ours[rng.Next(ours.Count)].i;
        }

        bool classic = !rules.Mode.Equals("nolimit", StringComparison.OrdinalIgnoreCase);
        var kinds = KindsOf(type).ToHashSet(StringComparer.Ordinal);
        var excluded = rules.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // One modifier per family in the Scourge list (the one being rerolled leaves its family free).
        var taken = ours.Where(p => p.i != replaced).SelectMany(p => catalog.Mods.ByHash(p.m.Hash)?.Families ?? []).ToHashSet();
        var open = new List<(ModCatalog.Mod Mod, int Weight)>();
        foreach (var s in Pool(catalog))
        {
            if (excluded.Contains(s.Mod.Id) || s.Mod.Level > item.ItemLevel || s.Mod.Families.Any(taken.Contains)) continue;
            int weight = classic ? s.Mod.WeightFor(type.Tags)
                : !s.Local || s.Kinds.Overlaps(kinds) ? s.AnyWeight : 0;
            if (weight > 0) open.Add((s.Mod, weight));
        }
        if (open.Count == 0) return new(null, "no scourge modifier fits this item");

        int roll = rng.Next(open.Sum(o => o.Weight));
        var pick = open.First(o => (roll -= o.Weight) < 0).Mod;
        var rolled = pick.Roll(ModSection.Scourge, rng);
        string message = $"scourged the item with {ModText.Of(rolled, catalog.Mods)}";
        if (replaced is int at)
        {
            message += $", replacing {ModText.Of(mods[at], catalog.Mods)}";
            mods[at] = rolled;
        }
        else mods.Add(rolled);
        return new(item with { Mods = mods }, message);
    }
}
