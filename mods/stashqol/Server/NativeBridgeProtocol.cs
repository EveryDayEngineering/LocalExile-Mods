using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
/// over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/>
/// directly so <c>System.Text.Json</c> never caches mod types in a collectible <c>AssemblyLoadContext</c>,
/// and coexists cleanly when an external <c>GatewayBridgeBus</c> is present.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = StashQolProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasStashQolPlugin;
    }

    readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    long _sequence;

    public ClientStatus? StatusOf(Player player) =>
        _clients.TryGetValue(player, out var status) ? status : null;

    public bool IsPluginReady(Player player) =>
        _clients.TryGetValue(player, out var status) && status.HasStashQolPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public void Clear() => _clients.Clear();

    /// <summary>
    /// Handles incoming <c>C→S 0x02CA</c> packets for ruleset <c>0xA0</c>.
    /// Returns <c>false</c> for <c>ClientHandshake</c> so every other LECE server mod also receives it,
    /// and returns <c>true</c> when consuming a message on the <c>stashqol</c> channel.
    /// </summary>
    public async Task<bool> TryHandleRulesetActionAsync(
        Player player,
        byte[] message,
        Func<Player, string, string, Task> onModMessage,
        Func<Player, Task>? onPluginHandshake = null)
    {
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row != HostRulesetId) return false;
        if (!TryDecodeEnvelope(payload, out string channel, out string messageType, out string payloadJson))
            return false;

        if (string.Equals(channel, SystemChannel, StringComparison.Ordinal)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool hasPlugin = ParseHasStashQolPlugin(payloadJson);
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasStashQolPlugin = hasPlugin;

            if (!HasExternalGatewayBus())
            {
                string handshakeJson = SerializeServerHandshakeJson();
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, handshakeJson,
                    "0x02c9 LECE ServerHandshake (0xA0)").ConfigureAwait(false);
            }

            if (hasPlugin && onPluginHandshake is not null)
            {
                await onPluginHandshake(player).ConfigureAwait(false);
            }

            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        var pluginStatus = _clients.GetOrCreateValue(player);
        pluginStatus.HasNativeHost = true;
        pluginStatus.HasStashQolPlugin = true;

        await onModMessage(player, messageType, payloadJson).ConfigureAwait(false);
        return true;
    }

    public Task SendToastAsync(Player player, StashQolToastNotification toast)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeToastJson(toast);
        return SendEnvelopeAsync(
            player,
            ModChannel,
            nameof(StashQolToastNotification),
            json,
            $"0x02c9 stashqol toast ({toast.Feature}: {toast.Title})");
    }

    public Task SendCustomAffinitiesAsync(Player player, IReadOnlyList<CustomAffinityRouteRule> routes)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeCustomAffinitiesJson(routes);
        return SendEnvelopeAsync(
            player,
            ModChannel,
            nameof(CustomAffinitySyncNotification),
            json,
            $"0x02c9 stashqol custom affinities ({routes.Count} route(s))");
    }

    async Task SendEnvelopeAsync(Player player, string channel, string messageType, string payloadJson, string log)
    {
        if (player.Closed || player.LeavingArea) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] frame = EncodeEnvelope(channel, messageType, payloadJson, seq);
        byte[] packet = InstanceRulesets.Data(HostRulesetId, frame);
        try
        {
            await Program.Send(player, packet, log).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient send errors during disconnect or unload.
        }
    }

    static bool HasExternalGatewayBus()
    {
        if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state)
            return false;
        if (!state.TryGetValue("participants", out object? raw)
            || raw is not ConcurrentDictionary<string, object[]> participants)
            return false;
        return !participants.IsEmpty;
    }

    static bool ParseHasStashQolPlugin(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out var mods)
                || mods.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(entry, "id", out var idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), StashQolProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }

        return false;
    }

    static string SerializeServerHandshakeJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("serverVersion", "LocalExile-3.29.3d");
            w.WriteString("bridgeVersion", "1.2.3");
            w.WriteNumber("protocolVersion", ProtocolVersion);
            w.WriteNumber("hostRulesetId", HostRulesetId);
            w.WriteNumber("preferredTransport", 1); // NetTransportKind.HostRuleset
            w.WriteStartArray("requiredMods");
            w.WriteEndArray();
            w.WriteStartArray("serverCapabilities");
            w.WriteStringValue(ModChannel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static string SerializeToastJson(StashQolToastNotification toast)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("feature", toast.Feature);
            w.WriteString("title", toast.Title);
            w.WriteString("message", toast.Message);
            w.WriteString("severity", toast.Severity);
            w.WriteNumber("affectedCount", toast.AffectedCount);
            w.WriteBoolean("requiresConfirmation", toast.RequiresConfirmation);
            if (toast.PendingTabIndex is int tab)
                w.WriteNumber("pendingTabIndex", tab);
            else
                w.WriteNull("pendingTabIndex");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static string SerializeCustomAffinitiesJson(IReadOnlyList<CustomAffinityRouteRule> routes)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("routes");
            foreach (var rule in routes)
            {
                w.WriteStartObject();
                w.WriteString("pattern", rule.Pattern);
                w.WriteNumber("tabIndex", rule.TabIndex);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ---- Zero-STJ-cache JsonDocument request parsers ----

    public static DepositAllRequest? ReadDepositAllRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new DepositAllRequest(
            FallbackTabIndex: GetNullableInt(root, "fallbackTabIndex"),
            RespectAffinities: GetBool(root, "respectAffinities", defaultValue: true));
    }

    public static VendorAllRequest? ReadVendorAllRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new VendorAllRequest(
            TabIndex: GetInt(root, "tabIndex", -1),
            Confirmed: GetBool(root, "confirmed", defaultValue: false));
    }

    public static InventorySortRequest? ReadInventorySortRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new InventorySortRequest(
            IncludeExpanded: GetBool(root, "includeExpanded", defaultValue: false));
    }

    public static UpgradeMapTiersRequest? ReadUpgradeMapTiersRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new UpgradeMapTiersRequest(
            MapTabIndex: GetInt(root, "mapTabIndex", -1),
            SpecificTier: GetNullableInt(root, "specificTier"),
            IncludeCorrupted: GetBool(root, "includeCorrupted", defaultValue: false));
    }

    public static UpgradeBlightOilsRequest? ReadUpgradeBlightOilsRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new UpgradeBlightOilsRequest(
            BlightTabIndex: GetInt(root, "blightTabIndex", -1),
            StopAtTier: GetNullableString(root, "stopAtTier"));
    }

    public static RollUntilRegexRequest? ReadRollUntilRegexRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new RollUntilRegexRequest(
            TargetInventoryId: GetUInt(root, "targetInventoryId", 0),
            TargetItemId: GetUInt(root, "targetItemId", 0),
            TargetGridX: GetInt(root, "targetGridX", 0),
            TargetGridY: GetInt(root, "targetGridY", 0),
            CurrencyMetadataPath: GetNullableString(root, "currencyMetadataPath") ?? StashQolProtocol.ChaosOrbMetadata,
            Pattern: GetNullableString(root, "pattern") ?? string.Empty,
            MaxRolls: GetInt(root, "maxRolls", 200),
            IgnoreCase: GetBool(root, "ignoreCase", defaultValue: true),
            MatchFullCard: GetBool(root, "matchFullCard", defaultValue: false));
    }

    public static BulkUseRequest? ReadBulkUseRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new BulkUseRequest(
            HoveredInventoryId: GetUInt(root, "hoveredInventoryId", 0),
            HoveredItemId: GetUInt(root, "hoveredItemId", 0),
            HoveredGridX: GetInt(root, "hoveredGridX", 0),
            HoveredGridY: GetInt(root, "hoveredGridY", 0),
            HoveredMetadataPath: GetNullableString(root, "hoveredMetadataPath") ?? string.Empty,
            HoveredStackSize: GetUInt(root, "hoveredStackSize", 0),
            CursorSourceInventoryId: GetNullableUInt(root, "cursorSourceInventoryId"),
            CursorItemId: GetNullableUInt(root, "cursorItemId"),
            CursorMetadataPath: GetNullableString(root, "cursorMetadataPath"),
            CursorStackSize: GetUInt(root, "cursorStackSize", 0),
            MaxActions: GetInt(root, "maxActions", 200));
    }

    public static PobImportRequest? ReadPobImportRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new PobImportRequest(
            Payload: GetNullableString(root, "payload") ?? string.Empty,
            AutoApplyOnLevelUp: GetBool(root, "autoApplyOnLevelUp", defaultValue: true),
            ApplyImmediately: GetBool(root, "applyImmediately", defaultValue: true));
    }

    public static PobToggleAutoApplyRequest? ReadPobToggleAutoApplyRequest(string json)
    {
        using var doc = TryParseObject(json);
        if (doc is null) return null;
        var root = doc.RootElement;
        return new PobToggleAutoApplyRequest(
            Enabled: GetBool(root, "enabled", defaultValue: true));
    }

    static JsonDocument? TryParseObject(string json)
    {
        try
        {
            var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return doc;
            doc.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    static bool GetBool(JsonElement obj, string name, bool defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var prop))
            return defaultValue;
        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => defaultValue,
        };
    }

    static int GetInt(JsonElement obj, string name, int defaultValue) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)
            ? v
            : defaultValue;

    static int? GetNullableInt(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)
            ? v
            : null;

    static uint GetUInt(JsonElement obj, string name, uint defaultValue) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt32(out uint v)
            ? v
            : defaultValue;

    static uint? GetNullableUInt(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt32(out uint v)
            ? v
            : null;

    static string? GetNullableString(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    // ---- NMOD binary envelope codec ----

    public static byte[] EncodeEnvelope(string channel, string messageType, string payloadJson, long sequence)
    {
        byte[] channelBytes = Encoding.UTF8.GetBytes(channel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payloadJson);

        int totalLength = 4 + 2 + 2 + channelBytes.Length + 2 + typeBytes.Length + 4 + payloadBytes.Length + 8;
        byte[] buffer = new byte[totalLength];
        Span<byte> span = buffer;
        int offset = 0;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), EnvelopeMagic);
        offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), ProtocolVersion);
        offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)channelBytes.Length);
        offset += 2;
        channelBytes.CopyTo(span.Slice(offset, channelBytes.Length));
        offset += channelBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)typeBytes.Length);
        offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length));
        offset += typeBytes.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)payloadBytes.Length);
        offset += 4;
        payloadBytes.CopyTo(span.Slice(offset, payloadBytes.Length));
        offset += payloadBytes.Length;
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), sequence);

        return buffer;
    }

    public static bool TryDecodeEnvelope(ReadOnlySpan<byte> frame, out string channel, out string messageType, out string payloadJson)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;

        if (frame.Length < 22) return false;
        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != EnvelopeMagic)
            return false;
        offset += 4;

        // protocolVersion (u16 BE)
        offset += 2;

        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + channelLen + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;

        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > frame.Length) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (offset + (long)payloadLen + 8 > frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
