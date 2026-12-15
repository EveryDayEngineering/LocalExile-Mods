using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Labyrinth Orb: one of the Lord's Labyrinth's enchantments (the game's GenerationType 10 item modifiers with a
/// helmet, gloves, boots or belt spawn tag, the Divine Font's pool) as an item's enchant, the one it had from this orb
/// replaced. The pool is read from the game's data: only the enchantments for the item's kind and item level, by their
/// own spawn weights. Every other modifier, the sockets and the Crucible tree stay. Enchantments the server cannot run
/// yet are left out by the settings' list.
/// </summary>
public static class Labyrinth
{
    public sealed record Rules(string[] Excluded);

    static readonly IReadOnlyDictionary<string, string> SlotOfClass = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Helmet"] = "helmet",
        ["Gloves"] = "gloves",
        ["Boots"] = "boots",
        ["Belt"] = "belt",
    };

    static readonly HashSet<string> Slots = [.. SlotOfClass.Values];

    /// <summary>An enchantment mod and the item kind it was made for, with its spawn weight on that kind.</summary>
    public sealed record Source(ModCatalog.Mod Mod, string Slot, int Weight);

    static readonly ConditionalWeakTable<ModCatalog, List<Source>> Pools = new();

    /// <summary>Every Labyrinth enchantment in the data, the excluded ones included.</summary>
    public static List<Source> Pool(ModCatalog mods) => Pools.GetValue(mods, m =>
    {
        var list = new List<Source>();
        foreach (var mod in m.All)
        {
            if (mod.Domain != 1 || mod.GenerationType != 10 || mod.Stats.Count == 0) continue;
            foreach (string slot in Slots)
            {
                int weight = mod.SpawnWeights.Where(w => w.Tag == slot).Select(w => w.Weight).FirstOrDefault();
                if (weight > 0)
                {
                    list.Add(new(mod, slot, weight));
                    break;
                }
            }
        }
        return list;
    });

    public static bool IsLabyrinth(ItemMod m, ModCatalog mods) =>
        m.Section == ModSection.Enchant && mods.ByHash(m.Hash) is { } row && row.Domain == 1 && row.GenerationType == 10
        && row.SpawnWeights.Any(w => Slots.Contains(w.Tag));

    public static Awakening.Outcome Apply(Item item, ItemCatalog catalog, Rules rules, Random rng)
    {
        if (item.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare or ItemRarity.Unique))
            return new(null, "needs a helmet, gloves, boots or belt");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted || item.Mirrored) return new(null, "the item cannot be modified");
        if (catalog.ByHash(item.TypeHash) is not { } type || !SlotOfClass.TryGetValue(type.Class, out string? slot))
            return new(null, "only helmets, gloves, boots and belts can be enchanted from the Labyrinth");

        var excluded = rules.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = item.Mods.FirstOrDefault(m => IsLabyrinth(m, catalog.Mods));
        var open = Pool(catalog.Mods).Where(s => s.Slot == slot && !excluded.Contains(s.Mod.Id)
            && s.Mod.Level <= item.ItemLevel && item.ItemLevel <= s.Mod.MaxLevel).ToList();
        if (open.Count == 0) return new(null, "no Labyrinth enchantment fits this item");

        int roll = rng.Next(open.Sum(s => s.Weight));
        var pick = open.First(s => (roll -= s.Weight) < 0).Mod;
        var rolled = pick.Roll(ModSection.Enchant, rng);
        var mods = item.Mods.Where(m => !IsLabyrinth(m, catalog.Mods)).Append(rolled).ToList();
        return new(item with { Mods = mods }, $"enchanted {ModText.Of(rolled, catalog.Mods)}"
            + (old is null ? "" : $", replacing {ModText.Of(old, catalog.Mods)}"));
    }
}
