// Derived from Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/Server/NativeBridgeProtocol.cs. Licensed under the Apache License, Version 2.0.
// Modified by Gerden for Forbidden Crafting: this mod's channel and messages. See docs/SIPHON_ORIGIN.md.
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// LECE HostRuleset 0xA0 "NMOD" envelopes over S-&gt;C 0x02C9 / C-&gt;S 0x02CA for the Orb of Implicit Siphoning
/// picker window: Siphon Orb 1.1.1's NativeBridgeProtocol, taken as it is, on the channel "forbiddencrafting" with
/// this mod's messages (<see cref="FcOpenPicker"/>, <see cref="FcSelectRequest"/>, <see cref="FcCancelPicker"/>,
/// <see cref="FcPickerResult"/>). JSON is written and read by hand, so no mod type is cached by System.Text.Json.
/// </summary>
public sealed class PickerBridge
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = FcProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    private const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    // Whether each player's client has the client half. The client tells it once, at connect (ClientHandshake), but the
    // mod is reloaded on every settings change: kept in the process (framework types only, so the reloaded assembly
    // reads the same table), the window keeps opening after a reload instead of falling back to the chat (0.5.13).
    private const string ClientsDomainKey = "LocalExile.Mods.ForbiddenCrafting.LeceClients.v1";
    private static readonly ConditionalWeakTable<Player, StrongBox<bool>> _clients = SharedClients();

    private static ConditionalWeakTable<Player, StrongBox<bool>> SharedClients()
    {
        lock (typeof(Player))
        {
            if (AppDomain.CurrentDomain.GetData(ClientsDomainKey) is ConditionalWeakTable<Player, StrongBox<bool>> shared) return shared;
            var created = new ConditionalWeakTable<Player, StrongBox<bool>>();
            AppDomain.CurrentDomain.SetData(ClientsDomainKey, created);
            return created;
        }
    }
    private readonly Func<Player, string, int, Task> _onSelect;
    private readonly Func<Player, string, Task> _onCancel;
    private readonly Action<string> _log;
    private long _sequence;

    public PickerBridge(Func<Player, string, int, Task> onSelect, Func<Player, string, Task> onCancel, Action<string> log)
    {
        _onSelect = onSelect;
        _onCancel = onCancel;
        _log = log;
    }

    /// <summary>Whether the player's client has this mod's client half (told by its ClientHandshake).</summary>
    public bool IsPluginReady(Player player) => _clients.TryGetValue(player, out var status) && status.Value;

    public void Remove(Player player) => _clients.Remove(player);

    /// <summary>C-&gt;S 0x02CA on ruleset 0xA0: false for the ClientHandshake (every LECE server mod sees it), true for
    /// a message on this mod's channel.</summary>
    public async Task<bool> TryHandleRulesetActionAsync(Player player, byte[] message)
    {
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }
        if (row != HostRulesetId) return false;
        if (!TryDecodeEnvelope(payload, out string channel, out string messageType, out string payloadJson)) return false;

        if (string.Equals(channel, SystemChannel, StringComparison.Ordinal) && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool has = ParseHasPlugin(payloadJson);
            _clients.GetOrCreateValue(player).Value = has;
            _log($"LECE ClientHandshake: forbiddencrafting client half {(has ? "installed" : "NOT installed")}");
            if (!HasExternalGatewayBus())
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(), "0x02c9 LECE ServerHandshake (0xA0)");
            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.OrdinalIgnoreCase)) return false;
        _clients.GetOrCreateValue(player).Value = true;
        if (messageType == nameof(FcSelectRequest))
        {
            if (TryReadToken(payloadJson, out string token) && TryReadInt(payloadJson, "index", out int index)) await _onSelect(player, token, index);
            return true;
        }
        if (messageType == nameof(FcCancelPicker))
        {
            if (TryReadToken(payloadJson, out string token)) await _onCancel(player, token);
            return true;
        }
        return true;
    }

    public Task SendOpenPickerAsync(Player player, FcOpenPicker picker) =>
        SendEnvelopeAsync(player, ModChannel, nameof(FcOpenPicker), OpenPickerJson(picker),
            $"0x02c9 forbiddencrafting FcOpenPicker ({picker.Mode}, {picker.Options.Count} implicits)");

    public static string OpenPickerJson(FcOpenPicker picker)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("sessionToken", picker.SessionToken);
            w.WriteNumber("mode", (int)picker.Mode);
            w.WriteString("targetItemName", picker.TargetItemName);
            w.WriteString("targetBaseType", picker.TargetBaseType);
            w.WriteString("targetRarity", picker.TargetRarity);
            if (picker.StoredText is null) w.WriteNull("storedText"); else w.WriteString("storedText", picker.StoredText);
            w.WriteStartArray("options");
            foreach (var o in picker.Options)
            {
                w.WriteStartObject();
                w.WriteNumber("index", o.Index);
                w.WriteString("text", o.Text);
                w.WriteBoolean("selectable", o.Selectable);
                if (o.DisabledReason is null) w.WriteNull("disabledReason"); else w.WriteString("disabledReason", o.DisabledReason);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("promptText", picker.PromptText);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public Task SendResultAsync(Player player, FcPickerResult result) =>
        SendEnvelopeAsync(player, ModChannel, nameof(FcPickerResult), ResultJson(result), $"0x02c9 forbiddencrafting FcPickerResult (ok={result.Success})");

    /// <summary>Closes the window as the player leaves the area: sent from PlayerLeaving, while the old world and its UI
    /// still exist (the server removes the area's projectiles at the same point), so the client hides a window that is
    /// still valid. LECE does not raise AreaLeft for every move (not for the first after logging in).</summary>
    public Task SendCloseOnLeavingAsync(Player player, string token) =>
        SendEnvelopeAsync(player, ModChannel, nameof(FcPickerResult), ResultJson(new FcPickerResult(token, false, "The choice ended: you left the area. Nothing was spent.")),
            "0x02c9 forbiddencrafting FcPickerResult (left the area)", whileLeaving: true);

    public static string ResultJson(FcPickerResult result)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("sessionToken", result.SessionToken);
            w.WriteBoolean("success", result.Success);
            w.WriteString("message", result.Message);
            w.WriteBoolean("closePicker", result.ClosePicker);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private async Task SendEnvelopeAsync(Player player, string channel, string messageType, string payloadJson, string log, bool whileLeaving = false)
    {
        if (player.Closed || (player.LeavingArea && !whileLeaving)) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] frame = EncodeEnvelope(channel, messageType, payloadJson, seq);
        byte[] packet = InstanceRulesets.Data(HostRulesetId, frame);
        try
        {
            await Program.Send(player, packet, log).ConfigureAwait(false);
            if (!string.Equals(channel, SystemChannel, StringComparison.Ordinal))
                _log($"=> {log} ({frame.Length} B envelope).");
        }
        catch (Exception ex)
        {
            // Transient send errors during disconnect or unload are expected; record them anyway.
            _log($"Send failed for {log}: {ex.GetType().Name}: {ex.Message}");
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

    private static bool ParseHasPlugin(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out JsonElement mods)
                || mods.ValueKind != JsonValueKind.Array)
                return false;
            foreach (JsonElement entry in mods.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(entry, "id", out JsonElement id)
                    && id.ValueKind == JsonValueKind.String && string.Equals(id.GetString(), FcProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        catch (JsonException) { }
        return false;
    }

    private static bool TryReadToken(string json, out string token)
    {
        token = string.Empty;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !TryGetPropertyIgnoreCase(doc.RootElement, "sessionToken", out JsonElement el)
                || el.ValueKind != JsonValueKind.String) return false;
            token = el.GetString() ?? string.Empty;
            return token.Length is > 0 and <= 64;
        }
        catch (JsonException) { return false; }
    }

    private static bool TryReadInt(string json, string name, out int value)
    {
        value = -1;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(doc.RootElement, name, out JsonElement el)
                && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
        }
        catch (JsonException) { return false; }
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

        if (BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2)) != ProtocolVersion) return false;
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
        if (offset + (long)payloadLen + 8 != frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
