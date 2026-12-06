using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.LootTools;

/// <summary>
/// LocalExile Gateway <see cref="IMod"/> entry point for <c>loottools</c>:
/// <list type="bullet">
/// <item>Filter-aware Loot Magnet, AoE Pickup, and atomic Ground Loot Merger over LECE <c>HostRuleset 0xA0</c>.</item>
/// <item>Optional throttled <see cref="GameEvents.AreaTick"/> auto-merge for nearby partial ground stacks.</item>
/// <item>Graceful <c>/loottools</c> chat command fallback for vanilla clients without LECE.</item>
/// </list>
/// </summary>
public sealed class LootToolsMod : IMod, IDisposable
{
    sealed record RawSettings(
        int MagnetRadius = LootToolsProtocol.DefaultMagnetRadiusCells,
        int PickupRadius = LootToolsProtocol.DefaultPickupRadiusCells,
        int MergeRadius = LootToolsProtocol.DefaultMergeRadiusCells,
        int MaxBatchSize = LootToolsProtocol.MaxBatchEntityCount,
        bool AutoMergeEnabled = false,
        double AutoMergeIntervalSeconds = LootToolsProtocol.DefaultAutoMergeIntervalSeconds,
        bool ScopeMergeToFilter = false);

    const string CommandUsage = "/loottools magnet|pickup|merge|automerge [on|off]|status|help";

    readonly NativeBridgeProtocol _bridge = new();
    readonly List<IDisposable> _subscriptions = [];
    LootToolsService? _service;
    NativeBridgeProtocol.Handlers? _bridgeHandlers;
    bool _disposed;

    public void Load(IModContext mod)
    {
        LootToolsSettings settings = LoadSettings(mod);
        _service = new LootToolsService(settings);
        _bridgeHandlers = new NativeBridgeProtocol.Handlers(
            OnLootMagnet: HandleClientMagnetAsync,
            OnAoePickup: HandleClientPickupAsync,
            OnLootMerge: HandleClientMergeAsync,
            OnSetAutoMerge: HandleClientSetAutoMergeAsync);

        string id = mod.Manifest.Id;

        _subscriptions.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(id, HandleRulesetAction));
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving));
        _subscriptions.Add(GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTick)));
        _subscriptions.Add(GameEvents.Command(id, "loottools", CommandUsage, HandleCommand));

        mod.Log(string.Create(
            CultureInfo.InvariantCulture,
            $"Loaded Loot Tools (magnet={settings.MagnetRadius}, pickup={settings.PickupRadius}, merge={settings.MergeRadius}, maxBatch={settings.MaxBatchSize}, autoMerge={settings.AutoMergeEnabled} every {settings.AutoMergeIntervalSeconds:0.##}s)."));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (IDisposable sub in _subscriptions)
        {
            sub.Dispose();
        }

        _subscriptions.Clear();
        _bridge.Clear();
        _service?.Clear();
        _service = null;
        _bridgeHandlers = null;
    }

    Task<bool> HandleRulesetAction(Player player, byte[] message)
    {
        if (_bridgeHandlers is not { } handlers) return Task.FromResult(false);
        return _bridge.TryHandleRulesetActionAsync(player, message, handlers);
    }

    Task OnPlayerLeaving(Player player, string _)
    {
        if (player.Closed)
        {
            _bridge.Remove(player);
            _service?.RemovePlayer(player);
        }

        return Task.CompletedTask;
    }

    async Task OnAreaTick(Player player, double _)
    {
        if (_service is not { } service || player.Closed || player.LeavingArea || player.Paused)
            return;

        LootMergeOutcome? outcome = await service.OnAreaTickAsync(player).ConfigureAwait(false);
        if (outcome is { PilesRemoved: > 0 } && _bridge.IsPluginReady(player))
        {
            await _bridge.SendToastAsync(player, new LootToolsToastNotification(
                Feature: "loot_merge",
                Title: "Auto Loot Merge",
                Message: outcome.Message,
                Severity: "Success",
                AffectedCount: outcome.GroupsMerged,
                MergedPilesRemoved: outcome.PilesRemoved,
                MergedPilesCreated: outcome.PilesCreated)).ConfigureAwait(false);
        }
    }

    async Task HandleClientMagnetAsync(Player player, LootMagnetRequest request)
    {
        if (_service is not { } service) return;
        LootMagnetOutcome outcome = await service.ExecuteLootMagnetAsync(player, request.EntityIds, request.RadiusCells).ConfigureAwait(false);
        await _bridge.SendToastAsync(player, new LootToolsToastNotification(
            Feature: "loot_magnet",
            Title: "Loot Magnet",
            Message: outcome.Message,
            Severity: outcome.RelocatedCount > 0 ? "Success" : outcome.Success ? "Info" : "Warning",
            AffectedCount: outcome.RelocatedCount)).ConfigureAwait(false);
    }

    async Task HandleClientPickupAsync(Player player, AoePickupRequest request)
    {
        if (_service is not { } service) return;
        AoePickupOutcome outcome = await service.ExecuteAoePickupAsync(player, request.EntityIds, request.RadiusCells).ConfigureAwait(false);
        string severity = !outcome.Success
            ? "Warning"
            : outcome.InventoryFullSkipped > 0
                ? "Warning"
                : (outcome.PickedItemCount > 0 || outcome.GoldPickedTotal > 0 ? "Success" : "Info");
        await _bridge.SendToastAsync(player, new LootToolsToastNotification(
            Feature: "aoe_pickup",
            Title: "AoE Pickup",
            Message: outcome.Message,
            Severity: severity,
            AffectedCount: outcome.PickedItemCount,
            GoldPicked: outcome.GoldPickedTotal,
            InventoryFullSkipped: outcome.InventoryFullSkipped)).ConfigureAwait(false);
    }

    async Task HandleClientMergeAsync(Player player, LootMergeRequest request)
    {
        if (_service is not { } service) return;
        LootMergeOutcome outcome = await service.ExecuteLootMergeAsync(player, request.EntityIds, request.RadiusCells, request.IsAutoMerge).ConfigureAwait(false);
        if (request.IsAutoMerge && outcome.PilesRemoved == 0)
            return;

        await _bridge.SendToastAsync(player, new LootToolsToastNotification(
            Feature: "loot_merge",
            Title: request.IsAutoMerge ? "Auto Loot Merge" : "Loot Merger",
            Message: outcome.Message,
            Severity: outcome.PilesRemoved > 0 ? "Success" : outcome.Success ? "Info" : "Warning",
            AffectedCount: outcome.GroupsMerged,
            MergedPilesRemoved: outcome.PilesRemoved,
            MergedPilesCreated: outcome.PilesCreated)).ConfigureAwait(false);
    }

    Task HandleClientSetAutoMergeAsync(Player player, LootToolsSetAutoMergeRequest request)
    {
        _service?.SetAutoMerge(player, request.Enabled, request.RadiusCells);
        return Task.CompletedTask;
    }

    async Task HandleCommand(Player player, string[] args)
    {
        if (_service is not { } service) return;

        string sub = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status";
        switch (sub)
        {
            case "magnet":
            {
                int radius = ParseOptionalRadius(args, 1, service.Settings.MagnetRadius);
                LootMagnetOutcome outcome = await service.ExecuteLootMagnetAsync(player, entityIds: null, radius).ConfigureAwait(false);
                await Client.For(player).SendChat($"[Loot Tools] {outcome.Message}").ConfigureAwait(false);
                return;
            }

            case "pickup":
            {
                int radius = ParseOptionalRadius(args, 1, service.Settings.PickupRadius);
                AoePickupOutcome outcome = await service.ExecuteAoePickupAsync(player, entityIds: null, radius).ConfigureAwait(false);
                await Client.For(player).SendChat($"[Loot Tools] {outcome.Message}").ConfigureAwait(false);
                return;
            }

            case "merge":
            {
                int radius = ParseOptionalRadius(args, 1, service.Settings.MergeRadius);
                LootMergeOutcome outcome = await service.ExecuteLootMergeAsync(player, entityIds: null, radius, isAutoMerge: false).ConfigureAwait(false);
                await Client.For(player).SendChat($"[Loot Tools] {outcome.Message}").ConfigureAwait(false);
                return;
            }

            case "automerge":
            {
                bool current = service.IsAutoMergeEnabledFor(player);
                bool next;
                if (args.Length < 2)
                {
                    next = !current;
                }
                else
                {
                    string arg = args[1].Trim().ToLowerInvariant();
                    if (arg is "on" or "true" or "1" or "enable")
                        next = true;
                    else if (arg is "off" or "false" or "0" or "disable")
                        next = false;
                    else
                    {
                        await Client.For(player).SendChat("[Loot Tools] Usage: /loottools automerge [on|off]").ConfigureAwait(false);
                        return;
                    }
                }

                service.SetAutoMerge(player, next);
                await Client.For(player).SendChat($"[Loot Tools] Auto-merge {(next ? "enabled" : "disabled")} (radius {service.GetMergeRadiusFor(player)} cells).").ConfigureAwait(false);
                return;
            }

            case "status":
            {
                LootToolsSettings cfg = service.Settings;
                NativeBridgeProtocol.ClientStatus? status = _bridge.StatusOf(player);
                string clientState = status is { HasLootToolsPlugin: true }
                    ? "LECE plugin connected (filter-aware)"
                    : status is { HasNativeHost: true }
                        ? "LECE host connected (loottools client plugin not loaded)"
                        : "vanilla client (radius-based /loottools commands)";
                bool autoMerge = service.IsAutoMergeEnabledFor(player);
                await Client.For(player).SendChat(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Loot Tools] magnet={cfg.MagnetRadius}, pickup={cfg.PickupRadius}, merge={service.GetMergeRadiusFor(player)}, maxBatch={cfg.MaxBatchSize}, autoMerge={(autoMerge ? "on" : "off")} ({cfg.AutoMergeIntervalSeconds:0.##}s) | client: {clientState}."))
                    .ConfigureAwait(false);
                return;
            }

            default:
                await Client.For(player).SendChat($"[Loot Tools] Commands: {CommandUsage}").ConfigureAwait(false);
                return;
        }
    }

    static int ParseOptionalRadius(string[] args, int index, int fallback)
    {
        if (args.Length > index && int.TryParse(args[index].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            return Math.Clamp(parsed, LootToolsProtocol.MinRadiusCells, LootToolsProtocol.MaxRadiusCells);
        return fallback;
    }

    static LootToolsSettings LoadSettings(IModContext mod)
    {
        try
        {
            RawSettings raw = mod.Settings<RawSettings>();
            return new LootToolsSettings(
                MagnetRadius: Math.Clamp(raw.MagnetRadius, LootToolsProtocol.MinRadiusCells, LootToolsProtocol.MaxRadiusCells),
                PickupRadius: Math.Clamp(raw.PickupRadius, LootToolsProtocol.MinRadiusCells, LootToolsProtocol.MaxRadiusCells),
                MergeRadius: Math.Clamp(raw.MergeRadius, LootToolsProtocol.MinRadiusCells, LootToolsProtocol.MaxRadiusCells),
                MaxBatchSize: Math.Clamp(raw.MaxBatchSize, 1, LootToolsProtocol.MaxBatchEntityCount),
                AutoMergeEnabled: raw.AutoMergeEnabled,
                AutoMergeIntervalSeconds: Math.Clamp(raw.AutoMergeIntervalSeconds, LootToolsProtocol.MinAutoMergeIntervalSeconds, LootToolsProtocol.MaxAutoMergeIntervalSeconds),
                ScopeMergeToFilter: raw.ScopeMergeToFilter);
        }
        catch (Exception ex)
        {
            mod.Log($"Using default settings ({ex.Message}).");
            return new LootToolsSettings();
        }
    }
}
