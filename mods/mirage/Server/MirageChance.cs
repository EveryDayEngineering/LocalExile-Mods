using GameServer.Core;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The game's chance for a map to hold a captive djinn: 3.30.0's WorldAreaLeagueChances gives the Mirage (CoreLeagues
/// "Mirage") its own column, which the 3.29 table has not, so its values are here by the table's row, and the area's row
/// is the 3.29 client's own (WorldAreas <c>LeagueChance1</c>, <c>LeagueChance2</c> in Ruthless, as
/// <see cref="LeagueChances"/> reads them). Every other row (unique maps, the campaign, bosses) has none; 3.30's Act 9
/// desert (35%) is out of the mod's scope, which holds captives in maps only.
/// </summary>
static class MirageChance
{
    static readonly Dictionary<string, int> ByRow = new(StringComparer.Ordinal)
    {
        ["MapWorldsDefault"] = 5,
        ["MapWorldsDefaultHardMode"] = 3,
        ["OldAtlasDefault"] = 8,
        ["MapTierLess"] = 8,
        ["Map2TierLess"] = 8,
        ["MapAtlasVaalPyramid"] = 8,
        ["MapAtlasScriptorium"] = 8,
    };

    // Area id → its rows' ids (normal, Ruthless), read once from the client tables.
    static readonly Lazy<Dictionary<string, (string? Normal, string? HardMode)>> Areas = new(Load, LazyThreadSafetyMode.PublicationOnly);

    /// <summary>The area's chance in percent before any stat, 0 for an area without one.</summary>
    public static int Of(string areaId, bool hardMode) =>
        Areas.Value.TryGetValue(areaId, out var rows) && (hardMode ? rows.HardMode : rows.Normal) is { } row
            ? ByRow.GetValueOrDefault(row) : 0;

    static Dictionary<string, (string?, string?)> Load()
    {
        var areas = new Dictionary<string, (string?, string?)>(StringComparer.Ordinal);
        if (ClientTables.TableOrNull("WorldAreaLeagueChances") is not { } chances || ClientTables.TableOrNull("WorldAreas") is not { } worldAreas)
        {
            MirageMod.Log("Mirage: no WorldAreas/WorldAreaLeagueChances table; the game's chance is 0 in every map");
            return areas;
        }
        List<string?> rows = [.. chances.Select(r => r.Text("Id"))];
        string? Row(int? index) => index is int i && (uint)i < (uint)rows.Count ? rows[i] : null;
        foreach (var a in worldAreas)
            if (a.Text("Id") is { } id)
                areas.TryAdd(id, (Row(a.IntOrNull("LeagueChance1")), Row(a.IntOrNull("LeagueChance2"))));
        return areas;
    }
}
