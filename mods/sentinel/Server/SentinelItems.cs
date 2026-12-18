using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// Sentinel items (3.18.0): the client's 26 DroneBaseTypes bases, their 3.18.0 affix pool (<see cref="SentinelTables318"/>,
/// whose stats and ranges stay the client's Mods rows), charges kept in the SentinelDrone component's byte, the Sentinel
/// slots (inventory row 72) and monster drops.
/// </summary>
internal static class SentinelItems
{
    /// <summary>PlayerInventories row 72 (inventory 0x30, 6x2): one 2x2 slot per Sentinel type at x 0 (Stalker),
    /// 2 (Pandemonium) and 4 (Apex), SentinelDroneInventoryLayout.</summary>
    internal const byte DroneRow = 72;

    /// <summary>A DroneBaseTypes row: Type 0 Stalker, 1 Pandemonium, 2 Apex.</summary>
    internal sealed record DroneBase(string BaseId, int Type, int Charges, int Duration, int EnemyLimit, int Empowerment,
        bool Crafted);

    /// <summary>The <c>dropRate</c> setting.</summary>
    internal static double DropRate = 1;

    /// <summary>Ours: GGG never published a Sentinel drop rate. About one Sentinel per 600 normal monsters before quantity.</summary>
    internal const double BaseDropChance = 1.0 / 600;

    /// <summary>Ours: how much more often a magic, rare and unique monster drops one.</summary>
    internal static double RarityFactor(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Normal => 1,
        MonsterRarity.Magic => 3,
        MonsterRarity.Rare => 12,
        _ => 25,
    };

    /// <summary>Ours: the rarity a dropped Sentinel gets (normal, magic, rare).</summary>
    static readonly (ItemRarity Rarity, int Weight)[] Rarities = [(ItemRarity.Normal, 55), (ItemRarity.Magic, 33), (ItemRarity.Rare, 12)];

    static Dictionary<string, DroneBase>? drones;
    static Dictionary<string, SentinelTables318.Base>? bases318;

    internal static void Clear() => (drones, bases318) = (null, null);

    internal static IReadOnlyDictionary<string, DroneBase> Drones => drones ??= LoadDrones();

    static IReadOnlyDictionary<string, SentinelTables318.Base> Bases318 =>
        bases318 ??= SentinelTables318.Bases.ToDictionary(b => b.Id, StringComparer.Ordinal);

    static Dictionary<string, DroneBase> LoadDrones()
    {
        var items = ClientTables.TableOrEmpty("BaseItemTypes");
        var result = new Dictionary<string, DroneBase>(StringComparer.Ordinal);
        foreach (var row in ClientTables.TableOrEmpty("DroneBaseTypes"))
        {
            if (row.IntOrNull("BaseType") is not int baseRow || items.Row(baseRow)?.Text("Id") is not { Length: > 0 } id) continue;
            result[id] = new(id, row.IntOrNull("Type") ?? 0, Math.Max(1, row.IntOrNull("Charges") ?? 1),
                row.IntOrNull("Duration") ?? 30, Math.Max(1, row.IntOrNull("EnemyLimit") ?? 1), row.IntOrNull("Empowerment") ?? 0,
                row.BoolOrNull("CreatedViaPowerCore") == true);
        }
        return result;
    }

    internal static DroneBase? DroneOf(ItemCatalog catalog, Item item) =>
        catalog.ByHash(item.TypeHash) is { } type && Drones.TryGetValue(type.Id, out var drone) ? drone : null;

    /// <summary>The content-data key of a Sentinel's client-half affixes (<see cref="SentinelClientMods"/>), by Mods Id
    /// and values ("SentinelAggroRadius3=55;SentinelLocalCharge1=2"). They stay out of <see cref="Item.Mods"/>, whose
    /// unknown ids stop a login, so the item still loads without the mod or the client half and only loses them.</summary>
    internal const string ClientModsKey = "sentinel.mods";

    /// <summary>The item's modifiers, its client-half affixes after its own.</summary>
    internal static IReadOnlyList<ItemMod> ModsOf(Item item, ModCatalog mods) =>
        ClientMods(item, mods) is { Count: > 0 } extra ? [.. item.Mods, .. extra] : item.Mods;

    /// <summary>The item's client-half affixes this server knows (<see cref="GameEvents.ItemExtraMods"/> puts them on
    /// the wire and in its stats); null without any.</summary>
    internal static IReadOnlyList<ItemMod>? ClientMods(Item item, ModCatalog mods)
    {
        if (item.ContentData?.GetValueOrDefault(ClientModsKey) is not { Length: > 0 } text) return null;
        List<ItemMod>? result = null;
        foreach (string entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = entry.IndexOf('=');
            if (eq <= 0 || mods.ById(entry[..eq]) is not { } mod) continue;
            string[] parts = entry[(eq + 1)..].Split(',');
            var values = new int[parts.Length];
            bool valid = parts.Length == mod.Stats.Count;
            for (int i = 0; valid && i < parts.Length; i++)
                valid = int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]);
            if (valid) (result ??= []).Add(new ItemMod(ModSection.Explicit, mod.Hash, values));
        }
        return result;
    }

    /// <summary>The item with these modifiers: client-half affixes in its content data, the others in
    /// <see cref="Item.Mods"/>.</summary>
    internal static Item WithMods(Item item, IEnumerable<ItemMod> all, ModCatalog mods)
    {
        var own = new List<ItemMod>();
        var client = new List<string>();
        foreach (var m in all)
            if (m.Section == ModSection.Explicit && mods.ByHash(m.Hash) is { } def && SentinelClientMods.Owns(def.Id))
                client.Add(def.Id + "=" + string.Join(',', m.Values.Select(v => v.ToString(CultureInfo.InvariantCulture))));
            else own.Add(m);
        var data = item.ContentData;
        if (client.Count > 0 || data?.ContainsKey(ClientModsKey) == true)
        {
            var copy = data is { } old ? new Dictionary<string, string>(old) : new Dictionary<string, string>();
            if (client.Count > 0) copy[ClientModsKey] = string.Join(';', client);
            else copy.Remove(ClientModsKey);
            data = copy.Count > 0 ? copy : null;
        }
        return item with { Mods = own, ContentData = data };
    }

    /// <summary>The sum of a stat over the item's active mods (implicits always; explicits only when identified).</summary>
    internal static int StatSum(Item item, ModCatalog mods, uint stat)
    {
        int sum = 0;
        foreach (var itemMod in ModsOf(item, mods))
        {
            if (!item.Identified && itemMod.Section == ModSection.Explicit) continue;
            if (mods.ByHash(itemMod.Hash) is { } mod)
                for (int i = 0; i < mod.Stats.Count && i < itemMod.Values.Count; i++)
                    if (mod.Stats[i].Id == stat) sum += itemMod.Values[i];
        }
        return sum;
    }

    internal static int MaxCharges(Item item, ModCatalog mods, DroneBase drone) =>
        Math.Clamp(drone.Charges + StatSum(item, mods, Stat.LocalSentinelDroneChargePlus), 1, byte.MaxValue);

    /// <summary>The SentinelDrone byte counts the charges used: at the maximum the client greys the deploy button
    /// ("Sentinel has no Charge"), and a Sentinel without the byte is full.</summary>
    internal static int ChargesLeft(Item item, ModCatalog mods, DroneBase drone)
    {
        int max = MaxCharges(item, mods, drone);
        if (item.ContentData?.GetValueOrDefault(Item.SentinelDroneContentKey) is not { Length: 2 } hex
            || !byte.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            return max;
        return Math.Clamp(max - value, 0, max);
    }

    internal static Item WithCharges(Item item, int left, int max)
    {
        int value = Math.Clamp(max - left, 0, byte.MaxValue);
        var data = item.ContentData is { } old ? new Dictionary<string, string>(old) : new Dictionary<string, string>();
        data[Item.SentinelDroneContentKey] = value.ToString("x2", CultureInfo.InvariantCulture);
        return item with { ContentData = data };
    }

    /// <summary>A new Sentinel of this base: implicits, 3.18.0 affixes for magic and rare, unidentified unless normal,
    /// full charge. Null when the base is unknown or its item cannot be sent (no SentinelDrone component support).</summary>
    internal static Item? Create(Player player, string baseId, ItemRarity rarity, int itemLevel, Random rng)
    {
        var catalog = ItemsFor(player);
        if (catalog.Find(baseId) is not { Supported: true } type || !Drones.TryGetValue(baseId, out var drone)) return null;
        itemLevel = Math.Clamp(itemLevel, 1, 100);
        var item = ItemCatalog.Create(type, random: rng);
        List<ItemMod> affixes = Bases318.TryGetValue(baseId, out var base318) && rarity is ItemRarity.Magic or ItemRarity.Rare
            ? RollAffixes(catalog.Mods, base318.Tags, itemLevel, rarity, rng) : [];
        if (affixes.Count == 0) rarity = ItemRarity.Normal;
        item = item with
        {
            ItemLevel = (byte)itemLevel,
            Rarity = rarity,
            Identified = rarity == ItemRarity.Normal,
            NameWords = rarity == ItemRarity.Rare ? RollsFor(player).RareName(type, rng) : [],
        };
        item = WithMods(item, [.. item.Mods, .. affixes], catalog.Mods);
        int max = MaxCharges(item, catalog.Mods, drone);
        return WithCharges(item, max, max);
    }

    /// <summary>3.18.0 prefixes and suffixes: magic 1-2 (one of each at most), rare 4-6 (three of each at most, the core
    /// rare count), weighted by the first 3.18.0 spawn tag the base has, at most one mod per family.</summary>
    internal static List<ItemMod> RollAffixes(ModCatalog catalog, string[] tags, int itemLevel, ItemRarity rarity, Random rng)
    {
        int count = rarity == ItemRarity.Magic ? rng.Next(1, 3) : rng.Next(12) switch { < 8 => 4, < 11 => 5, _ => 6 };
        int most = rarity == ItemRarity.Magic ? 1 : 3;
        var pool = new List<(ModCatalog.Mod Mod, bool Prefix, int Weight)>();
        foreach (var affix in SentinelTables318.Affixes)
        {
            int weight = WeightFor(affix, tags);
            if (affix.Level > itemLevel || weight <= 0) continue;
            if (catalog.ById(affix.Id) is { } mod) pool.Add((mod, affix.Prefix, weight));
        }

        var chosen = new List<(ModCatalog.Mod Mod, bool Prefix)>();
        var families = new HashSet<int>();
        int prefixes = 0, suffixes = 0;
        bool Fits((ModCatalog.Mod Mod, bool Prefix, int Weight) e) =>
            (e.Prefix ? prefixes : suffixes) < most && !e.Mod.Families.Any(families.Contains) && !chosen.Any(c => c.Mod == e.Mod);
        for (int i = 0; i < count; i++)
        {
            long total = 0;
            foreach (var e in pool) if (Fits(e)) total += e.Weight;
            if (total == 0) break;
            long pick = rng.NextInt64(total);
            foreach (var e in pool)
            {
                if (!Fits(e) || (pick -= e.Weight) >= 0) continue;
                chosen.Add((e.Mod, e.Prefix));
                foreach (int family in e.Mod.Families) families.Add(family);
                if (e.Prefix) prefixes++; else suffixes++;
                break;
            }
        }
        return [.. chosen.OrderBy(c => c.Prefix ? 0 : 1).Select(c => c.Mod.Roll(ModSection.Explicit, rng))];
    }

    /// <summary>The 3.18.0 spawn tags of a Sentinel base, or null for a base not in 3.18.0.</summary>
    internal static string[]? TagsOf(string baseId) => Bases318.TryGetValue(baseId, out var base318) ? base318.Tags : null;

    internal static int WeightFor(SentinelTables318.Affix affix, string[] tags)
    {
        foreach (var (tag, weight) in affix.Weights)
            if (Array.IndexOf(tags, tag) >= 0) return weight;
        return 0;
    }

    /// <summary>A base for a monster of this level: one of the bases that drop (not Power Core crafted, not the Cosmic
    /// Apex), with drop level at most the monster's, the Rusted Stalker (A1) only below level 25, weighted toward bases
    /// near the monster's level as the core's item drops are.</summary>
    internal static string? PickBase(ItemCatalog catalog, int level, Random rng)
    {
        var eligible = new List<ItemCatalog.BaseType>();
        foreach (var b in SentinelTables318.Bases)
            if (b.DropLevel <= level && !b.Id.Contains("Crafted", StringComparison.Ordinal)
                && !b.Id.Contains("Unique", StringComparison.Ordinal) && (level < 25 || !b.Id.EndsWith("SentinelA1", StringComparison.Ordinal))
                && catalog.Find(b.Id) is { } type)
                eligible.Add(type);
        return eligible.Count == 0 ? null : ItemDrops.PickLevelWeighted(eligible, level, rng).Id;
    }

    internal static ItemRarity PickRarity(Random rng)
    {
        int pick = rng.Next(Rarities.Sum(r => r.Weight));
        foreach (var (rarity, weight) in Rarities)
            if ((pick -= weight) < 0) return rarity;
        return ItemRarity.Normal;
    }

    /// <summary>A found Sentinel's rarity: with the Controller's "Found Normal-rarity Sentinels are upgraded to Magic
    /// rarity" node, a Normal one comes as Magic (3.18.0d: Sentinels from monsters you kill and chests you open).</summary>
    internal static ItemRarity FoundRarity(Player player, Random rng) =>
        PickRarity(rng) is var rarity && rarity == ItemRarity.Normal
            && SentinelController.Own(player, Stat.NormalSentinelsDropAsMagic) > 0 ? ItemRarity.Magic : rarity;

    /// <summary>How many of a found Sentinel or Power Core drop: two when the Controller's "X% chance for found
    /// Sentinels (Power Cores) to be Duplicated" node succeeds, else one.</summary>
    internal static int Copies(Player player, ItemCatalog catalog, Item item, Random rng)
    {
        uint stat = DroneOf(catalog, item) is not null ? Stat.PctChanceToDuplicateDroppedSentinels
            : catalog.ByHash(item.TypeHash) is { } type && PowerCores.Contains(type.Id) ? Stat.SentinelPowerCoreDuplicateChancePct : 0;
        return stat != 0 && rng.Next(100) < SentinelController.Own(player, stat) ? 2 : 1;
    }

    static readonly HashSet<string> PowerCores = new(StringComparer.Ordinal)
    {
        "Metadata/Items/Currency/SentinelCurrencyBasic", "Metadata/Items/Currency/SentinelCurrencyMutate",
        "Metadata/Items/Currency/SentinelCurrencyUpgradeMod", "Metadata/Items/Currency/SentinelCurrencyAddMod",
    };

    /// <summary>The league's crafting currency (BaseItemTypes 4727-4733) with drop weights. The client keeps only the
    /// drop levels (Power Core 1, Transforming 45, Amplifying and Augmenting 60, Recombinators 68); the weights are
    /// estimates: the plain Power Core the common one, its variants and the Recombinators rarer.</summary>
    static readonly (string Id, int Weight)[] Currencies =
    [
        ("Metadata/Items/Currency/SentinelCurrencyBasic", 60),
        ("Metadata/Items/Currency/SentinelCurrencyMutate", 10),
        ("Metadata/Items/Currency/SentinelCurrencyUpgradeMod", 10),
        ("Metadata/Items/Currency/SentinelCurrencyAddMod", 10),
        ("Metadata/Items/Currency/SentinelCurrencyArmour", 3),
        ("Metadata/Items/Currency/SentinelCurrencyWeapon", 3),
        ("Metadata/Items/Currency/SentinelCurrencyJewellery", 3),
    ];

    /// <summary>One Power Core or Recombinator a monster of this level can drop, or null when none can.</summary>
    internal static Item? PickCurrency(ItemCatalog catalog, int level, Random rng)
    {
        var eligible = new List<(ItemCatalog.BaseType Type, int Weight)>();
        foreach (var (id, weight) in Currencies)
            if (catalog.Find(id) is { Supported: true } type && type.DropLevel <= level)
                eligible.Add((type, weight));
        if (eligible.Count == 0) return null;
        int pick = rng.Next(eligible.Sum(e => e.Weight));
        foreach (var (type, weight) in eligible)
            if ((pick -= weight) < 0) return ItemCatalog.Create(type);
        return null;
    }

    /// <summary><see cref="GameEvents.Drops"/>: a Sentinel now and then from hostile monsters in areas that allow league
    /// encounters (maps and the campaign's combat areas; not unique maps, 3.18.0e). Quantity applies.</summary>
    internal static void Drops(DropRoll roll)
    {
        if (roll.Cancel || DropRate <= 0) return;
        var player = roll.Player;
        var monster = roll.Monster;
        var rng = Random.Shared;
        // Per kill: roll first against the most quantity could make it, and look up the area and the player's quantity
        // only for the few kills that pass.
        double chance = BaseDropChance * RarityFactor(monster.Rarity) * roll.Quantity * DropRate;
        double draw = rng.NextDouble();
        if (draw >= Math.Min(1, chance * MostQuantity)) return;
        if (!AllowsRandomLeagueEncounters(player, (monster.X, monster.Y))) return;
        SpawnedMonster? body;
        lock (player.Area.Monsters) player.Area.Monsters.TryGetValue(monster.ObjectId, out body);
        double quantity = LootModifiersOf(player, body, monster.Level, (monster.X, monster.Y)).MonsterQuantityWithPartyFactor;
        if (draw >= Math.Min(1, chance * Math.Min(quantity, MostQuantity))) return;
        if (PickBase(ItemsFor(player), monster.Level, rng) is { } baseId && Create(player, baseId, FoundRarity(player, rng), monster.Level, rng) is { } item)
            for (int n = Copies(player, ItemsFor(player), item, rng); n > 0; n--) roll.Made.Add(item);
    }

    /// <summary>Ours: the most the player's item quantity and party multiply the Sentinel drop chance by.</summary>
    const double MostQuantity = 20;

    /// <summary><see cref="GameEvents.InventoryRefusal"/>: the Sentinel slots take identified Sentinels only (the client
    /// also refuses an unidentified one).</summary>
    internal static string? Refusal(Player player, byte row, Item item)
    {
        if (row != DroneRow) return null;
        if (DroneOf(ItemsFor(player), item) is null) return "Only Sentinels go in the Sentinel slots.";
        if (!item.Identified) return "Identify the Sentinel first.";
        return SentinelDeploy.Locked(player) ? Locked : null;
    }

    const string Locked = "Sentinel Configuration locked in until next area.";

    /// <summary><see cref="GameEvents.CurrencyRefusal"/>: "Sentinels drop as unidentified and are Unmodifiable"
    /// (poewiki.net/wiki/Sentinel), which the 3.29 bases no longer flag: only identifying them takes currency (Power
    /// Cores and Recombinators combine them in the assembly window).</summary>
    internal static string? CurrencyRefusal(Player player, Item target, uint currency)
    {
        var catalog = ItemsFor(player);
        if (DroneOf(catalog, target) is null) return null;
        return catalog.ByHash(currency)?.Id == "Metadata/Items/Currency/CurrencyIdentification" ? null : "Sentinels are Unmodifiable.";
    }

    /// <summary><see cref="GameEvents.InventoryPick"/>: once a Sentinel has deployed in the area, the equipped ones stay
    /// in their slots until the next area (the client shows the lock on the Sentinel slots too).</summary>
    internal static Task<bool> RefusedPick(Player player, InstanceItems.PickUpItem pick) =>
        Task.FromResult(PlayerInventories.Row(pick.InventoryId) == DroneRow && SentinelDeploy.Locked(player));

    /// <summary><see cref="GameEvents.InventoryPlacementRefusal"/>: each type in its own 2x2 slot.</summary>
    internal static string? PlacementRefusal(InventoryPlacement placement)
    {
        if (placement.Row != DroneRow) return null;
        if (DroneOf(ItemsFor(placement.Player), placement.Item) is not { } drone) return "Only Sentinels go in the Sentinel slots.";
        if (!placement.Item.Identified) return "Identify the Sentinel first.";
        return placement.X == drone.Type * 2 && placement.Y == 0 ? null : "That Sentinel goes in its own slot.";
    }

    /// <summary>The equipped Sentinel of this type (0 Stalker, 1 Pandemonium, 2 Apex), if any.</summary>
    internal static (InventoryItem Slot, DroneBase Drone)? Equipped(Player player, int type)
    {
        var catalog = ItemsFor(player);
        foreach (var entry in ItemsOf(player).Items(DroneRow))
            if (DroneOf(catalog, entry.Item) is { } drone && drone.Type == type) return (entry, drone);
        return null;
    }
}
