using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Idols;

/// <summary>
/// Zero-dependency LECE / NativeMods <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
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
    public const string ModChannel = IdolBoardProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasIdolsPlugin;
    }

    readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    long _sequence;

    public ClientStatus? StatusOf(Player player) =>
        _clients.TryGetValue(player, out var status) ? status : null;

    public bool IsPluginReady(Player player) =>
        _clients.TryGetValue(player, out var status) && status.HasIdolsPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public void Clear() => _clients.Clear();

    /// <summary>
    /// Handles incoming <c>C→S 0x02CA</c> packets for ruleset <c>0xA0</c>:
    /// returns <c>false</c> for <c>ClientHandshake</c> (so all dual mods and any external bus also see it),
    /// and returns <c>true</c> for messages addressed to the <c>"idols"</c> channel.
    /// </summary>
    public async Task<bool> TryHandleRulesetActionAsync(
        Player player,
        byte[] message,
        Func<Player, Task> onPluginHandshake,
        Func<Player, string, string, Task> onChannelMessage)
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
            bool hasPlugin = ParseHasIdolsPlugin(payloadJson);
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasIdolsPlugin = hasPlugin;

            if (!HasExternalGatewayBus())
            {
                string handshakeJson = SerializeServerHandshakeJson();
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, handshakeJson,
                    "0x02c9 NativeMods ServerHandshake (0xA0 idols)").ConfigureAwait(false);
            }

            if (hasPlugin)
            {
                await onPluginHandshake(player).ConfigureAwait(false);
            }

            return false;
        }

        if (string.Equals(channel, ModChannel, StringComparison.Ordinal))
        {
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasIdolsPlugin = true;
            await onChannelMessage(player, messageType, payloadJson).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public Task SendBoardSyncAsync(Player player, IdolBoardStateSync sync)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeBoardSyncJson(sync);
        return SendEnvelopeAsync(player, ModChannel, IdolBoardProtocol.StateSyncMessageType, json,
            $"0x02c9 idols sync (placed={sync.Placed.Length}, inv={sync.Inventory.Length}, open={sync.OpenPanel})");
    }

    public Task SendToastAsync(Player player, IdolBoardToast toast)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeToastJson(toast);
        return SendEnvelopeAsync(player, ModChannel, IdolBoardProtocol.ToastMessageType, json,
            $"0x02c9 idols toast ({toast.Severity}: {toast.Title})");
    }

    public static bool TryParsePlaceRequest(string json, out PlaceIdolRequest request)
    {
        request = new PlaceIdolRequest(0, 0, -1, -1);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetUInt32(doc.RootElement, "sourceInventoryId", out uint srcInv)) return false;
            if (!TryGetUInt32(doc.RootElement, "itemId", out uint itemId)) return false;
            if (!TryGetInt32(doc.RootElement, "col", out int col)) return false;
            if (!TryGetInt32(doc.RootElement, "row", out int row)) return false;
            request = new PlaceIdolRequest(srcInv, itemId, col, row);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryParseRemoveRequest(string json, out RemoveIdolRequest request)
    {
        request = new RemoveIdolRequest(0);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetUInt32(doc.RootElement, "itemId", out uint itemId)) return false;
            request = new RemoveIdolRequest(itemId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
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

    static bool ParseHasIdolsPlugin(string json)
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
                    && string.Equals(idProp.GetString(), IdolBoardProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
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

    static bool TryGetUInt32(JsonElement obj, string name, out uint value)
    {
        value = 0;
        return TryGetPropertyIgnoreCase(obj, name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetUInt32(out value);
    }

    static bool TryGetInt32(JsonElement obj, string name, out int value)
    {
        value = 0;
        return TryGetPropertyIgnoreCase(obj, name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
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

    static string SerializeBoardSyncJson(IdolBoardStateSync sync)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();

            w.WriteStartArray("placed");
            foreach (var p in sync.Placed)
            {
                w.WriteStartObject();
                w.WriteNumber("itemId", p.ItemId);
                w.WriteNumber("col", p.Col);
                w.WriteNumber("row", p.Row);
                w.WriteNumber("width", p.Width);
                w.WriteNumber("height", p.Height);
                w.WriteString("name", p.Name);
                w.WriteString("baseName", p.BaseName);
                w.WriteNumber("rarity", p.Rarity);
                w.WriteBoolean("identified", p.Identified);
                w.WriteString("iconPath", p.IconPath);
                w.WriteStartArray("modLines");
                foreach (string line in p.ModLines) w.WriteStringValue(line);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("inventory");
            foreach (var inv in sync.Inventory)
            {
                w.WriteStartObject();
                w.WriteNumber("sourceInventoryId", inv.SourceInventoryId);
                w.WriteNumber("itemId", inv.ItemId);
                w.WriteNumber("col", inv.Col);
                w.WriteNumber("row", inv.Row);
                w.WriteNumber("width", inv.Width);
                w.WriteNumber("height", inv.Height);
                w.WriteString("name", inv.Name);
                w.WriteString("baseName", inv.BaseName);
                w.WriteNumber("rarity", inv.Rarity);
                w.WriteBoolean("identified", inv.Identified);
                w.WriteString("iconPath", inv.IconPath);
                w.WriteStartArray("modLines");
                foreach (string line in inv.ModLines) w.WriteStringValue(line);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteNumber("activeCellsTotal", sync.ActiveCellsTotal);
            w.WriteNumber("occupiedCells", sync.OccupiedCells);
            w.WriteNumber("legacyPanelCount", sync.LegacyPanelCount);
            w.WriteStartArray("activeModSummary");
            foreach (string line in sync.ActiveModSummary) w.WriteStringValue(line);
            w.WriteEndArray();
            w.WriteString("statusMessage", sync.StatusMessage);
            w.WriteBoolean("succeeded", sync.Succeeded);
            w.WriteBoolean("openPanel", sync.OpenPanel);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static string SerializeToastJson(IdolBoardToast toast)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("title", toast.Title);
            w.WriteString("message", toast.Message);
            w.WriteString("severity", toast.Severity);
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
        if (offset + (long)payloadLen + 8 > frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
