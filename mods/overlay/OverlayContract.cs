namespace LocalExile.Mods.Overlay;

/// <summary>
/// Shared channel identifiers and wire message DTOs compiled directly into both the server mod
/// and the LECE client plugin (zero cross-assembly dependency, safe for collectible ALCs).
/// </summary>
public static class OverlayProtocol
{
    public const string ModId = "overlay";
    public const string ChannelName = "overlay";

    public const string HelloReqType = nameof(OverlayHelloReq);
    public const string HelloAckType = nameof(OverlayHelloAck);
    public const string CmdListType = nameof(OverlayCmdList);
    public const string CmdReqType = nameof(OverlayCmdReq);
    public const string CmdRespType = nameof(OverlayCmdResp);
    public const string SyncTickType = nameof(OverlaySyncTick);
    public const string SyncReqType = nameof(OverlaySyncReq);
    public const string MinimapReqType = nameof(OverlayMinimapReq);
    public const string MinimapChunkType = nameof(OverlayMinimapChunk);
    public const string WorldReqType = nameof(OverlayWorldReq);
    public const string WorldRespType = nameof(OverlayWorldResp);
    public const string WorldActionType = nameof(OverlayWorldAction);
    public const string CharActionType = nameof(OverlayCharAction);
    public const string ActionAckType = nameof(OverlayActionAck);
    public const string PacketReqType = nameof(OverlayPacketReq);
    public const string PacketRespType = nameof(OverlayPacketResp);

    /// <summary>Maximum base64 payload characters per minimap chunk to stay well under the 65,535-byte ruleset frame cap.</summary>
    public const int MinimapChunkChars = 36_000;
}

public sealed record OverlayHelloReq(string ClientVersion = "1.0.0", string SdkVersion = "1.5.0");

public sealed record OverlayHelloAck(
    string ServerVersion,
    bool AllowGmActions,
    bool AllowWorldTravel,
    bool AllowCharacterEdits,
    bool AllowMinimapTeleport,
    bool AllowPacketCounters,
    int SyncIntervalMs,
    bool AccountAllowed,
    string AccountName,
    int TotalAreas,
    string? ServerBuild = null);

public sealed record OverlayCmdEntry(string Name, string Usage, IReadOnlyList<string> Arguments);

public sealed record OverlayCmdList(int ChunkIndex, int ChunkCount, IReadOnlyList<OverlayCmdEntry> Commands);

public sealed record OverlayCmdReq(int RequestId, string CommandLine);

public sealed record OverlayCmdResp(int RequestId, string CommandLine, bool Ok, double ElapsedMs, IReadOnlyList<string> Lines);

public sealed record OverlaySyncTick(
    long ServerTimeMs,
    string AreaId,
    string AreaName,
    ushort AreaHash,
    uint AreaSeed,
    int GridX,
    int GridY,
    int GridW,
    int GridH,
    bool HasWalkable,
    bool ServerGenerated,
    float TickMs,
    uint Life,
    uint MaxLife,
    uint Mana,
    uint MaxMana,
    string CharacterName,
    string League,
    int Level,
    uint Experience,
    uint Gold,
    int PassiveCount,
    int RefundPoints,
    int WaypointCount,
    int QuestFlagCount,
    int LiveInstanceCount,
    int OnlinePlayerCount,
    float OutgoingPacketsPerSec,
    int ServerGeneration = 0,
    string ObservedMode = "unconfirmed");

public sealed record OverlaySyncReq(ushort ExpectedHash = 0);

public sealed record OverlayMinimapReq(ushort ExpectedHash = 0);

public sealed record OverlayMinimapMarker(int X, int Y, string Kind, string Label, ushort DestHash = 0);

public sealed record OverlayMinimapChunk(
    ushort AreaHash,
    string AreaId,
    uint AreaSeed,
    int GridW,
    int GridH,
    int SpawnX,
    int SpawnY,
    bool HasWalkable,
    bool ServerGenerated,
    int ChunkIndex,
    int ChunkCount,
    string DataBase64,
    IReadOnlyList<OverlayMinimapMarker> Markers);

public sealed record OverlayWorldReq(string Filter = "", int MaxAreas = 120);

public sealed record OverlayLiveInstance(string AreaId, string AreaName, ushort Hash, uint Seed, int GridW, int GridH, string ViewPlayer);

public sealed record OverlayAreaSummary(string Id, string Name);

public sealed record OverlayWorldResp(
    IReadOnlyList<OverlayLiveInstance> Instances,
    IReadOnlyList<OverlayMinimapMarker> Transitions,
    IReadOnlyList<OverlayAreaSummary> Areas,
    int TotalAreas);

public sealed record OverlayWorldAction(
    int RequestId,
    string Action,
    int X = 0,
    int Y = 0,
    string Target = "",
    bool FlagValue = true);

public sealed record OverlayCharAction(
    int RequestId,
    string Action,
    long Value = 0);

public sealed record OverlayActionAck(int RequestId, string Action, bool Ok, string Message);

public sealed record OverlayPacketReq(bool Reset = false, int Limit = 128);

public sealed record OverlayPacketCount(ushort Opcode, long Count);

public sealed record OverlayPacketResp(long TotalOutgoing, float PacketsPerSec, IReadOnlyList<OverlayPacketCount> Outgoing);
