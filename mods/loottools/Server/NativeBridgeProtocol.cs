using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.LootTools;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
/// over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/>
/// directly so <c>System.Text.Json</c> never caches mod types in a collectible <c>AssemblyLoadContext</c>,
/// and coexists cleanly with other LECE mods and any external <c>GatewayBridgeBus</c>.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = LootToolsProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasLootToolsPlugin;
    }

    public sealed record Handlers(
        Func<Player, LootMagnetRequest, Task> OnLootMagnet,
        Func<Player, AoePickupRequest, Task> OnAoePickup,
        Func<Player, LootMergeRequest, Task> OnLootMerge,
        Func<Player, LootToolsSetAutoMergeRequest, Task> OnSetAutoMerge);

    readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    long _sequence;

    public ClientStatus? StatusOf(Player player) =>
        _clients.TryGetValue(player, out var status) ? status : null;

    public bool IsPluginReady(Player player) =>
        _clients.TryGetValue(player, out var status) && status.HasLootToolsPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public void Clear() => _clients.Clear();

    /// <summary>
    /// Handles incoming <c>C→S 0x02CA</c> packets for ruleset <c>0xA0</c>.
    /// Returns <c>false</c> for <c>ClientHandshake</c> so every LECE server mod observes it;
    /// returns <c>true</c> for <c>channel == "loottools"</c> messages after dispatching them.
    /// </summary>
    public async Task<bool> TryHandleRulesetActionAsync(Player player, byte[] message, Handlers handlers)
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
            bool hasPlugin = ParseHasLootToolsPlugin(payloadJson);
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasLootToolsPlugin = hasPlugin;

            if (!HasExternalGatewayBus())
            {
                string handshakeJson = SerializeServerHandshakeJson();
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, handshakeJson,
                    "0x02c9 LECE ServerHandshake (0xA0)").ConfigureAwait(false);
            }

            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.Ordinal))
            return false;

        var client = _clients.GetOrCreateValue(player);
        client.HasNativeHost = true;
        client.HasLootToolsPlugin = true;

        switch (messageType)
        {
            case LootToolsProtocol.LootMagnetRequestType:
                if (TryParseLootMagnetRequest(payloadJson, out LootMagnetRequest? magnetReq))
                    await handlers.OnLootMagnet(player, magnetReq).ConfigureAwait(false);
                return true;

            case LootToolsProtocol.AoePickupRequestType:
                if (TryParseAoePickupRequest(payloadJson, out AoePickupRequest? pickupReq))
                    await handlers.OnAoePickup(player, pickupReq).ConfigureAwait(false);
                return true;

            case LootToolsProtocol.LootMergeRequestType:
                if (TryParseLootMergeRequest(payloadJson, out LootMergeRequest? mergeReq))
                    await handlers.OnLootMerge(player, mergeReq).ConfigureAwait(false);
                return true;

            case LootToolsProtocol.SetAutoMergeRequestType:
                if (TryParseSetAutoMergeRequest(payloadJson, out LootToolsSetAutoMergeRequest? autoMergeReq))
                    await handlers.OnSetAutoMerge(player, autoMergeReq).ConfigureAwait(false);
                return true;

            default:
                return true;
        }
    }

    public Task SendToastAsync(Player player, LootToolsToastNotification notification)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeToastNotificationJson(notification);
        return SendEnvelopeAsync(player, ModChannel, LootToolsProtocol.ToastNotificationType, json,
            $"0x02c9 loottools toast ({notification.Feature}: {notification.Title})");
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

    static bool ParseHasLootToolsPlugin(string json)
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
                    && string.Equals(idProp.GetString(), LootToolsProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }
        return false;
    }

    static bool TryParseLootMagnetRequest(string json, out LootMagnetRequest request)
    {
        request = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            uint[] entityIds = ReadUIntArray(doc.RootElement, "entityIds") ?? [];
            int radius = ReadInt32(doc.RootElement, "radiusCells", LootToolsProtocol.DefaultMagnetRadiusCells);
            request = new LootMagnetRequest(entityIds, radius);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    static bool TryParseAoePickupRequest(string json, out AoePickupRequest request)
    {
        request = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            uint[] entityIds = ReadUIntArray(doc.RootElement, "entityIds") ?? [];
            int radius = ReadInt32(doc.RootElement, "radiusCells", LootToolsProtocol.DefaultPickupRadiusCells);
            request = new AoePickupRequest(entityIds, radius);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    static bool TryParseLootMergeRequest(string json, out LootMergeRequest request)
    {
        request = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            uint[]? entityIds = ReadUIntArray(doc.RootElement, "entityIds");
            int radius = ReadInt32(doc.RootElement, "radiusCells", LootToolsProtocol.DefaultMergeRadiusCells);
            bool isAutoMerge = ReadBool(doc.RootElement, "isAutoMerge", false);
            request = new LootMergeRequest(entityIds, radius, isAutoMerge);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    static bool TryParseSetAutoMergeRequest(string json, out LootToolsSetAutoMergeRequest request)
    {
        request = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            bool enabled = ReadBool(doc.RootElement, "enabled", false);
            int radius = ReadInt32(doc.RootElement, "radiusCells", LootToolsProtocol.DefaultMergeRadiusCells);
            request = new LootToolsSetAutoMergeRequest(enabled, radius);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;
        foreach (JsonProperty prop in obj.EnumerateObject())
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

    static uint[]? ReadUIntArray(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement elem) || elem.ValueKind != JsonValueKind.Array)
            return null;
        int len = elem.GetArrayLength();
        if (len == 0) return [];
        var list = new List<uint>(Math.Min(len, LootToolsProtocol.MaxBatchEntityCount * 2));
        foreach (JsonElement item in elem.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out uint id))
                list.Add(id);
        }
        return [.. list];
    }

    static int ReadInt32(JsonElement obj, string name, int fallback) =>
        TryGetPropertyIgnoreCase(obj, name, out JsonElement elem)
        && elem.ValueKind == JsonValueKind.Number
        && elem.TryGetInt32(out int value)
            ? value
            : fallback;

    static bool ReadBool(JsonElement obj, string name, bool fallback) =>
        TryGetPropertyIgnoreCase(obj, name, out JsonElement elem)
        && elem.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? elem.GetBoolean()
            : fallback;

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

    static string SerializeToastNotificationJson(LootToolsToastNotification n)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("feature", n.Feature);
            w.WriteString("title", n.Title);
            w.WriteString("message", n.Message);
            w.WriteString("severity", n.Severity);
            w.WriteNumber("affectedCount", n.AffectedCount);
            w.WriteNumber("goldPicked", n.GoldPicked);
            w.WriteNumber("inventoryFullSkipped", n.InventoryFullSkipped);
            w.WriteNumber("mergedPilesRemoved", n.MergedPilesRemoved);
            w.WriteNumber("mergedPilesCreated", n.MergedPilesCreated);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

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
        // Compared as long: offset + payloadLen + 8 overflows an int for a huge length.
        if (offset + (long)payloadLen + 8 > frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
