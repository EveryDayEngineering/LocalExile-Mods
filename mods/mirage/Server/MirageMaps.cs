using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// Empowered Mirage maps (3.28): a map can drop with the enchantment MapEnchantmentFaridunOverrun, stat
/// map_is_overrun_by_faridun, "Area contains an Empowered Mirage which covers the entire Map" in the 3.29 client. Its
/// stat reaches the map's area stats and the Mirage copied from it: such a map always holds the captive djinn
/// (<see cref="MirageTuning"/>), and its Mirage takes the whole map (<see cref="MirageRegion"/>), where the client blocks
/// no ground outside the region (0x141eb0470 runs only with map_is_djinn_recreated_area set and this stat not).
/// </summary>
static class MirageMaps
{
    public static bool Empowered(IReadOnlyDictionary<uint, int>? stats) => stats?.GetValueOrDefault(MirageData.StatOverrun) > 0;

    /// <summary>
    /// A newly dropped map, by the setting's chance, gets the enchantment. Only a plain one: not unique, and without an
    /// implicit or an enchantment of its own (guardian, Vaal Temple, uber and blighted maps keep theirs).
    /// </summary>
    public static Item Prepare(Player player, Item item)
    {
        int chance = MirageMod.Settings.empowered_chance;
        if (chance <= 0 || item.Rarity == ItemRarity.Unique
            || item.Mods.Any(m => m.Section is ModSection.Implicit or ModSection.Enchant)) return item;
        var items = ItemsFor(player);
        if ((items.ByHash(item.TypeHash) ?? Items.ByHash(item.TypeHash)) is not
            { Quest: null, Class: MapDevice.MapClass or MapDevice.MapKeyClass } type) return item;
        if (Random.Shared.Next(100) >= chance || items.Mods.ById(MirageData.EmpoweredEnchant) is not { } enchant) return item;
        MirageMod.Log($"{CharacterName(player)}: {type.Id} dropped as an Empowered Mirage map");
        return item with { Mods = [.. item.Mods, enchant.Roll(ModSection.Enchant, Random.Shared)] };
    }
}
