using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using static System.Buffers.Binary.BinaryPrimitives;
using SessionState = System.Runtime.CompilerServices.StrongBox<(string? Nonce, long Generation, byte? Replacement)>;

namespace LocalExile.Mods.Mercenaries326;

/// <summary>LECE HostRuleset transport. The shared keys and value layouts match GatewayBridgeBus and ServerBridgeLite.</summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    const uint EnvelopeMagic = 0x4E4D4F44; // NMOD
    const uint ChunkMagic = 0x4E4D434B; // NMCK
    const ushort ProtocolVersion = 1;
    const string SystemChannel = "__host";
    const string ModChannel = "mercenaries326";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly UTF8Encoding Utf8 = new(false, true);

    public enum ClientStatus { Vanilla, Host, Plugin }

    // Store only shared types here. No mod object, delegate, or strong player reference survives an unload.
    static readonly ConcurrentDictionary<string, object> Bus = GetBus();
    static readonly ConcurrentDictionary<string, object[]> Handshakes = (ConcurrentDictionary<string, object[]>)
        Bus.GetOrAdd("handshakes", _ => new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal));
    static readonly ConcurrentDictionary<string, long> Replies = (ConcurrentDictionary<string, long>)
        Bus.GetOrAdd("lite_handshake_replies", _ => new ConcurrentDictionary<string, long>(StringComparer.Ordinal));
    static readonly ConditionalWeakTable<Player, SessionState> Sessions = (ConditionalWeakTable<Player, SessionState>)
        Bus.GetOrAdd(ModChannel + ".sessions.v1", _ => new ConditionalWeakTable<Player, SessionState>());
    static readonly long[] Generation = (long[])Bus.GetOrAdd(ModChannel + ".generation", _ => new long[1]);

    readonly ConditionalWeakTable<Player, ChunkBuffer> _chunks = new();
    readonly ConditionalWeakTable<Player, CachedClient> _clients = new();
    sealed record CachedClient(byte[] Handshake, ClientStatus Status);

    public static long NextGeneration() => Interlocked.Increment(ref Generation[0]);

    static ConcurrentDictionary<string, object> GetBus()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> bus)
                return bus;
            var created = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);
            created["participants"] = new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal);
            created["counter"] = new long[1];
            AppDomain.CurrentDomain.SetData(GatewayBusDomainKey, created);
            return created;
        }
    }

    public static SessionState Session(Player player) => Sessions.GetOrCreateValue(player);

    public ClientStatus StatusOf(Player player)
    {
        if (!Handshakes.TryGetValue(Client.For(player).ConnectionId, out var entry)
            || entry is not [byte row, byte[] frame, false, long, ..] || row != HostRulesetId)
            return ClientStatus.Vanilla;
        if (_clients.TryGetValue(player, out var cached) && ReferenceEquals(cached.Handshake, frame))
            return cached.Status;

        // A reload loses local state. Replay only a valid handshake for this exact connection and transport.
        var status = Decode(frame) is { Channel: SystemChannel, Type: "ClientHandshake" } hello
            ? ParseHandshake(hello.Json) : ClientStatus.Vanilla;
        _clients.AddOrUpdate(player, new(frame, status));
        return status;
    }

    public void Remove(Player player)
    {
        Sessions.Remove(player);
        _clients.Remove(player);
        _chunks.Remove(player);
        string id = Client.For(player).ConnectionId;
        Handshakes.TryRemove(id, out _);
        foreach (string key in Replies.Keys)
            if (key.StartsWith(id + "|", StringComparison.Ordinal)) Replies.TryRemove(key, out _);
    }

    public void Clear(bool reloading)
    {
        _clients.Clear();
        _chunks.Clear();
        if (!reloading) Sessions.Clear();
    }

    public async Task<bool> HandleAsync(Player player, ReadOnlyMemory<byte> payload,
        Func<Player, Task> refresh, Func<Player, ExileRequest, Task> exile)
    {
        if (payload.Length < 4 || player.Closed || player.LeavingArea) return false;
        if (ReadUInt32BigEndian(payload.Span) == ChunkMagic)
        {
            // Every observer must see the partial frames, including the host bus and other Lite mods.
            if (_chunks.GetOrCreateValue(player).Feed(payload.Span) is not { } full) return false;
            payload = full;
        }
        if (Decode(payload.Span) is not { } message) return false;
        if (message is { Channel: SystemChannel, Type: "ClientHandshake" })
        {
            var client = Client.For(player);
            var status = ParseHandshake(message.Json);
            if (status != ClientStatus.Vanilla)
            {
                // A connection can disappear while all bridge participants are unloaded.
                long now = DateTime.UtcNow.Ticks;
                if (Handshakes.Count >= 4096)
                    foreach (var pair in Handshakes)
                        if (pair.Value is [_, _, _, long timestamp, ..] && timestamp < now - TimeSpan.TicksPerDay)
                            Handshakes.TryRemove(pair);
                byte[] frame = payload.ToArray();
                Handshakes[client.ConnectionId] = [HostRulesetId, frame, false, now];
                _clients.AddOrUpdate(player, new(frame, status));
                if (ClaimReply(client.ConnectionId, message.Sequence))
                    await SendAsync(player, SystemChannel, "ServerHandshake", new
                    {
                        serverVersion = "LocalExile", bridgeVersion = "1.6.11", protocolVersion = ProtocolVersion,
                        hostRulesetId = HostRulesetId, preferredTransport = 1,
                        requiredMods = Array.Empty<string>(), serverCapabilities = new[] { ModChannel }
                    });
            }
            return false;
        }
        if (message.Channel != ModChannel) return false;
        if (StatusOf(player) != ClientStatus.Plugin || message.Json.Length > 1024) return true;
        var session = Session(player);
        ExileRequest? action = null;
        try
        {
            if (message.Type == nameof(ExileStateRequest))
            {
                var request = JsonSerializer.Deserialize<ExileStateRequest>(message.Json, Json);
                if (request is null || !Guid.TryParseExact(request.Session, "N", out _)) return true;
                lock (session) session.Value.Nonce = request.Session;
            }
            else if (message.Type == nameof(ExileRequest))
            {
                var request = JsonSerializer.Deserialize<ExileRequest>(message.Json, Json);
                if (request?.Session is null) return true;
                lock (session)
                {
                    if (request.Session != session.Value.Nonce) return true;
                    if (request.Generation == session.Value.Generation) action = request;
                }
            }
            else return true;
        }
        catch (JsonException) { return true; }

        // A stale confirmation can only fetch a fresh offer, never spend a wager.
        if (action is null) await refresh(player);
        else await exile(player, action);
        return true;
    }

    static bool ClaimReply(string connectionId, long sequence)
    {
        if (Bus.TryGetValue("participants", out var value) && value is ConcurrentDictionary<string, object[]> { IsEmpty: false })
            return false;
        long now = DateTime.UtcNow.Ticks;
        if (Replies.Count >= 4096)
            foreach (var pair in Replies)
                if (pair.Value < now - TimeSpan.TicksPerMinute * 5) Replies.TryRemove(pair);
        string key = $"{connectionId}|{HostRulesetId}|{sequence}";
        return Replies.TryAdd(key, now) || Replies.TryGetValue(key, out var previous)
            && now - previous >= TimeSpan.TicksPerMillisecond * 500 && Replies.TryUpdate(key, now, previous);
    }

    static ClientStatus ParseHandshake(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("protocolVersion", out var version)
                || !version.TryGetInt32(out int protocol) || protocol != ProtocolVersion
                || !root.TryGetProperty("installedMods", out var mods) || mods.ValueKind != JsonValueKind.Array)
                return ClientStatus.Vanilla;
            foreach (var mod in mods.EnumerateArray())
                if (mod.ValueKind == JsonValueKind.Object && mod.TryGetProperty("id", out var id)
                    && string.Equals(id.GetString(), ModChannel, StringComparison.OrdinalIgnoreCase))
                    return ClientStatus.Plugin;
            return ClientStatus.Host;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return ClientStatus.Vanilla; }
    }

    public Task SendStateAsync(Player player, ExileStateSync state) =>
        SendAsync(player, ModChannel, nameof(ExileStateSync), state);

    // When enabled mid-area with a cached host handshake, prompt the plugin to supply its current nonce.
    public Task RequestSessionAsync(Player player) =>
        SendAsync(player, ModChannel, nameof(ExileStateRequest), new ExileStateRequest(""));

    Task SendAsync<T>(Player player, string channel, string type, T message)
    {
        if (player.Closed || player.LeavingArea || (channel == ModChannel && StatusOf(player) != ClientStatus.Plugin))
            return Task.CompletedTask;
        var json = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        // Only fixed handshake fields, a single encounter and at most three counters ever travel outbound.
        byte[] frame = new byte[22 + channel.Length + type.Length + json.Length];
        WriteUInt32BigEndian(frame, EnvelopeMagic);
        WriteUInt16BigEndian(frame.AsSpan(4), ProtocolVersion);
        WriteUInt16BigEndian(frame.AsSpan(6), (ushort)channel.Length);
        int pos = 8 + Encoding.ASCII.GetBytes(channel, frame.AsSpan(8));
        WriteUInt16BigEndian(frame.AsSpan(pos), (ushort)type.Length);
        pos += 2 + Encoding.ASCII.GetBytes(type, frame.AsSpan(pos + 2));
        WriteUInt32BigEndian(frame.AsSpan(pos), (uint)json.Length);
        json.CopyTo(frame, pos + 4);
        WriteInt64BigEndian(frame.AsSpan(frame.Length - 8), NextGeneration());
        return Client.For(player).SendRuleset(HostRulesetId, frame, $"0x02c9 {ModChannel} {type}");
    }

    readonly record struct Envelope(string Channel, string Type, string Json, long Sequence);

    static Envelope? Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 22 || ReadUInt32BigEndian(frame) != EnvelopeMagic
            || ReadUInt16BigEndian(frame[4..]) != ProtocolVersion) return null;
        int channelLength = ReadUInt16BigEndian(frame[6..]);
        if (channelLength == 0 || frame.Length < 22 + channelLength) return null;
        int typeLength = ReadUInt16BigEndian(frame[(8 + channelLength)..]);
        int offset = 10 + channelLength + typeLength;
        if (typeLength == 0 || frame.Length < offset + 12
            || ReadUInt32BigEndian(frame[offset..]) != frame.Length - offset - 12) return null;
        try
        {
            return new(Utf8.GetString(frame.Slice(8, channelLength)), Utf8.GetString(frame.Slice(10 + channelLength, typeLength)),
                Utf8.GetString(frame[(offset + 4)..^8]), ReadInt64BigEndian(frame[^8..]));
        }
        catch (DecoderFallbackException) { return null; }
    }

    // Bounded per connection, including incomplete, duplicated or interleaved transfers from other channels.
    sealed class ChunkBuffer
    {
        sealed class Transfer(int count, int size)
        {
            public readonly long Started = Environment.TickCount64;
            public readonly byte[][] Parts = new byte[count][];
            public readonly int Size = size;
            public int Bytes, Received;
        }
        readonly Dictionary<uint, Transfer> _active = [];

        public byte[]? Feed(ReadOnlySpan<byte> frame)
        {
            if (frame.Length <= 22 || ReadUInt16BigEndian(frame[4..]) != 1) return null;
            uint id = ReadUInt32BigEndian(frame[6..]);
            int index = ReadUInt16BigEndian(frame[10..]), count = ReadUInt16BigEndian(frame[12..]);
            uint size = ReadUInt32BigEndian(frame[14..]);
            if (id == 0 || index >= count || count > 1024 || size is < 22 or > 4 * 1024 * 1024
                || ReadUInt32BigEndian(frame[18..]) != frame.Length - 22) return null;
            lock (_active)
            {
                foreach (var pair in _active)
                    if (Environment.TickCount64 - pair.Value.Started > 30_000) _active.Remove(pair.Key);
                if (!_active.TryGetValue(id, out var transfer))
                {
                    if (_active.Count >= 4) return null;
                    _active[id] = transfer = new(count, (int)size);
                }
                if (transfer.Size != size || transfer.Parts.Length != count || transfer.Parts[index] is not null
                    || transfer.Bytes + frame.Length - 22 > size) return null;
                transfer.Parts[index] = frame[22..].ToArray();
                transfer.Bytes += frame.Length - 22;
                if (++transfer.Received != count) return null;
                _active.Remove(id);
                if (transfer.Bytes != size) return null;
                byte[] result = new byte[size];
                int offset = 0;
                foreach (var part in transfer.Parts)
                {
                    part.CopyTo(result, offset);
                    offset += part.Length;
                }
                return result;
            }
        }
    }
}
