using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

/// <summary>
/// Zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope codec for the <c>qol</c> channel.
/// Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/> directly so mod reloads never leak serializer caches.
/// </summary>
internal sealed class QolNativeBridge
{
    public const byte HostRulesetId = Client.DefaultRulesetId;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string ModId = "qol";
    public const string SystemChannel = "__host";
    public const string ModChannel = "qol";
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    public const string ActionMessageType = "Action";
    public const string PollMessageType = "Poll";
    public const string ShiftMessageType = "Shift";
    public const string StatePushMessageType = "StatePush";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    readonly ConditionalWeakTable<Player, ClientState> _clients = new();
    readonly ConcurrentDictionary<string, SessionPrefs> _sessions = new(StringComparer.Ordinal);
    long _sequence;

    internal sealed class SessionPrefs
    {
        public bool HasPlugin;
        public bool WantGems;
        public bool WantCrafts;
        public bool ShiftHeld;
    }

    internal readonly record struct StateSnapshot(
        bool Prices,
        bool FreePortalKey,
        bool CollapseTabList,
        bool ShiftOpensCurrency,
        string TabType,
        bool VendorArmed,
        string Message);

    internal sealed class ClientState
    {
        public IClientChannel? Channel;
        public SessionPrefs? Prefs;
        public StateSnapshot? LastPushed;
    }

    public bool IsShiftHeld(Player player) => TryGetState(player, out var st) && (st.Prefs?.ShiftHeld ?? false);

    public bool TryGetState(Player player, out ClientState state)
    {
        if (_clients.TryGetValue(player, out state!) && state.Prefs is { HasPlugin: true } && state.Channel is { Connected: true })
            return true;

        var ch = Client.For(player);
        if (ch.Connected && _sessions.TryGetValue(ch.ConnectionId, out var prefs) && prefs.HasPlugin)
        {
            state = _clients.GetValue(player, _ => new ClientState());
            state.Channel = ch;
            state.Prefs = prefs;
            return true;
        }

        state = null!;
        return false;
    }

    public void InvalidateLastPush(Player player)
    {
        if (_clients.TryGetValue(player, out var state))
            state.LastPushed = null;
    }

    public void RemovePlayer(Player player)
    {
        if (_clients.TryGetValue(player, out var st) && st.Channel is { } ch)
            _sessions.TryRemove(ch.ConnectionId, out _);
        _clients.Remove(player);
    }

    public void Clear()
    {
        _clients.Clear();
        _sessions.Clear();
    }

    public async Task<bool> TryHandleRulesetAsync(
        IClientChannel channel,
        ReadOnlyMemory<byte> payload,
        Action<Player, string> onAction,
        Func<Player, ClientState, IClientChannel, Task> onPushState)
    {
        if (!TryDecodeEnvelope(payload.Span, out string envChannel, out string messageType, out string payloadJson))
            return false;

        if (string.Equals(envChannel, SystemChannel, StringComparison.Ordinal)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool hasPlugin = ParseHasPlugin(payloadJson);
            if (hasPlugin)
            {
                var prefs = _sessions.GetOrAdd(channel.ConnectionId, static _ => new SessionPrefs());
                prefs.HasPlugin = true;
                var st = _clients.GetOrCreateValue(channel.Player);
                st.Channel = channel;
                st.Prefs = prefs;
                st.LastPushed = null;
            }

            if (!HasExternalGatewayBus())
            {
                await SendEnvelopeAsync(channel, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(),
                    "qol: LECE ServerHandshake").ConfigureAwait(false);
            }

            if (hasPlugin && TryGetState(channel.Player, out var clientState))
                await onPushState(channel.Player, clientState, channel).ConfigureAwait(false);

            // Always return false so other LECE server mods also receive ClientHandshake.
            return false;
        }

        if (!string.Equals(envChannel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        var sessionPrefs = _sessions.GetOrAdd(channel.ConnectionId, static _ => new SessionPrefs());
        sessionPrefs.HasPlugin = true;
        var currentState = _clients.GetOrCreateValue(channel.Player);
        currentState.Channel = channel;
        currentState.Prefs = sessionPrefs;

        if (string.Equals(messageType, ActionMessageType, StringComparison.OrdinalIgnoreCase))
        {
            string? action = ReadString(payloadJson, "action");
            if (!string.IsNullOrWhiteSpace(action))
            {
                currentState.LastPushed = null;
                onAction(channel.Player, action);
            }
            return true;
        }

        if (string.Equals(messageType, PollMessageType, StringComparison.OrdinalIgnoreCase))
        {
            sessionPrefs.WantGems = ReadBool(payloadJson, "wantGems", sessionPrefs.WantGems);
            sessionPrefs.WantCrafts = ReadBool(payloadJson, "wantCrafts", sessionPrefs.WantCrafts);
            currentState.LastPushed = null;
            await onPushState(channel.Player, currentState, channel).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(messageType, ShiftMessageType, StringComparison.OrdinalIgnoreCase))
        {
            sessionPrefs.ShiftHeld = ReadBool(payloadJson, "held", sessionPrefs.ShiftHeld);
            return true;
        }

        return true;
    }

    public async Task SendStateIfChangedAsync(ClientState state, IClientChannel channel, StateSnapshot snapshot)
    {
        if (state.LastPushed == snapshot) return;
        state.LastPushed = snapshot;
        await SendEnvelopeAsync(channel, ModChannel, StatePushMessageType, SerializeStateJson(snapshot), "qol: state push").ConfigureAwait(false);
    }

    static string SerializeStateJson(in StateSnapshot s)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteBoolean("connected", true);
            w.WriteBoolean("prices", s.Prices);
            w.WriteBoolean("freePortalKey", s.FreePortalKey);
            w.WriteBoolean("collapseTabList", s.CollapseTabList);
            w.WriteBoolean("shiftOpensCurrency", s.ShiftOpensCurrency);
            w.WriteString("tabType", s.TabType);
            w.WriteBoolean("vendorArmed", s.VendorArmed);
            w.WriteString("message", s.Message);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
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
                    && string.Equals(idProp.GetString(), ModId, StringComparison.OrdinalIgnoreCase))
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

    static string? ReadString(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return TryGetPropertyIgnoreCase(doc.RootElement, name, out var prop) && prop.ValueKind == JsonValueKind.String
                ? prop.GetString()
                : null;
        }
        catch (JsonException) { return null; }
    }

    static bool ReadBool(string json, string name, bool def)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return def;
            return TryGetPropertyIgnoreCase(doc.RootElement, name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? prop.GetBoolean()
                : def;
        }
        catch (JsonException) { return def; }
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

    static byte[] EncodeEnvelope(string channel, string messageType, string payloadJson, long sequence)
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

    static bool TryDecodeEnvelope(ReadOnlySpan<byte> frame, out string channel, out string messageType, out string payloadJson)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;

        if (frame.Length < 22) return false;
        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != EnvelopeMagic)
            return false;
        offset += 4;

        offset += 2; // protocolVersion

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
