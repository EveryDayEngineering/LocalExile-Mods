using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Rune Orb: one of the Settlers league's runesmithing enchantments (the <c>Village*</c> item modifiers, which the game's
/// data still has) as a weapon's enchant, the one it had from this orb replaced. Every other modifier, the sockets and
/// the Crucible tree stay. Classic keeps the league's rule that the two-handed variants (a <c>TwoHand</c> modifier and
/// the one-handed modifiers of its family) go on their own kind of weapon; NoLimit puts any of them on any weapon. Every
/// modifier left alike (no weights in the data). Modifiers the server cannot run yet are left out by the settings' list.
/// </summary>
public static class Rune
{
    public sealed record Rules(string Mode, string[] Excluded);

    const string Prefix = "Village";
    static readonly HashSet<string> NotRunes = new(StringComparer.Ordinal) { "VillageTormentHauntedItem" };
    static readonly HashSet<string> TwoHanded = new(StringComparer.OrdinalIgnoreCase) { "Staff", "Warstaff", "Bow" };

    public static bool IsWeapon(ItemCatalog.BaseType t) => t.Tags.Contains("weapon") && t.Class != "FishingRod";
    public static bool IsTwoHanded(ItemCatalog.BaseType t) => t.Class.StartsWith("Two Hand", StringComparison.OrdinalIgnoreCase) || TwoHanded.Contains(t.Class);

    /// <summary>A rune modifier and which weapons Classic allows it on: null any, true two-handed, false one-handed.</summary>
    public sealed record Source(ModCatalog.Mod Mod, bool? TwoHand);

    static readonly ConditionalWeakTable<ModCatalog, List<Source>> Pools = new();

    /// <summary>Every runesmithing modifier in the data, the excluded ones included.</summary>
    public static List<Source> Pool(ModCatalog mods) => Pools.GetValue(mods, m =>
    {
        var runes = m.All.Where(mod => mod.Domain == 1 && mod.Id.StartsWith(Prefix, StringComparison.Ordinal) && !NotRunes.Contains(mod.Id)
            && mod.Stats.Count > 0).ToList();
        var twoHandFamilies = runes.Where(r => r.Id.Contains("TwoHand")).SelectMany(r => r.Families).ToHashSet();
        return [.. runes.Select(r => new Source(r, r.Id.Contains("TwoHand") ? true : r.Families.Any(twoHandFamilies.Contains) ? false : null))];
    });

    public static bool IsRune(ItemMod m, ModCatalog mods) =>
        m.Section == ModSection.Enchant && mods.ByHash(m.Hash) is { } row && row.Id.StartsWith(Prefix, StringComparison.Ordinal);

    public static Awakening.Outcome Apply(Item item, ItemCatalog catalog, Rules rules, Random rng)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare or ItemRarity.Unique)) return new(null, "needs a magic, rare or unique weapon");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted || item.Mirrored) return new(null, "the item cannot be modified");
        if (catalog.ByHash(item.TypeHash) is not { } type || !IsWeapon(type)) return new(null, "only weapons can be enchanted with runes");

        bool classic = !rules.Mode.Equals("nolimit", StringComparison.OrdinalIgnoreCase);
        bool twoHanded = IsTwoHanded(type);
        var excluded = rules.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = item.Mods.FirstOrDefault(m => IsRune(m, catalog.Mods));
        var open = Pool(catalog.Mods).Where(s => !excluded.Contains(s.Mod.Id)
            && (!classic || s.TwoHand is null || s.TwoHand == twoHanded)).ToList();
        if (open.Count == 0) return new(null, "no rune enchantment fits this weapon");

        var rolled = open[rng.Next(open.Count)].Mod.Roll(ModSection.Enchant, rng);
        var mods = item.Mods.Where(m => !IsRune(m, catalog.Mods)).Append(rolled).ToList();
        return new(item with { Mods = mods }, $"enchanted {ModText.Of(rolled, catalog.Mods)}"
            + (old is null ? "" : $", replacing {ModText.Of(old, catalog.Mods)}"));
    }
}
