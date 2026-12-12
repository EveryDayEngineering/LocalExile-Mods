using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ExpandedCurrencies;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope codec.
/// Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/> directly so <c>System.Text.Json</c>
/// never caches mod types in a collectible <c>AssemblyLoadContext</c>, and coexists cleanly with other LECE mods.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = Client.DefaultRulesetId;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = ExpandedCurrenciesProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    readonly ConditionalWeakTable<Player, ClientState> _clients = new();
    long _sequence;

    sealed class ClientState
    {
        public bool HasPlugin;
    }

    public bool HasPlugin(Player player) =>
        _clients.TryGetValue(player, out var state) && state.HasPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public async Task<bool> TryHandleRulesetAsync(
        IClientChannel channel,
        ReadOnlyMemory<byte> payload,
        Func<IClientChannel, ExpandedActionRequest, Task> onAction,
        Func<IClientChannel, Task> onPluginReady)
    {
        if (!TryDecodeEnvelope(payload.Span, out string envChannel, out string messageType, out string payloadJson))
            return false;

        if (string.Equals(envChannel, SystemChannel, StringComparison.Ordinal)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool hasPlugin = ParseHasPlugin(payloadJson);
            if (hasPlugin)
                _clients.GetOrCreateValue(channel.Player).HasPlugin = true;

            if (!HasExternalGatewayBus())
            {
                await SendEnvelopeAsync(channel, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(),
                    "expandedcurrencies: LECE ServerHandshake").ConfigureAwait(false);
            }

            if (hasPlugin)
                await onPluginReady(channel).ConfigureAwait(false);

            // Always return false so other LECE server mods also receive ClientHandshake.
            return false;
        }

        if (!string.Equals(envChannel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        _clients.GetOrCreateValue(channel.Player).HasPlugin = true;

        if (string.Equals(messageType, ExpandedCurrenciesProtocol.ActionRequestType, StringComparison.Ordinal))
        {
            var req = ReadActionRequest(payloadJson);
            if (req is not null)
                await onAction(channel, req).ConfigureAwait(false);
        }

        return true;
    }

    public Task SendCatalogChunkAsync(IClientChannel channel, int catalogVersion, int chunkIndex, int totalChunks,
        IReadOnlyList<ExpandedSlotMeta> slots)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        var buffer = new ArrayBufferWriter<byte>(8192);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("catalogVersion", catalogVersion);
            w.WriteNumber("chunkIndex", chunkIndex);
            w.WriteNumber("totalChunks", totalChunks);
            w.WriteStartArray("slots");
            for (int i = 0; i < slots.Count; i++)
                WriteSlotMeta(w, slots[i]);
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return SendEnvelopeAsync(
            channel,
            ModChannel,
            ExpandedCurrenciesProtocol.CatalogChunkType,
            Encoding.UTF8.GetString(buffer.WrittenSpan),
            $"expandedcurrencies: catalog chunk {chunkIndex + 1}/{totalChunks}");
    }

    public Task SendCountsUpdateAsync(
        IClientChannel channel,
        long rev,
        int catalogVersion,
        int storedKinds,
        long totalUnits,
        IReadOnlyDictionary<string, long> counts,
        IReadOnlyList<ExpandedSlotMeta>? extraSlots)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("rev", rev);
            w.WriteNumber("catalogVersion", catalogVersion);
            w.WriteNumber("storedKinds", storedKinds);
            w.WriteNumber("totalUnits", totalUnits);
            w.WriteStartObject("counts");
            foreach (var (id, count) in counts)
            {
                if (count > 0)
                    w.WriteNumber(id, count);
            }
            w.WriteEndObject();
            if (extraSlots is { Count: > 0 })
            {
                w.WriteStartArray("extraSlots");
                for (int i = 0; i < extraSlots.Count; i++)
                    WriteSlotMeta(w, extraSlots[i]);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }

        return SendEnvelopeAsync(
            channel,
            ModChannel,
            ExpandedCurrenciesProtocol.CountsUpdateType,
            Encoding.UTF8.GetString(buffer.WrittenSpan),
            $"expandedcurrencies: counts rev {rev} ({storedKinds} kinds)");
    }

    public Task SendToastAsync(IClientChannel channel, string title, string message, string severity = "info")
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("title", title);
            w.WriteString("message", message);
            w.WriteString("severity", severity);
            w.WriteEndObject();
        }

        return SendEnvelopeAsync(
            channel,
            ModChannel,
            ExpandedCurrenciesProtocol.ToastNoticeType,
            Encoding.UTF8.GetString(buffer.WrittenSpan),
            $"expandedcurrencies: toast ({title})");
    }

    static void WriteSlotMeta(Utf8JsonWriter w, ExpandedSlotMeta s)
    {
        w.WriteStartObject();
        w.WriteString("id", s.Id);
        w.WriteString("name", s.Name);
        w.WriteString("cat", s.Cat);
        w.WriteString("mod", s.Mod);
        w.WriteString("icon", s.Icon);
        w.WriteString("desc", s.Desc);
        w.WriteNumber("maxStack", s.MaxStack);
        w.WriteEndObject();
    }

    async Task SendEnvelopeAsync(IClientChannel channel, string envChannel, string messageType, string payloadJson, string log)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] frame = EncodeEnvelope(envChannel, messageType, payloadJson, seq);
        try
        {
            await channel.SendRuleset(HostRulesetId, frame, log).ConfigureAwait(false);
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

    static bool ParseHasPlugin(string json)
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
                    && string.Equals(idProp.GetString(), ExpandedCurrenciesProtocol.ModId, StringComparison.OrdinalIgnoreCase))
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
            w.WriteString("bridgeVersion", "1.3.0");
            w.WriteNumber("protocolVersion", ProtocolVersion);
            w.WriteNumber("hostRulesetId", HostRulesetId);
            w.WriteNumber("preferredTransport", 1);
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

    static ExpandedActionRequest? ReadActionRequest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var root = doc.RootElement;
            string action = GetString(root, "action") ?? "";
            if (string.IsNullOrWhiteSpace(action)) return null;
            return new ExpandedActionRequest(
                Action: action,
                Id: GetString(root, "id"),
                Count: GetInt(root, "count", 1),
                All: GetBool(root, "all", false),
                ItemId: GetUInt(root, "itemId", 0),
                CatalogVersion: GetInt(root, "catalogVersion", 0));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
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

    static string? GetString(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    static bool GetBool(JsonElement obj, string name, bool def) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : def;

    static int GetInt(JsonElement obj, string name, int def) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)
            ? v
            : def;

    static uint GetUInt(JsonElement obj, string name, uint def) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt32(out uint v)
            ? v
            : def;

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
