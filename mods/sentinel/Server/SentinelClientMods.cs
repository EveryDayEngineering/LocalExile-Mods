using GameServer.Modding;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// The 14 Sentinel affixes of 3.18.0 the current client's Mods table no longer has (Hostile … Combative, Ample …
/// Capacious, of Reprieve … of Serenity, of Mystery). The client half appends them (client-assets/patches/
/// sentinel.datpatch.json); the server learns their rows and hashes from the merge's content-row-map.json, so it knows
/// them only when the server's client folder has the client half installed, and every player then needs it too.
/// </summary>
static class SentinelClientMods
{
    /// <summary>A missing affix: the stock 3.29 row it is cloned from (its stats' Local and Scalable flags, ModType),
    /// its 3.18.0 name, level and ranges, and the family the tiers share.</summary>
    sealed record Missing(string Id, string From, string Name, int GenerationType, int Level, (int Min, int Max)[] Ranges,
        string ModType, int Family);

    /// <summary>"of Mystery" has no ModFamily row in the current client (one per reward type, Sentinel's gone), and
    /// LECE's bundled schema cannot append one: a family number past the client's (5,4xx) keeps its tiers apart.</summary>
    const int MysteryFamily = 1_000_000;

    static readonly Missing[] Mods =
    [
        new("SentinelAggroRadius1", "SentinelDroneAggroRadiusUnique1", "Hostile", 1, 1, [(30, 39)], "SentinelDroneAggroRadius", 5423),
        new("SentinelAggroRadius2", "SentinelDroneAggroRadiusUnique1", "Insistent", 1, 45, [(40, 49)], "SentinelDroneAggroRadius", 5423),
        new("SentinelAggroRadius3", "SentinelDroneAggroRadiusUnique1", "Combative", 1, 60, [(50, 59)], "SentinelDroneAggroRadius", 5423),
        new("SentinelLocalCharge1", "SentinelDroneLocalChargeUnique1", "Ample", 1, 1, [(1, 2)], "SentinelDroneLocalCharge", 5426),
        new("SentinelLocalCharge2", "SentinelDroneLocalChargeUnique1", "Vast", 1, 7, [(3, 4)], "SentinelDroneLocalCharge", 5426),
        new("SentinelLocalCharge3", "SentinelDroneLocalChargeUnique1", "Substantial", 1, 29, [(5, 6)], "SentinelDroneLocalCharge", 5426),
        new("SentinelLocalCharge4", "SentinelDroneLocalChargeUnique1", "Extensive", 1, 55, [(7, 8)], "SentinelDroneLocalCharge", 5426),
        new("SentinelLocalCharge5", "SentinelDroneLocalChargeUnique1", "Capacious", 1, 75, [(9, 10)], "SentinelDroneLocalCharge", 5426),
        new("SentinelReducedDifficulty1", "SentinelIncreasedDifficulty1", "of Reprieve", 2, 1, [(-19, -10)], "SentinelDroneReducedDifficulty", 5437),
        new("SentinelReducedDifficulty2", "SentinelIncreasedDifficulty1", "of Solace", 2, 45, [(-29, -20)], "SentinelDroneReducedDifficulty", 5437),
        new("SentinelReducedDifficulty3", "SentinelIncreasedDifficulty1", "of Serenity", 2, 60, [(-40, -30)], "SentinelDroneReducedDifficulty", 5437),
        new("SentinelDroneSentinelRewardChance1", "SentinelDroneDeliriumRewardChance1", "of Mystery", 2, 24, [(20, 25), (4, 4)], "SentinelDroneSentinelRewardChance", MysteryFamily),
        new("SentinelDroneSentinelRewardChance2", "SentinelDroneDeliriumRewardChance1", "of Mystery", 2, 68, [(26, 30), (6, 6)], "SentinelDroneSentinelRewardChance", MysteryFamily),
        new("SentinelDroneSentinelRewardChance3", "SentinelDroneDeliriumRewardChance1", "of Mystery", 2, 80, [(31, 40), (8, 8)], "SentinelDroneSentinelRewardChance", MysteryFamily),
    ];

    static readonly HashSet<string> Ids = new(Mods.Select(m => m.Id), StringComparer.Ordinal);

    /// <summary>Whether this Mods id is one of the client half's affixes, which items keep in their content data
    /// (<see cref="SentinelItems.ClientModsKey"/>).</summary>
    internal static bool Owns(string modId) => Ids.Contains(modId);

    /// <summary>Registers the affixes the client half appended (until the mod unloads); none without its merge. Items
    /// keep them in their content data, from which <see cref="GameEvents.ItemExtraMods"/> adds them to the item.</summary>
    internal static void Register(string owner, IModuleContext module)
    {
        GameEvents.ItemExtraMods.Add(owner, item => item.ContentData is { } data && data.ContainsKey(SentinelItems.ClientModsKey)
            ? SentinelItems.ClientMods(item, Program.Items.Mods) : null);
        ContentRowMap? map;
        try { map = ContentRowMap.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            module.Log($"Sentinel: the client half's row map cannot be read ({ex.Message}); the 14 3.18 affixes are off");
            return;
        }
        if (map is null)
        {
            module.Log("Sentinel: no client mods merged in the server's client folder; the 14 3.18 affixes are off");
            return;
        }
        var stock = Program.Items.Mods;
        // The rows another mod already holds: a stale row map must not put one of ours over them.
        var held = new Dictionary<int, string>();
        foreach (var x in stock.All)
            if (!Ids.Contains(x.Id)) held[x.Row] = x.Id;
        int added = 0;
        foreach (var m in Mods)
        {
            if (map.Find("Mods", m.Id) is not { Hash16: ushort hash } row || row.ModId != owner)
            {
                module.Log($"Sentinel: {m.Id} is not in the client half's row map; it is off");
                continue;
            }
            if (held.TryGetValue(row.RowIndex, out string? holder))
            {
                module.Log($"Sentinel: {m.Id}'s row {row.RowIndex} is {holder}'s in this client; {m.Id} is off");
                continue;
            }
            if (stock.ById(m.From) is not { } clone || clone.Stats.Count != m.Ranges.Length)
            {
                module.Log($"Sentinel: no {m.From} with {m.Ranges.Length} stat(s) in this client; {m.Id} is off");
                continue;
            }
            if (stock.ByHash(hash) is { } taken && taken.Id != m.Id)
            {
                module.Log($"Sentinel: {m.Id}'s hash {hash:x4} is {taken.Id}'s in this client; {m.Id} is off");
                continue;
            }
            var stats = clone.Stats.Select((s, i) => s with { Min = m.Ranges[i].Min, Max = m.Ranges[i].Max });
            // The Sentinel's reward chance (of Mystery's first stat) replaces the Delirium one of its clone.
            if (m.Family == MysteryFamily) stats = stats.Select((s, i) => i == 0 ? s with { Id = Stat.SentinelTagSentinelRewardChancePermillage } : s);
            module.Lifetime.Own(ModCatalog.RegisterOverlay(owner, clone with
            {
                Row = row.RowIndex, Id = m.Id, Hash = hash, Name = m.Name, GenerationType = m.GenerationType, Level = m.Level,
                Stats = stats.ToArray(), MaxLevel = 100, Families = [m.Family], ModType = m.ModType, Ranges = null,
                // Rolled from SentinelTables318.Affixes (3.18.0's weights), not from the catalog's.
                SpawnWeights = [], GenerationWeights = [],
            }));
            added++;
        }
        module.Log($"Sentinel: {added} of the {Mods.Length} 3.18 affixes from the client half");
    }
}
