using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Idols;

/// <summary>
/// Zero-dependency LECE / NativeMods <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope transport
/// over <c>S→C 0x02C9</c> / <c>C→S 0x02CA</c>. Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/>
/// directly so <c>System.Text.Json</c> never caches mod types in a collectible <c>AssemblyLoadContext</c>,
/// and coexists cleanly when an external <c>GatewayBridgeBus</c> is present.
/// </summary>
internal sealed class NativeBridgeProtocol
{
    public const byte HostRulesetId = 0xA0;
    public const ushort ProtocolVersion = BridgeFrames.Version;
    const string SystemChannel = "__host";
    const string ModChannel = IdolBoardProtocol.ChannelName;
    const string ServerHandshakeType = "ServerHandshake";

    public sealed class ClientStatus
    {
        public bool HasNativeHost;
        public bool HasIdolsPlugin;
        public BridgeFrames.Receiver Chunks { get; } = new();
    }

    readonly ConditionalWeakTable<Player, ClientStatus> _clients = new();

    public ClientStatus? StatusOf(Player player)
    {
        if (_clients.TryGetValue(player, out var status) && status.HasNativeHost) return status;
        if (GatewayBridgeBus.TryReplay(Client.For(player).ConnectionId, out var envelope)
            && TryReadHandshake(envelope, out bool installed))
        {
            status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasIdolsPlugin = installed;
        }
        return status;
    }

    public bool IsPluginReady(Player player) => StatusOf(player)?.HasIdolsPlugin == true;

    public void Remove(Player player)
    {
        _clients.Remove(player);
        GatewayBridgeBus.Forget(Client.For(player).ConnectionId);
    }

    public void Clear()
    {
        // Leave the shared handshake intact for reloading mods. Only a departing connection evicts it.
        foreach (var (player, status) in _clients)
            if (status.HasIdolsPlugin && !player.Closed && !player.LeavingArea)
                _ = SendBoardSyncAsync(player, new([], [], IdolBoardGeometry.ActiveCellCount, 0, 0, [], "", Available: false));
        _clients.Clear();
    }

    public async Task<bool> TryHandleRulesetActionAsync(
        Player player,
        byte[] message,
        Func<Player, Task> onPluginHandshake,
        Func<Player, string, string, Task> onChannelMessage)
    {
        if (player.Closed || player.LeavingArea) return false;
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row != HostRulesetId) return false;
        if (BridgeFrames.IsChunk(payload))
        {
            if (_clients.GetOrCreateValue(player).Chunks.Feed(payload) is not { } complete) return false;
            payload = complete;
        }

        if (!BridgeFrames.TryDecode(payload, out var envelope)) return false;
        if (TryReadHandshake(envelope, out bool installed))
        {
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasIdolsPlugin = installed;
            if (GatewayBridgeBus.Remember(Client.For(player).ConnectionId, payload, envelope.Sequence))
                await SendEnvelopeAsync(player, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(),
                    "0x02c9 LECE ServerHandshake").ConfigureAwait(false);
            if (installed) await onPluginHandshake(player).ConfigureAwait(false);
            return false;
        }

        if (envelope.Channel != ModChannel) return false;
        // An explicit sync also handles a client half loaded after the original handshake.
        if (envelope.Type == IdolBoardProtocol.SyncRequestType)
        {
            var status = _clients.GetOrCreateValue(player);
            status.HasNativeHost = true;
            status.HasIdolsPlugin = true;
        }
        if (IsPluginReady(player))
            await onChannelMessage(player, envelope.Type, envelope.Json).ConfigureAwait(false);
        return true;
    }

    public Task SendBoardSyncAsync(Player player, IdolBoardStateSync sync)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeBoardSyncJson(sync);
        return SendEnvelopeAsync(player, ModChannel, IdolBoardProtocol.StateSyncMessageType, json,
            $"0x02c9 idols sync (placed={sync.Placed.Length}, inv={sync.Inventory.Length}, open={sync.OpenPanel})");
    }

    public Task SendToastAsync(Player player, IdolBoardToast toast)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        string json = SerializeToastJson(toast);
        return SendEnvelopeAsync(player, ModChannel, IdolBoardProtocol.ToastMessageType, json,
            $"0x02c9 idols toast ({toast.Severity}: {toast.Title})");
    }

    public static bool TryParsePlaceRequest(string json, out PlaceIdolRequest request)
    {
        request = new PlaceIdolRequest(0, 0, -1, -1);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetUInt32(doc.RootElement, "sourceInventoryId", out uint srcInv)) return false;
            if (!TryGetUInt32(doc.RootElement, "itemId", out uint itemId)) return false;
            if (!TryGetInt32(doc.RootElement, "col", out int col)) return false;
            if (!TryGetInt32(doc.RootElement, "row", out int row)) return false;
            request = new PlaceIdolRequest(srcInv, itemId, col, row);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryParseRepositionRequest(string json, out RepositionIdolRequest request)
    {
        request = new(0, -1, -1);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryGetUInt32(root, "itemId", out uint itemId)
                || !TryGetInt32(root, "col", out int col) || !TryGetInt32(root, "row", out int row)) return false;
            request = new(itemId, col, row);
            return true;
        }
        catch (JsonException) { return false; }
    }

    public static bool TryParseRemoveRequest(string json, out RemoveIdolRequest request)
    {
        request = new(0);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryGetUInt32(root, "itemId", out uint itemId)) return false;
            bool Specified(string name) => TryGetPropertyIgnoreCase(root, name, out var prop) && prop.ValueKind != JsonValueKind.Null;
            if (!Specified("targetCol") && !Specified("targetRow") && !Specified("targetInventoryId"))
                request = new(itemId);
            else
            {
                if (!TryGetInt32(root, "targetCol", out int col) || !TryGetInt32(root, "targetRow", out int row)) return false;
                uint? target = null;
                if (Specified("targetInventoryId"))
                {
                    if (!TryGetUInt32(root, "targetInventoryId", out uint id)) return false;
                    target = id;
                }
                request = new(itemId, col, row, target);
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    static async Task SendEnvelopeAsync(Player player, string channel, string messageType, string json, string log)
    {
        long sequence = GatewayBridgeBus.NextSequence();
        var bytes = BridgeFrames.Encode(channel, messageType, json, sequence);
        uint transferId = (uint)sequence;
        if (transferId == 0) transferId = (uint)GatewayBridgeBus.NextSequence();
        try
        {
            foreach (var frame in BridgeFrames.Split(bytes, transferId))
            {
                if (player.Closed || player.LeavingArea) return;
                await Program.Send(player, InstanceRulesets.Data(HostRulesetId, frame), log).ConfigureAwait(false);
            }
        }
        catch (Exception) when (player.Closed || player.LeavingArea) { }
    }

    static bool TryReadHandshake(BridgeFrames.Envelope envelope, out bool installed)
    {
        installed = false;
        if (envelope.Channel != SystemChannel || envelope.Type != "ClientHandshake") return false;
        try
        {
            using var doc = JsonDocument.Parse(envelope.Json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetInt32(doc.RootElement, "protocolVersion", out int version) || version != ProtocolVersion
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out var mods)
                || mods.ValueKind != JsonValueKind.Array) return false;
            foreach (var entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(entry, "id", out var id)
                    && id.ValueKind == JsonValueKind.String && string.Equals(id.GetString(), IdolBoardProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                {
                    installed = true;
                    break;
                }
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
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

    static bool TryGetUInt32(JsonElement obj, string name, out uint value)
    {
        value = 0;
        return TryGetPropertyIgnoreCase(obj, name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetUInt32(out value);
    }

    static bool TryGetInt32(JsonElement obj, string name, out int value)
    {
        value = 0;
        return TryGetPropertyIgnoreCase(obj, name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
    }

    static string SerializeServerHandshakeJson()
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
            w.WriteStringValue(ModChannel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static string SerializeBoardSyncJson(IdolBoardStateSync sync)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();

            w.WriteStartArray("placed");
            foreach (var p in sync.Placed)
            {
                w.WriteStartObject();
                w.WriteNumber("itemId", p.ItemId);
                w.WriteNumber("col", p.Col);
                w.WriteNumber("row", p.Row);
                w.WriteNumber("width", p.Width);
                w.WriteNumber("height", p.Height);
                w.WriteString("name", p.Name);
                w.WriteString("baseName", p.BaseName);
                w.WriteNumber("rarity", p.Rarity);
                w.WriteBoolean("identified", p.Identified);
                w.WriteString("iconPath", p.IconPath);
                w.WriteStartArray("modLines");
                foreach (string line in p.ModLines) w.WriteStringValue(line);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("inventory");
            foreach (var inv in sync.Inventory)
            {
                w.WriteStartObject();
                w.WriteNumber("sourceInventoryId", inv.SourceInventoryId);
                w.WriteNumber("itemId", inv.ItemId);
                w.WriteNumber("col", inv.Col);
                w.WriteNumber("row", inv.Row);
                w.WriteNumber("width", inv.Width);
                w.WriteNumber("height", inv.Height);
                w.WriteString("name", inv.Name);
                w.WriteString("baseName", inv.BaseName);
                w.WriteNumber("rarity", inv.Rarity);
                w.WriteBoolean("identified", inv.Identified);
                w.WriteString("iconPath", inv.IconPath);
                w.WriteString("placementRefusal", inv.PlacementRefusal);
                w.WriteStartArray("modLines");
                foreach (string line in inv.ModLines) w.WriteStringValue(line);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteNumber("activeCellsTotal", sync.ActiveCellsTotal);
            w.WriteNumber("occupiedCells", sync.OccupiedCells);
            w.WriteNumber("legacyPanelCount", sync.LegacyPanelCount);
            w.WriteStartArray("activeModSummary");
            foreach (string line in sync.ActiveModSummary) w.WriteStringValue(line);
            w.WriteEndArray();
            w.WriteString("statusMessage", sync.StatusMessage);
            w.WriteBoolean("succeeded", sync.Succeeded);
            w.WriteBoolean("openPanel", sync.OpenPanel);
            w.WriteNumber("mainInventoryId", sync.MainInventoryId);
            w.WriteBoolean("available", sync.Available);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static string SerializeToastJson(IdolBoardToast toast)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("title", toast.Title);
            w.WriteString("message", toast.Message);
            w.WriteString("severity", toast.Severity);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
