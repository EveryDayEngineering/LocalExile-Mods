using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Orb of Unique Siphoning's rules, without the inventory (the inventory and the choice are <see cref="SiphonSessions"/>',
/// shared with Orb of Implicit Siphoning). One explicit modifier of a unique item goes, whole (its Mod ID, every stat and
/// value, an empowered one too), into a Charged Orb of Unique Siphoning, and from there onto a magic or rare item as an
/// explicit. A unique's modifier is neither a prefix nor a suffix (GenerationType 3), so it never takes an affix's place;
/// the orb keeps its own count of them. Where a modifier may go is the kind of item ("family") it comes from: any weapon
/// for a weapon's, a belt for a belt's and so on. NoLimit lets a modifier that is not bound to its item go on any
/// equipment; a bound one (a local stat: it changes only the item it is on, sockets, a slot) stays on its family.
/// Every unique's explicits come from the game's data; the excluded list holds the ones the server does not run and the
/// technical ones (sockets, indexes), stage 1's classes D and E.
/// </summary>
public static class UniqueSiphoning
{
    public sealed record Rules(string Mode, int Max, bool ReplaceAtLimit, string[] Excluded, string[] Kinds);

    public const int UniqueGeneration = 3;

    static readonly HashSet<string> Weapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claw", "Dagger", "Rune Dagger", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre",
        "Wand", "Bow", "Staff", "Warstaff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace",
    };
    static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase)
        { "Helmet", "Body Armour", "Gloves", "Boots", "Shield", "Quiver", "Belt", "Ring", "Amulet" };

    /// <summary>The family of a kind of item: "weapon" for every weapon, the class itself for the rest of the
    /// equipment, null for anything else (jewels, flasks, maps …).</summary>
    public static string? Family(string? itemClass) =>
        itemClass is null ? null : Weapons.Contains(itemClass) ? "weapon" : Others.Contains(itemClass) ? itemClass : null;

    public static readonly string[] AllFamilies = ["weapon", "Helmet", "Body Armour", "Gloves", "Boots", "Shield", "Quiver", "Belt", "Ring", "Amulet"];

    /// <summary>Modifiers that are bound to where they are although none of their stats is local: The Squire's
    /// (supports from the off-hand), Twyzel's (the main hand's area) and The Queen's Hunger's (the body armour).</summary>
    static readonly HashSet<string> SlotBound = new(StringComparer.Ordinal)
    {
        "SupportGemsSocketedInOffHandAlsoSupportMainHandSkills", "OffHandAreaOfEffectWhileInMainHandUnique__1",
        "TriggerRandomOfferingSkillUnique__1",
    };

    /// <summary>A modifier that works only on the item it is on (or in its slot).</summary>
    public static bool Bound(ModCatalog.Mod mod) => SlotBound.Contains(mod.Id)
        || mod.Stats.Any(s => s.Local || s.Name.StartsWith("local_", StringComparison.Ordinal));

    static readonly ConditionalWeakTable<ItemCatalog, Dictionary<ushort, HashSet<string>>> Families = new();

    /// <summary>For every unique's explicit modifier, the families of the uniques that have it.</summary>
    public static Dictionary<ushort, HashSet<string>> FamiliesOf(ItemCatalog catalog, UniqueCatalog uniques) => Families.GetValue(catalog, _ =>
    {
        var map = new Dictionary<ushort, HashSet<string>>();
        foreach (var unique in uniques.All)
        {
            void Add(string modId, string? baseId)
            {
                if (catalog.Mods.ById(modId) is not { } mod || Family(catalog.Find(baseId ?? unique.BaseTypeId)?.Class) is not { } family) return;
                if (!map.TryGetValue(mod.Hash, out var set)) map[mod.Hash] = set = new(StringComparer.OrdinalIgnoreCase);
                set.Add(family);
            }
            foreach (string id in unique.Mods) Add(id, null);
            foreach (var v in unique.Variants ?? []) foreach (string id in v.Mods) Add(id, v.BaseTypeId);
            // Modifiers a unique draws at random (Precursor's Emblem's charge bonuses, Voices' passives …).
            foreach (var g in unique.RollGroups ?? []) foreach (string id in g.Options) Add(id, null);
        }
        return map;
    });

    static readonly Dictionary<string, string> TagFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["weapon"] = "weapon", ["helmet"] = "Helmet", ["body_armour"] = "Body Armour", ["gloves"] = "Gloves", ["boots"] = "Boots",
        ["shield"] = "Shield", ["quiver"] = "Quiver", ["belt"] = "Belt", ["ring"] = "Ring", ["amulet"] = "Amulet",
    };

    /// <summary>The families a modifier comes from. A modifier no unique lists (in its modifiers, variants or random
    /// roll groups) has those of its spawn tags; with none of those, every family.</summary>
    public static IReadOnlySet<string> FamiliesFor(ModCatalog.Mod mod, ItemCatalog catalog, UniqueCatalog uniques)
    {
        if (FamiliesOf(catalog, uniques).TryGetValue(mod.Hash, out var known)) return known;
        var tags = mod.SpawnWeights.Where(w => w.Weight > 0).Select(w => TagFamilies.GetValueOrDefault(w.Tag)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return tags.Count > 0 ? tags : AllFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where a modifier may go: its families, any family under NoLimit unless it is bound.</summary>
    public static bool Fits(ModCatalog.Mod mod, string targetFamily, IReadOnlySet<string> families, Rules rules) =>
        families.Contains(targetFamily) || rules.Mode == "nolimit" && !Bound(mod);

    static bool Excluded(ModCatalog.Mod mod, Rules rules) => rules.Excluded.Contains(mod.Id, StringComparer.Ordinal);

    // ---- siphoning a unique ----

    /// <summary>The unique's explicits that can go into a Charged Orb: a unique's modifier (not a fractured one, not an
    /// excluded one).</summary>
    public static Siphoning.StealPlan PlanSteal(Item item, ItemCatalog catalog, Rules rules)
    {
        var type = catalog.ByHash(item.TypeHash);
        if (item.Rarity != ItemRarity.Unique) return new([], "only unique items can be siphoned (a Charged Orb implants on magic and rare items)");
        if (!item.Identified) return new([], "the item is unidentified");
        if (item.Corrupted || item.Mirrored) return new([], "the item cannot be modified");
        if (Family(type?.Class) is null) return new([], "only unique equipment can be siphoned");
        var options = new List<Siphoning.Option>();
        int explicitIndex = 0;
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var m = item.Mods[i];
            if (m.Section != ModSection.Explicit) continue;
            bool fractured = explicitIndex++ < item.FracturedCount;
            if (fractured || catalog.Mods.ByHash(m.Hash) is not { } mod || mod.GenerationType != UniqueGeneration || Excluded(mod, rules)) continue;
            options.Add(OptionAt(item, i, catalog));
        }
        return options.Count == 0 ? new([], "the item has no unique modifier that can be siphoned") : new(options, null);
    }

    static Siphoning.Option OptionAt(Item item, int i, ItemCatalog catalog) =>
        new(i, item.Mods[i].Hash, [.. item.Mods[i].Values], ModText.Of(item.Mods[i], catalog.Mods));

    /// <summary>The option as it is on the item now (same modifier, same values), or null when it is gone.</summary>
    public static Siphoning.Option? Current(Item item, Siphoning.Option chosen, ItemCatalog catalog)
    {
        int i = item.Mods.ToList().FindIndex(m => m.Section == ModSection.Explicit && m.Hash == chosen.Hash && m.Values.SequenceEqual(chosen.Values));
        return i < 0 ? null : OptionAt(item, i, catalog);
    }

    // ---- implanting ----

    /// <summary>The modifiers a unique gave this magic or rare item: its explicits of GenerationType 3.</summary>
    public static List<int> Implanted(Item item, ModCatalog mods) =>
        [.. item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && mods.ByHash(p.m.Hash)?.GenerationType == UniqueGeneration).Select(p => p.i)];

    public static Siphoning.ImplantPlan PlanImplant(Item target, ItemMod stored, ItemCatalog catalog, UniqueCatalog uniques, Rules rules)
    {
        var type = catalog.ByHash(target.TypeHash);
        if (target.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) return new([], false, "only magic and rare items can take a unique modifier", null);
        if (!target.Identified) return new([], false, "the item is unidentified", null);
        if (target.Corrupted || target.Mirrored) return new([], false, "the item cannot be modified", null);
        if (Family(type?.Class) is not { } family) return new([], false, "only equipment can take a unique modifier", null);
        if (!rules.Kinds.Contains(family, StringComparer.OrdinalIgnoreCase)) return new([], false, $"{Plural(family)} cannot take unique modifiers (settings)", null);
        if (catalog.Mods.ByHash(stored.Hash) is not { } mod) return new([], false, "the stored modifier is unknown", null);
        if (Excluded(mod, rules)) return new([], false, "the stored modifier is turned off (settings)", null);
        var families = FamiliesFor(mod, catalog, uniques);
        if (!Fits(mod, family, families, rules))
            return new([], false, $"this modifier goes only on {string.Join(", ", families.Order().Select(Plural))}" +
                (rules.Mode == "nolimit" ? " (it works only on its own kind of item)" : ""), null);
        if (target.Mods.Any(m => m.Hash == stored.Hash)) return new([], false, "the item already has this modifier", null);

        var implanted = Implanted(target, catalog.Mods);
        var groups = mod.Families.ToHashSet();
        var clashing = target.Mods.Select((m, i) => (m, i)).Where(p => (catalog.Mods.ByHash(p.m.Hash)?.Families ?? []).Any(groups.Contains)).Select(p => p.i).ToList();
        // Two modifiers of one group would be the same line twice: one that clashes must be the one replaced.
        if (clashing.FirstOrDefault(i => !implanted.Contains(i), -1) is int fixedClash and >= 0)
            return new([], false, $"it clashes with \"{ModText.Of(target.Mods[fixedClash], catalog.Mods)}\"", null);
        if (clashing.Count > 0) return new([.. clashing.Select(i => OptionAt(target, i, catalog))], true, null, null);
        if (implanted.Count >= rules.Max)
        {
            if (!rules.ReplaceAtLimit)
                return new([], false, $"the item already has {implanted.Count} unique modifier{(implanted.Count == 1 ? "" : "s")} (at most {rules.Max})", null);
            return new([.. implanted.Select(i => OptionAt(target, i, catalog))], true, null, null);
        }
        return new([], false, null, null);
    }

    static string Plural(string family) => family switch
    {
        "weapon" => "weapons", "Body Armour" => "body armours", "Gloves" or "Boots" => family.ToLowerInvariant(),
        _ => family.ToLowerInvariant() + "s",
    };

    /// <summary>The item with the stored modifier as an explicit: in the place of <paramref name="replace"/>, or after
    /// the last explicit (so fractured ones, which are the first, stay as they are).</summary>
    public static Item Implant(Item target, ItemMod stored, Siphoning.Option? replace)
    {
        var mods = target.Mods.ToList();
        var added = new ItemMod(ModSection.Explicit, stored.Hash, [.. stored.Values]);
        if (replace is not null) { mods[replace.Index] = added; return target with { Mods = mods }; }
        int at = mods.FindLastIndex(m => m.Section == ModSection.Explicit) + 1;
        if (at == 0) at = mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
        mods.Insert(at, added);
        return target with { Mods = mods };
    }
}
