using System.Globalization;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace Necropolis;

public sealed record NecropolisStatValue(int Stat, int Value);

public sealed record NecropolisCoffinData(
    int CorpseLevel,
    string CorpseType,
    int CorpseTypeRow,
    string MonsterVarietyId,
    int CraftingModRow,
    string CraftingModId,
    IReadOnlyList<NecropolisStatValue> Stats);

/// <summary>
/// Stores Filled Coffin properties in Item.ContentData. LocalExile writes the native
/// NecropolisCorpse component from the structured keys on ground, inventory and stash items.
/// </summary>
public static class NecropolisCoffin
{
    public const string FilledCoffinBaseId = "Metadata/Items/Currency/CurrencyItemisedNecropolisCorpse";
    public const uint FilledCoffinTypeHash = 2677579197u;
    public const int FilledCoffinBaseRow = 54;

    public const string KeyCorpseLevel = Item.NecropolisCorpseLevelKey;
    public const string KeyCorpseType = "necropolis.corpse_type";
    public const string KeyCorpseTypeRow = "necropolis.corpse_type_row";
    public const string KeyMonsterVariety = "necropolis.monster_variety";
    public const string KeyMonsterVarietyHash16 = Item.NecropolisMonsterVarietyHash16Key;
    public const string KeyCraftingModRow = Item.NecropolisCraftingModRowKey;
    public const string KeyCraftingModKey = Item.NecropolisCraftingModKey;
    public const string KeyCraftingModId = "necropolis.crafting_mod_id";
    public const string KeyCraftingStats = "necropolis.crafting_stats";

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static ItemCatalog.BaseType? ResolveBaseType(ItemCatalog items) =>
        items.ByHash(FilledCoffinTypeHash) ?? items.ById(FilledCoffinBaseId);

    public static Item Create(
        ItemCatalog items,
        int corpseLevel,
        CorpseTypeTagEntry corpseType,
        string monsterVarietyId,
        ushort monsterVarietyHash16,
        NecropolisCraftingModEntry mod)
    {
        var baseType = ResolveBaseType(items)
            ?? throw new InvalidOperationException($"Filled Coffin base type '{FilledCoffinBaseId}' ({FilledCoffinTypeHash}) not found in ItemCatalog.");

        if (!baseType.Supported || !baseType.Components.Contains(Item.NecropolisCorpseContentKey))
            throw new InvalidOperationException("Filled Coffins require native NecropolisCorpse support.");
        if (mod.Key is < 0 or > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(mod));

        int clampedLevel = Math.Clamp(corpseLevel, 1, 100);
        var stats = BuildStats(mod);
        string statsJson = JsonSerializer.Serialize(stats, JsonOpts);

        var contentData = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [KeyCorpseLevel] = clampedLevel.ToString(CultureInfo.InvariantCulture),
            [KeyCorpseType] = corpseType.Name,
            [KeyCorpseTypeRow] = corpseType.Row.ToString(CultureInfo.InvariantCulture),
            [KeyMonsterVariety] = monsterVarietyId,
            [KeyMonsterVarietyHash16] = monsterVarietyHash16.ToString(CultureInfo.InvariantCulture),
            [KeyCraftingModRow] = mod.Row.ToString(CultureInfo.InvariantCulture),
            [KeyCraftingModKey] = mod.Key.ToString(CultureInfo.InvariantCulture),
            [KeyCraftingModId] = mod.Id,
            [KeyCraftingStats] = statsJson,
        };

        var item = ItemCatalog.Create(baseType);
        return item with
        {
            ItemLevel = (byte)clampedLevel,
            StackSize = 1,
            ContentData = contentData,
            Note = null,
        };
    }

    public static bool TryRead(Item item, out NecropolisCoffinData? data)
    {
        data = null;
        if (item.TypeHash != FilledCoffinTypeHash || item.StackSize != 1 || item.ContentData is not { } cd)
            return false;
        if (!cd.TryGetValue(KeyCraftingModRow, out string? modRowText) || !int.TryParse(modRowText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int modRow))
            return false;

        int level = cd.TryGetValue(KeyCorpseLevel, out string? lvlText) && int.TryParse(lvlText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedLevel)
            ? parsedLevel
            : item.ItemLevel;
        string corpseType = cd.GetValueOrDefault(KeyCorpseType, "Undead");
        int corpseTypeRow = cd.TryGetValue(KeyCorpseTypeRow, out string? ctRowText) && int.TryParse(ctRowText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCtRow)
            ? parsedCtRow
            : 3;
        string varietyId = cd.GetValueOrDefault(KeyMonsterVariety, "");
        string modId = cd.GetValueOrDefault(KeyCraftingModId, "");

        // Saved metadata identifies a catalog entry. Never use arbitrary stat IDs or values
        // from a stored JSON blob to determine the effects or number of rewards.
        var catalog = NecropolisCatalog.Current;
        if (level is < 1 or > 100 || !catalog.CraftingModByRow.TryGetValue(modRow, out var mod) ||
            mod.Row < 2 || mod.Id != modId ||
            !catalog.CorpseTypeByName.TryGetValue(corpseType, out var type) || type.Row != corpseTypeRow ||
            (cd.TryGetValue(KeyCraftingModKey, out var key) && key != mod.Key.ToString(CultureInfo.InvariantCulture)))
            return false;

        var stats = BuildStats(mod);
        data = new NecropolisCoffinData(level, corpseType, corpseTypeRow, varietyId, modRow, modId, stats);
        return true;
    }

    public static IReadOnlyList<NecropolisStatValue> BuildStats(NecropolisCraftingModEntry mod)
    {
        int count = Math.Min(mod.StatIds.Length, mod.StatValues.Length);
        if (count == 0) return [];
        var list = new NecropolisStatValue[count];
        for (int i = 0; i < count; i++)
            list[i] = new NecropolisStatValue(mod.StatIds[i], mod.StatValues[i]);
        return list;
    }
}
