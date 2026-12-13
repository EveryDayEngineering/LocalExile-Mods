using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using LocalExile.Mods.PassiveLoadouts;

/// <summary>
/// The LECE client half's transport: LECE's <c>NMOD</c> envelope in the host ruleset (<c>0xA0</c>) over
/// S→C <c>0x02C9</c> / C→S <c>0x02CA</c>, as LocalExile-Mods' <c>deathrecap</c> does it. JSON is read and written with
/// <see cref="JsonDocument"/> and <see cref="Utf8JsonWriter"/>, so no serializer caches this mod's types.
/// A client without the half never sends on the channel, and then nothing is sent to it.
/// </summary>
sealed class ClientBridge
{
    const byte HostRulesetId = 0xA0;
    const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    const ushort ProtocolVersion = 1;
    const string SystemChannel = "__host";
    const string Channel = PassiveLoadoutsProtocol.ChannelName;
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    sealed class Seen
    {
        public long LastRequest = -1000;
        public long LastChange = -1000;
    }
    readonly ConditionalWeakTable<Player, Seen> _clients = new();
    long _sequence;

    /// <summary>The client asked for the loadouts or changed them through the half, on this connection.</summary>
    public bool HasClient(Player player) => _clients.TryGetValue(player, out _);

    /// <summary>C→S 0x2CA: a message of the channel, as (type, payload); null for anything else. A client handshake is
    /// answered (when no other bridge answers it) and left to the others.</summary>
    public async Task<(string Type, JsonElement Payload)?> Read(Player player, byte[] message)
    {
        if (message.Length > 16 * 1024 || InstanceRulesets.ActionLength(message) != message.Length) return null;
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return null; }
        if (row != HostRulesetId || !TryDecode(payload, out string channel, out string type, out string json)) return null;
        if (channel == SystemChannel && type == "ClientHandshake")
        {
            if (!HasExternalGatewayBus())
                await Send(player, SystemChannel, "ServerHandshake", HandshakeJson(), "0x02c9 LECE ServerHandshake (passiveloadouts)");
            return null;
        }
        if (channel != Channel) return null;
        if (type is not (nameof(LoadoutsRequest) or nameof(LoadoutSwitch) or nameof(LoadoutRename))
            || json.Length > 1024) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            int expected = type == nameof(LoadoutsRequest) ? 0 : type == nameof(LoadoutSwitch) ? 1 : 2;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != expected) return null;
            if (type != nameof(LoadoutsRequest) && (!root.TryGetProperty("index", out var i)
                || i.ValueKind != JsonValueKind.Number || !i.TryGetInt32(out int index)
                || (uint)index >= PassiveLoadoutsProtocol.Count)) return null;
            if (type == nameof(LoadoutRename) && (!root.TryGetProperty("name", out var n)
                || n.ValueKind != JsonValueKind.String || n.GetString() is not { Length: <= 128 })) return null;
            var seen = _clients.GetOrCreateValue(player);
            long now = Environment.TickCount64;
            lock (seen)
            {
                if (type == nameof(LoadoutsRequest))
                {
                    if (now - seen.LastRequest < 100) return null;
                    seen.LastRequest = now;
                }
                else
                {
                    if (now - seen.LastChange < 100) return null;
                    seen.LastChange = now;
                }
            }
            return (type, root.Clone());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    public Task SendState(Player player, int active, IEnumerable<string> names, string? message)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("active", active);
            w.WriteStartArray("names");
            foreach (string name in names) w.WriteStringValue(name);
            w.WriteEndArray();
            if (message is null) w.WriteNull("message"); else w.WriteString("message", message);
            w.WriteEndObject();
        }
        return Send(player, Channel, nameof(LoadoutsState), Encoding.UTF8.GetString(buffer.WrittenSpan), "0x02c9 passive loadouts");
    }

    static bool HasExternalGatewayBus() =>
        AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> state
        && state.TryGetValue("participants", out object? registered)
        && registered is ConcurrentDictionary<string, object[]> participants
        && !participants.IsEmpty;

    static string HandshakeJson()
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
            w.WriteStringValue(Channel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    Task Send(Player player, string channel, string type, string json, string label)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        byte[] envelope = Encode(channel, type, json, Interlocked.Increment(ref _sequence));
        return Program.Send(player, InstanceRulesets.Data(HostRulesetId, envelope), label);
    }

    // u32 magic, u16 version, u16+bytes channel, u16+bytes type, u32+bytes JSON, i64 sequence; all big-endian.
    static byte[] Encode(string channel, string type, string json, long sequence)
    {
        byte[] c = Encoding.UTF8.GetBytes(channel), t = Encoding.UTF8.GetBytes(type), p = Encoding.UTF8.GetBytes(json);
        byte[] buffer = new byte[4 + 2 + 2 + c.Length + 2 + t.Length + 4 + p.Length + 8];
        Span<byte> s = buffer;
        int o = 0;
        BinaryPrimitives.WriteUInt32BigEndian(s[o..], EnvelopeMagic); o += 4;
        BinaryPrimitives.WriteUInt16BigEndian(s[o..], ProtocolVersion); o += 2;
        BinaryPrimitives.WriteUInt16BigEndian(s[o..], (ushort)c.Length); o += 2;
        c.CopyTo(s[o..]); o += c.Length;
        BinaryPrimitives.WriteUInt16BigEndian(s[o..], (ushort)t.Length); o += 2;
        t.CopyTo(s[o..]); o += t.Length;
        BinaryPrimitives.WriteUInt32BigEndian(s[o..], (uint)p.Length); o += 4;
        p.CopyTo(s[o..]); o += p.Length;
        BinaryPrimitives.WriteInt64BigEndian(s[o..], sequence);
        return buffer;
    }

    static bool TryDecode(ReadOnlySpan<byte> frame, out string channel, out string type, out string json)
    {
        channel = type = json = "";
        if (frame.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic
            || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != ProtocolVersion) return false;
        int o = 6;
        int cl = BinaryPrimitives.ReadUInt16BigEndian(frame[o..]); o += 2;
        if (cl is 0 or > 128 || o + cl + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(o, cl)); o += cl;
        int tl = BinaryPrimitives.ReadUInt16BigEndian(frame[o..]); o += 2;
        if (tl is 0 or > 128 || o + tl + 4 > frame.Length) return false;
        type = Encoding.UTF8.GetString(frame.Slice(o, tl)); o += tl;
        long pl = BinaryPrimitives.ReadUInt32BigEndian(frame[o..]); o += 4;
        if (o + pl + 8 != frame.Length || channel is not (Channel or SystemChannel)) return false;
        try { json = StrictUtf8.GetString(frame.Slice(o, (int)pl)); }
        catch (DecoderFallbackException) { return false; }
        return true;
    }
}
