using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.Overlay;

/// <summary>
/// Server-side companion for the LECE <c>overlay</c> mod. Streams throttled authoritative sync ticks,
/// serves command metadata + captured command replies, compresses server walkable minimap grids,
/// executes permission-gated world/character actions, and tracks lightweight atomic S→C opcode counts.
/// </summary>
public sealed class OverlayMod : IMod, IDisposable
{
    sealed class OverlaySettings
    {
        public bool AllowGmActions { get; set; } = true;
        public bool AllowWorldTravel { get; set; } = true;
        public bool AllowCharacterEdits { get; set; } = true;
        public bool AllowMinimapTeleport { get; set; } = true;
        public bool AllowPacketCounters { get; set; } = true;
        public int SyncIntervalMs { get; set; } = 200;
        public string AllowedAccounts { get; set; } = "";
    }

    const string ChatUsage = "/overlay (show area/position summary and LECE overlay bridge status)";
    const int MaxMinimapGridDim = 2048;
    const int MaxChunkJsonBytes = 48_000;
    const int MaxMinimapCacheEntries = 16;

    sealed class PlayerState
    {
        public readonly SemaphoreSlim CommandGate = new(1, 1);
        public long LastMinimapMs;
        public ushort LastMinimapHash;
        public uint LastMinimapSeed;
        public long LastSaveMs;
    }

    readonly record struct MinimapCacheKey(ushort Hash, uint Seed, int GridW, int GridH);

    readonly NativeBridgeProtocol _bridge = new();
    readonly List<IDisposable> _subscriptions = [];
    readonly ConditionalWeakTable<Player, PlayerState> _players = new();
    readonly object _minimapCacheGate = new();
    readonly Dictionary<MinimapCacheKey, string> _minimapCache = [];
    readonly Queue<MinimapCacheKey> _minimapCacheOrder = new();
    readonly long[] _outgoingCounts = new long[65_536];
    long _totalOutgoing;
    long _rateSampleTick = Stopwatch.GetTimestamp();
    long _rateSampleTotal;
    float _outgoingRate;
    long _countsCacheTick;
    int _cachedLiveInstances;
    int _cachedOnlinePlayers;
    int _serverGeneration;

    OverlaySettings _settings = new();
    HashSet<string>? _allowedAccounts;
    bool _outgoingHooked;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _settings = mod.Settings<OverlaySettings>();
        _settings.SyncIntervalMs = Math.Clamp(_settings.SyncIntervalMs, 50, 5000);
        _allowedAccounts = ParseAllowedAccounts(_settings.AllowedAccounts);
        _serverGeneration = Random.Shared.Next(1, int.MaxValue);
        _bridge.SetLogger(msg => mod.Log(msg));

        if (_settings.AllowPacketCounters)
        {
            Program.Outgoing += OnOutgoingPacket;
            _outgoingHooked = true;
        }

        _subscriptions.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(id,
            (player, msg) => _bridge.TryHandleRulesetActionAsync(player, msg, OnOverlayMessageAsync, SendHelloBundleAsync)));

        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.Remove(player);
            _players.Remove(player);
            return Task.CompletedTask;
        }));

        _subscriptions.Add(GameEvents.AreaTick.Add(id, CreateAreaTicker));

        _subscriptions.Add(GameEvents.Command(id, "overlay", ChatUsage, async (player, _) =>
        {
            var (x, y) = player.Walk.Position(player.Clock.Elapsed.TotalSeconds);
            bool ready = _bridge.IsPluginReady(player);
            int areas = AreaFrames.LiveAreas().Length;
            await player.Commands!.Reply(
                $"Overlay: area={player.Layout.Id} (0x{player.Layout.Hash:x4}, seed {player.Seed}) pos=({x}, {y}) grid={player.Layout.GridW}x{player.Layout.GridH} " +
                $"instances={areas} bridge={(ready ? "connected (press Insert)" : "not connected (chat fallback)")}.");
        }));

        mod.Log($"Loaded (sync={_settings.SyncIntervalMs}ms, packets={_settings.AllowPacketCounters}, gm={_settings.AllowGmActions}).");
    }

    public void Dispose()
    {
        if (_outgoingHooked)
        {
            Program.Outgoing -= OnOutgoingPacket;
            _outgoingHooked = false;
        }
        foreach (IDisposable sub in _subscriptions) sub.Dispose();
        _subscriptions.Clear();
        _bridge.Clear();
        _bridge.SetLogger(null);
        _players.Clear();
        lock (_minimapCacheGate)
        {
            _minimapCache.Clear();
            _minimapCacheOrder.Clear();
        }
    }

    (int LiveInstances, int OnlinePlayers) GetCachedPopulationCounts()
    {
        long now = Stopwatch.GetTimestamp();
        long prev = Interlocked.Read(ref _countsCacheTick);
        if (prev == 0 || (now - prev) >= Stopwatch.Frequency)
        {
            if (Interlocked.CompareExchange(ref _countsCacheTick, now, prev) == prev)
            {
                int live = AreaFrames.LiveAreas().Length;
                int online = Program.InGame.Count;
                Volatile.Write(ref _cachedLiveInstances, live);
                Volatile.Write(ref _cachedOnlinePlayers, online);
                return (live, online);
            }
            if (prev == 0)
                return (AreaFrames.LiveAreas().Length, Program.InGame.Count);
        }
        return (Volatile.Read(ref _cachedLiveInstances), Volatile.Read(ref _cachedOnlinePlayers));
    }

    void OnOutgoingPacket(Player player, byte[] bytes)
    {
        // Zero-allocation fast path; skip completely when no overlay client has completed handshake.
        if (_bridge.ReadyClientCount <= 0 || bytes.Length < 2) return;
        ushort opcode = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        Interlocked.Increment(ref _outgoingCounts[opcode]);
        Interlocked.Increment(ref _totalOutgoing);
    }

    float SampleOutgoingRate()
    {
        long now = Stopwatch.GetTimestamp();
        long prev = Interlocked.Read(ref _rateSampleTick);
        double elapsed = (now - prev) / (double)Stopwatch.Frequency;
        if (elapsed >= 0.5 && Interlocked.CompareExchange(ref _rateSampleTick, now, prev) == prev)
        {
            long total = Interlocked.Read(ref _totalOutgoing);
            long prevTotal = Interlocked.Exchange(ref _rateSampleTotal, total);
            float rate = (float)Math.Max(0.0, (total - prevTotal) / elapsed);
            Volatile.Write(ref _outgoingRate, rate);
            return rate;
        }
        return Volatile.Read(ref _outgoingRate);
    }

    Func<Player, double, Task> CreateAreaTicker(Player owner)
    {
        double lastSent = double.NegativeInfinity;
        double lastTickAt = double.NegativeInfinity;
        float smoothedTickMs = 0f;
        return (player, now) =>
        {
            if (double.IsFinite(lastTickAt))
            {
                float dtMs = (float)Math.Clamp((now - lastTickAt) * 1000.0, 0.0, 5000.0);
                smoothedTickMs = smoothedTickMs <= 0f ? dtMs : (smoothedTickMs * 0.8f) + (dtMs * 0.2f);
            }
            lastTickAt = now;

            if (!_bridge.IsPluginReady(player) || player.Closed || player.LeavingArea)
                return Task.CompletedTask;

            double intervalSec = _settings.SyncIntervalMs / 1000.0;
            if (now - lastSent < intervalSec)
                return Task.CompletedTask;

            lastSent = now;
            return SendSyncTickAsync(player, now, smoothedTickMs);
        };
    }

    static HashSet<string>? ParseAllowedAccounts(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set.Count > 0 ? set : null;
    }

    bool IsAccountAllowed(Player player) =>
        _allowedAccounts is null || (!string.IsNullOrEmpty(player.Character.Account) && _allowedAccounts.Contains(player.Character.Account));

    async Task SendHelloBundleAsync(Player player)
    {
        await SendHelloAckAsync(player).ConfigureAwait(false);
        await SendCommandListAsync(player).ConfigureAwait(false);
        await SendSyncTickAsync(player, player.Clock.Elapsed.TotalSeconds, 0f).ConfigureAwait(false);
    }

    async Task<bool> OnOverlayMessageAsync(Player player, string messageType, string payloadJson)
    {
        JsonDocument? doc = null;
        try
        {
            doc = string.IsNullOrWhiteSpace(payloadJson) ? JsonDocument.Parse("{}") : JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return true;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            switch (messageType)
            {
                case OverlayProtocol.HelloReqType:
                    await SendHelloBundleAsync(player).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.CmdReqType:
                    await HandleCommandReqAsync(player, root).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.SyncReqType:
                    await SendSyncTickAsync(player, player.Clock.Elapsed.TotalSeconds, 0f).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.MinimapReqType:
                    await HandleMinimapReqAsync(player, root).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.WorldReqType:
                    await HandleWorldReqAsync(player, root).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.WorldActionType:
                    await HandleWorldActionAsync(player, root).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.CharActionType:
                    await HandleCharActionAsync(player, root).ConfigureAwait(false);
                    return true;

                case OverlayProtocol.PacketReqType:
                    await HandlePacketReqAsync(player, root).ConfigureAwait(false);
                    return true;

                default:
                    return false;
            }
        }
    }

    Task SendHelloAckAsync(Player player)
    {
        int totalAreas = AreaTransitionCatalog.Areas.Count();
        bool allowed = IsAccountAllowed(player);
        string account = player.Character.Account ?? "";
        return _bridge.SendJsonAsync(player, OverlayProtocol.HelloAckType, w =>
        {
            w.WriteStartObject();
            w.WriteString("serverVersion", ServerBuild.Current.Label);
            w.WriteString("serverBuild", ServerBuild.Current.Details);
            w.WriteBoolean("allowGmActions", _settings.AllowGmActions && allowed);
            w.WriteBoolean("allowWorldTravel", _settings.AllowWorldTravel && allowed);
            w.WriteBoolean("allowCharacterEdits", _settings.AllowCharacterEdits && allowed);
            w.WriteBoolean("allowMinimapTeleport", _settings.AllowMinimapTeleport && allowed);
            w.WriteBoolean("allowPacketCounters", _settings.AllowPacketCounters && allowed);
            w.WriteNumber("syncIntervalMs", _settings.SyncIntervalMs);
            w.WriteBoolean("accountAllowed", allowed);
            w.WriteString("accountName", account);
            w.WriteNumber("totalAreas", totalAreas);
            w.WriteEndObject();
        });
    }

    async Task SendCommandListAsync(Player player)
    {
        var all = Program.CommandUsages()
            .OrderBy(static c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Batch by exact UTF-8 JSON byte budget so chunks stay below the 65,500-byte envelope cap.
        var chunks = new List<List<(string Name, string Usage, IReadOnlyList<string> Arguments)>>();
        var current = new List<(string Name, string Usage, IReadOnlyList<string> Arguments)>(64);
        int currentBytes = 64;
        var scratch = new ArrayBufferWriter<byte>(256);

        int maxEntryBytes = MaxChunkJsonBytes - 64;
        static int MeasureEntry(ArrayBufferWriter<byte> buf, string name, string usage, IReadOnlyList<string> args)
        {
            buf.Clear();
            using (var w = new Utf8JsonWriter(buf))
            {
                w.WriteStartObject();
                w.WriteString("name", name);
                w.WriteString("usage", usage);
                w.WriteStartArray("arguments");
                foreach (string a in args) w.WriteStringValue(a);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return buf.WrittenCount + 1;
        }

        foreach (var entry in all)
        {
            string name = entry.Name;
            string usage = entry.Usage;
            IReadOnlyList<string> args = entry.Arguments;
            int entryBytes = MeasureEntry(scratch, name, usage, args);
            if (entryBytes > maxEntryBytes)
            {
                args = [];
                name = TruncateSafe(name, 256);
                int maxUsage = Math.Min(usage.Length, 4096);
                usage = TruncateSafe(usage, maxUsage);
                entryBytes = MeasureEntry(scratch, name, usage, args);
                while (entryBytes > maxEntryBytes && maxUsage > 0)
                {
                    maxUsage /= 2;
                    usage = TruncateSafe(usage, maxUsage);
                    entryBytes = MeasureEntry(scratch, name, usage, args);
                }
            }
            if (current.Count > 0 && currentBytes + entryBytes > MaxChunkJsonBytes)
            {
                chunks.Add(current);
                current = new List<(string Name, string Usage, IReadOnlyList<string> Arguments)>(64);
                currentBytes = 64;
            }
            current.Add((name, usage, args));
            currentBytes += entryBytes;
        }
        chunks.Add(current);

        int chunkCount = chunks.Count;
        for (int ci = 0; ci < chunkCount; ci++)
        {
            var batch = chunks[ci];
            int idx = ci;
            await _bridge.SendJsonAsync(player, OverlayProtocol.CmdListType, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("chunkIndex", idx);
                w.WriteNumber("chunkCount", chunkCount);
                w.WriteStartArray("commands");
                foreach (var (name, usage, args) in batch)
                {
                    w.WriteStartObject();
                    w.WriteString("name", name);
                    w.WriteString("usage", usage);
                    w.WriteStartArray("arguments");
                    foreach (string a in args) w.WriteStringValue(a);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }).ConfigureAwait(false);
        }
    }

    async Task HandleCommandReqAsync(Player player, JsonElement root)
    {
        int reqId = NativeBridgeProtocol.GetInt(root, "requestId");
        string raw = NativeBridgeProtocol.GetString(root, "commandLine").Trim();
        if (string.IsNullOrEmpty(raw))
        {
            await SendCmdRespAsync(player, reqId, raw, false, 0, ["Empty command."]).ConfigureAwait(false);
            return;
        }

        if (!_settings.AllowGmActions || !IsAccountAllowed(player))
        {
            await SendCmdRespAsync(player, reqId, raw, false, 0, ["Blocked by overlay settings.json (allowGmActions / allowedAccounts)."]).ConfigureAwait(false);
            return;
        }

        string line = raw.StartsWith('/') ? raw : "/" + raw;
        var scratch = new ArrayBufferWriter<byte>(256);
        static int MeasureJsonString(ArrayBufferWriter<byte> buf, string s)
        {
            buf.Clear();
            using (var w = new Utf8JsonWriter(buf))
                w.WriteStringValue(s);
            return buf.WrittenCount + 1;
        }

        string respLine = MeasureJsonString(scratch, line) > 4096 ? TruncateSafe(line, 512) : line;
        var captured = new List<string>(8);
        int capturedBytes = 96 + MeasureJsonString(scratch, respLine);
        bool truncated = false;
        void AddCapturedLine(string s)
        {
            if (truncated) return;
            // Measure exact escaped UTF-8 JSON bytes so escape-heavy lines never blow the 65,500 B envelope.
            int exact = MeasureJsonString(scratch, s);
            if (captured.Count >= 120 || capturedBytes + exact > MaxChunkJsonBytes)
            {
                truncated = true;
                captured.Add("... (truncated)");
                return;
            }
            captured.Add(s);
            capturedBytes += exact;
        }

        var sw = Stopwatch.StartNew();
        bool ok = false;

        try
        {
            // Handle /commands directly so output stays in the overlay Results drawer instead of chat.
            string[] parts = line[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && (parts[0].Equals("commands", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("com", StringComparison.OrdinalIgnoreCase)))
            {
                string filter = parts.Length > 1 ? parts[1] : "";
                var matched = Program.CommandUsages()
                    .Where(c => filter.Length == 0 || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || c.Usage.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(static c => c.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(100);
                foreach (var c in matched) AddCapturedLine(c.Usage);
                ok = true;
            }
            else
            {
                ok = await RunCapturedAsync(player, line, AddCapturedLine).ConfigureAwait(false);
                if (!ok && captured.Count == 0 && parts.Length > 0)
                    AddCapturedLine($"Unknown command /{parts[0]}. Use Help tab or /commands.");
                else if (captured.Count == 0 && ok)
                    AddCapturedLine("(command executed with no text output)");
            }
        }
        catch (Exception ex)
        {
            ok = false;
            AddCapturedLine($"Error: {ex.Message}");
        }

        sw.Stop();
        await SendCmdRespAsync(player, reqId, respLine, ok, Math.Round(sw.Elapsed.TotalMilliseconds, 2), captured).ConfigureAwait(false);
    }

    async Task<bool> RunCapturedAsync(Player player, string line, Action<string> append)
    {
        PlayerState state = _players.GetOrCreateValue(player);
        await state.CommandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Leaving or unloading removes the state. Do not run requests queued behind a departing player.
            if (!_players.TryGetValue(player, out var current) || current != state)
                return false;

            ChatCommands commands = Program.Commands(player);
            // Handlers read player.Commands.Reply, but only replies in this async flow belong to this request.
            var inCommand = new AsyncLocal<bool>();
            var gate = new object();
            bool active = true;
            ChatCommands? previous = null;
            var capture = new ChatCommands
            {
                Send = commands.Send,
                Reply = text =>
                {
                    lock (gate)
                    {
                        if (active && inCommand.Value)
                        {
                            if (!string.IsNullOrEmpty(text))
                                foreach (string part in text.Split('\n')) append(part.TrimEnd('\r'));
                            return Task.CompletedTask;
                        }
                    }
                    return (previous ?? commands).Reply(text);
                },
            };

            previous = Interlocked.Exchange(ref player.Commands, capture);
            try
            {
                inCommand.Value = true;
                return await commands.RunAsync(line).ConfigureAwait(false);
            }
            finally
            {
                lock (gate) active = false;
                inCommand.Value = false;
                // ForgetCommands can replace our table with Emptied() during a reload. It copies Reply,
                // so detach that copy too, without reattaching unloaded handlers or replacing fresh chat.
                ChatCommands? installed = Interlocked.CompareExchange(ref player.Commands, previous, capture);
                if (installed != capture && installed?.Reply == capture.Reply)
                    Interlocked.CompareExchange(ref player.Commands, commands.Emptied(), installed);
            }
        }
        finally
        {
            state.CommandGate.Release();
        }
    }

    static string TruncateSafe(string s, int maxChars)
    {
        if (s.Length <= maxChars) return s;
        if (maxChars <= 0) return "...";
        int end = maxChars;
        if (end < s.Length && char.IsHighSurrogate(s[end - 1])) end--;
        return end > 0 ? string.Concat(s.AsSpan(0, end), "...") : "...";
    }

    Task SendCmdRespAsync(Player player, int reqId, string line, bool ok, double elapsedMs, IReadOnlyList<string> lines) =>
        _bridge.SendJsonAsync(player, OverlayProtocol.CmdRespType, w =>
        {
            w.WriteStartObject();
            w.WriteNumber("requestId", reqId);
            w.WriteString("commandLine", line);
            w.WriteBoolean("ok", ok);
            w.WriteNumber("elapsedMs", elapsedMs);
            w.WriteStartArray("lines");
            foreach (string l in lines) w.WriteStringValue(l);
            w.WriteEndArray();
            w.WriteEndObject();
        });

    Task SendSyncTickAsync(Player player, double nowSeconds, float tickMs)
    {
        AreaLayout layout = player.Layout;
        var (gx, gy) = player.Walk.Position(nowSeconds);
        IPlayerWorld world = Program.WorldOf(player);
        var pools = player.Pools;
        string areaName = AreaTransitionCatalog.NameOf(layout.Hash) ?? layout.Id;
        var (liveInstances, onlinePlayers) = GetCachedPopulationCounts();
        float rate = _settings.AllowPacketCounters && IsAccountAllowed(player) ? SampleOutgoingRate() : 0f;
        long serverMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int gen = _serverGeneration;

        return _bridge.SendJsonAsync(player, OverlayProtocol.SyncTickType, w =>
        {
            w.WriteStartObject();
            w.WriteNumber("serverTimeMs", serverMs);
            w.WriteString("areaId", layout.Id);
            w.WriteString("areaName", areaName);
            w.WriteNumber("areaHash", layout.Hash);
            w.WriteNumber("areaSeed", player.Seed);
            w.WriteNumber("gridX", gx);
            w.WriteNumber("gridY", gy);
            w.WriteNumber("gridW", layout.GridW);
            w.WriteNumber("gridH", layout.GridH);
            w.WriteBoolean("hasWalkable", layout.Walkable is not null);
            w.WriteBoolean("serverGenerated", layout.ServerGenerated);
            w.WriteNumber("tickMs", MathF.Round(tickMs, 2));
            w.WriteNumber("life", player.PlayerLife);
            w.WriteNumber("maxLife", pools.Life);
            w.WriteNumber("mana", player.PlayerMana);
            w.WriteNumber("maxMana", pools.Mana);
            w.WriteString("characterName", Program.CharacterName(player));
            w.WriteString("league", player.Character.League ?? "Standard");
            w.WriteNumber("level", pools.Level);
            w.WriteNumber("experience", player.Character.Experience);
            w.WriteNumber("gold", world.Gold);
            w.WriteNumber("passiveCount", player.Character.Passives.Count);
            w.WriteNumber("refundPoints", world.RefundPoints);
            w.WriteNumber("waypointCount", player.Character.Waypoints.Count);
            w.WriteNumber("questFlagCount", player.Character.QuestFlags.Count);
            w.WriteNumber("liveInstanceCount", liveInstances);
            w.WriteNumber("onlinePlayerCount", onlinePlayers);
            w.WriteNumber("outgoingPacketsPerSec", MathF.Round(rate, 1));
            w.WriteNumber("serverGeneration", gen);
            w.WriteString("observedMode", player.Connection.LockstepConfirmed ? "lockstep"
                : player.Connection.LockstepClient ? "unconfirmed" : "predictive");
            w.WriteEndObject();
        });
    }

    async Task HandleMinimapReqAsync(Player player, JsonElement root)
    {
        _ = root;
        AreaLayout layout = player.Layout;
        long nowMs = Environment.TickCount64;
        PlayerState cd = _players.GetOrCreateValue(player);
        if (cd.LastMinimapHash == layout.Hash && cd.LastMinimapSeed == player.Seed && nowMs - cd.LastMinimapMs < 1000)
            return;
        cd.LastMinimapMs = nowMs;
        cd.LastMinimapHash = layout.Hash;
        cd.LastMinimapSeed = player.Seed;

        int gw = Math.Clamp(layout.GridW, 0, MaxMinimapGridDim);
        int gh = Math.Clamp(layout.GridH, 0, MaxMinimapGridDim);
        var markers = CollectMarkers(layout);

        string encoded = string.Empty;
        bool hasWalk = layout.Walkable is not null && gw > 0 && gh > 0;
        if (hasWalk)
        {
            var cacheKey = new MinimapCacheKey(layout.Hash, player.Seed, gw, gh);
            string? cached;
            lock (_minimapCacheGate)
                _minimapCache.TryGetValue(cacheKey, out cached);

            if (cached is not null)
            {
                encoded = cached;
            }
            else
            {
                int byteCount = (gw * gh + 7) / 8;
                byte[] bits = new byte[byteCount];
                Func<int, int, bool> walkable = layout.Walkable!;
                int bitIdx = 0;
                for (int y = 0; y < gh; y++)
                {
                    for (int x = 0; x < gw; x++)
                    {
                        if (walkable(x, y))
                            bits[bitIdx >> 3] |= (byte)(1 << (bitIdx & 7));
                        bitIdx++;
                    }
                }

                using var ms = new MemoryStream(Math.Min(byteCount, 8192));
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                    ds.Write(bits, 0, bits.Length);
                encoded = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);

                lock (_minimapCacheGate)
                {
                    if (!_minimapCache.ContainsKey(cacheKey))
                    {
                        if (_minimapCacheOrder.Count >= MaxMinimapCacheEntries)
                            _minimapCache.Remove(_minimapCacheOrder.Dequeue());
                        _minimapCache[cacheKey] = encoded;
                        _minimapCacheOrder.Enqueue(cacheKey);
                    }
                }
            }
        }

        int chunkSize = OverlayProtocol.MinimapChunkChars;
        int chunkCount = Math.Max(1, (encoded.Length + chunkSize - 1) / chunkSize);
        for (int ci = 0; ci < chunkCount; ci++)
        {
            int start = ci * chunkSize;
            int len = Math.Min(chunkSize, Math.Max(0, encoded.Length - start));
            string slice = len > 0 ? encoded.Substring(start, len) : string.Empty;
            int idx = ci;
            await _bridge.SendJsonAsync(player, OverlayProtocol.MinimapChunkType, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("areaHash", layout.Hash);
                w.WriteString("areaId", layout.Id);
                w.WriteNumber("areaSeed", player.Seed);
                w.WriteNumber("gridW", gw);
                w.WriteNumber("gridH", gh);
                w.WriteNumber("spawnX", layout.SpawnX);
                w.WriteNumber("spawnY", layout.SpawnY);
                w.WriteBoolean("hasWalkable", hasWalk);
                w.WriteBoolean("serverGenerated", layout.ServerGenerated);
                w.WriteNumber("chunkIndex", idx);
                w.WriteNumber("chunkCount", chunkCount);
                w.WriteString("dataBase64", slice);
                w.WriteStartArray("markers");
                if (idx == 0)
                {
                    foreach (var m in markers)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("x", m.X);
                        w.WriteNumber("y", m.Y);
                        w.WriteString("kind", m.Kind);
                        w.WriteString("label", m.Label);
                        w.WriteNumber("destHash", m.DestHash);
                        w.WriteEndObject();
                    }
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }).ConfigureAwait(false);
        }
    }

    static List<OverlayMinimapMarker> CollectMarkers(AreaLayout layout)
    {
        var list = new List<OverlayMinimapMarker>(layout.AreaTransitions.Length + 2)
        {
            new(layout.SpawnX, layout.SpawnY, "spawn", "Spawn"),
        };
        if (layout.Waypoint is { } wp)
            list.Add(new(wp.GridX, wp.GridY, "waypoint", "Waypoint"));
        foreach (var (_, t) in layout.AreaTransitions)
        {
            string label = AreaTransitionCatalog.NameOf(t.DestinationHash16)
                ?? AreaTransitionCatalog.IdOf(t.DestinationHash16)
                ?? $"0x{t.DestinationHash16:x4}";
            list.Add(new(t.GridX, t.GridY, "transition", label, t.DestinationHash16));
        }
        return list;
    }

    Task HandleWorldReqAsync(Player player, JsonElement root)
    {
        string filter = NativeBridgeProtocol.GetString(root, "filter").Trim();
        int maxAreas = Math.Clamp(NativeBridgeProtocol.GetInt(root, "maxAreas", 120), 10, 250);
        bool canSeeAllInstances = IsAccountAllowed(player);
        var live = canSeeAllInstances ? AreaFrames.LiveAreas() : [];
        var transitions = CollectMarkers(player.Layout);

        int total = 0;
        var matched = new List<OverlayAreaSummary>(maxAreas);
        foreach (var (id, name) in AreaTransitionCatalog.Areas)
        {
            total++;
            if (matched.Count >= maxAreas) continue;
            string display = string.IsNullOrEmpty(name) ? id : name;
            if (filter.Length == 0
                || id.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || display.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                matched.Add(new(id, display));
            }
        }

        return _bridge.SendJsonAsync(player, OverlayProtocol.WorldRespType, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("instances");
            if (canSeeAllInstances)
            {
                foreach (var (_, view) in live.Take(64))
                {
                    AreaLayout l = view.Layout;
                    w.WriteStartObject();
                    w.WriteString("areaId", l.Id);
                    w.WriteString("areaName", AreaTransitionCatalog.NameOf(l.Hash) ?? l.Id);
                    w.WriteNumber("hash", l.Hash);
                    w.WriteNumber("seed", view.Seed);
                    w.WriteNumber("gridW", l.GridW);
                    w.WriteNumber("gridH", l.GridH);
                    w.WriteString("viewPlayer", Program.CharacterName(view));
                    w.WriteEndObject();
                }
            }
            else
            {
                AreaLayout l = player.Layout;
                w.WriteStartObject();
                w.WriteString("areaId", l.Id);
                w.WriteString("areaName", AreaTransitionCatalog.NameOf(l.Hash) ?? l.Id);
                w.WriteNumber("hash", l.Hash);
                w.WriteNumber("seed", player.Seed);
                w.WriteNumber("gridW", l.GridW);
                w.WriteNumber("gridH", l.GridH);
                w.WriteString("viewPlayer", Program.CharacterName(player));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("transitions");
            foreach (var m in transitions)
            {
                w.WriteStartObject();
                w.WriteNumber("x", m.X);
                w.WriteNumber("y", m.Y);
                w.WriteString("kind", m.Kind);
                w.WriteString("label", m.Label);
                w.WriteNumber("destHash", m.DestHash);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("areas");
            foreach (var a in matched)
            {
                w.WriteStartObject();
                w.WriteString("id", a.Id);
                w.WriteString("name", a.Name);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("totalAreas", total);
            w.WriteEndObject();
        });
    }

    async Task HandleWorldActionAsync(Player player, JsonElement root)
    {
        int reqId = NativeBridgeProtocol.GetInt(root, "requestId");
        string action = NativeBridgeProtocol.GetString(root, "action").Trim().ToLowerInvariant();
        int x = NativeBridgeProtocol.GetInt(root, "x");
        int y = NativeBridgeProtocol.GetInt(root, "y");
        string target = NativeBridgeProtocol.GetString(root, "target").Trim();
        bool flagValue = NativeBridgeProtocol.GetBool(root, "flagValue", true);

        if (!IsAccountAllowed(player))
        {
            await SendAckAsync(player, reqId, action, false, "Account not in overlay allowedAccounts.").ConfigureAwait(false);
            return;
        }

        try
        {
            switch (action)
            {
                case "tp":
                {
                    if (!_settings.AllowMinimapTeleport)
                    {
                        await SendAckAsync(player, reqId, action, false, "Minimap teleport disabled in settings.json.").ConfigureAwait(false);
                        return;
                    }
                    if (player.PlayerLife == 0)
                    {
                        await SendAckAsync(player, reqId, action, false, "Cannot teleport while dead.").ConfigureAwait(false);
                        return;
                    }
                    int tx = Math.Clamp(x, 0, Math.Max(0, player.Layout.GridW - 1));
                    int ty = Math.Clamp(y, 0, Math.Max(0, player.Layout.GridH - 1));
                    if (player.Layout.Walkable is { } walk && !walk(tx, ty))
                    {
                        var near = player.Layout.Near((tx, ty));
                        tx = near.X;
                        ty = near.Y;
                    }
                    using (Game.ProjectileMutation(player))
                    {
                        Interlocked.Increment(ref player.ActionCount);
                        player.Walk.Teleport(tx, ty, Game.ProjectileWorldTime(player));
                    }
                    await Game.SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, tx, ty),
                        $"0x01b7 overlay tp to ({tx}, {ty})").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, $"Teleported to ({tx}, {ty}).").ConfigureAwait(false);
                    return;
                }

                case "travel":
                {
                    if (!_settings.AllowWorldTravel)
                    {
                        await SendAckAsync(player, reqId, action, false, "World travel disabled in settings.json.").ConfigureAwait(false);
                        return;
                    }
                    if (string.IsNullOrEmpty(target))
                    {
                        await SendAckAsync(player, reqId, action, false, "Missing target area id.").ConfigureAwait(false);
                        return;
                    }
                    bool moved = await Program.WorldOf(player).TravelTo(target, "overlay travel").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, moved, moved ? $"Traveling to {target}." : $"Cannot travel to '{target}'.").ConfigureAwait(false);
                    return;
                }

                case "unlock_waypoint":
                {
                    if (!_settings.AllowWorldTravel)
                    {
                        await SendAckAsync(player, reqId, action, false, "World actions disabled in settings.json.").ConfigureAwait(false);
                        return;
                    }
                    string areaId = string.IsNullOrEmpty(target) ? player.Layout.Id : target;
                    int added = await Program.WorldOf(player).GrantWaypointsAsync([areaId], "overlay").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, added > 0 ? $"Unlocked waypoint for {areaId}." : $"Waypoint {areaId} already active or unavailable.").ConfigureAwait(false);
                    return;
                }

                case "unlock_all_waypoints":
                {
                    if (!_settings.AllowWorldTravel)
                    {
                        await SendAckAsync(player, reqId, action, false, "World actions disabled in settings.json.").ConfigureAwait(false);
                        return;
                    }
                    int added = await Program.WorldOf(player).GrantWaypointsAsync(AreaTransitionCatalog.Areas.Select(static a => a.Id), "overlay").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, $"Unlocked {added} new waypoint(s).").ConfigureAwait(false);
                    return;
                }

                case "set_quest_flag":
                {
                    if (!_settings.AllowWorldTravel)
                    {
                        await SendAckAsync(player, reqId, action, false, "Quest actions disabled in settings.json.").ConfigureAwait(false);
                        return;
                    }
                    if (string.IsNullOrEmpty(target) || target.Length > 128 || target.Any(char.IsControl))
                    {
                        await SendAckAsync(player, reqId, action, false, "Quest flag name must be 1..128 printable characters.").ConfigureAwait(false);
                        return;
                    }
                    await Program.WorldOf(player).SetQuestFlagsAsync([target], flagValue).ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, $"Quest flag '{target}' = {(flagValue ? "ON" : "OFF")}.").ConfigureAwait(false);
                    return;
                }

                case "save_now":
                {
                    if (!_settings.AllowGmActions)
                    {
                        await SendAckAsync(player, reqId, action, false, "Save now disabled in settings.json (allowGmActions).").ConfigureAwait(false);
                        return;
                    }
                    long nowMs = Environment.TickCount64;
                    PlayerState cd = _players.GetOrCreateValue(player);
                    if (nowMs - cd.LastSaveMs < 1000)
                    {
                        await SendAckAsync(player, reqId, action, false, "Save now cooldown active (1 s).").ConfigureAwait(false);
                        return;
                    }
                    cd.LastSaveMs = nowMs;
                    Program.SaveUnsavedProgressNow("overlay Save now");
                    await SendAckAsync(player, reqId, action, true, "Saved unsaved progress.").ConfigureAwait(false);
                    return;
                }

                default:
                    await SendAckAsync(player, reqId, action, false, $"Unknown world action '{action}'.").ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex)
        {
            await SendAckAsync(player, reqId, action, false, ex.Message).ConfigureAwait(false);
        }
    }

    async Task HandleCharActionAsync(Player player, JsonElement root)
    {
        int reqId = NativeBridgeProtocol.GetInt(root, "requestId");
        string action = NativeBridgeProtocol.GetString(root, "action").Trim().ToLowerInvariant();
        long value = NativeBridgeProtocol.GetLong(root, "value");

        if (!_settings.AllowCharacterEdits || !IsAccountAllowed(player))
        {
            await SendAckAsync(player, reqId, action, false, "Character edits disabled in settings.json.").ConfigureAwait(false);
            return;
        }

        IPlayerWorld world = Program.WorldOf(player);
        try
        {
            switch (action)
            {
                case "set_level":
                {
                    int lvl = (int)Math.Clamp(value, 1, 100);
                    bool ok = await world.SetLevelAsync(lvl, "overlay").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, ok, ok ? $"Level set to {lvl}." : "SetLevelAsync refused.").ConfigureAwait(false);
                    break;
                }
                case "add_gold":
                {
                    long clampedDelta = Math.Clamp(value, -(long)uint.MaxValue, uint.MaxValue);
                    uint total = await world.AddGoldAsync(clampedDelta, "overlay").ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, $"Gold updated ({clampedDelta:+#;-#;0}) -> {total:N0}.").ConfigureAwait(false);
                    break;
                }
                case "set_refunds":
                {
                    ushort pts = (ushort)Math.Clamp(value, 0, 200);
                    ushort now = await world.SetRefundPointsAsync(pts).ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, $"Refund points set to {now}.").ConfigureAwait(false);
                    break;
                }
                case "refresh_stats":
                {
                    await world.RefreshStats().ConfigureAwait(false);
                    await SendAckAsync(player, reqId, action, true, "Stats rebuilt and synced.").ConfigureAwait(false);
                    break;
                }
                default:
                    await SendAckAsync(player, reqId, action, false, $"Unknown character action '{action}'.").ConfigureAwait(false);
                    return;
            }
            await SendSyncTickAsync(player, player.Clock.Elapsed.TotalSeconds, 0f).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await SendAckAsync(player, reqId, action, false, ex.Message).ConfigureAwait(false);
        }
    }

    Task HandlePacketReqAsync(Player player, JsonElement root)
    {
        bool allowed = IsAccountAllowed(player);
        bool packetsAllowed = _settings.AllowPacketCounters && allowed;
        bool reset = NativeBridgeProtocol.GetBool(root, "reset");
        int limit = Math.Clamp(NativeBridgeProtocol.GetInt(root, "limit", 128), 8, 256);
        if (reset && packetsAllowed && _settings.AllowGmActions)
        {
            for (int i = 0; i < _outgoingCounts.Length; i++)
                Interlocked.Exchange(ref _outgoingCounts[i], 0);
            Interlocked.Exchange(ref _totalOutgoing, 0);
            Interlocked.Exchange(ref _rateSampleTotal, 0);
            Volatile.Write(ref _outgoingRate, 0f);
        }

        var top = new List<(ushort Op, long Count)>(128);
        if (packetsAllowed)
        {
            for (int i = 0; i < _outgoingCounts.Length; i++)
            {
                long c = Volatile.Read(ref _outgoingCounts[i]);
                if (c > 0) top.Add(((ushort)i, c));
            }
            top.Sort(static (a, b) => b.Count.CompareTo(a.Count));
            if (top.Count > limit) top.RemoveRange(limit, top.Count - limit);
        }

        long total = packetsAllowed ? Interlocked.Read(ref _totalOutgoing) : 0L;
        float rate = packetsAllowed ? SampleOutgoingRate() : 0f;
        return _bridge.SendJsonAsync(player, OverlayProtocol.PacketRespType, w =>
        {
            w.WriteStartObject();
            w.WriteNumber("totalOutgoing", total);
            w.WriteNumber("packetsPerSec", MathF.Round(rate, 1));
            w.WriteStartArray("outgoing");
            foreach (var (op, c) in top)
            {
                w.WriteStartObject();
                w.WriteNumber("opcode", op);
                w.WriteNumber("count", c);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    Task SendAckAsync(Player player, int reqId, string action, bool ok, string message) =>
        _bridge.SendJsonAsync(player, OverlayProtocol.ActionAckType, w =>
        {
            w.WriteStartObject();
            w.WriteNumber("requestId", reqId);
            w.WriteString("action", action);
            w.WriteBoolean("ok", ok);
            w.WriteString("message", message);
            w.WriteEndObject();
        });
}
