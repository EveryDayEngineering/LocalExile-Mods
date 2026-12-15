using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SiphonOrb;

/// <summary>
/// Zero-dependency, collectible-ALC-safe LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c>/<c>NMCK</c>
/// bridge over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Coordinates with <c>GatewayBridgeBus</c> and
/// <c>ServerBridgeLite</c> via the shared <see cref="AppDomain"/> state dictionary (<c>LocalExile.NativeMods.GatewayBus.v1</c>):
/// dedupes <c>ServerHandshake</c> replies across co-loaded mods, caches and re-hydrates <c>ClientHandshake</c>
/// across <c>/mod_reload siphon-orb</c>, validates envelope protocol versions, and supports bounded <c>NMCK</c> chunking.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44u; // "NMOD"
    public const uint ChunkMagic = 0x4E4D434Bu;    // "NMCK"
    public const ushort ProtocolVersion = 1;
    public const ushort ChunkVersion = 1;
    public const int ChunkHeaderBytes = 22;
    public const int MaxRulesetPayloadBytes = 0xFFFF;
    public const int DefaultChunkPayloadBytes = 60_000;
    public const int DefaultMaxReassembledBytes = 128 * 1024;

    public const string SystemChannel = "__host";
    public const string ModChannel = SiphonProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";

    private const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";
    private const string BusParticipantsKey = "participants";
    private const string BusHandshakesKey = "handshakes";
    private const string BusLiteRepliesKey = "lite_handshake_replies";
    private const int MaxBusEntries = 4096;

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasSiphonPlugin;
        public ChunkReassembler Reassembler { get; } = new(DefaultMaxReassembledBytes);
    }

    private readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    private readonly Func<Player, string, int, Task> _onSelectAffix;
    private readonly Func<Player, string, Task> _onCancelPicker;
    private long _sequence;
    private uint _transferId;

    public NativeBridgeProtocol(
        Func<Player, string, int, Task> onSelectAffix,
        Func<Player, string, Task> onCancelPicker)
    {
        _onSelectAffix = onSelectAffix;
        _onCancelPicker = onCancelPicker;
    }

    public ClientStatus? StatusOf(Player player) => TryGetOrHydrateState(player);

    public bool IsClientReady(Player player) => TryGetOrHydrateState(player) is { HasNativeHost: true };

    public bool IsPluginReady(Player player) => TryGetOrHydrateState(player) is { HasSiphonPlugin: true };

    public void Remove(Player player)
    {
        if (_clients.TryGetValue(player, out ClientStatus? status))
            status.Reassembler.Clear();
        _clients.Remove(player);
        ClearClientFromBus(ResolveConnectionKey(player));
    }

    /// <summary>Clears local per-mod tracking only (preserving AppDomain handshake cache across /mod_reload).</summary>
    public void Clear() => _clients.Clear();

    /// <summary>
    /// Observes incoming <c>C→S 0x02CA</c> packets for ruleset <c>0xA0</c>.
    /// Always returns <c>false</c> for <c>__host/ClientHandshake</c> (and partial <c>NMCK</c> chunks) so
    /// co-loaded mods and any external <c>GatewayBridgeBus</c> also observe them; returns <c>true</c> only
    /// for messages addressed to <see cref="ModChannel"/> (<c>"siphon-orb"</c>).
    /// </summary>
    public async Task<bool> TryHandleRulesetActionAsync(Player player, byte[] message)
    {
        if (player.Closed || player.LeavingArea || InstanceRulesets.ActionLength(message) != message.Length)
            return false;

        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row != HostRulesetId) return false;

        ClientStatus status = _clients.GetOrCreateValue(player);
        ReadOnlyMemory<byte> frameBytes = payload;

        if (IsChunkFrame(frameBytes.Span))
        {
            if (!status.Reassembler.TryFeedChunk(frameBytes, out byte[]? reassembled) || reassembled is null)
                return false;
            frameBytes = reassembled;
        }

        if (!TryDecodeEnvelope(frameBytes.Span, out string channel, out string messageType, out string payloadJson, out long envelopeSeq))
            return false;

        if (string.Equals(channel, SystemChannel, StringComparison.OrdinalIgnoreCase)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            if (TryParseClientHandshake(payloadJson, out bool hasPlugin))
            {
                status.HasNativeHost = true;
                status.HasSiphonPlugin = hasPlugin;

                string connKey = ResolveConnectionKey(player);
                CacheHandshakeOnBus(connKey, frameBytes.ToArray(), isChatFallback: false);

                if (ShouldSendServerHandshakeReply(connKey, envelopeSeq))
                {
                    string handshakeJson = SerializeServerHandshakeJson();
                    await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, handshakeJson,
                        "0x02c9 LECE ServerHandshake (0xA0)").ConfigureAwait(false);
                }
            }

            // Always return false on __host/ClientHandshake so co-loaded mods and GatewayBridgeBus also receive it.
            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        // Only a valid host handshake establishes readiness. An arbitrary
        // channel message must never enable custom drops or /siphon give.
        if (!IsPluginReady(player) || payloadJson.Length > 512)
            return true;

        if (string.Equals(messageType, SiphonProtocol.SelectAffixMessageType, StringComparison.Ordinal))
        {
            if (TryParseSelectAffix(payloadJson, out string token, out int affixIndex))
            {
                await _onSelectAffix(player, token, affixIndex).ConfigureAwait(false);
            }

            return true;
        }

        if (string.Equals(messageType, SiphonProtocol.CancelPickerMessageType, StringComparison.Ordinal))
        {
            if (TryParseCancelPicker(payloadJson, out string token))
            {
                await _onCancelPicker(player, token).ConfigureAwait(false);
            }

            return true;
        }

        return true;
    }

    public Task SendOpenPickerAsync(Player player, OpenSiphonPicker picker)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeOpenPickerJson(picker);
        return SendEnvelopeAsync(player, ModChannel, SiphonProtocol.OpenPickerMessageType, json,
            $"0x02c9 siphon-orb OpenSiphonPicker ({picker.Mode}, {picker.Affixes.Count} affixes)");
    }

    public Task SendResultAsync(Player player, SiphonResultNotification result)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeResultNotificationJson(result);
        return SendEnvelopeAsync(player, ModChannel, SiphonProtocol.ResultNotificationMessageType, json,
            $"0x02c9 siphon-orb SiphonResultNotification (ok={result.Success}, mode={result.Mode})");
    }

    private async Task SendEnvelopeAsync(Player player, string channel, string messageType, string payloadJson, string log)
    {
        if (player.Closed || player.LeavingArea) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] frame = EncodeEnvelope(channel, messageType, payloadJson, seq);
        try
        {
            if (frame.Length <= MaxRulesetPayloadBytes)
            {
                byte[] packet = InstanceRulesets.Data(HostRulesetId, frame);
                await Program.Send(player, packet, log).ConfigureAwait(false);
                return;
            }

            byte[][] chunks = SplitEnvelopeBytes(frame, NextTransferId(), DefaultChunkPayloadBytes);
            for (int i = 0; i < chunks.Length; i++)
            {
                if (player.Closed || player.LeavingArea) return;
                byte[] packet = InstanceRulesets.Data(HostRulesetId, chunks[i]);
                await Program.Send(player, packet, $"{log} chunk {i + 1}/{chunks.Length}").ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore transient send errors during disconnect or unload.
        }
    }

    private ClientStatus? TryGetOrHydrateState(Player player)
    {
        if (_clients.TryGetValue(player, out ClientStatus? existing) && existing.HasNativeHost)
            return existing;

        string connKey = ResolveConnectionKey(player);
        if (TryGetCachedHandshakeFromBus(connKey, out byte[] rawBytes)
            && TryDecodeEnvelope(rawBytes, out string channel, out string msgType, out string payloadJson, out _)
            && string.Equals(channel, SystemChannel, StringComparison.OrdinalIgnoreCase)
            && string.Equals(msgType, ClientHandshakeType, StringComparison.Ordinal)
            && TryParseClientHandshake(payloadJson, out bool hasPlugin))
        {
            ClientStatus hydrated = _clients.GetOrCreateValue(player);
            hydrated.HasNativeHost = true;
            hydrated.HasSiphonPlugin = hasPlugin;
            return hydrated;
        }

        return existing;
    }

    private static string ResolveConnectionKey(Player player)
    {
        try
        {
            string connId = Client.For(player).ConnectionId;
            if (!string.IsNullOrWhiteSpace(connId))
                return connId;
        }
        catch
        {
        }

        return $"obj:{RuntimeHelpers.GetHashCode(player)}";
    }

    private static ConcurrentDictionary<string, object> GetOrCreateBusState()
    {
        if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> existing)
            return existing;

        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is ConcurrentDictionary<string, object> lockedExisting)
                return lockedExisting;

            var created = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);
            created[BusParticipantsKey] = new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal);
            created["counter"] = new long[1];
            created[BusHandshakesKey] = new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal);
            created[BusLiteRepliesKey] = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
            AppDomain.CurrentDomain.SetData(GatewayBusDomainKey, created);
            return created;
        }
    }

    private static bool ShouldSendServerHandshakeReply(string connectionKey, long clientHandshakeSeq)
    {
        ConcurrentDictionary<string, object> state = GetOrCreateBusState();
        if (state.TryGetValue(BusParticipantsKey, out object? rawParticipants)
            && rawParticipants is ConcurrentDictionary<string, object[]> participants
            && !participants.IsEmpty)
        {
            // External GatewayBridgeBus owns ServerHandshake replies.
            return false;
        }

        var replies = (ConcurrentDictionary<string, long>)state.GetOrAdd(
            BusLiteRepliesKey,
            static _ => new ConcurrentDictionary<string, long>(StringComparer.Ordinal));

        if (replies.Count >= MaxBusEntries)
        {
            long cutoff = DateTime.UtcNow.AddMinutes(-5).Ticks;
            foreach (KeyValuePair<string, long> kv in replies)
            {
                if (kv.Value < cutoff)
                    replies.TryRemove(kv.Key, out _);
            }
        }

        string dedupeKey = $"{connectionKey}|{HostRulesetId}|{clientHandshakeSeq}";
        long nowTicks = DateTime.UtcNow.Ticks;
        long dedupeWindowTicks = TimeSpan.FromMilliseconds(500).Ticks;

        while (true)
        {
            if (replies.TryGetValue(dedupeKey, out long previousTicks))
            {
                if (nowTicks - previousTicks < dedupeWindowTicks)
                    return false;
                if (replies.TryUpdate(dedupeKey, nowTicks, previousTicks))
                    return true;
            }
            else if (replies.Count >= MaxBusEntries)
                return false;
            else if (replies.TryAdd(dedupeKey, nowTicks))
            {
                return true;
            }
        }
    }

    private static void CacheHandshakeOnBus(string connectionKey, byte[] rawEnvelopeBytes, bool isChatFallback)
    {
        if (string.IsNullOrWhiteSpace(connectionKey) || rawEnvelopeBytes.Length == 0)
            return;

        ConcurrentDictionary<string, object> state = GetOrCreateBusState();
        var handshakes = (ConcurrentDictionary<string, object[]>)state.GetOrAdd(
            BusHandshakesKey,
            static _ => new ConcurrentDictionary<string, object[]>(StringComparer.Ordinal));

        if (handshakes.Count >= MaxBusEntries)
        {
            long cutoff = DateTime.UtcNow.AddHours(-24).Ticks;
            foreach (KeyValuePair<string, object[]> kv in handshakes)
            {
                if (kv.Value.Length >= 4 && kv.Value[3] is long ts && ts < cutoff)
                    handshakes.TryRemove(kv.Key, out _);
            }
        }

        if (handshakes.Count >= MaxBusEntries && !handshakes.ContainsKey(connectionKey))
            return;

        // Exact 4-slot BCL layout shared with GatewayBridgeBus and ServerBridgeLite:
        // [rulesetId, envelopeBytes, isChatFallback, utcTicks]
        handshakes[connectionKey] = [HostRulesetId, rawEnvelopeBytes, isChatFallback, DateTime.UtcNow.Ticks];
    }

    private static bool TryGetCachedHandshakeFromBus(string connectionKey, out byte[] rawEnvelopeBytes)
    {
        rawEnvelopeBytes = [];
        if (string.IsNullOrWhiteSpace(connectionKey)
            || AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state
            || !state.TryGetValue(BusHandshakesKey, out object? rawMap)
            || rawMap is not ConcurrentDictionary<string, object[]> handshakes
            || !handshakes.TryGetValue(connectionKey, out object[]? entry)
            || entry.Length < 4)
        {
            return false;
        }

        byte cachedRuleset = entry[0] is byte b ? b : (byte)0;
        bool cachedChat = entry[2] is bool c && c;
        if (!cachedChat && cachedRuleset != HostRulesetId)
            return false;
        if (entry[1] is not byte[] bytes || bytes.Length == 0)
            return false;

        rawEnvelopeBytes = bytes;
        return true;
    }

    private static void ClearClientFromBus(string connectionKey)
    {
        if (string.IsNullOrWhiteSpace(connectionKey)
            || AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state)
        {
            return;
        }

        if (state.TryGetValue(BusHandshakesKey, out object? rawHandshakes)
            && rawHandshakes is ConcurrentDictionary<string, object[]> handshakes)
        {
            handshakes.TryRemove(connectionKey, out _);
        }

        if (state.TryGetValue(BusLiteRepliesKey, out object? rawReplies)
            && rawReplies is ConcurrentDictionary<string, long> replies)
        {
            string prefix = $"{connectionKey}|";
            foreach (string replyKey in replies.Keys)
            {
                if (replyKey.StartsWith(prefix, StringComparison.Ordinal))
                    replies.TryRemove(replyKey, out _);
            }
        }
    }

    private static bool TryParseClientHandshake(string json, out bool hasSiphonPlugin)
    {
        hasSiphonPlugin = false;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "protocolVersion", out JsonElement proto)
                || proto.ValueKind != JsonValueKind.Number || !proto.TryGetInt32(out int version) || version != ProtocolVersion
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out JsonElement mods)
                || mods.ValueKind != JsonValueKind.Array)
                return false;

            foreach (JsonElement entry in mods.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !TryGetPropertyIgnoreCase(entry, "id", out JsonElement id)
                    || id.ValueKind != JsonValueKind.String)
                    return false;
                if (string.Equals(id.GetString(), SiphonProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    hasSiphonPlugin = true;
            }

            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseSelectAffix(string json, out string sessionToken, out int affixIndex)
    {
        sessionToken = string.Empty;
        affixIndex = -1;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.GetPropertyCount() != 2)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "sessionToken", out JsonElement tokEl)
                || tokEl.ValueKind != JsonValueKind.String)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "affixIndex", out JsonElement idxEl)
                || idxEl.ValueKind != JsonValueKind.Number
                || !idxEl.TryGetInt32(out affixIndex)
                || affixIndex is < SiphonProtocol.PickerUnavailable or >= SiphonProtocol.MaxAffixes)
                return false;

            sessionToken = tokEl.GetString() ?? string.Empty;
            return SiphonProtocol.ValidToken(sessionToken);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseCancelPicker(string json, out string sessionToken)
    {
        sessionToken = string.Empty;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.GetPropertyCount() != 1)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "sessionToken", out JsonElement tokEl)
                || tokEl.ValueKind != JsonValueKind.String)
                return false;

            sessionToken = tokEl.GetString() ?? string.Empty;
            return SiphonProtocol.ValidToken(sessionToken);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string SerializeServerHandshakeJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("serverVersion", "LocalExile-3.29.3d");
            w.WriteString("bridgeVersion", "1.6.11");
            w.WriteNumber("protocolVersion", ProtocolVersion);
            w.WriteNumber("hostRulesetId", HostRulesetId);
            w.WriteNumber("preferredTransport", 1); // NetTransportKind.HostRuleset
            w.WriteStartArray("requiredMods");
            w.WriteEndArray();
            w.WriteStartArray("serverCapabilities");
            w.WriteStringValue("ruleset.0x2c9");
            w.WriteStringValue("transport.chunking");
            w.WriteStringValue(ModChannel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string SerializeOpenPickerJson(OpenSiphonPicker picker)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("sessionToken", picker.SessionToken);
            w.WriteNumber("mode", (int)picker.Mode);
            w.WriteNumber("currencyInventoryId", picker.CurrencyInventoryId);
            w.WriteNumber("currencyItemId", picker.CurrencyItemId);
            w.WriteNumber("targetInventoryId", picker.TargetInventoryId);
            w.WriteNumber("targetItemId", picker.TargetItemId);
            w.WriteString("targetItemName", picker.TargetItemName);
            w.WriteString("targetBaseType", picker.TargetBaseType);
            w.WriteString("targetRarity", picker.TargetRarity);

            if (picker.StoredAffix is { } stored)
            {
                w.WritePropertyName("storedAffix");
                WriteStoredAffix(w, stored);
            }
            else
            {
                w.WriteNull("storedAffix");
            }

            w.WriteStartArray("affixes");
            foreach (SiphonAffixOption opt in picker.Affixes)
            {
                w.WriteStartObject();
                w.WriteNumber("index", opt.Index);
                w.WriteString("modId", opt.ModId);
                w.WriteString("displayName", opt.DisplayName);
                w.WriteString("statText", opt.StatText);
                w.WriteBoolean("isPrefix", opt.IsPrefix);
                w.WriteBoolean("isSuffix", opt.IsSuffix);
                w.WriteString("group", opt.Group);
                w.WriteNumber("tier", opt.Tier);
                w.WriteStartArray("rolledValues");
                foreach (int v in opt.RolledValues)
                {
                    w.WriteNumberValue(v);
                }
                w.WriteEndArray();
                w.WriteBoolean("selectable", opt.Selectable);
                if (opt.DisabledReason is not null)
                    w.WriteString("disabledReason", opt.DisabledReason);
                else
                    w.WriteNull("disabledReason");
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteString("promptText", picker.PromptText);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string SerializeResultNotificationJson(SiphonResultNotification note)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("sessionToken", note.SessionToken);
            w.WriteBoolean("success", note.Success);
            w.WriteNumber("mode", (int)note.Mode);
            w.WriteString("message", note.Message);

            if (note.ResultingStoredAffix is { } stored)
            {
                w.WritePropertyName("resultingStoredAffix");
                WriteStoredAffix(w, stored);
            }
            else
            {
                w.WriteNull("resultingStoredAffix");
            }

            if (note.CreatedChargedItemId is uint createdId)
                w.WriteNumber("createdChargedItemId", createdId);
            else
                w.WriteNull("createdChargedItemId");

            w.WriteBoolean("closePicker", note.ClosePicker);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteStoredAffix(Utf8JsonWriter w, SiphonStoredAffixDto stored)
    {
        w.WriteStartObject();
        w.WriteString("modId", stored.ModId);
        w.WriteString("displayName", stored.DisplayName);
        w.WriteString("statText", stored.StatText);
        w.WriteBoolean("isPrefix", stored.IsPrefix);
        w.WriteBoolean("isSuffix", stored.IsSuffix);
        w.WriteString("group", stored.Group);
        w.WriteNumber("tier", stored.Tier);
        w.WriteStartArray("rolledValues");
        foreach (int v in stored.RolledValues)
        {
            w.WriteNumberValue(v);
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static byte[] EncodeEnvelope(string channel, string messageType, string payloadJson, long sequence)
    {
        byte[] channelBytes = Encoding.UTF8.GetBytes(channel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payloadJson);

        int totalLength = 4 + 2 + 2 + channelBytes.Length + 2 + typeBytes.Length + 4 + payloadBytes.Length + 8;
        byte[] buffer = new byte[totalLength];
        Span<byte> span = buffer;
        int offset = 0;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), EnvelopeMagic);
        offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), ProtocolVersion);
        offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), checked((ushort)channelBytes.Length));
        offset += 2;
        channelBytes.CopyTo(span.Slice(offset, channelBytes.Length));
        offset += channelBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), checked((ushort)typeBytes.Length));
        offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length));
        offset += typeBytes.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)payloadBytes.Length);
        offset += 4;
        payloadBytes.CopyTo(span.Slice(offset, payloadBytes.Length));
        offset += payloadBytes.Length;
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), sequence);

        return buffer;
    }

    public static bool TryDecodeEnvelope(
        ReadOnlySpan<byte> frame,
        out string channel,
        out string messageType,
        out string payloadJson,
        out long sequence)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;
        sequence = 0;

        if (frame.Length is < 22 or > DefaultMaxReassembledBytes) return false;
        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != EnvelopeMagic)
            return false;
        offset += 4;

        ushort version = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        if (version != ProtocolVersion)
            return false;
        offset += 2;

        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (channelLen is 0 or > 128 || offset + channelLen + 2 > frame.Length
            || !System.Text.Unicode.Utf8.IsValid(frame.Slice(offset, channelLen))) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;

        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (typeLen is 0 or > 128 || offset + typeLen + 4 > frame.Length
            || !System.Text.Unicode.Utf8.IsValid(frame.Slice(offset, typeLen))) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (offset + (long)payloadLen + 8 != frame.Length
            || !System.Text.Unicode.Utf8.IsValid(frame.Slice(offset, (int)payloadLen))) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        offset += (int)payloadLen;

        sequence = BinaryPrimitives.ReadInt64BigEndian(frame.Slice(offset, 8));
        return true;
    }

    public static bool IsChunkFrame(ReadOnlySpan<byte> frame) =>
        frame.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(frame[..4]) == ChunkMagic;

    public static byte[][] SplitEnvelopeBytes(ReadOnlySpan<byte> encodedEnvelope, uint transferId, int maxChunkPayloadBytes)
    {
        int totalChunks = checked((int)(((long)encodedEnvelope.Length + maxChunkPayloadBytes - 1) / maxChunkPayloadBytes));
        var frames = new byte[totalChunks][];
        int offset = 0;
        for (int i = 0; i < totalChunks; i++)
        {
            int sliceLen = Math.Min(maxChunkPayloadBytes, encodedEnvelope.Length - offset);
            byte[] frame = new byte[ChunkHeaderBytes + sliceLen];
            Span<byte> span = frame;
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(0, 4), ChunkMagic);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), ChunkVersion);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(6, 4), transferId);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(10, 2), (ushort)i);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(12, 2), (ushort)totalChunks);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(14, 4), (uint)encodedEnvelope.Length);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(18, 4), (uint)sliceLen);
            encodedEnvelope.Slice(offset, sliceLen).CopyTo(span.Slice(ChunkHeaderBytes));
            frames[i] = frame;
            offset += sliceLen;
        }

        return frames;
    }

    private uint NextTransferId()
    {
        uint id = Interlocked.Increment(ref _transferId);
        return id == 0 ? Interlocked.Increment(ref _transferId) : id;
    }

    internal sealed class ChunkReassembler(int maxReassembledBytes)
    {
        private sealed class Transfer(ushort totalChunks, int totalBytes, long nowTicks)
        {
            public ushort TotalChunks { get; } = totalChunks;
            public int TotalBytes { get; } = totalBytes;
            public byte[]?[] Chunks { get; } = new byte[]?[totalChunks];
            public int ReceivedCount;
            public long ReceivedBytes;
            public long LastTicks = nowTicks;
        }

        private const int MaxPendingTransfers = 4;
        private static readonly long TimeoutTicks = TimeSpan.FromSeconds(30).Ticks;

        private readonly Dictionary<uint, Transfer> _transfers = [];
        private readonly Lock _gate = new();

        public bool TryFeedChunk(ReadOnlyMemory<byte> chunkFrame, out byte[]? reassembled)
        {
            reassembled = null;
            if (chunkFrame.Length < ChunkHeaderBytes)
                return false;

            ReadOnlySpan<byte> span = chunkFrame.Span;
            if (BinaryPrimitives.ReadUInt32BigEndian(span.Slice(0, 4)) != ChunkMagic
                || BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2)) != ChunkVersion)
                return false;

            uint transferId = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(6, 4));
            ushort chunkIndex = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(10, 2));
            ushort totalChunks = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(12, 2));
            uint totalBytes = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(14, 4));
            uint chunkLen = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(18, 4));

            if (transferId == 0
                || totalChunks is 0 or > 128
                || totalChunks > totalBytes
                || chunkIndex >= totalChunks
                || totalBytes == 0
                || totalBytes > (uint)maxReassembledBytes
                || chunkLen == 0
                || chunkLen > totalBytes
                || ChunkHeaderBytes + (long)chunkLen != chunkFrame.Length)
            {
                return false;
            }

            ReadOnlyMemory<byte> data = chunkFrame.Slice(ChunkHeaderBytes, (int)chunkLen);
            long now = DateTime.UtcNow.Ticks;

            lock (_gate)
            {
                long cutoff = now - TimeoutTicks;
                foreach (uint expiredId in _transfers.Where(kv => kv.Value.LastTicks < cutoff).Select(kv => kv.Key).ToArray())
                    _transfers.Remove(expiredId);

                if (!_transfers.TryGetValue(transferId, out Transfer? transfer))
                {
                    if (_transfers.Count >= MaxPendingTransfers)
                        return false;

                    transfer = new Transfer(totalChunks, (int)totalBytes, now);
                    _transfers[transferId] = transfer;
                }
                else if (transfer.TotalChunks != totalChunks || transfer.TotalBytes != (int)totalBytes)
                {
                    _transfers.Remove(transferId);
                    return false;
                }

                if (transfer.Chunks[chunkIndex] is { } dup)
                {
                    if (data.Span.SequenceEqual(dup)) return true;
                    _transfers.Remove(transferId);
                    return false;
                }
                transfer.LastTicks = now;

                if (transfer.ReceivedBytes + data.Length > transfer.TotalBytes)
                {
                    _transfers.Remove(transferId);
                    return false;
                }

                transfer.Chunks[chunkIndex] = data.ToArray();
                transfer.ReceivedCount++;
                transfer.ReceivedBytes += data.Length;

                if (transfer.ReceivedCount < transfer.TotalChunks)
                    return true;

                _transfers.Remove(transferId);
                if (transfer.ReceivedBytes != transfer.TotalBytes)
                    return false;

                byte[] merged = new byte[transfer.TotalBytes];
                int offset = 0;
                for (int i = 0; i < transfer.TotalChunks; i++)
                {
                    byte[] part = transfer.Chunks[i]!;
                    Buffer.BlockCopy(part, 0, merged, offset, part.Length);
                    offset += part.Length;
                }

                reassembled = merged;
                return true;
            }
        }

        public void Clear()
        {
            lock (_gate)
                _transfers.Clear();
        }
    }
}
