using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// The LECE messages of the Sentinel Assembly window: NMOD envelopes on LECE's host ruleset (0xA0) over S→C 0x02c9
/// and C→S 0x02ca. An envelope is, big-endian: u32 magic "NMOD", u16 protocol, u16 length + channel, u16 length + type,
/// u32 length + JSON payload, i64 sequence. A client whose handshake lists this mod gets the window; others never get
/// a message and use the chat. JSON is written and read by hand, so System.Text.Json caches none of the mod's types.
/// </summary>
internal static class SentinelBridge
{
    const byte HostRuleset = 0xA0;
    const uint Magic = 0x4E4D4F44;
    const uint ChunkMagic = 0x4E4D434B;
    const ushort Protocol = 1, ChunkVersion = 1;
    const int ChunkHeader = 22, ChunkSize = 60_000, SingleFrameLimit = 65_000;
    const string HostChannel = "__host";
    const string Channel = SentinelAssemblyProtocol.ChannelName;

    /// <summary>The shared LECE gateway bus some mods register: when it has participants it answers handshakes.</summary>
    const string BusKey = "LocalExile.NativeMods.GatewayBus.v1";

    /// <summary>Which players' clients have the client half; kept in the AppDomain so a mod reload keeps it.</summary>
    const string ReadyKey = "LocalExile.Mods.Sentinel.AssemblyClients.v1";

    static long sequence;
    static uint transferId;
    static readonly Lock Gate = new();

    static ConditionalWeakTable<Player, StrongBox<bool>> Clients
    {
        get
        {
            if (AppDomain.CurrentDomain.GetData(ReadyKey) is ConditionalWeakTable<Player, StrongBox<bool>> table) return table;
            lock (Gate)
            {
                if (AppDomain.CurrentDomain.GetData(ReadyKey) is ConditionalWeakTable<Player, StrongBox<bool>> again) return again;
                var created = new ConditionalWeakTable<Player, StrongBox<bool>>();
                AppDomain.CurrentDomain.SetData(ReadyKey, created);
                return created;
            }
        }
    }

    internal static bool HasWindow(Player player) => Clients.TryGetValue(player, out var ready) && ready.Value;

    internal static void Forget(Player player) => Clients.Remove(player);

    /// <summary>C→S 0x02ca: the handshake (left for the other mods too) and this mod's own messages.</summary>
    internal static async Task<bool> Receive(Player player, byte[] message, Func<Player, string, JsonElement, Task> handle)
    {
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }
        if (row != HostRuleset || !TryRead(payload, out string channel, out string type, out string json)) return false;

        if (channel == HostChannel)
        {
            if (type != "ClientHandshake") return false;
            bool installed = Lists(json, SentinelAssemblyProtocol.ModId);
            Clients.AddOrUpdate(player, new StrongBox<bool>(installed));
            if (!BusAnswers()) await Send(player, HostChannel, "ServerHandshake", ServerHandshake);
            return false;
        }
        if (channel != Channel) return false;
        Clients.AddOrUpdate(player, new StrongBox<bool>(true));
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object) await handle(player, type, document.RootElement);
        }
        catch (JsonException) { }
        return true;
    }

    internal static Task<bool> Send(Player player, string type, Action<Utf8JsonWriter> write, bool whileLeaving = false)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return Send(player, Channel, type, Encoding.UTF8.GetString(buffer.WrittenSpan), whileLeaving);
    }

    static async Task<bool> Send(Player player, string channel, string type, string json, bool whileLeaving = false)
    {
        if (player.Closed || (player.LeavingArea && !whileLeaving)) return false;
        byte[] frame = Frame(channel, type, json, Interlocked.Increment(ref sequence));
        try
        {
            if (frame.Length <= SingleFrameLimit)
            {
                await Program.Send(player, InstanceRulesets.Data(HostRuleset, frame), $"0x02c9 sentinel {type}");
                return true;
            }
            uint transfer = unchecked((uint)Interlocked.Increment(ref transferId));
            if (transfer == 0) transfer = unchecked((uint)Interlocked.Increment(ref transferId));
            int count = (frame.Length + ChunkSize - 1) / ChunkSize;
            if (count > ushort.MaxValue) return false;
            for (int i = 0; i < count; i++)
            {
                if (player.Closed || (player.LeavingArea && !whileLeaving)) return false;
                int start = i * ChunkSize;
                int length = Math.Min(ChunkSize, frame.Length - start);
                byte[] piece = new byte[ChunkHeader + length];
                BinaryPrimitives.WriteUInt32BigEndian(piece, ChunkMagic);
                BinaryPrimitives.WriteUInt16BigEndian(piece.AsSpan(4), ChunkVersion);
                BinaryPrimitives.WriteUInt32BigEndian(piece.AsSpan(6), transfer);
                BinaryPrimitives.WriteUInt16BigEndian(piece.AsSpan(10), (ushort)i);
                BinaryPrimitives.WriteUInt16BigEndian(piece.AsSpan(12), (ushort)count);
                BinaryPrimitives.WriteInt32BigEndian(piece.AsSpan(14), frame.Length);
                BinaryPrimitives.WriteInt32BigEndian(piece.AsSpan(18), length);
                Buffer.BlockCopy(frame, start, piece, ChunkHeader, length);
                await Program.Send(player, InstanceRulesets.Data(HostRuleset, piece),
                    $"0x02c9 sentinel {type} chunk {i + 1}/{count}");
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    static bool BusAnswers() =>
        AppDomain.CurrentDomain.GetData(BusKey) is ConcurrentDictionary<string, object> bus
        && bus.TryGetValue("participants", out object? value) && value is ConcurrentDictionary<string, object[]> { IsEmpty: false };

    static string ServerHandshake =>
        $$"""{"serverVersion":"LocalExile","bridgeVersion":"1.0.0","protocolVersion":{{Protocol}},"hostRulesetId":{{HostRuleset}},"preferredTransport":1,"requiredMods":[],"serverCapabilities":["{{Channel}}"],"expectedContentRowMapDigest":null}""";

    /// <summary>Whether the handshake's installedMods (or mods) lists this id.</summary>
    static bool Lists(string json, string id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.NameEquals("installedMods") && !property.NameEquals("mods") || property.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var mod in property.Value.EnumerateArray())
                    if (mod.ValueKind == JsonValueKind.Object && mod.TryGetProperty("id", out var value)
                        && value.ValueKind == JsonValueKind.String
                        && string.Equals(value.GetString(), id, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return false;
    }

    static byte[] Frame(string channel, string type, string json, long seq)
    {
        byte[] c = Encoding.UTF8.GetBytes(channel), t = Encoding.UTF8.GetBytes(type), p = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + 2 + 2 + c.Length + 2 + t.Length + 4 + p.Length + 8];
        var span = frame.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, Magic);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], Protocol);
        int at = 6;
        BinaryPrimitives.WriteUInt16BigEndian(span[at..], (ushort)c.Length); c.CopyTo(span[(at += 2)..]); at += c.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span[at..], (ushort)t.Length); t.CopyTo(span[(at += 2)..]); at += t.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span[at..], (uint)p.Length); p.CopyTo(span[(at += 4)..]); at += p.Length;
        BinaryPrimitives.WriteInt64BigEndian(span[at..], seq);
        return frame;
    }

    static bool TryRead(ReadOnlySpan<byte> frame, out string channel, out string type, out string json)
    {
        channel = type = json = "";
        if (frame.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(frame) != Magic
            || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != Protocol) return false;
        int at = 6;
        if (!Field(frame, ref at, 2, out channel) || !Field(frame, ref at, 2, out type) || !Field(frame, ref at, 4, out json)) return false;
        return at + 8 <= frame.Length;
    }

    static bool Field(ReadOnlySpan<byte> frame, ref int at, int lengthBytes, out string text)
    {
        text = "";
        if (at + lengthBytes > frame.Length) return false;
        long length = lengthBytes == 2 ? BinaryPrimitives.ReadUInt16BigEndian(frame[at..]) : BinaryPrimitives.ReadUInt32BigEndian(frame[at..]);
        at += lengthBytes;
        if (at + length > frame.Length) return false;
        text = Encoding.UTF8.GetString(frame.Slice(at, (int)length));
        at += (int)length;
        return true;
    }
}
