namespace LocalExile.Mods.ExpandedCurrencies;

/// <summary>Shared LECE HostRuleset wire contract between the server and client halves of <c>expandedcurrencies</c>.</summary>
public static class ExpandedCurrenciesProtocol
{
    public const string ModId = "expandedcurrencies";
    public const string ChannelName = "expandedcurrencies";

    public const string ActionRequestType = "ActionRequest";
    public const string CatalogChunkType = "CatalogChunk";
    public const string CountsUpdateType = "CountsUpdate";
    public const string ToastNoticeType = "ToastNotice";
}

/// <summary>Client → Server action request over LECE <c>HostRuleset</c> (<c>0xA0</c>).</summary>
public sealed record ExpandedActionRequest(
    string Action,
    string? Id = null,
    int Count = 1,
    bool All = false,
    uint ItemId = 0,
    int CatalogVersion = 0);

/// <summary>Static currency slot metadata transmitted once per catalog version in compact chunks.</summary>
public sealed record ExpandedSlotMeta(
    string Id,
    string Name,
    string Cat,
    string Mod,
    string Icon,
    string Desc,
    int MaxStack);

/// <summary>Server → Client chunk of static slot metadata.</summary>
public sealed record ExpandedCatalogChunk(
    int CatalogVersion,
    int ChunkIndex,
    int TotalChunks,
    List<ExpandedSlotMeta> Slots);

/// <summary>Server → Client push of non-zero stored counts and summary totals.</summary>
public sealed record ExpandedCountsUpdate(
    long Rev,
    int CatalogVersion,
    int StoredKinds,
    long TotalUnits,
    Dictionary<string, long> Counts,
    List<ExpandedSlotMeta>? ExtraSlots = null);

/// <summary>Server → Client HUD toast message.</summary>
public sealed record ExpandedToastNotice(
    string Title,
    string Message,
    string Severity = "info");
