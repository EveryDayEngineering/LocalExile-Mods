using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.StashQol;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, AllowDuplicateProperties = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(DepositAllRequest))]
[JsonSerializable(typeof(VendorAllRequest))]
[JsonSerializable(typeof(InventorySortRequest))]
[JsonSerializable(typeof(UpgradeMapTiersRequest))]
[JsonSerializable(typeof(UpgradeBlightOilsRequest))]
[JsonSerializable(typeof(CaptureRequest))]
[JsonSerializable(typeof(CaptureNotification))]
[JsonSerializable(typeof(RollUntilRegexRequest))]
[JsonSerializable(typeof(BulkUseRequest))]
[JsonSerializable(typeof(PobImportRequest))]
[JsonSerializable(typeof(PobToggleAutoApplyRequest))]
[JsonSerializable(typeof(PobClearPlanRequest))]
[JsonSerializable(typeof(StashQolToastNotification))]
[JsonSerializable(typeof(CustomAffinitySyncNotification))]
[JsonSerializable(typeof(CustomAffinityRouteRule[]))]
[JsonSerializable(typeof(PobPlan))]
internal sealed partial class QolJson : JsonSerializerContext;

/// <summary>LECE HostRuleset transport. Only BCL values may cross the shared GatewayBridgeBus boundary.</summary>
internal sealed class NativeBridgeProtocol
{
    private const byte Host = 0xA0;
    private const ushort Version = 1;
    private const uint EnvelopeMagic = 0x4E4D4F44, ChunkMagic = 0x4E4D434B;
    private const int MaxBytes = 8 * 1024 * 1024, Header = 22;
    private const string BusKey = "LocalExile.NativeMods.GatewayBus.v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ConditionalWeakTable<Player, State> clients = new();
    private long sequence;

    private sealed class State
    {
        public bool Ready;
        public bool Seen;
        public readonly Dictionary<uint, Transfer> Transfers = [];
    }

    private sealed class Transfer(int bytes, int count)
    {
        public readonly long Expires = Environment.TickCount64 + 30_000;
        public readonly int Total = bytes;
        public readonly byte[]?[] Parts = new byte[count][];
        public int Received;
        public int Size;
    }

    private static string Key(Player p) => $"{p.Connection.Remote}#{p.Id}";

    private static ConcurrentDictionary<string, object> Bus()
    {
        var domain = AppDomain.CurrentDomain;
        lock (domain)
        {
            if (domain.GetData(BusKey) is ConcurrentDictionary<string, object> bus) return bus;
            bus = new(StringComparer.Ordinal)
            {
                ["participants"] = new ConcurrentDictionary<string, object[]>(),
                ["counter"] = new long[1],
                ["handshakes"] = new ConcurrentDictionary<string, object[]>(),
                ["lite_handshake_replies"] = new ConcurrentDictionary<string, long>()
            };
            domain.SetData(BusKey, bus);
            return bus;
        }
    }

    private readonly ConcurrentDictionary<string, object> bus = Bus();
    private ConcurrentDictionary<string, object[]> Handshakes =>
        (ConcurrentDictionary<string, object[]>)bus.GetOrAdd("handshakes", _ => new ConcurrentDictionary<string, object[]>());
    private ConcurrentDictionary<string, long> Replies =>
        (ConcurrentDictionary<string, long>)bus.GetOrAdd("lite_handshake_replies", _ => new ConcurrentDictionary<string, long>());

    public void Remove(Player p)
    {
        clients.Remove(p);
        string key = Key(p);
        Handshakes.TryRemove(key, out _);
        foreach (string reply in Replies.Keys)
            if (reply.StartsWith(key + "|", StringComparison.Ordinal)) Replies.TryRemove(reply, out _);
    }

    public void Clear() => clients.Clear(); // Keep the shared wire bytes through /mod_reload.
    public bool Ready(Player p) => clients.TryGetValue(p, out var state) && state.Ready;

    private bool ShouldReply(string key, long seq)
    {
        if (bus.TryGetValue("participants", out var value) &&
            value is ConcurrentDictionary<string, object[]> { IsEmpty: false }) return false;
        var replies = Replies;
        string stamp = $"{key}|{Host}|{seq}";
        long now = DateTime.UtcNow.Ticks;
        if (replies.Count >= 4096)
            foreach (var old in replies)
                if (now - old.Value > TimeSpan.TicksPerMinute * 5) replies.TryRemove(old);
        if (replies.TryAdd(stamp, now)) return true;
        return replies.TryGetValue(stamp, out var last) && now - last >= TimeSpan.TicksPerMillisecond * 500 &&
            replies.TryUpdate(stamp, now, last);
    }

    private static bool Handshake(string json, out bool installed)
    {
        installed = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("protocolVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != Version ||
                !root.TryGetProperty("installedMods", out var mods) || mods.ValueKind != JsonValueKind.Array) return false;
            installed = mods.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.Object &&
                m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
                string.Equals(id.GetString(), StashQolProtocol.ModId, StringComparison.OrdinalIgnoreCase));
            return true;
        }
        catch (JsonException) { return false; }
    }

    public Task Replay(Player p, Func<Player, Task> sync)
    {
        var state = clients.GetOrCreateValue(p);
        if (state.Seen || p.Closed || p.LeavingArea) return Task.CompletedTask;
        state.Seen = true;
        if (Handshakes.TryGetValue(Key(p), out var cached) && cached is [Host, byte[] bytes, false, long _] &&
            Decode(bytes) is { Channel: "__host", Type: "ClientHandshake" } msg &&
            Handshake(msg.Json, out bool installed) && installed)
        {
            state.Ready = true;
            return sync(p);
        }
        return Task.CompletedTask;
    }

    public async Task<bool> Handle(Player p, byte[] packet, Func<Player, Task> sync, Func<Player, string, string, Task> dispatch)
    {
        if (packet.Length < 4 || packet[2] != Host || InstanceRulesets.ActionLength(packet) != packet.Length) return false;
        var (_, frame) = InstanceRulesets.ReadAction(packet);
        var state = clients.GetOrCreateValue(p);
        if (frame.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(frame) == ChunkMagic)
        {
            var complete = Feed(state, frame);
            if (complete is null) return false; // Other mods must see every fragment too.
            frame = complete;
        }
        if (Decode(frame) is not { } msg) return false;
        if (msg is { Channel: "__host", Type: "ClientHandshake" })
        {
            if (frame.Length > 512 * 1024 || !Handshake(msg.Json, out bool installed)) return false;
            state.Seen = true;
            state.Ready = installed;
            string key = Key(p);
            Handshakes[key] = [Host, frame, false, DateTime.UtcNow.Ticks];
            if (ShouldReply(key, msg.Sequence))
            {
                const string reply = """
                    {"serverVersion":"LocalExile","bridgeVersion":"1.6.11","protocolVersion":1,"hostRulesetId":160,"preferredTransport":1,"requiredMods":[],"serverCapabilities":["ruleset.0x2c9","transport.chunking","stashqol"],"expectedContentRowMapDigest":null}
                    """;
                await SendFrame(p, "__host", "ServerHandshake", reply);
            }
            if (installed) await sync(p);
            return false;
        }
        if (msg.Channel != StashQolProtocol.ChannelName) return false;
        await Replay(p, sync);
        if (state.Ready) await dispatch(p, msg.Type, msg.Json);
        return true;
    }

    public Task Send<T>(Player p, T data, JsonTypeInfo<T> type) => Ready(p) && !p.Closed && !p.LeavingArea
        ? SendFrame(p, StashQolProtocol.ChannelName, typeof(T).Name, JsonSerializer.Serialize(data, type))
        : Task.CompletedTask;

    private async Task SendFrame(Player p, string channel, string type, string json)
    {
        long seq = Interlocked.Increment(ref sequence);
        var frame = EncodeEnvelope(channel, type, json, seq);
        foreach (byte[] part in Split(frame, (uint)Random.Shared.Next(1, int.MaxValue)))
            await Program.Send(p, InstanceRulesets.Data(Host, part), $"stashqol {type}");
    }

    internal static IEnumerable<byte[]> Split(byte[] frame, uint transfer)
    {
        if (frame.Length <= ushort.MaxValue) { yield return frame; yield break; }
        const int size = 60_000;
        int count = (frame.Length + size - 1) / size;
        for (int i = 0; i < count; i++)
        {
            int length = Math.Min(size, frame.Length - size * i);
            var part = new byte[length + Header];
            BinaryPrimitives.WriteUInt32BigEndian(part, ChunkMagic);
            BinaryPrimitives.WriteUInt16BigEndian(part.AsSpan(4), Version);
            BinaryPrimitives.WriteUInt32BigEndian(part.AsSpan(6), transfer);
            BinaryPrimitives.WriteUInt16BigEndian(part.AsSpan(10), (ushort)i);
            BinaryPrimitives.WriteUInt16BigEndian(part.AsSpan(12), (ushort)count);
            BinaryPrimitives.WriteInt32BigEndian(part.AsSpan(14), frame.Length);
            BinaryPrimitives.WriteInt32BigEndian(part.AsSpan(18), length);
            frame.AsSpan(size * i, length).CopyTo(part.AsSpan(Header));
            yield return part;
        }
    }

    private static byte[]? Feed(State state, ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length <= Header || chunk.Length > ushort.MaxValue ||
            BinaryPrimitives.ReadUInt16BigEndian(chunk[4..]) != Version) return null;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(chunk[6..]);
        int index = BinaryPrimitives.ReadUInt16BigEndian(chunk[10..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(chunk[12..]);
        int bytes = BinaryPrimitives.ReadInt32BigEndian(chunk[14..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(chunk[18..]);
        if (id == 0 || index >= count || count > 1024 || bytes < count || bytes > MaxBytes ||
            length != chunk.Length - Header || length > bytes) return null;
        var transfers = state.Transfers;
        foreach (var expired in transfers.Where(kv => kv.Value.Expires < Environment.TickCount64).ToArray())
            transfers.Remove(expired.Key);
        if (!transfers.TryGetValue(id, out var t))
        {
            if (transfers.Count >= 4 || transfers.Values.Sum(other => other.Total) + bytes > MaxBytes) return null;
            transfers[id] = t = new(bytes, count);
        }
        if (t.Total != bytes || t.Parts.Length != count) { transfers.Remove(id); return null; }
        if (t.Parts[index] is { } prior)
        {
            if (!chunk[Header..].SequenceEqual(prior)) transfers.Remove(id);
            return null;
        }
        t.Size += length;
        if (t.Size > bytes) { transfers.Remove(id); return null; }
        t.Parts[index] = chunk[Header..].ToArray();
        if (++t.Received < count) return null;
        transfers.Remove(id);
        if (t.Size != bytes) return null;
        var frame = new byte[bytes];
        int offset = 0;
        foreach (var part in t.Parts) { part!.CopyTo(frame, offset); offset += part.Length; }
        return frame;
    }

    internal sealed record Envelope(string Channel, string Type, string Json, long Sequence);

    internal static Envelope? Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < Header || frame.Length > MaxBytes || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic ||
            BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != Version) return null;
        int channel = BinaryPrimitives.ReadUInt16BigEndian(frame[6..]);
        if (channel is 0 or > 256 || frame.Length < Header + channel) return null;
        int type = BinaryPrimitives.ReadUInt16BigEndian(frame[(8 + channel)..]);
        int start = 14 + channel + type;
        if (type is 0 or > 256 || frame.Length < start + 8 ||
            BinaryPrimitives.ReadInt32BigEndian(frame[(start - 4)..]) != frame.Length - start - 8) return null;
        try
        {
            return new(Utf8.GetString(frame.Slice(8, channel)), Utf8.GetString(frame.Slice(10 + channel, type)),
                Utf8.GetString(frame[start..^8]), BinaryPrimitives.ReadInt64BigEndian(frame[^8..]));
        }
        catch (DecoderFallbackException) { return null; }
    }

    internal static byte[] EncodeEnvelope(string channel, string type, string json, long seq)
    {
        var name = Utf8.GetBytes(channel);
        var kind = Utf8.GetBytes(type);
        var payload = Utf8.GetBytes(json);
        var bytes = new byte[Header + name.Length + kind.Length + payload.Length];
        Span<byte> span = bytes;
        BinaryPrimitives.WriteUInt32BigEndian(span, EnvelopeMagic);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], Version);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], checked((ushort)name.Length));
        name.CopyTo(span[8..]);
        span = span[(8 + name.Length)..];
        BinaryPrimitives.WriteUInt16BigEndian(span, checked((ushort)kind.Length));
        kind.CopyTo(span[2..]);
        span = span[(2 + kind.Length)..];
        BinaryPrimitives.WriteInt32BigEndian(span, payload.Length);
        payload.CopyTo(span[4..]);
        BinaryPrimitives.WriteInt64BigEndian(span[^8..], seq);
        return bytes;
    }
}
