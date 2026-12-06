using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using GameServer.Core.Protocol.Login;

internal static class PrestigePanel
{
    static readonly byte[] RequestHeader = Header("RankRequest");
    static readonly byte[] ReplyHeader = Header("RankReply");

    // LECE's v1 envelope: NMOD, protocol version, length-prefixed channel and message type,
    // length-prefixed UTF-8 JSON, then an eight-byte sequence number.
    static byte[] Header(string messageType) =>
        new LoginWriter().Bytes("NMOD"u8).U16(1).Str("prestige").Str(messageType).ToArray();

    internal static void Register(string owner, bool rankShimmer) =>
        Client.OnRuleset(owner, Client.DefaultRulesetId, async (channel, message) =>
        {
            if (!TryReadRequest(message.Span, out long requestId)) return false;
            if (!channel.Player.LeavingArea && channel.Player.Character.Name is { } name)
            {
                int rank = PrestigeRetirement.History(name).Rank;
                await channel.SendRuleset(Client.DefaultRulesetId, Reply(requestId, rank, rankShimmer), "prestige: character panel rank");
            }
            return true;
        });

    internal static bool TryReadRequest(ReadOnlySpan<byte> frame, out long requestId)
    {
        requestId = 0;
        if (!frame.StartsWith(RequestHeader)) return false;
        var body = frame[RequestHeader.Length..];
        int digits = body.Length - sizeof(uint) - sizeof(long);
        if (digits is < 1 or > 19 || BinaryPrimitives.ReadUInt32BigEndian(body) != digits) return false;
        var json = body.Slice(sizeof(uint), digits);
        return json[0] is >= (byte)'1' and <= (byte)'9' &&
            Utf8Parser.TryParse(json, out requestId, out int consumed) && consumed == digits;
    }

    internal static byte[] Reply(long requestId, int rank, bool rankShimmer)
    {
        string shimmer = rankShimmer ? ",\"shimmer\":true" : string.Empty;
        byte[] json = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"{{\"requestId\":{requestId},\"rank\":{rank}{shimmer}}}"));
        Span<byte> sequence = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(sequence, requestId);
        return new LoginWriter().Bytes(ReplyHeader).U32((uint)json.Length).Bytes(json).Bytes(sequence).ToArray();
    }
}
