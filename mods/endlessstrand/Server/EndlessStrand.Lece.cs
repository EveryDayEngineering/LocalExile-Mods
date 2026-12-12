using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: LECE link (Phase 4). Handshake, HUD state, toasts, the plugin's buttons.
public sealed partial class EndlessStrandMod
{
    // Phase 4 (LECE client plugin endlessstrand.Client.dll): HostRuleset 0xA0 "NMOD" envelopes on S->C 0x2c9 / C->S 0x2ca.
    const byte LeceRuleset = 0xA0;

    const string LeceChannel = "endlessstrand";

    readonly HashSet<string> _leceNames = LeceKept("names", () => new HashSet<string>(StringComparer.Ordinal));   // characters whose client has the plugin (toasts replace chat)

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object> _leceReady = LeceKept("ready", () => new System.Runtime.CompilerServices.ConditionalWeakTable<Player, object>());   // this connection re-handshook

    long _leceSeq = DateTime.UtcNow.Ticks;   // always above the numbers sent before a mod reload

    // The HUD link outlives a mod reload (it was lost until the next area change: no cleared card after a boss). Kept on the
    // server's process, in its own types only, never the mod's (that would keep the old mod loaded).
    static T LeceKept<T>(string what, Func<T> make) where T : class
    {
        string key = "endlessstrand.lece." + what;
        if (AppDomain.CurrentDomain.GetData(key) is T kept) return kept;
        var made = make();
        AppDomain.CurrentDomain.SetData(key, made);
        return made;
    }

    // ---- Phase 4: LECE plugin ----
    bool KnownLece(Player player) { lock (_leceNames) return _leceNames.Contains(Name(player)); }

    static Task Fire(Task t) => Task.CompletedTask;

    static string J(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    // Sends one message to the plugin, only once its client said ClientReady (the area finished loading: plugin messages
    // during the loading screen hung map entry). Toasts and the pop-up wait up to 30 s; a state is dropped (ready pushes one).
    async Task Lece(Player player, string type, string json)
    {
        try
        {
            if (type == "StrandState" && !_leceReady.TryGetValue(player, out _)) return;
            for (int i = 0; i < 300 && !_leceReady.TryGetValue(player, out _); i++) { if (player.Closed) return; await Task.Delay(100); }
            if (player.Closed || !_leceReady.TryGetValue(player, out _)) return;
            await Program.PlayerOf(player).Send(InstanceRulesets.Data(LeceRuleset, Envelope(LeceChannel, type, json, Interlocked.Increment(ref _leceSeq))),
                $"0x02c9 endlessstrand {type}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: LECE send {type} failed: {e.GetBaseException().Message}"); }
    }

    // The HUD tracker: Depth (the Strand you are on or open next), best, next milestone, portals left, re-roll, Lilly.
    Task PushState(Player player)
    {
        if (!KnownLece(player) || player.Closed) return Task.CompletedTask;
        var p = Of(player);
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(Name(player));
        bool home = Game.OwnHideout(player);
        int portals = run is { Cleared: false } ? MapDevice.PortalCount - run.Entries : -1;
        bool reroll = home && run is not null;   // a cleared run: the button is Next Strand (free)
        bool cleared = InEndless(player) ? EndlessOf(player)?.Cleared == true : run is { Cleared: true };   // Endless: the zone
        int lilly = WaitingRewards(player).Count + (AscendancyPending(player) ? 1 : 0);
        _mod.Log($"endlessstrand {Name(player)}: state depth {p.Depth + 1} best {p.Best} portals {portals} reroll {reroll} lilly {lilly}");
        return Lece(player, "StrandState",
            $"{{\"depth\":{p.Depth + 1},\"best\":{p.Best},\"next\":{J(NextMilestone(player))},\"portals\":{portals},\"canReroll\":{(reroll ? "true" : "false")},\"lilly\":{lilly},\"pickWait\":{PickWaiting(player)},\"cleared\":{(cleared ? "true" : "false")},\"wait\":{RogueWaiting(player)},\"picks\":{EndlessPicks(player, RoguePicksJson(player))},\"prestige\":{TreePrestigeJson(Name(player))},\"tree\":{TreeStateJson(Name(player))},\"forge\":{ForgeStateJson(player)},\"endless\":{EndlessStateJson(player)}}}");
    }

    static string NextMilestone(Player player)
    {
        int level = player.Pools.Level;
        var next = PassiveMilestones.Select(m => (m.Level, Text: "+3 passives"))
            .Concat(AscendancyMilestones.Select(m => (m.Level, Text: "+2 ascendancy")))
            .Where(m => m.Level > level).OrderBy(m => m.Level).ToList();
        if (next.Count == 0) return "all done";
        int at = next[0].Level;
        return $"Lv {at} " + string.Join(", ", next.Where(m => m.Level == at).Select(m => m.Text));
    }

    static bool HandshakeHasPlugin(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (prop.Name.Equals("installedMods", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var m in prop.Value.EnumerateArray())
                        if (m.ValueKind == System.Text.Json.JsonValueKind.Object)
                            foreach (var f in m.EnumerateObject())
                                if (f.Name.Equals("id", StringComparison.OrdinalIgnoreCase) && f.Value.GetString() is { } v && v.Equals(LeceChannel, StringComparison.OrdinalIgnoreCase))
                                    return true;
        }
        catch (Exception) { }
        return false;
    }

    // NMOD envelope: [u32 magic][u16 ver][u16+channel][u16+type][u32+json][i64 seq], big-endian.
    static byte[] Envelope(string channel, string type, string json, long seq)
    {
        byte[] c = System.Text.Encoding.UTF8.GetBytes(channel), t = System.Text.Encoding.UTF8.GetBytes(type), j = System.Text.Encoding.UTF8.GetBytes(json);
        var buf = new byte[4 + 2 + 2 + c.Length + 2 + t.Length + 4 + j.Length + 8];
        var sp = buf.AsSpan();
        int o = 0;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sp[o..], 0x4E4D4F44); o += 4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(sp[o..], 1); o += 2;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(sp[o..], (ushort)c.Length); o += 2; c.CopyTo(sp[o..]); o += c.Length;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(sp[o..], (ushort)t.Length); o += 2; t.CopyTo(sp[o..]); o += t.Length;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sp[o..], (uint)j.Length); o += 4; j.CopyTo(sp[o..]); o += j.Length;
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(sp[o..], seq);
        return buf;
    }

    static bool Unwrap(ReadOnlySpan<byte> f, out string channel, out string type, out string json)
    {
        channel = type = json = "";
        if (f.Length < 22 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f) != 0x4E4D4F44) return false;
        int o = 6;
        int cl = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(f[o..]); o += 2;
        if (o + cl + 2 > f.Length) return false;
        channel = System.Text.Encoding.UTF8.GetString(f.Slice(o, cl)); o += cl;
        int tl = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(f[o..]); o += 2;
        if (o + tl + 4 > f.Length) return false;
        type = System.Text.Encoding.UTF8.GetString(f.Slice(o, tl)); o += tl;
        long jl = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f[o..]); o += 4;
        if (o + jl + 8 > f.Length) return false;
        json = System.Text.Encoding.UTF8.GetString(f.Slice(o, (int)jl));
        return true;
    }

    void HookLece(string id)
    {
        // LECE: the host's handshake (every instance connection) says whether our plugin is installed; then the plugin's buttons.
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, async (player, message) =>
        {
            byte row; byte[] payload;
            try { (row, payload) = InstanceRulesets.ReadAction(message); } catch (InvalidDataException) { return false; }
            if (row != LeceRuleset || !Unwrap(payload, out var channel, out var type, out var json)) return false;
            if (channel == "__host" && type == "ClientHandshake")
            {
                bool has = HandshakeHasPlugin(json);
                lock (_leceNames) { if (has) _leceNames.Add(Name(player)); else _leceNames.Remove(Name(player)); }
                if (!has) return false;
                await Program.PlayerOf(player).Send(InstanceRulesets.Data(LeceRuleset, Envelope("__host", "ServerHandshake",
                    "{\"serverVersion\":\"LocalExile-3.29.3d\",\"bridgeVersion\":\"1.2.3\",\"protocolVersion\":1,\"hostRulesetId\":160,\"preferredTransport\":1,\"requiredMods\":[],\"serverCapabilities\":[\"endlessstrand\"],\"expectedContentRowMapDigest\":null}",
                    Interlocked.Increment(ref _leceSeq))), "0x02c9 LECE ServerHandshake (endlessstrand)");
                _mod.Log($"endlessstrand {Name(player)}: LECE plugin connected");
                return false;   // other LECE server mods see the handshake too
            }
            if (!channel.Equals(LeceChannel, StringComparison.OrdinalIgnoreCase)) return false;
            _mod.Log($"endlessstrand {Name(player)}: client {type}");
            if (type == "ClientReady") { _leceReady.AddOrUpdate(player, new object()); _ = PushState(player); }
            else if (type == "RerollRequest") _ = Reroll(player);   // not awaited: a packet hook shares the player's queue
            else if (type == "PortalNextRequest") { if (InEndless(player)) _ = EndlessNext(player); else await PortalNext(player); }
            else if (type == "EndlessStartRequest") _ = EndlessStart(player);   // Endless mode (Zones)
            else if (type == "PortalHomeRequest") { if (InEndless(player)) _ = EndlessHome(player); else await PortalHome(player); }
            else if (type == "TreeBuyRequest") _ = TreeBuyFromTracker(player, json);   // prestige tree (Tree)
            else if (type == "ForgeRequest") _ = json.Contains("\"remove:") ? PactRemoveFromTracker(player, json) : ForgeFromTracker(player, json);   // Pact remove (Cards)   // Strand Forge (Forge)
            else if (type == "PickRequest") _ = CardFromTracker(player, json);
            else if (type == "PickOpenRequest") _ = CardOpenFromTracker(player);   // the HUD pick square (Cards)
            else if (type == "PickOpenRequest") _ = OpenPickFromTracker(player);   // v32: the HUD Reward square   // picks + Pacts card window (Cards)
            return true;
        });
    }
}
