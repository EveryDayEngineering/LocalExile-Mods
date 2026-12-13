using System.Buffers.Binary;
using System.Text;

namespace GameServer.Modules.Idols;

/// <summary>LECE HostRuleset NMOD envelopes and NMCK v1 frames. All fields are big endian.</summary>
internal static class BridgeFrames
{
    const uint Magic = 0x4E4D4F44;
    const uint ChunkMagic = 0x4E4D434B;
    const ushort ChunkVersion = 1;
    const int Header = 22, ChunkSize = 60_000;
    public const ushort Version = 1;
    static readonly UTF8Encoding Utf8 = new(false, true);

    public readonly record struct Envelope(string Channel, string Type, string Json, long Sequence);

    public static byte[] Encode(string channel, string type, string json, long sequence)
    {
        int a = Utf8.GetByteCount(channel), b = Utf8.GetByteCount(type), n = Utf8.GetByteCount(json);
        byte[] bytes = new byte[checked(22 + a + b + n)];
        Span<byte> frame = bytes;
        BinaryPrimitives.WriteUInt32BigEndian(frame, Magic);
        BinaryPrimitives.WriteUInt16BigEndian(frame[4..], Version);
        BinaryPrimitives.WriteUInt16BigEndian(frame[6..], checked((ushort)a));
        Utf8.GetBytes(channel, frame[8..]);
        BinaryPrimitives.WriteUInt16BigEndian(frame[(8 + a)..], checked((ushort)b));
        Utf8.GetBytes(type, frame[(10 + a)..]);
        BinaryPrimitives.WriteInt32BigEndian(frame[(10 + a + b)..], n);
        Utf8.GetBytes(json, frame[(14 + a + b)..]);
        BinaryPrimitives.WriteInt64BigEndian(frame[^8..], sequence);
        return bytes;
    }

    public static bool TryDecode(ReadOnlySpan<byte> frame, out Envelope envelope)
    {
        envelope = default;
        if (frame.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(frame) != Magic
            || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != Version) return false;
        int a = BinaryPrimitives.ReadUInt16BigEndian(frame[6..]);
        if (a == 0 || a > frame.Length - 22) return false;
        int b = BinaryPrimitives.ReadUInt16BigEndian(frame[(8 + a)..]);
        if (b == 0 || b > frame.Length - 22 - a) return false;
        int n = BinaryPrimitives.ReadInt32BigEndian(frame[(10 + a + b)..]);
        if (n != frame.Length - 22 - a - b) return false;
        try
        {
            envelope = new(Utf8.GetString(frame.Slice(8, a)), Utf8.GetString(frame.Slice(10 + a, b)),
                Utf8.GetString(frame.Slice(14 + a + b, n)), BinaryPrimitives.ReadInt64BigEndian(frame[^8..]));
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    public static IEnumerable<byte[]> Split(byte[] envelope, uint transfer)
    {
        if (envelope.Length <= ChunkSize)
        {
            yield return envelope;
            yield break;
        }

        int count = (envelope.Length + ChunkSize - 1) / ChunkSize;
        for (int index = 0; index < count; index++)
        {
            int start = index * ChunkSize;
            int length = Math.Min(ChunkSize, envelope.Length - start);
            byte[] bytes = new byte[Header + length];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, ChunkMagic);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), ChunkVersion);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), transfer);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), (ushort)index);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(12), checked((ushort)count));
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(14), envelope.Length);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(18), length);
            Buffer.BlockCopy(envelope, start, bytes, Header, length);
            yield return bytes;
        }
    }

    public static bool IsChunk(ReadOnlySpan<byte> frame) =>
        frame.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(frame) == ChunkMagic;

    // A shared ruleset also carries other mods' requests. Bound memory per connection and
    // leave incomplete chunks unconsumed so every subscriber can assemble its own message.
    public sealed class Receiver
    {
        sealed class Transfer(int size, int count, long started)
        {
            public readonly int Size = size;
            public readonly long Started = started;
            public readonly byte[]?[] Parts = new byte[count][];
            public int Received, Bytes;
        }

        readonly Dictionary<uint, Transfer> _pending = [];

        public byte[]? Feed(ReadOnlySpan<byte> frame)
        {
            if (frame.Length <= Header || !IsChunk(frame) || BinaryPrimitives.ReadUInt16BigEndian(frame[4..]) != ChunkVersion)
                return null;
            uint id = BinaryPrimitives.ReadUInt32BigEndian(frame[6..]);
            int index = BinaryPrimitives.ReadUInt16BigEndian(frame[10..]);
            int count = BinaryPrimitives.ReadUInt16BigEndian(frame[12..]);
            int size = BinaryPrimitives.ReadInt32BigEndian(frame[14..]);
            int length = BinaryPrimitives.ReadInt32BigEndian(frame[18..]);
            if (id == 0 || count > 1024 || index >= count || size < count || size > 1024 * 1024
                || length != frame.Length - Header || length > size) return null;

            long now = Environment.TickCount64;
            foreach (var pair in _pending)
                if (now - pair.Value.Started > 30_000) _pending.Remove(pair.Key);
            if (!_pending.TryGetValue(id, out var t))
            {
                if (_pending.Count >= 4) return null;
                _pending[id] = t = new(size, count, now);
            }
            if (size != t.Size || count != t.Parts.Length || t.Bytes + length > size || t.Parts[index] is not null)
                return null;
            t.Parts[index] = frame[Header..].ToArray();
            t.Bytes += length;
            if (++t.Received != count) return null;
            _pending.Remove(id);
            if (t.Bytes != size) return null;

            byte[] result = new byte[size];
            int offset = 0;
            foreach (var part in t.Parts)
            {
                part!.CopyTo(result, offset);
                offset += part.Length;
            }
            return result;
        }
    }
}
