using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Minimal zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport over
/// <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c> for channel <c>"crucible"</c>. Stock unmodded PoE 3.29 clients silently drop
/// unknown ruleset <c>0xA0</c> frames and fall back to action-bar channelling; when an external <c>GatewayBridgeBus</c>
/// or another dual mod is also loaded, <c>ClientHandshake</c> is observed without swallowing it.
/// </summary>
public static class CrucibleNativeBridge
{
    public const byte HostRulesetId = 0xA0;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = "crucible";
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";

    // Server -> Client popup messages
    public const string StateMessageType = "CruciblePopupState";
    public const string ItemSyncMessageType = "CruciblePopupItemSync";
    public const string XpPreviewMessageType = "CruciblePopupXpPreview";
    public const string CompletedMessageType = "CruciblePopupCompleted";

    // Client -> Server popup messages
    public const string SelectItemMessageType = "CruciblePopupSelectItem";
    public const string SelectNodeMessageType = "CruciblePopupSelectNode";

    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasCruciblePlugin;
    }

    public readonly record struct PopupState(bool Enabled);
    public readonly record struct PopupItemSync(uint InventoryId, uint ItemId);
    public readonly record struct PopupXpPreview(int Experience);
    public readonly record struct PopupCompleted(uint InventoryId, uint ItemId);
    public readonly record struct PopupSelectItem(uint InventoryId, uint ItemId);
    public readonly record struct PopupChannel(ushort Sequence);
    public readonly record struct PopupButton([property: System.Text.Json.Serialization.JsonRequired] ushort Sequence,
        [property: System.Text.Json.Serialization.JsonRequired] bool Held);
    public readonly record struct PopupSelectNode(int Column, int Row);

    sealed record ServerHandshakePayload(
        string ServerVersion,
        string BridgeVersion,
        int ProtocolVersion,
        byte HostRulesetId,
        int PreferredTransport,
        string[] RequiredMods,
        string[] ServerCapabilities,
        string? ExpectedContentRowMapDigest = null);

    static readonly ConditionalWeakTable<Player, ClientStatus> Clients = new();
    static long _sequence;

    public static bool HasClientPlugin(Player player) =>
        Clients.TryGetValue(player, out var status) && status.HasCruciblePlugin;

    public static void MarkClientPlugin(Player player, bool hasPlugin)
    {
        var status = Clients.GetOrCreateValue(player);
        status.HasNativeHost = true;
        status.HasCruciblePlugin = hasPlugin;
    }

    public static void Remove(Player player) => Clients.Remove(player);

    public static void Clear() => Clients.Clear();

    /// <summary>
    /// Observes <c>C→S 0x02CA</c> packets for <c>HostRuleset 0xA0</c>.
    /// Returns <c>false</c> for <c>ClientHandshake</c> (so other dual mods and any gateway bus see it too)
    /// and <c>true</c> only for messages addressed to channel <c>"crucible"</c>.
    /// </summary>
    public static async Task<bool> TryHandleRulesetActionAsync(
        Player player,
        byte[] message,
        Func<Player, Task> onPluginReady,
        Func<Player, uint, uint, Task> onSelectItem,
        Func<Player, int, int, Task> onSelectNode,
        Func<Player, ushort, bool, Task>? onButton = null)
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
            bool hasPlugin = ParseHasCruciblePlugin(payloadJson);
            MarkClientPlugin(player, hasPlugin);

            if (!HasExternalGatewayBus())
            {
                var handshake = new ServerHandshakePayload(
                    ServerVersion: "LocalExile-3.29.3d",
                    BridgeVersion: "1.2.3",
                    ProtocolVersion: ProtocolVersion,
                    HostRulesetId: HostRulesetId,
                    PreferredTransport: 1, // NetTransportKind.HostRuleset
                    RequiredMods: [],
                    ServerCapabilities: [ModChannel]);
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType,
                    JsonSerializer.Serialize(handshake, JsonOptions),
                    "0x02c9 NativeMods ServerHandshake (0xA0)").ConfigureAwait(false);
            }

            if (hasPlugin)
                await onPluginReady(player).ConfigureAwait(false);
            return false;
        }

        if (!string.Equals(channel, ModChannel, StringComparison.Ordinal))
            return false;

        if (messageType == "CruciblePopupButton" && onButton is not null && HasClientPlugin(player))
        {
            try
            {
                var button = JsonSerializer.Deserialize<PopupButton>(payloadJson, JsonOptions);
                await onButton(player, button.Sequence, button.Held).ConfigureAwait(false);
            }
            catch (JsonException) { }
            return true;
        }

        if (string.Equals(messageType, SelectItemMessageType, StringComparison.Ordinal))
        {
            try
            {
                var pick = JsonSerializer.Deserialize<PopupSelectItem>(payloadJson, JsonOptions);
                await onSelectItem(player, pick.InventoryId, pick.ItemId).ConfigureAwait(false);
            }
            catch (JsonException) { }
            return true;
        }

        if (string.Equals(messageType, SelectNodeMessageType, StringComparison.Ordinal))
        {
            try
            {
                var pick = JsonSerializer.Deserialize<PopupSelectNode>(payloadJson, JsonOptions);
                await onSelectNode(player, pick.Column, pick.Row).ConfigureAwait(false);
            }
            catch (JsonException) { }
            return true;
        }

        return true;
    }

    public static Task SendChannelAsync(Player player, ushort sequence) =>
        SendEnvelopeAsync(player, ModChannel, "CruciblePopupChannel",
            JsonSerializer.Serialize(new PopupChannel(sequence), JsonOptions), null);

    public static Task SendStateAsync(Player player, bool enabled) =>
        SendEnvelopeAsync(player, ModChannel, StateMessageType,
            JsonSerializer.Serialize(new PopupState(enabled), JsonOptions),
            $"0x02c9 crucible popup state (enabled={enabled})");

    public static Task SendItemSyncAsync(Player player, uint inventoryId, uint itemId) =>
        SendEnvelopeAsync(player, ModChannel, ItemSyncMessageType,
            JsonSerializer.Serialize(new PopupItemSync(inventoryId, itemId), JsonOptions),
            $"0x02c9 crucible popup item ({inventoryId},{itemId})");

    public static Task SendXpPreviewAsync(Player player, int experience) =>
        SendEnvelopeAsync(player, ModChannel, XpPreviewMessageType,
            JsonSerializer.Serialize(new PopupXpPreview(experience), JsonOptions),
            null);

    public static Task SendCompletedAsync(Player player, uint inventoryId, uint itemId) =>
        SendEnvelopeAsync(player, ModChannel, CompletedMessageType,
            JsonSerializer.Serialize(new PopupCompleted(inventoryId, itemId), JsonOptions),
            $"0x02c9 crucible popup completed ({inventoryId},{itemId})");

    static async Task SendEnvelopeAsync(Player player, string channel, string messageType, string payloadJson, string? log)
    {
        if (player.Closed || player.LeavingArea) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] frame = EncodeEnvelope(channel, messageType, payloadJson, seq);
        byte[] packet = InstanceRulesets.Data(HostRulesetId, frame);
        try
        {
            await Send(player, packet, log).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient send errors during disconnect or unload.
        }
    }

    static bool HasExternalGatewayBus()
    {
        if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state)
            return false;
        if (!state.TryGetValue("participants", out object? raw)
            || raw is not ConcurrentDictionary<string, object[]> participants)
            return false;
        return !participants.IsEmpty;
    }

    static bool ParseHasCruciblePlugin(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("installedMods", out var mods) || mods.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("id", out var idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), ModChannel, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }
        return false;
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
        if (BinaryPrimitives.ReadUInt32BigEndian(frame[..4]) != EnvelopeMagic) return false;
        int offset = 6; // magic (4) + protocolVersion (2)

        if (offset + 2 > frame.Length) return false;
        int channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + channelLen + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;

        int typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > frame.Length) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (payloadLen > (uint)(frame.Length - offset - 8)) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}
