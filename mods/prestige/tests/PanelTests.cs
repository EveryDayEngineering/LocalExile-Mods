internal static class PanelTests
{
    internal static void Run()
    {
        // Fixtures from the published LECE 1.3.0 MessageCodec.EncodeEnvelope.
        const long token = 2147483648;
        byte[] request = Convert.FromHexString("4E4D4F44000100087072657374696765000B52616E6B526571756573740000000A323134373438333634380000000000000052");
        byte[] expectedReply = Convert.FromHexString("4E4D4F44000100087072657374696765000952616E6B5265706C79000000217B22726571756573744964223A323134373438333634382C2272616E6B223A357D0000000080000000");
        byte[] expectedShimmerReply = Convert.FromHexString("4E4D4F44000100087072657374696765000952616E6B5265706C79000000307B22726571756573744964223A323134373438333634382C2272616E6B223A352C227368696D6D6572223A747275657D0000000080000000");
        Check(PrestigePanel.TryReadRequest(request, out long decoded) && decoded == token, "SDK request");
        Check(PrestigePanel.Reply(token, 5, false).SequenceEqual(expectedReply), "shimmer off preserves original SDK reply");
        Check(PrestigePanel.Reply(token, 5, new PrestigeSettings().RankShimmer).SequenceEqual(expectedShimmerReply),
            "default sends optional shimmer field");
        Check(!PrestigePanel.TryReadRequest(request[..^1], out _), "truncated request");
        request[8] = (byte)'z'; // first character of channel
        Check(!PrestigePanel.TryReadRequest(request, out _), "unrelated mod channel");
        request[8] = (byte)'p';
        request[^9] = (byte)'?'; // last byte of numeric JSON before the sequence
        Check(!PrestigePanel.TryReadRequest(request, out _), "invalid request id");
    }

    static void Check(bool value, string name)
    {
        if (!value) throw new Exception("Prestige panel test failed: " + name);
    }
}
