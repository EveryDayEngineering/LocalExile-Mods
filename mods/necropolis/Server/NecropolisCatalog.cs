using System.Collections.Frozen;
using GameServer.Core;
using Microsoft.Data.Sqlite;

namespace Necropolis;

public sealed record CorpseTypeTagEntry(
    int Row,
    int TagRow,
    string TagId,
    string Name,
    int TypeTag,
    string Icon);

public sealed record NecropolisCraftingModEntry(
    int Row,
    string Id,
    int Key,
    int[] StatIds,
    int[] StatValues,
    int? CraftingItemType,
    bool CorpsesNotConsumed,
    int[] CraftingItemTypes,
    int MatchingMonsters,
    int SpawnWeight,
    int MinCorpseLevel,
    string Tier);

public sealed record NecropolisCraftBaseEntry(
    int Row,
    string Id,
    int? BaseItemRow,
    int? UniqueCraftRow,
    int? CraftItemTypeRow,
    string Name,
    int? CraftTagRow);

public sealed record NecropolisCraftItemTypeEntry(
    int Row,
    string Id,
    string Name,
    int? ItemClassRow,
    string ExorciseIcon,
    string IllustrationIcon);

public sealed record NecropolisUniqueCraftEntry(
    int Row,
    string Id,
    int[] StatIds);

internal sealed record CraftingModWeightRow(
    int ModRow,
    string ModId,
    int SpawnWeight,
    int MinCorpseLevel,
    string Tier);

/// <summary>Immutable in-memory snapshot of Necropolis client tables joined with <c>world.db</c> weights.</summary>
public sealed class NecropolisCatalogSnapshot
{
    public IReadOnlyList<CorpseTypeTagEntry> CorpseTypes { get; }
    public FrozenDictionary<int, CorpseTypeTagEntry> CorpseTypeByTagRow { get; }
    public FrozenDictionary<string, CorpseTypeTagEntry> CorpseTypeByName { get; }
    public FrozenDictionary<string, CorpseTypeTagEntry> MonsterCorpseTypeByVarietyId { get; }
    public FrozenDictionary<string, ushort> MonsterHash16ByVarietyId { get; }
    public FrozenDictionary<int, (string VarietyId, ushort Hash16)> SampleVarietyByCorpseTypeRow { get; }
    public FrozenDictionary<int, (string VarietyId, ushort Hash16)[]> SampleVarietiesByCorpseTypeRow { get; }

    public IReadOnlyList<NecropolisCraftingModEntry> CraftingMods { get; }
    public FrozenDictionary<int, NecropolisCraftingModEntry> CraftingModByRow { get; }
    public FrozenDictionary<string, NecropolisCraftingModEntry> CraftingModById { get; }

    public IReadOnlyList<NecropolisCraftBaseEntry> CraftBases { get; }
    public IReadOnlyList<NecropolisCraftItemTypeEntry> CraftItemTypes { get; }
    public IReadOnlyList<NecropolisUniqueCraftEntry> UniqueCrafts { get; }
    public FrozenDictionary<int, string> StatIdByRow { get; }
    public NecropolisWorldSettings WorldSettings { get; }

    readonly CorpseTypeTagEntry _fallbackCorpseType;

    internal NecropolisCatalogSnapshot(
        IReadOnlyList<CorpseTypeTagEntry> corpseTypes,
        FrozenDictionary<string, CorpseTypeTagEntry> monsterCorpseTypeByVarietyId,
        FrozenDictionary<string, ushort> monsterHash16ByVarietyId,
        FrozenDictionary<int, (string VarietyId, ushort Hash16)> sampleVarietyByCorpseTypeRow,
        FrozenDictionary<int, (string VarietyId, ushort Hash16)[]> sampleVarietiesByCorpseTypeRow,
        IReadOnlyList<NecropolisCraftingModEntry> craftingMods,
        IReadOnlyList<NecropolisCraftBaseEntry> craftBases,
        IReadOnlyList<NecropolisCraftItemTypeEntry> craftItemTypes,
        IReadOnlyList<NecropolisUniqueCraftEntry> uniqueCrafts,
        FrozenDictionary<int, string> statIdByRow,
        NecropolisWorldSettings worldSettings)
    {
        CorpseTypes = corpseTypes;
        CorpseTypeByTagRow = corpseTypes.ToFrozenDictionary(c => c.TagRow);
        CorpseTypeByName = corpseTypes.ToFrozenDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        MonsterCorpseTypeByVarietyId = monsterCorpseTypeByVarietyId;
        MonsterHash16ByVarietyId = monsterHash16ByVarietyId;
        SampleVarietyByCorpseTypeRow = sampleVarietyByCorpseTypeRow;
        SampleVarietiesByCorpseTypeRow = sampleVarietiesByCorpseTypeRow;
        CraftingMods = craftingMods;
        CraftingModByRow = craftingMods.ToFrozenDictionary(m => m.Row);
        CraftingModById = craftingMods.ToFrozenDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        CraftBases = craftBases;
        CraftItemTypes = craftItemTypes;
        UniqueCrafts = uniqueCrafts;
        StatIdByRow = statIdByRow;
        WorldSettings = worldSettings;

        _fallbackCorpseType = CorpseTypeByName.GetValueOrDefault("Undead")
            ?? (corpseTypes.Count > 0 ? corpseTypes[0] : new CorpseTypeTagEntry(3, 73, "undead", "Undead", 5, ""));
    }

    public CorpseTypeTagEntry ResolveCorpseType(string? monsterVarietyId)
    {
        if (!string.IsNullOrEmpty(monsterVarietyId) && MonsterCorpseTypeByVarietyId.TryGetValue(monsterVarietyId, out var entry))
            return entry;
        return _fallbackCorpseType;
    }

    public ushort ResolveMonsterHash16(string? monsterVarietyId)
    {
        if (!string.IsNullOrEmpty(monsterVarietyId) && MonsterHash16ByVarietyId.TryGetValue(monsterVarietyId, out ushort hash16))
            return hash16;
        return 0;
    }

    public (string VarietyId, ushort Hash16) SampleVarietyForCorpseType(CorpseTypeTagEntry corpseType)
    {
        if (SampleVarietiesByCorpseTypeRow.TryGetValue(corpseType.Row, out var pool) && pool.Length > 0)
            return pool[Random.Shared.Next(pool.Length)];
        if (SampleVarietyByCorpseTypeRow.TryGetValue(corpseType.Row, out var sample) && sample.Hash16 > 0)
            return sample;
        foreach (var fallback in SampleVarietyByCorpseTypeRow.Values)
        {
            if (fallback.Hash16 > 0)
                return fallback;
        }
        return ("Metadata/Monsters/Necropolis/TestCorpse", (ushort)0);
    }

    public NecropolisCraftingModEntry? RollCraftingMod(int corpseLevel, Random rng, double highTierMultiplier = 1.0)
    {
        return RollWeightedMod(CraftingMods, corpseLevel, rng, highTierMultiplier)
            ?? RollWeightedMod(CraftingMods, int.MaxValue, rng, highTierMultiplier);
    }

    static bool IsHighRarityTier(string tier) =>
        tier.Equals("chase", StringComparison.OrdinalIgnoreCase) ||
        tier.Equals("special", StringComparison.OrdinalIgnoreCase) ||
        tier.Equals("meta", StringComparison.OrdinalIgnoreCase) ||
        tier.Equals("unique", StringComparison.OrdinalIgnoreCase);

    static long EffectiveSpawnWeight(NecropolisCraftingModEntry mod, double highTierMultiplier)
    {
        if (mod.SpawnWeight <= 0)
            return 0;
        if (highTierMultiplier > 1.001 && IsHighRarityTier(mod.Tier))
            return Math.Max(1L, (long)Math.Round(mod.SpawnWeight * highTierMultiplier));
        return mod.SpawnWeight;
    }

    static NecropolisCraftingModEntry? RollWeightedMod(
        IReadOnlyList<NecropolisCraftingModEntry> mods,
        int maxRequiredLevel,
        Random rng,
        double highTierMultiplier)
    {
        long totalWeight = 0;
        for (int i = 0; i < mods.Count; i++)
        {
            var m = mods[i];
            if (m.MinCorpseLevel <= maxRequiredLevel)
                totalWeight += EffectiveSpawnWeight(m, highTierMultiplier);
        }
        if (totalWeight <= 0)
            return null;

        long roll = rng.NextInt64(totalWeight);
        for (int i = 0; i < mods.Count; i++)
        {
            var m = mods[i];
            if (m.MinCorpseLevel > maxRequiredLevel)
                continue;
            long w = EffectiveSpawnWeight(m, highTierMultiplier);
            if (w <= 0)
                continue;
            if (roll < w)
                return m;
            roll -= w;
        }
        return null;
    }
}

/// <summary>Loads Necropolis client tables from <see cref="ClientTables"/> and server weights from <c>world.db</c>.</summary>
public static class NecropolisCatalog
{
    static NecropolisCatalogSnapshot? _current;

    public static NecropolisCatalogSnapshot Current =>
        Volatile.Read(ref _current) ?? throw new InvalidOperationException("NecropolisCatalog has not been loaded yet.");

    public static NecropolisCatalogSnapshot Load(Action<string>? log = null)
    {
        var tagsTable = ClientTables.Table("Tags");
        var corpseTypeTable = ClientTables.Table("CorpseTypeTags");
        var craftingModsTable = ClientTables.Table("NecropolisCraftingMods");
        var craftBasesTable = ClientTables.Table("NecropolisCraftBases");
        var craftItemTypesTable = ClientTables.Table("NecropolisCraftItemTypes");
        var uniqueCraftsTable = ClientTables.Table("NecropolisUniqueCrafts");
        var monsterVarietiesTable = ClientTables.Table("MonsterVarieties");
        var statsTable = ClientTables.Table("Stats");

        var corpseTypes = new List<CorpseTypeTagEntry>(corpseTypeTable.Count);
        var corpseTypeByTagRow = new Dictionary<int, CorpseTypeTagEntry>();
        foreach (var row in corpseTypeTable)
        {
            int tagRow = row.Int("Tag");
            string tagId = tagRow >= 0 && tagRow < tagsTable.Count ? tagsTable[tagRow].Text("Id") ?? "" : "";
            var entry = new CorpseTypeTagEntry(
                Row: row.Index,
                TagRow: tagRow,
                TagId: tagId,
                Name: row.Text("Name") ?? tagId,
                TypeTag: row.Int("TypeTag"),
                Icon: row.Text("Icon") ?? "");
            corpseTypes.Add(entry);
            corpseTypeByTagRow[tagRow] = entry;
        }

        var monsterCorpseMap = new Dictionary<string, CorpseTypeTagEntry>(StringComparer.OrdinalIgnoreCase);
        var monsterHash16Map = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        var sampleVarietyMap = new Dictionary<int, (string VarietyId, ushort Hash16)>();
        var sampleVarietyPools = new Dictionary<int, List<(string VarietyId, ushort Hash16)>>();
        foreach (var row in monsterVarietiesTable)
        {
            string? id = row.Text("Id");
            if (string.IsNullOrEmpty(id)) continue;
            string? name = row.Text("Name");
            bool validDisplayName = IsValidDisplayMonsterName(name);
            ushort hash16 = row.IntOrNull("HASH16") is int h and > 0 and <= ushort.MaxValue ? (ushort)h : (ushort)0;
            if (hash16 > 0 && validDisplayName)
                monsterHash16Map[id] = hash16;

            int[] tagRows = row.Ints("TagsKeys");
            for (int i = 0; i < tagRows.Length; i++)
            {
                if (corpseTypeByTagRow.TryGetValue(tagRows[i], out var corpseType))
                {
                    monsterCorpseMap[id] = corpseType;
                    if (hash16 > 0 && validDisplayName)
                    {
                        if (!sampleVarietyMap.ContainsKey(corpseType.Row))
                            sampleVarietyMap[corpseType.Row] = (id, hash16);
                        if (!sampleVarietyPools.TryGetValue(corpseType.Row, out var pool))
                        {
                            pool = [];
                            sampleVarietyPools[corpseType.Row] = pool;
                        }
                        if (pool.Count < 64)
                            pool.Add((id, hash16));
                    }
                    break;
                }
            }
        }

        var (weights, worldSettings) = LoadWorldData(log);

        var craftingMods = new List<NecropolisCraftingModEntry>(craftingModsTable.Count);
        foreach (var row in craftingModsTable)
        {
            string id = row.Text("Id") ?? "";
            int weight = 0;
            int minLevel = 1;
            string tier = "common";

            if (weights.TryGetValue(row.Index, out var w))
            {
                weight = w.SpawnWeight;
                minLevel = w.MinCorpseLevel;
                tier = w.Tier;
            }
            else if (row.Index >= 2 && !string.Equals(id, "NULL", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(id, "DoesNothing", StringComparison.OrdinalIgnoreCase))
            {
                // Safe fallback if world.db migration has not run yet.
                weight = 100;
                minLevel = 1;
                tier = "fallback";
            }

            craftingMods.Add(new NecropolisCraftingModEntry(
                Row: row.Index,
                Id: id,
                Key: row.Int("__col1"),
                StatIds: row.Ints("Stats"),
                StatValues: row.Ints("StatsValues"),
                CraftingItemType: row.IntOrNull("CraftingItemType"),
                CorpsesNotConsumed: row.Bool("CorpsesNotConsumed"),
                CraftingItemTypes: row.Ints("CraftingItemTypes"),
                MatchingMonsters: row.Int("MatchingMonsters"),
                SpawnWeight: weight,
                MinCorpseLevel: minLevel,
                Tier: tier));
        }

        var craftBases = new List<NecropolisCraftBaseEntry>(craftBasesTable.Count);
        foreach (var row in craftBasesTable)
        {
            craftBases.Add(new NecropolisCraftBaseEntry(
                Row: row.Index,
                Id: row.Text("Id") ?? "",
                BaseItemRow: row.IntOrNull("BaseItem"),
                UniqueCraftRow: row.IntOrNull("UniqueCraft"),
                CraftItemTypeRow: row.IntOrNull("CraftItemType"),
                Name: row.Text("Name") ?? "",
                CraftTagRow: row.IntOrNull("CraftTag")));
        }

        var craftItemTypes = new List<NecropolisCraftItemTypeEntry>(craftItemTypesTable.Count);
        foreach (var row in craftItemTypesTable)
        {
            craftItemTypes.Add(new NecropolisCraftItemTypeEntry(
                Row: row.Index,
                Id: row.Text("Id") ?? "",
                Name: row.Text("Name") ?? "",
                ItemClassRow: row.IntOrNull("ItemClass"),
                ExorciseIcon: row.Text("ExorciseIcon") ?? "",
                IllustrationIcon: row.Text("IllustratuionIcon") ?? ""));
        }

        var uniqueCrafts = new List<NecropolisUniqueCraftEntry>(uniqueCraftsTable.Count);
        foreach (var row in uniqueCraftsTable)
        {
            uniqueCrafts.Add(new NecropolisUniqueCraftEntry(
                Row: row.Index,
                Id: row.Text("Id") ?? "",
                StatIds: row.Ints("Stats")));
        }

        var statIdByRow = new Dictionary<int, string>();
        foreach (var mod in craftingMods)
        {
            foreach (int sid in mod.StatIds)
            {
                if (sid >= 0 && sid < statsTable.Count && !statIdByRow.ContainsKey(sid))
                {
                    string? statId = statsTable[sid].Text("Id");
                    if (!string.IsNullOrEmpty(statId))
                        statIdByRow[sid] = statId;
                }
            }
        }

        var snapshot = new NecropolisCatalogSnapshot(
            corpseTypes,
            monsterCorpseMap.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            monsterHash16Map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            sampleVarietyMap.ToFrozenDictionary(),
            sampleVarietyPools.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
            craftingMods,
            craftBases,
            craftItemTypes,
            uniqueCrafts,
            statIdByRow.ToFrozenDictionary(),
            worldSettings);

        Volatile.Write(ref _current, snapshot);
        return snapshot;
    }

    static bool IsValidDisplayMonsterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return !name.Contains("<ERROR>", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("DNT", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("UNUSED", StringComparison.OrdinalIgnoreCase)
            && !name.Contains('[');
    }

    static (Dictionary<int, CraftingModWeightRow> Weights, NecropolisWorldSettings Settings) LoadWorldData(Action<string>? log)
    {
        var weights = new Dictionary<int, CraftingModWeightRow>();
        var settings = new NecropolisWorldSettings();

        string worldDbPath = GameData.DefaultPath;
        if (!File.Exists(worldDbPath))
        {
            log?.Invoke($"world.db not found at '{worldDbPath}', using fallback Necropolis weights.");
            return (weights, settings);
        }

        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = worldDbPath,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString());
            conn.Open();

            if (TableExists(conn, "necropolis_crafting_mod_weights"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT mod_row, mod_id, spawn_weight, min_corpse_level, tier FROM necropolis_crafting_mod_weights ORDER BY mod_row";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    int modRow = reader.GetInt32(0);
                    weights[modRow] = new CraftingModWeightRow(
                        modRow,
                        reader.GetString(1),
                        reader.GetInt32(2),
                        reader.GetInt32(3),
                        reader.GetString(4));
                }
            }

            if (TableExists(conn, "necropolis_settings"))
            {
                var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT key, value FROM necropolis_settings";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    map[reader.GetString(0)] = reader.GetDouble(1);

                settings = new NecropolisWorldSettings(
                    CoffinBaseDropChance: map.GetValueOrDefault("coffin_base_drop_chance", settings.CoffinBaseDropChance),
                    MagicMultiplier: map.GetValueOrDefault("coffin_magic_multiplier", settings.MagicMultiplier),
                    RareMultiplier: map.GetValueOrDefault("coffin_rare_multiplier", settings.RareMultiplier),
                    UniqueMultiplier: map.GetValueOrDefault("coffin_unique_multiplier", settings.UniqueMultiplier),
                    MagicLevelBonus: (int)Math.Round(map.GetValueOrDefault("coffin_magic_level_bonus", settings.MagicLevelBonus)),
                    RareLevelBonus: (int)Math.Round(map.GetValueOrDefault("coffin_rare_level_bonus", settings.RareLevelBonus)),
                    UniqueLevelBonus: (int)Math.Round(map.GetValueOrDefault("coffin_unique_level_bonus", settings.UniqueLevelBonus)));
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Failed reading Necropolis tables from world.db: {ex.Message}. Using fallback weights.");
        }

        return (weights, settings);
    }

    static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }
}
