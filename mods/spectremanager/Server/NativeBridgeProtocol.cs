// Adapted from the deathrecap mod in this repository (Apache License 2.0, see LICENSE at the repository root): renamed and trimmed to this mod's messages.
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SpectreManager;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
/// over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/>
/// directly so <c>System.Text.Json</c> never caches mod types in a collectible <c>AssemblyLoadContext</c>.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = SpectreManagerProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    sealed class ClientStatus
    {
        public bool HasPlugin;
        public long Window;
        public int Requests;

        public bool Admit()
        {
            lock (this)
            {
                long now = Environment.TickCount64;
                if (now - Window >= 1000) { Window = now; Requests = 0; }
                return ++Requests <= 12;
            }
        }
    }

    readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    long _sequence;

    public bool IsPluginReady(Player player) =>
        _clients.TryGetValue(player, out var status) && status.HasPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    /// <summary>Handles the client's handshake and <see cref="SpectreManagerRequest"/>s; anything else is left to others.</summary>
    public async Task<bool> TryHandleRulesetActionAsync(Player player, byte[] message, Func<Player, SpectreManagerRequest, Task> onRequest)
    {
        if (message.Length > ushort.MaxValue + 8 || player.Closed || player.LeavingArea) return false;
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row != HostRulesetId) return false;
        if (!TryDecodeEnvelope(payload, out string channel, out string messageType, out string payloadJson))
            return false;

        if (channel == SystemChannel && messageType == ClientHandshakeType)
        {
            _clients.GetOrCreateValue(player).HasPlugin = ParseHasPlugin(payloadJson);
            if (!HasExternalGatewayBus())
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(),
                    "0x02c9 LECE ServerHandshake (0xA0)").ConfigureAwait(false);
            return false;
        }

        if (channel != ModChannel || messageType != nameof(SpectreManagerRequest)) return false;
        var status = _clients.GetOrCreateValue(player);
        if (status.Admit() && ParseRequest(payloadJson) is { } request)
        {
            status.HasPlugin = true;
            await onRequest(player, request).ConfigureAwait(false);
        }
        return true;
    }

    // Batches count up across mod reloads (the client drops parts older than what it shows).
    static long _batch = DateTime.UtcNow.Ticks;

    /// <summary>Sends the state, in several messages when the library is too long for one.</summary>
    public async Task SendStateAsync(Player player, SpectreManagerState state)
    {
        var parts = SpectreStateWire.Split(state, Interlocked.Increment(ref _batch));
        foreach (var part in parts)
            await SendEnvelopeAsync(player, ModChannel, SpectreManagerProtocol.StateType, SpectreStateWire.Json(part),
                parts.Count == 1 ? "0x02c9 spectremanager state" : $"0x02c9 spectremanager state {part.Part + 1}/{parts.Count}").ConfigureAwait(false);
    }

    /// <summary>Sends one spectre's info window (short enough for one message: the modifier list is capped).</summary>
    public Task SendInfoAsync(Player player, SpectreManagerInfo info)
    {
        string json = SpectreInfoWire.Json(info);
        if (Encoding.UTF8.GetByteCount(json) > SpectreStateWire.MaxPartBytes)
            json = SpectreInfoWire.Json(new("Spectre", "This report is too large to display.", [], [], []));
        return SendEnvelopeAsync(player, ModChannel, SpectreManagerProtocol.InfoType, json, "0x02c9 spectremanager info");
    }

    static SpectreManagerRequest? ParseRequest(string payloadJson)
    {
        if (payloadJson.Length > 4096) return null;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "action", out var action) || action.ValueKind != JsonValueKind.String)
                return null;
            int number = TryGetPropertyIgnoreCase(doc.RootElement, "number", out var n) && n.ValueKind == JsonValueKind.Number
                && n.TryGetInt32(out int value) ? value : 0;
            uint Id(string name) => TryGetPropertyIgnoreCase(doc.RootElement, name, out var p) && p.ValueKind == JsonValueKind.Number
                && p.TryGetUInt32(out uint v) ? v : 0;
            string Text(string name) => TryGetPropertyIgnoreCase(doc.RootElement, name, out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString() ?? "" : "";
            var request = new SpectreManagerRequest(action.GetString()!, number, Id("id"), Id("replace"), Text("value"), Text("variety"));
            if (request.Variety.Length > 1024 || request.Value.Length > 16 || number < 0) return null;
            return request.Action switch
            {
                SpectreManagerProtocol.List => request,
                SpectreManagerProtocol.Scope when SpectreBook.ParseScope(request.Value) != null => request,
                SpectreManagerProtocol.Unsummon when request.Id != 0 => request,
                SpectreManagerProtocol.Info when request.Id != 0 || request.Variety.Length > 0 => request,
                SpectreManagerProtocol.Lay or SpectreManagerProtocol.Raise or SpectreManagerProtocol.Forget
                    or SpectreManagerProtocol.Favorite when request.Variety.Length > 0 => request,
                _ => null
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    static bool ParseHasPlugin(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out var modsProp)
                && !TryGetPropertyIgnoreCase(doc.RootElement, "mods", out modsProp))
                return false;
            if (modsProp.ValueKind != JsonValueKind.Array) return false;
            foreach (var entry in modsProp.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(entry, "id", out var idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), SpectreManagerProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return false; }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        value = default;
        return false;
    }

    static bool HasExternalGatewayBus() =>
        AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> state
        && state.TryGetValue("participants", out object? registered)
        && registered is ConcurrentDictionary<string, object[]> participants
        && !participants.IsEmpty;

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

    Task SendEnvelopeAsync(Player player, string channel, string messageType, string payloadJson, string label)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] packet = InstanceRulesets.Data(HostRulesetId, EncodeEnvelope(channel, messageType, payloadJson, seq));
        return Program.Send(player, packet, label);
    }

    static byte[] EncodeEnvelope(string channel, string messageType, string payloadJson, long sequence)
    {
        byte[] channelBytes = Encoding.UTF8.GetBytes(channel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        byte[] buffer = new byte[4 + 2 + 2 + channelBytes.Length + 2 + typeBytes.Length + 4 + payloadBytes.Length + 8];
        Span<byte> span = buffer;
        int offset = 0;
        BinaryPrimitives.WriteUInt32BigEndian(span[offset..], EnvelopeMagic); offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span[offset..], ProtocolVersion); offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(span[offset..], (ushort)channelBytes.Length); offset += 2;
        channelBytes.CopyTo(span[offset..]); offset += channelBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span[offset..], (ushort)typeBytes.Length); offset += 2;
        typeBytes.CopyTo(span[offset..]); offset += typeBytes.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span[offset..], (uint)payloadBytes.Length); offset += 4;
        payloadBytes.CopyTo(span[offset..]); offset += payloadBytes.Length;
        BinaryPrimitives.WriteInt64BigEndian(span[offset..], sequence);
        return buffer;
    }

    static bool TryDecodeEnvelope(ReadOnlySpan<byte> frame, out string channel, out string messageType, out string payloadJson)
    {
        channel = messageType = payloadJson = string.Empty;
        if (frame.Length is < 22 or > ushort.MaxValue || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic
            || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != ProtocolVersion) return false;
        int offset = 6; // magic, protocol version
        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame[offset..]); offset += 2;
        if (channelLen is 0 or > 128 || offset + channelLen + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen)); offset += channelLen;
        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame[offset..]); offset += 2;
        if (typeLen is 0 or > 128 || offset + typeLen + 4 > frame.Length) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen)); offset += typeLen;
        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame[offset..]); offset += 4;
        if (offset + (long)payloadLen + 8 != frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
