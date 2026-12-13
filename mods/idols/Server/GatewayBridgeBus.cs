using System.Collections.Concurrent;

namespace GameServer.Modules.Idols;

/// <summary>Shared ServerBridgeLite state. Only BCL data may survive a mod reload in this slot.</summary>
internal static class GatewayBridgeBus
{
    const string DomainKey = "LocalExile.NativeMods.GatewayBus.v1";
    const int Limit = 4096;
    static readonly ConcurrentDictionary<string, object> State = GetBus();
    static readonly ConcurrentDictionary<string, object[]> Participants = Map<object[]>("participants");
    static readonly ConcurrentDictionary<string, object[]> Handshakes = Map<object[]>("handshakes");
    static readonly ConcurrentDictionary<string, long> Replies = Map<long>("lite_handshake_replies");
    static readonly long[] Sequence = (long[])State.GetOrAdd("lite_envelope_sequence", static _ => new long[1]);

    static ConcurrentDictionary<string, object> GetBus()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(DomainKey) is ConcurrentDictionary<string, object> existing)
                return existing;
            var bus = new ConcurrentDictionary<string, object>(StringComparer.Ordinal)
            {
                ["participants"] = new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal),
                ["handshakes"] = new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal),
                ["lite_handshake_replies"] = new ConcurrentDictionary<string, long>(StringComparer.Ordinal),
                ["counter"] = new long[1],
            };
            AppDomain.CurrentDomain.SetData(DomainKey, bus);
            return bus;
        }
    }

    static ConcurrentDictionary<string, T> Map<T>(string key) =>
        (ConcurrentDictionary<string, T>)State.GetOrAdd(key, static _ => new ConcurrentDictionary<string, T>(StringComparer.Ordinal));

    public static long NextSequence() => Interlocked.Increment(ref Sequence[0]);

    public static bool Remember(string key, byte[] frame, long sequence)
    {
        long now = DateTime.UtcNow.Ticks;
        if (Handshakes.Count >= Limit)
            foreach (var pair in Handshakes)
                if (pair.Value is [_, _, _, long ticks, ..] && now - ticks > TimeSpan.TicksPerDay)
                    Handshakes.TryRemove(pair);

        Handshakes[key] = [NativeBridgeProtocol.HostRulesetId, frame, false, now];
        if (!Participants.IsEmpty) return false; // The full bus owns the reply.
        if (Replies.Count >= Limit)
            foreach (var pair in Replies)
                if (now - pair.Value > 5 * TimeSpan.TicksPerMinute) Replies.TryRemove(pair);

        string id = $"{key}|{NativeBridgeProtocol.HostRulesetId}|{sequence}";
        while (!Replies.TryAdd(id, now))
        {
            if (!Replies.TryGetValue(id, out long previous)) continue;
            if (now - previous < TimeSpan.TicksPerSecond / 2) return false;
            if (Replies.TryUpdate(id, now, previous)) return true;
        }
        return true;
    }

    public static bool TryReplay(string key, out BridgeFrames.Envelope envelope)
    {
        envelope = default;
        return Handshakes.TryGetValue(key, out var entry)
            && entry is [NativeBridgeProtocol.HostRulesetId, byte[] frame, false, long, ..]
            && BridgeFrames.TryDecode(frame, out envelope);
    }

    public static void Forget(string key)
    {
        Handshakes.TryRemove(key, out _);
        string prefix = key + "|";
        foreach (var pair in Replies)
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal)) Replies.TryRemove(pair);
    }
}
