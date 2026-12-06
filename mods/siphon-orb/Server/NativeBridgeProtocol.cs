using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.SiphonOrb;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
/// over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/>
/// directly so <c>System.Text.Json</c> never caches mod types in a collectible <c>AssemblyLoadContext</c>,
/// and coexists cleanly when an external <c>GatewayBridgeBus</c> or other LECE server mods are present.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = SiphonProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    private const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasSiphonPlugin;
    }

    private readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();
    private readonly Func<Player, string, int, Task> _onSelectAffix;
    private readonly Func<Player, string, Task> _onCancelPicker;
    private long _sequence;

    public NativeBridgeProtocol(
        Func<Player, string, int, Task> onSelectAffix,
        Func<Player, string, Task> onCancelPicker)
    {
        _onSelectAffix = onSelectAffix;
        _onCancelPicker = onCancelPicker;
    }

    public ClientStatus? StatusOf(Player player) =>
        _clients.TryGetValue(player, out ClientStatus? status) ? status : null;

    public bool IsPluginReady(Player player) =>
        _clients.TryGetValue(player, out ClientStatus? status) && status.HasSiphonPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public void Clear() => _clients.Clear();

    /// <summary>
    /// Observes incoming <c>C→S 0x02CA</c> packets for ruleset <c>0xA0</c>.
    /// Returns <c>false</c> for <c>ClientHandshake</c> (so every LECE server mod receives it) and
    /// <c>true</c> for messages addressed to <see cref="ModChannel"/> (<c>"siphon-orb"</c>).
    /// </summary>
    public async Task<bool> TryHandleRulesetActionAsync(Player player, byte[] message)
    {
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row != HostRulesetId) return false;
        if (!TryDecodeEnvelope(payload, out string channel, out string messageType, out string payloadJson))
            return false;

        if (string.Equals(channel, SystemChannel, StringComparison.Ordinal)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool hasPlugin = ParseHasSiphonPlugin(payloadJson);
            ClientStatus status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasSiphonPlugin = hasPlugin;

            if (!HasExternalGatewayBus())
            {
                string handshakeJson = SerializeServerHandshakeJson();
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, handshakeJson,
                    "0x02c9 LECE ServerHandshake (0xA0)").ConfigureAwait(false);
            }

            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        // Receiving a message on our mod channel implies the client plugin is loaded even if handshake raced.
        ClientStatus activeStatus = _clients.GetOrCreateValue(player);
        activeStatus.HasNativeHost = true;
        activeStatus.HasSiphonPlugin = true;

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
        byte[] packet = InstanceRulesets.Data(HostRulesetId, frame);
        try
        {
            await Program.Send(player, packet, log).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient send errors during disconnect or unload.
        }
    }

    private static bool HasExternalGatewayBus()
    {
        if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state)
            return false;
        if (!state.TryGetValue("participants", out object? raw)
            || raw is not ConcurrentDictionary<string, object[]> participants)
            return false;
        return !participants.IsEmpty;
    }

    private static bool ParseHasSiphonPlugin(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out JsonElement mods)
                || mods.ValueKind != JsonValueKind.Array)
                return false;

            foreach (JsonElement entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(entry, "id", out JsonElement idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), SiphonProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (JsonException)
        {
        }

        return false;
    }

    private static bool TryParseSelectAffix(string json, out string sessionToken, out int affixIndex)
    {
        sessionToken = string.Empty;
        affixIndex = -1;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "sessionToken", out JsonElement tokEl)
                || tokEl.ValueKind != JsonValueKind.String)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "affixIndex", out JsonElement idxEl)
                || idxEl.ValueKind != JsonValueKind.Number
                || !idxEl.TryGetInt32(out affixIndex))
                return false;

            sessionToken = tokEl.GetString() ?? string.Empty;
            return true;
        }
        catch (JsonException)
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
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (!TryGetPropertyIgnoreCase(doc.RootElement, "sessionToken", out JsonElement tokEl)
                || tokEl.ValueKind != JsonValueKind.String)
                return false;

            sessionToken = tokEl.GetString() ?? string.Empty;
            return true;
        }
        catch (JsonException)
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
            w.WriteString("bridgeVersion", "1.2.3");
            w.WriteNumber("protocolVersion", ProtocolVersion);
            w.WriteNumber("hostRulesetId", HostRulesetId);
            w.WriteNumber("preferredTransport", 1); // NetTransportKind.HostRuleset
            w.WriteStartArray("requiredMods");
            w.WriteEndArray();
            w.WriteStartArray("serverCapabilities");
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
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)channelBytes.Length);
        offset += 2;
        channelBytes.CopyTo(span.Slice(offset, channelBytes.Length));
        offset += channelBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)typeBytes.Length);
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

    public static bool TryDecodeEnvelope(ReadOnlySpan<byte> frame, out string channel, out string messageType, out string payloadJson)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;

        if (frame.Length < 22) return false;
        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != EnvelopeMagic)
            return false;
        offset += 4;

        // protocolVersion (u16 BE)
        offset += 2;

        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + channelLen + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;

        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > frame.Length) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (offset + (long)payloadLen + 8 > frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
