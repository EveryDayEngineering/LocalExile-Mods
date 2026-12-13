namespace LocalExile.Mods.LootTools;

/// <summary>
/// Shared constants, keybind/slot identifiers, wire message names, and server-clamped limits for <c>loottools</c>.
/// Compiled directly into both <c>loottools.dll</c> and <c>loottools.Client.dll</c>.
/// </summary>
public static class LootToolsProtocol
{
    public const string ModId = "loottools";
    public const string ChannelName = "loottools";

    public const string PanelUiPath = "Metadata/UI/Mods/LootTools/LootToolsPanel.ui";
    public const string PanelWindowId = "loottools_panel";

    public const string MagnetKeybindId = "loottools.magnet";
    public const string AoePickupKeybindId = "loottools.aoe_pickup";
    public const string LootMergeKeybindId = "loottools.merge";
    public const string FilterReloadKeybindId = "loottools.filter_reload";
    public const string TogglePanelKeybindId = "loottools.toggle_panel";

    public const string RailUiPath = "Metadata/UI/Mods/LootTools/LootToolsRail.ui";
    public const string RailId = "loottools.rail";

    // Bound the filter hint independently of the number of items the server may actually act on.
    public const int MaxCandidateIds = 4096;
    public const int MagnetDeadZone = 4;

    public const int MinRadiusCells = 5;
    public const int MaxRadiusCells = 80;
    public const int DefaultMagnetRadiusCells = 60;
    public const int DefaultPickupRadiusCells = 50;
    public const int DefaultMergeRadiusCells = 60;
    public const int MaxBatchEntityCount = 64;

    public const float MinAutoMergeIntervalSeconds = 0.5f;
    public const float MaxAutoMergeIntervalSeconds = 10.0f;
    public const float DefaultAutoMergeIntervalSeconds = 1.0f;

    /// <summary>Path of Exile 3.29 conversion factor from grid cells to 3D world units.</summary>
    public const float WorldUnitsPerGridCell = 10.869565f;

    public const ushort GoldMaxGroundStack = ushort.MaxValue;
}

/// <summary>
/// Client-to-server request to pull filter-visible ground items near the player.
/// Client never invents items — only sends <see cref="EntityIds"/> that passed PoE's active local item filter.
/// </summary>
public sealed record LootMagnetRequest(
    uint[] EntityIds,
    int RadiusCells = LootToolsProtocol.DefaultMagnetRadiusCells);

/// <summary>
/// Client-to-server request to pick up filter-visible ground items within pickup radius.
/// </summary>
public sealed record AoePickupRequest(
    uint[] EntityIds,
    int RadiusCells = LootToolsProtocol.DefaultPickupRadiusCells);

/// <summary>
/// A manual scan of all nearby stacks requires an explicit opt-in and server permission.
/// A filter response echoes a one-use server request. An empty list alone never expands the scope.
/// </summary>
public sealed record LootMergeRequest(uint[] EntityIds, int RadiusCells, bool AllNearby = false, long PassId = 0);

public sealed record LootToolsFilterPass(long PassId, int RadiusCells, bool Automatic);

public sealed record LootToolsPreferences(
    int MagnetRadius,
    int PickupRadius,
    int MergeRadius,
    bool AutoMergeEnabled,
    bool ScopeMergeToFilter);

public sealed record LootToolsStateRequest();

public sealed record LootToolsState(
    string CharacterName,
    string AreaId,
    string AreaName,
    bool CombatArea,
    int MaxMagnetRadius,
    int MaxPickupRadius,
    int MaxMergeRadius,
    int MaxBatchSize,
    double AutoMergeIntervalSeconds,
    bool RequireFilter,
    LootToolsPreferences Preferences);

public sealed record LootToolsToastNotification(
    string Title,
    string Message,
    string Severity = "Info",
    int GoldPicked = 0);
