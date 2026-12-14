using System.Text.Json;
using System.Runtime.CompilerServices;
using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: LECE link (Phase 4). Handshake, HUD state, toasts, the plugin's buttons.
public sealed partial class EndlessStrandMod
{
    // Phase 4 (LECE client plugin endlessstrand.Client.dll): HostRuleset 0xA0 "NMOD" envelopes on S->C 0x2c9 / C->S 0x2ca.
    const byte LeceRuleset = 0xA0;

    const string LeceChannel = "endlessstrand";

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object> _leceClients =
        LeceKept("clients", () => new System.Runtime.CompilerServices.ConditionalWeakTable<Player, object>());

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
    bool KnownLece(Player player) => _leceClients.TryGetValue(player, out _);

    static Task Fire(Task t) => Task.CompletedTask;

    static string J(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    // Sends one message to the plugin, only once its client said ClientReady (the area finished loading: plugin messages
    // during the loading screen hung map entry). Toasts and the pop-up wait up to 30 s; a state is dropped (ready pushes one).
    async Task Lece(Player player, string type, string json)
    {
        try
        {
            if (_stopping.IsCancellationRequested || !KnownLece(player)) return;
            if (type == "StrandState" && !_leceReady.TryGetValue(player, out _)) return;
            for (int i = 0; i < 300 && !_leceReady.TryGetValue(player, out _); i++) { if (player.Closed || player.LeavingArea || !KnownLece(player)) return; await Task.Delay(100, _stopping); }
            if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea || !_leceReady.TryGetValue(player, out _)) return;
            await Program.PlayerOf(player).Send(InstanceRulesets.Data(LeceRuleset, Envelope(LeceChannel, type, json, Interlocked.Increment(ref _leceSeq))),
                $"0x02c9 endlessstrand {type}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: LECE send {type} failed: {e.GetBaseException().Message}"); }
    }

    // The HUD tracker: Depth (the Strand you are on or open next), best, next milestone, portals left, re-roll, Lilly.
    Task PushState(Player player)
    {
        if (_stopping.IsCancellationRequested || player.Closed || player.LeavingArea || !_leceReady.TryGetValue(player, out _)) return Task.CompletedTask;
        var p = Of(player);
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
        bool home = Game.OwnHideout(player);
        int portals = run is { Cleared: false } ? MapDevice.PortalCount - run.Entries : -1;
        bool reroll = home && run is not null;   // a cleared run: the button is Next Strand (free)
        bool cleared = InEndless(player) ? EndlessOf(player)?.Cleared == true : home ? run is { Cleared: true } : InClearedStrand(player);   // Endless: the zone
        int lilly = WaitingRewards(player).Count + (AscendancyPending(player) ? 1 : 0);
        _mod.Log($"endlessstrand {Name(player)}: state depth {p.Depth + 1} best {p.Best} portals {portals} reroll {reroll} lilly {lilly}");
        return Lece(player, "StrandState",
            $"{{\"lang\":{J(_lang)},\"mon\":{MonasteryHud(player)},\"focus\":{FocusHudJson(player)},\"depth\":{p.Depth + 1},\"best\":{p.Best},\"next\":{J(NextMilestone(player))},\"portals\":{portals},\"canReroll\":{(reroll ? "true" : "false")},\"lilly\":{lilly},\"pickWait\":{PickWaiting(player)},\"cleared\":{(cleared ? "true" : "false")},\"wait\":{RogueWaiting(player)},\"picks\":{EndlessPicks(player, RoguePicksJson(player))},\"prestige\":{TreePrestigeJson(CharacterKey(player))},\"tree\":{TreeStateJson(CharacterKey(player), player)},\"forge\":{ForgeStateJson(player)},\"endless\":{EndlessStateJson(player)},\"maps\":{MapPickJson(player)}}}");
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

    static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    static bool Unwrap(ReadOnlySpan<byte> f, out string channel, out string type, out string json, out long sequence)
    {
        sequence = 0;
        channel = type = json = "";
        try
        {
            if (f.Length > ushort.MaxValue || !Decode(f, out channel, out type, out json)) return false;
            sequence = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(f[^8..]);
            return true;
        }
        catch (System.Text.DecoderFallbackException) { return false; }
    }

    static bool Decode(ReadOnlySpan<byte> f, out string channel, out string type, out string json)
    {
        channel = type = json = "";
        if (f.Length < 22 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f) != 0x4E4D4F44) return false;
        if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(f[4..]) != 1) return false;
        int o = 6;
        int cl = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(f[o..]); o += 2;
        if (cl is 0 or > 64 || o + cl + 2 > f.Length) return false;
        channel = StrictUtf8.GetString(f.Slice(o, cl)); o += cl;
        int tl = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(f[o..]); o += 2;
        if (tl is 0 or > 48 || o + tl + 4 > f.Length) return false;
        type = StrictUtf8.GetString(f.Slice(o, tl)); o += tl;
        long jl = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f[o..]); o += 4;
        if (o + jl + 8 != f.Length) return false;
        json = StrictUtf8.GetString(f.Slice(o, (int)jl));
        return true;
    }

    readonly ConditionalWeakTable<Player, long[]> _requests = LeceKept("requests", () => new ConditionalWeakTable<Player, long[]>());

    bool AcceptSequence(Player player, long sequence, bool ready)
    {
        var state = _requests.GetValue(player, static _ => new long[2]);
        lock (state)
        {
            long now = Environment.TickCount64;
            if (sequence <= state[0] || ready && state[1] > now) return false;
            state[0] = sequence;
            if (ready) state[1] = now + 500;
            return true;
        }
    }

    static bool ForgeAction(string action)
    {
        static bool Revision(string s) => s.Length == 65 && s[0] is '0' or '1' && s.All(char.IsAsciiHexDigit);
        return action.Split(':') switch
        {
            ["refresh" or "collecthaul" or "melt"] => true,
            ["focus", "0" or "1" or "2", var rev] => Revision(rev),
            ["focusroll", var rev] => Revision(rev),
            ["focusrepeat", "0" or "1", var rev] => Revision(rev),
            ["boost", var id, "1" or "2" or "3"] => Boosts.Any(b => b.Id == id),
            ["buyfuel", var n] => n == ForgeGoldBuySmall.ToString() || n == ForgeGoldBuyBig.ToString(),
            ["remove" or "empower" or "ascend" or "seal", var mech] => MechBy(mech) is not null,
            ["reroll" or "vaal", var mech, var index] => MechBy(mech) is not null && index.Length == 1 && char.IsAsciiDigit(index[0]),
            _ => false
        };
    }

    readonly record struct Button(string Arg, uint Id = 0, bool Later = false, bool Reroll = false);

    static bool TryButton(string type, string json, out Button button)
    {
        button = new("");
        if (json.Length is < 2 or > 1024) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (type == "PickRequest")
            {
                if (!root.TryGetProperty("id", out var i) || i.ValueKind != JsonValueKind.Number || !i.TryGetUInt32(out uint id)) return false;
                bool later = false, reroll = false;
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == "id") continue;
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
                    if (prop.Name == "later") later = prop.Value.GetBoolean();
                    else if (prop.Name == "reroll") reroll = prop.Value.GetBoolean();
                    else return false;
                }
                button = new("", id, later, reroll);
                return id == 0 ? later != reroll : !later && !reroll;
            }
            if (type is "ClientReady" or "PortalNextRequest" or "PortalHomeRequest" or "RerollRequest" or "EndlessStartRequest" or "PickOpenRequest" or "MonasteryRequest")
                return !root.EnumerateObject().Any();
            string field = type switch { "EndlessClaimRequest" => "n", "MapPickRequest" or "TreeBuyRequest" => "id", _ => "a" };
            if (root.EnumerateObject().Count() != 1 || !root.TryGetProperty(field, out var value)
                || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 128 } arg || arg.Any(char.IsControl)) return false;
            button = new(arg);
            return type switch
            {
                "PrestigeRequest" => arg is "respec" or "retire",
                "ForgeRequest" => ForgeAction(arg),
                "TreeBuyRequest" => TreeNodes.Any(n => n.Id == arg),
                "MapPickRequest" => MapPicks.Any(m => m.Id == arg),
                "EndlessClaimRequest" => EndlessUnlocks.Any(u => u.Name == arg),
                _ => false
            };
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    void HookLece(string id)
    {
        GameEvents.PlayerLeaving.Add(id, (player, reason) =>
        {
            _leceReady.Remove(player);
            _leceClients.Remove(player);
            _requests.Remove(player);
            return Task.CompletedTask;
        });

        // LECE: the host's handshake (every instance connection) says whether our plugin is installed; then the plugin's buttons.
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, async (player, message) =>
        {
            if (InstanceRulesets.ActionLength(message) != message.Length) return false;
            byte row; byte[] payload;
            try { (row, payload) = InstanceRulesets.ReadAction(message); } catch (InvalidDataException) { return false; }
            if (row != LeceRuleset || !Unwrap(payload, out var channel, out var type, out var json, out long sequence)) return false;
            if (player.Closed || player.LeavingArea || _stopping.IsCancellationRequested) return false;
            if (channel == "__host" && type == "ClientHandshake")
            {
                bool has = HandshakeHasPlugin(json);
                if (has) _leceClients.AddOrUpdate(player, new object());
                else { _leceClients.Remove(player); _leceReady.Remove(player); }
                if (!has) return false;
                await Program.PlayerOf(player).Send(InstanceRulesets.Data(LeceRuleset, Envelope("__host", "ServerHandshake",
                    "{\"serverVersion\":\"LocalExile-3.29.3d\",\"bridgeVersion\":\"1.2.3\",\"protocolVersion\":1,\"hostRulesetId\":160,\"preferredTransport\":1,\"requiredMods\":[],\"serverCapabilities\":[\"endlessstrand\"],\"expectedContentRowMapDigest\":null}",
                    Interlocked.Increment(ref _leceSeq))), "0x02c9 LECE ServerHandshake (endlessstrand)");
                _mod.Log($"endlessstrand {Name(player)}: LECE plugin connected");
                return false;   // other LECE server mods see the handshake too
            }
            if (!channel.Equals(LeceChannel, StringComparison.OrdinalIgnoreCase)) return false;
            if (!KnownLece(player) || player.Closed || player.LeavingArea || _stopping.IsCancellationRequested
                || !TryButton(type, json, out var button) || !AcceptSequence(player, sequence, type == "ClientReady")) return true;
            if (type == "ClientReady")
            {
                _leceReady.AddOrUpdate(player, new object());
                await PushState(player);
                if (InClearedStrand(player)) _ = SendStrandCleared(player, 300);
                else if (InEndlessZone(player) && EndlessOf(player) is { Cleared: true, Over: false } run && run.Instance == player.InstanceNumber)
                    await Lece(player, "StrandCleared", $"{{\"depth\":{run.P.Depth},\"home\":true}}");
                OpenOffer? open;
                lock (_offers) _offers.TryGetValue(CharacterKey(player), out open);
                if (open is { Open: true, Card: true } && CanPickHere(player) && PickWaiting(player) > 0)
                    await Lece(player, "PickOffer", CardOfferJson(player, open));
                return true;
            }
            if (!_leceReady.TryGetValue(player, out _) || player.PlayerLife == 0 || player.PendingTransfer is not null || player.BuildImport.HasPending) return true;
            lock (_prestigeSaves) if (_prestigeSaves.GetValueOrDefault(CharacterKey(player)) is { Pending.Length: > 0 }) return true;
            if (type is not ("PortalNextRequest" or "PortalHomeRequest" or "PickRequest" or "PickOpenRequest" or "MonasteryRequest")
                && (!Game.OwnHideout(player) || InEndless(player))) return true;
            // Finish each request on the player's packet queue before accepting another spend or pick.
            switch (type)
            {
                case "RerollRequest": await Reroll(player); break;
                case "PortalNextRequest": if (InEndless(player)) await EndlessNext(player); else await PortalNext(player); break;
                case "EndlessStartRequest": await EndlessStart(player); break;
                case "EndlessClaimRequest": await EndlessClaimFromTracker(player, button.Arg); break;
                case "MapPickRequest": await MapPickFromTracker(player, button.Arg); break;
                case "PortalHomeRequest": if (InEndless(player)) await EndlessHome(player); else await PortalHome(player); break;
                case "TreeBuyRequest": await TreeBuy(player, button.Arg, "tracker"); break;
                case "PrestigeRequest": await PrestigeFromTracker(player, button.Arg); break;
                case "ForgeRequest": await ForgeFromTracker(player, button.Arg); break;
                case "PickRequest": await CardFromTracker(player, button); break;
                case "PickOpenRequest": await CardOpenFromTracker(player); break;
                case "MonasteryRequest": await MonasteryFromTracker(player); break;   // the HUD square checks hideout / Monastery itself
            }
            return true;
        });
    }
}
