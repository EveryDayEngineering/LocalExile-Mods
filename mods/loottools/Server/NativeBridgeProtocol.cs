using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LocalExile.Mods.LootTools;

// Keep metadata local to this mod and accept only the explicit 1.2 wire contracts.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(LootMagnetRequest))]
[JsonSerializable(typeof(AoePickupRequest))]
[JsonSerializable(typeof(LootMergeRequest))]
[JsonSerializable(typeof(LootToolsPreferences))]
[JsonSerializable(typeof(LootToolsStateRequest))]
[JsonSerializable(typeof(LootToolsState))]
[JsonSerializable(typeof(LootToolsFilterPass))]
[JsonSerializable(typeof(LootToolsToastNotification))]
internal partial class LootJson : JsonSerializerContext;

internal sealed class NativeBridgeProtocol
{
    const byte HostRulesetId = 0xA0;
    const uint EnvelopeMagic = 0x4E4D4F44; // NMOD
    const uint ChunkMagic = 0x4E4D434B; // NMCK
    const ushort ProtocolVersion = 1;
    const string SystemChannel = "__host";
    const string ModChannel = LootToolsProtocol.ChannelName;
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";
    const string ServerHandshake = """
        {"serverVersion":"LocalExile-0.7.4-beta","bridgeVersion":"1.6.11","protocolVersion":1,"hostRulesetId":160,
         "preferredTransport":1,"requiredMods":[],"serverCapabilities":["ruleset.0x2c9","transport.chunking","loottools"]}
        """;

    // ServerBridgeLite and GatewayBridgeBus exchange only BCL types in this domain slot.
    // Never put mod objects, delegates, or player references in it.
    static ConcurrentDictionary<string, object> Bus()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> state)
                return state;
            state = new(StringComparer.Ordinal)
            {
                ["participants"] = new ConcurrentDictionary<string, object[]>(),
                ["counter"] = new long[1],
                ["handshakes"] = new ConcurrentDictionary<string, object[]>(),
                ["lite_handshake_replies"] = new ConcurrentDictionary<string, long>(),
            };
            AppDomain.CurrentDomain.SetData(GatewayBusDomainKey, state);
            return state;
        }
    }

    readonly ConcurrentDictionary<string, object> _bus = Bus();
    ConcurrentDictionary<string, object[]> Handshakes =>
        (ConcurrentDictionary<string, object[]>)_bus.GetOrAdd("handshakes", static _ => new ConcurrentDictionary<string, object[]>());
    ConcurrentDictionary<string, long> Replies =>
        (ConcurrentDictionary<string, long>)_bus.GetOrAdd("lite_handshake_replies", static _ => new ConcurrentDictionary<string, long>());

    sealed class Session
    {
        public bool? HasPlugin;
        public readonly Dictionary<uint, Transfer> Transfers = [];
    }

    readonly ConditionalWeakTable<Player, Session> _clients = new();
    long _sequence;

    public bool IsPluginReady(Player player)
    {
        var session = _clients.GetOrCreateValue(player);
        if (session.HasPlugin is null &&
            Handshakes.TryGetValue(Client.For(player).ConnectionId, out var cached) &&
            cached is [HostRulesetId, byte[] bytes, false, long, ..] &&
            Decode(bytes, out var frame) && TryHandshake(frame, out bool installed))
            session.HasPlugin = installed;
        return session.HasPlugin == true;
    }

    public void Remove(Player player)
    {
        _clients.Remove(player);
        string key = Client.For(player).ConnectionId;
        Handshakes.TryRemove(key, out _);
        foreach (string reply in Replies.Keys)
            if (reply.StartsWith(key + "|", StringComparison.Ordinal)) Replies.TryRemove(reply, out _);
    }

    // A mod reload must leave the live connections' handshakes available to the next mod instance.
    public void Clear() => _clients.Clear();

    bool ShouldReply(string key, long sequence)
    {
        if (_bus.TryGetValue("participants", out var raw) && raw is ConcurrentDictionary<string, object[]> { IsEmpty: false })
            return false;
        var replies = Replies;
        string id = $"{key}|{HostRulesetId}|{sequence}";
        long now = DateTime.UtcNow.Ticks;
        if (replies.Count >= 4096)
            foreach (var pair in replies)
                if (now - pair.Value > TimeSpan.TicksPerMinute * 5) replies.TryRemove(pair);
        if (replies.TryAdd(id, now)) return true;
        return replies.TryGetValue(id, out long previous) && now - previous >= TimeSpan.TicksPerSecond / 2
            && replies.TryUpdate(id, now, previous);
    }

    public async Task<bool> Receive(IClientChannel client, ReadOnlyMemory<byte> payload, Func<Player, object, Task> dispatch)
    {
        var player = client.Player;
        var session = _clients.GetOrCreateValue(player);
        if (payload.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(payload.Span) == ChunkMagic)
        {
            if (Reassemble(session, payload.Span) is not { } joined) return false;
            payload = joined;
        }
        if (!Decode(payload, out var frame)) return false;
        if (frame.Channel == SystemChannel)
        {
            if (TryHandshake(frame, out bool installed))
            {
                session.HasPlugin = installed;
                var cache = Handshakes;
                long now = DateTime.UtcNow.Ticks;
                if (cache.Count >= 4096)
                    foreach (var pair in cache)
                        if (pair.Value is [_, _, _, long timestamp, ..] && now - timestamp > TimeSpan.TicksPerDay)
                            cache.TryRemove(pair);
                cache[client.ConnectionId] = [HostRulesetId, payload.ToArray(), false, now];
                if (ShouldReply(client.ConnectionId, frame.Sequence))
                    await Write(client, SystemChannel, "ServerHandshake", Encoding.UTF8.GetBytes(ServerHandshake));
                if (installed) await dispatch(player, new LootToolsStateRequest());
            }
            return false; // All co-loaded plugins must see ClientHandshake.
        }
        if (frame.Channel != ModChannel) return false;
        if (!IsPluginReady(player) || frame.Json.Length > ushort.MaxValue) return true;
        if (ParseRequest(frame.Type, frame.Json.Span) is { } request) await dispatch(player, request);
        return true;
    }

    static bool TryHandshake(Frame frame, out bool installed)
    {
        installed = false;
        if (frame.Channel != SystemChannel || frame.Type != "ClientHandshake") return false;
        try
        {
            using var json = JsonDocument.Parse(frame.Json);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("protocolVersion", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int protocol) || protocol != ProtocolVersion
                || !root.TryGetProperty("installedMods", out var mods) || mods.ValueKind != JsonValueKind.Array)
                return false;
            installed = mods.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.Object
                && m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                && string.Equals(id.GetString(), LootToolsProtocol.ModId, StringComparison.OrdinalIgnoreCase));
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static object? ParseRequest(string type, ReadOnlySpan<byte> json)
    {
        static bool Valid(uint[]? ids) => ids is { Length: > 0 and <= LootToolsProtocol.MaxCandidateIds }
            && !ids.Contains(0u);

        try
        {
            var codec = LootJson.Default;
            switch (type)
            {
                case nameof(LootToolsStateRequest): return JsonSerializer.Deserialize(json, codec.LootToolsStateRequest);
                case nameof(LootToolsPreferences): return JsonSerializer.Deserialize(json, codec.LootToolsPreferences);
                case nameof(LootMagnetRequest):
                    var magnet = JsonSerializer.Deserialize(json, codec.LootMagnetRequest);
                    return Valid(magnet?.EntityIds) ? magnet : null;
                case nameof(AoePickupRequest):
                    var pickup = JsonSerializer.Deserialize(json, codec.AoePickupRequest);
                    return Valid(pickup?.EntityIds) ? pickup : null;
                case nameof(LootMergeRequest):
                    var merge = JsonSerializer.Deserialize(json, codec.LootMergeRequest);
                    if (merge is null || merge.PassId < 0) return null;
                    if (merge.AllNearby) return merge is { PassId: 0, EntityIds.Length: 0 } ? merge : null;
                    if (merge is { PassId: > 0, EntityIds.Length: 0 }) return merge;
                    return Valid(merge.EntityIds) ? merge : null;
                default: return null;
            }
        }
        catch (JsonException) { return null; }
    }

    public Task Send<T>(Player player, T payload, JsonTypeInfo<T> codec) =>
        Write(Client.For(player), ModChannel, typeof(T).Name, JsonSerializer.SerializeToUtf8Bytes(payload, codec));

    Task Write(IClientChannel client, string channel, string type, byte[] json)
    {
        if (!client.Connected || client.Player.LeavingArea) return Task.CompletedTask;
        // Outgoing messages are small snapshots, pass requests and toasts, all bounded to one frame.
        byte[] frame = new byte[22 + channel.Length + type.Length + json.Length];
        var span = frame.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, EnvelopeMagic);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], ProtocolVersion);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)channel.Length);
        int offset = 8 + Encoding.ASCII.GetBytes(channel, span[8..]);
        BinaryPrimitives.WriteUInt16BigEndian(span[offset..], (ushort)type.Length);
        offset += 2;
        offset += Encoding.ASCII.GetBytes(type, span[offset..]);
        BinaryPrimitives.WriteInt32BigEndian(span[offset..], json.Length);
        json.CopyTo(span[(offset + 4)..]);
        BinaryPrimitives.WriteInt64BigEndian(span[^8..], Interlocked.Increment(ref _sequence));
        return client.SendRuleset(HostRulesetId, frame, $"0x02c9 {channel}/{type}");
    }

    internal readonly record struct Frame(string Channel, string Type, ReadOnlyMemory<byte> Json, long Sequence);

    internal static bool Decode(ReadOnlyMemory<byte> bytes, out Frame frame)
    {
        frame = default;
        var data = bytes.Span;
        if (data.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(data) != EnvelopeMagic
            || BinaryPrimitives.ReadUInt16BigEndian(data[4..]) != ProtocolVersion) return false;
        int channel = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (channel == 0 || channel > data.Length - 22) return false;
        int type = BinaryPrimitives.ReadUInt16BigEndian(data[(8 + channel)..]);
        if (type == 0 || type > data.Length - 22 - channel) return false;
        int offset = 10 + channel + type;
        int length = BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
        if (length != data.Length - offset - 12) return false;
        frame = new(Encoding.UTF8.GetString(data.Slice(8, channel)), Encoding.UTF8.GetString(data.Slice(10 + channel, type)),
            bytes.Slice(offset + 4, length), BinaryPrimitives.ReadInt64BigEndian(data[^8..]));
        return true;
    }

    // Other channels share 0xA0. Retain only a small number of short-lived transfers per connection.
    sealed class Transfer(int count, int total)
    {
        public readonly byte[]?[] Parts = new byte[count][];
        public readonly long Started = Environment.TickCount64;
        public readonly int Total = total;
        public int Received;
        public int Size;
    }

    static byte[]? Reassemble(Session session, ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length <= 22 || BinaryPrimitives.ReadUInt16BigEndian(chunk[4..]) != 1) return null;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(chunk[6..]);
        int index = BinaryPrimitives.ReadUInt16BigEndian(chunk[10..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(chunk[12..]);
        int total = BinaryPrimitives.ReadInt32BigEndian(chunk[14..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(chunk[18..]);
        if (id == 0 || index >= count || count > 128 || total is < 22 or > 1048576
            || length != chunk.Length - 22 || length > total) return null;
        var transfers = session.Transfers;
        lock (transfers)
        {
            foreach (var pair in transfers)
                if (Environment.TickCount64 - pair.Value.Started > 15000) transfers.Remove(pair.Key);
            if (!transfers.TryGetValue(id, out var transfer))
            {
                if (transfers.Count >= 4) return null;
                transfers[id] = transfer = new(count, total);
            }
            if (transfer.Total != total || transfer.Parts.Length != count)
            {
                transfers.Remove(id);
                return null;
            }
            if (transfer.Parts[index] is not null) return null;
            if (transfer.Size + length > total)
            {
                transfers.Remove(id);
                return null;
            }
            transfer.Parts[index] = chunk[22..].ToArray();
            transfer.Size += length;
            if (++transfer.Received < count) return null;
            transfers.Remove(id);
            return transfer.Size == total ? [.. transfer.Parts.SelectMany(part => part!)] : null;
        }
    }
}
