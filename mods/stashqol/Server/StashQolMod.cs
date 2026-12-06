using System.Collections.Concurrent;
using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.StashQol;

/// <summary>
/// LocalExile Gateway <see cref="IMod"/> entry point for <c>stashqol</c>.
/// Bridges optional LECE client messages over zero-dependency <see cref="NativeBridgeProtocol"/> (<c>HostRuleset 0xA0</c>),
/// auto-allocates planned PoB passives on <see cref="GameEvents.LevelUp"/>, and exposes <c>/stashqol</c>
/// for graceful vanilla-client usage without LECE.
/// </summary>
public sealed class StashQolMod : IMod, IDisposable
{
    sealed record RawSettings(
        int MaxRegexRolls = 500,
        bool VendorAllRequiresConfirmation = true,
        int BulkUseMaxActions = 200,
        bool PobAutoApplyOnLevelUp = true,
        bool UpgradeCorruptedMaps = false,
        List<string>? CustomAffinityRoutes = null);

    private const string CommandUsage =
        "/stashqol [deposit [tab] | sort | vendor <tab> [confirm] | maps [tab] [tier] | oils [tab] [stopTier] | affinity [list|add <pattern> <tab>|remove <pattern>|clear] | status | help]";

    private readonly NativeBridgeProtocol _bridge = new();
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ConcurrentDictionary<string, int> _pendingChatVendorConfirm = new(StringComparer.Ordinal);

    private LocalExileStashQolBackend? _backend;
    private StashQolEngine? _engine;
    private StatDescriptions? _statDescriptions;
    private bool _disposed;

    public void Load(IModContext mod)
    {
        _statDescriptions = TryLoadStatDescriptions(mod.Log);
        StashQolSettings settings = LoadSettings(mod);

        _backend = new LocalExileStashQolBackend(_statDescriptions, mod.Log);
        _engine = new StashQolEngine(_backend, settings);

        string id = mod.Manifest.Id;
        _subscriptions.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(id, HandleRulesetAction));
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving));
        _subscriptions.Add(GameEvents.LevelUp.Add(id, OnLevelUp));
        _subscriptions.Add(GameEvents.Command(id, "stashqol", CommandUsage, HandleCommand));

        int routeCount = settings.CustomAffinityRoutes?.Count ?? 0;
        mod.Log($"Loaded Stash QoL (maxRegexRolls={settings.MaxRegexRolls}, vendorConfirm={settings.VendorAllRequiresConfirmation}, bulkMax={settings.BulkUseMaxActions}, pobAutoApply={settings.PobAutoApplyOnLevelUp}, upgradeCorruptedMaps={settings.UpgradeCorruptedMaps}, customAffinities={routeCount}).");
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
        _pendingChatVendorConfirm.Clear();
        _bridge.Clear();
        _engine?.Clear();
        _engine = null;
        _backend = null;
        _statDescriptions = null;
    }

    private Task<bool> HandleRulesetAction(Player player, byte[] message)
    {
        if (_disposed || _engine is null) return Task.FromResult(false);
        return _bridge.TryHandleRulesetActionAsync(
            player,
            message,
            HandleClientMessageAsync,
            OnClientPluginHandshakeAsync);
    }

    private Task OnClientPluginHandshakeAsync(Player player)
    {
        if (_disposed || _engine is null) return Task.CompletedTask;
        IReadOnlyList<CustomAffinityRouteRule> routes = _engine.GetEffectiveAffinityRoutes(player);
        return routes.Count > 0
            ? _bridge.SendCustomAffinitiesAsync(player, routes)
            : Task.CompletedTask;
    }

    private async Task HandleClientMessageAsync(Player player, string messageType, string payloadJson)
    {
        if (_disposed || _engine is not { } engine) return;

        switch (messageType)
        {
            case nameof(DepositAllRequest):
            {
                DepositAllRequest req = NativeBridgeProtocol.ReadDepositAllRequest(payloadJson) ?? new DepositAllRequest(null);
                DepositAllOutcome outcome = engine.ExecuteDepositAll(player, req);
                await SendToastAsync(player, "deposit_all", "Deposit All", outcome.Message, outcome.Success ? "Success" : "Warning", outcome.DepositedCount).ConfigureAwait(false);
                break;
            }
            case nameof(VendorAllRequest):
            {
                VendorAllRequest req = NativeBridgeProtocol.ReadVendorAllRequest(payloadJson) ?? new VendorAllRequest(-1);
                VendorAllOutcome outcome = engine.ExecuteVendorAll(player, req);
                string severity = outcome.RequiresConfirmation ? "Warning" : outcome.Success ? "Success" : "Error";
                await SendToastAsync(
                    player,
                    "vendor_all",
                    "Vendor All",
                    outcome.Message,
                    severity,
                    outcome.SoldCount,
                    outcome.RequiresConfirmation,
                    outcome.RequiresConfirmation ? req.TabIndex : null).ConfigureAwait(false);
                break;
            }
            case nameof(InventorySortRequest):
            {
                InventorySortRequest req = NativeBridgeProtocol.ReadInventorySortRequest(payloadJson) ?? new InventorySortRequest();
                InventorySortOutcome outcome = engine.ExecuteInventorySort(player, req);
                await SendToastAsync(player, "inventory_sort", "Inventory Sort", outcome.Message, outcome.Success ? "Success" : "Warning", outcome.MovedCount).ConfigureAwait(false);
                break;
            }
            case nameof(UpgradeMapTiersRequest):
            {
                UpgradeMapTiersRequest req = NativeBridgeProtocol.ReadUpgradeMapTiersRequest(payloadJson) ?? new UpgradeMapTiersRequest(-1);
                MapUpgradeOutcome outcome = engine.ExecuteMapTierUpgrades(player, req);
                await SendToastAsync(player, "upgrade_maps", "Map Upgrade 3->1", outcome.Message, outcome.Success && outcome.UpgradedCount > 0 ? "Success" : "Info", outcome.UpgradedCount).ConfigureAwait(false);
                break;
            }
            case nameof(UpgradeBlightOilsRequest):
            {
                UpgradeBlightOilsRequest req = NativeBridgeProtocol.ReadUpgradeBlightOilsRequest(payloadJson) ?? new UpgradeBlightOilsRequest(-1);
                BlightOilUpgradeOutcome outcome = engine.ExecuteBlightOilUpgrades(player, req);
                await SendToastAsync(player, "upgrade_oils", "Blight Oils", outcome.Message, outcome.Success && outcome.TotalUpgrades > 0 ? "Success" : "Info", outcome.TotalUpgrades).ConfigureAwait(false);
                break;
            }
            case nameof(RollUntilRegexRequest):
            {
                RollUntilRegexRequest req = NativeBridgeProtocol.ReadRollUntilRegexRequest(payloadJson)
                    ?? new RollUntilRegexRequest(0, 0, 0, 0, StashQolProtocol.ChaosOrbMetadata, string.Empty);
                RegexRollOutcome outcome = engine.ExecuteRollUntilRegex(player, req);
                string severity = outcome.Matched ? "Success" : outcome.Success ? "Warning" : "Error";
                await SendToastAsync(player, "regex_roll", "Regex Roller", outcome.Message, severity, outcome.RollsUsed).ConfigureAwait(false);
                break;
            }
            case nameof(BulkUseRequest):
            {
                BulkUseRequest req = NativeBridgeProtocol.ReadBulkUseRequest(payloadJson)
                    ?? new BulkUseRequest(0, 0, 0, 0, string.Empty, 0);
                BulkUseOutcome outcome = await engine.ExecuteBulkUseAsync(player, req).ConfigureAwait(false);
                await SendToastAsync(player, "bulk_use", "Bulk Stack Use", outcome.Message, outcome.Success ? "Success" : "Warning", outcome.ActionsExecuted).ConfigureAwait(false);
                break;
            }
            case nameof(PobImportRequest):
            {
                PobImportRequest req = NativeBridgeProtocol.ReadPobImportRequest(payloadJson) ?? new PobImportRequest(string.Empty);
                PobApplyOutcome outcome = await engine.ImportAndApplyPobPlanAsync(player, req).ConfigureAwait(false);
                await SendToastAsync(player, "pob_passives", "PoB Passives", outcome.Message, outcome.Success ? "Success" : "Error", outcome.AllocatedNodes.Count).ConfigureAwait(false);
                break;
            }
            case nameof(PobToggleAutoApplyRequest):
            {
                PobToggleAutoApplyRequest req = NativeBridgeProtocol.ReadPobToggleAutoApplyRequest(payloadJson) ?? new PobToggleAutoApplyRequest(true);
                engine.SetPobAutoApply(player, req.Enabled);
                await SendToastAsync(player, "pob_passives", "PoB Auto-Apply", req.Enabled ? "Enabled auto-apply on level up." : "Disabled auto-apply on level up.", "Info").ConfigureAwait(false);
                break;
            }
            case nameof(PobClearPlanRequest):
            {
                engine.ClearPobPlan(player);
                await SendToastAsync(player, "pob_passives", "PoB Passives", "Cleared stored PoB passive plan.", "Info").ConfigureAwait(false);
                break;
            }
        }
    }

    private async Task OnLevelUp(Player player, int prevLevel, int newLevel)
    {
        if (_disposed || _engine is not { } engine) return;
        PobApplyOutcome outcome = await engine.OnLevelUpAsync(player, prevLevel, newLevel).ConfigureAwait(false);
        if (outcome.AllocatedNodes.Count == 0) return;

        if (_bridge.IsPluginReady(player))
        {
            await SendToastAsync(
                player,
                "pob_passives",
                $"Level {newLevel} Auto-Passives",
                outcome.Message,
                "Success",
                outcome.AllocatedNodes.Count).ConfigureAwait(false);
        }
        else
        {
            await Client.For(player).SendChat($"[Stash QoL] {outcome.Message}").ConfigureAwait(false);
        }
    }

    private Task OnPlayerLeaving(Player player, string reason)
    {
        _ = reason;
        if (player.Closed)
        {
            string connKey = LocalExileStashQolBackend.ConnectionKeyOf(player);
            _bridge.Remove(player);
            _pendingChatVendorConfirm.TryRemove(connKey, out _);
            _engine?.OnPlayerLeft(connKey);
        }

        return Task.CompletedTask;
    }

    private async Task HandleCommand(Player player, string[] args)
    {
        if (_disposed || _engine is not { } engine) return;
        string sub = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "help";

        switch (sub)
        {
            case "deposit":
            {
                int? fallbackTab = args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tab)
                    ? tab
                    : null;
                DepositAllOutcome outcome = engine.ExecuteDepositAll(player, new DepositAllRequest(fallbackTab, RespectAffinities: true));
                await ReplyAsync(player, outcome.Message).ConfigureAwait(false);
                break;
            }
            case "sort":
            {
                InventorySortOutcome outcome = engine.ExecuteInventorySort(player, new InventorySortRequest());
                await ReplyAsync(player, outcome.Message).ConfigureAwait(false);
                break;
            }
            case "vendor":
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tabIndex))
                {
                    await ReplyAsync(player, "Usage: /stashqol vendor <tabIndex> [confirm]").ConfigureAwait(false);
                    return;
                }

                string connKey = LocalExileStashQolBackend.ConnectionKeyOf(player);
                bool explicitConfirm = args.Length > 2 && args[2].Equals("confirm", StringComparison.OrdinalIgnoreCase);
                bool latchedConfirm = _pendingChatVendorConfirm.TryGetValue(connKey, out int pendingTab) && pendingTab == tabIndex;
                bool confirmed = explicitConfirm || latchedConfirm;

                VendorAllOutcome outcome = engine.ExecuteVendorAll(player, new VendorAllRequest(tabIndex, confirmed));
                if (outcome.RequiresConfirmation)
                {
                    _pendingChatVendorConfirm[connKey] = tabIndex;
                    await ReplyAsync(player, $"{outcome.Message} Run '/stashqol vendor {tabIndex} confirm' (or repeat the command) to sell.").ConfigureAwait(false);
                }
                else
                {
                    _pendingChatVendorConfirm.TryRemove(connKey, out _);
                    await ReplyAsync(player, outcome.Message).ConfigureAwait(false);
                }

                break;
            }
            case "maps":
            {
                int mapTab = -1;
                int? specificTier = null;
                if (args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTab))
                {
                    mapTab = parsedTab;
                }

                if (args.Length > 2 && int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTier))
                {
                    specificTier = parsedTier;
                }

                MapUpgradeOutcome outcome = engine.ExecuteMapTierUpgrades(player, new UpgradeMapTiersRequest(mapTab, specificTier, IncludeCorrupted: false));
                await ReplyAsync(player, outcome.Message).ConfigureAwait(false);
                break;
            }
            case "oils":
            {
                int blightTab = -1;
                string? stopTier = null;
                if (args.Length > 1)
                {
                    if (int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTab))
                    {
                        blightTab = parsedTab;
                        if (args.Length > 2)
                        {
                            stopTier = string.Join(" ", args.Skip(2)).Trim();
                        }
                    }
                    else
                    {
                        stopTier = string.Join(" ", args.Skip(1)).Trim();
                    }
                }

                BlightOilUpgradeOutcome outcome = engine.ExecuteBlightOilUpgrades(player, new UpgradeBlightOilsRequest(blightTab, stopTier));
                await ReplyAsync(player, outcome.Message).ConfigureAwait(false);
                break;
            }
            case "affinity":
            {
                await HandleAffinityCommandAsync(player, engine, args.Skip(1).ToArray()).ConfigureAwait(false);
                break;
            }
            case "status":
            {
                StashQolSettings cfg = engine.Settings;
                var status = _bridge.StatusOf(player);
                string clientState = status is { HasStashQolPlugin: true }
                    ? "LECE stashqol plugin connected"
                    : status is { HasNativeHost: true }
                        ? "LECE host connected (stashqol client plugin not loaded)"
                        : "vanilla client (using /stashqol chat commands)";
                QolPobPlan? plan = engine.GetPobPlan(player);
                string pobState = plan is null
                    ? "none"
                    : $"{plan.Nodes.Count} nodes (auto-apply={(plan.AutoApplyOnLevelUp ? "ON" : "OFF")})";
                IReadOnlyList<CustomAffinityRouteRule> routes = engine.GetEffectiveAffinityRoutes(player);

                await ReplyAsync(player, string.Create(
                    CultureInfo.InvariantCulture,
                    $"maxRegexRolls={cfg.MaxRegexRolls}, vendorConfirm={cfg.VendorAllRequiresConfirmation}, bulkMax={cfg.BulkUseMaxActions}, pobAutoApply={cfg.PobAutoApplyOnLevelUp}, upgradeCorruptedMaps={cfg.UpgradeCorruptedMaps} | PoB: {pobState} | custom affinities: {routes.Count} | client: {clientState}."))
                    .ConfigureAwait(false);
                break;
            }
            default:
            {
                await ReplyAsync(player, CommandUsage).ConfigureAwait(false);
                break;
            }
        }
    }

    private async Task HandleAffinityCommandAsync(Player player, StashQolEngine engine, string[] args)
    {
        string action = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "list";
        switch (action)
        {
            case "add":
            {
                if (args.Length < 3 || !ushort.TryParse(args[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort tabIndex))
                {
                    await ReplyAsync(player, "Usage: /stashqol affinity add <ItemClassOrBaseName> <tabIndex>").ConfigureAwait(false);
                    return;
                }

                string pattern = string.Join(" ", args.Skip(1).Take(args.Length - 2)).Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    await ReplyAsync(player, "Usage: /stashqol affinity add <ItemClassOrBaseName> <tabIndex>").ConfigureAwait(false);
                    return;
                }

                IReadOnlyList<CustomAffinityRouteRule> updated = engine.AddOrUpdateAffinityRoute(player, pattern, tabIndex);
                if (_bridge.IsPluginReady(player))
                {
                    await _bridge.SendCustomAffinitiesAsync(player, updated).ConfigureAwait(false);
                }

                await ReplyAsync(player, $"Added custom affinity: {CustomAffinityMatcher.NormalizePattern(pattern)} -> tab {tabIndex}.").ConfigureAwait(false);
                break;
            }
            case "remove":
            {
                if (args.Length < 2)
                {
                    await ReplyAsync(player, "Usage: /stashqol affinity remove <ItemClassOrBaseName>").ConfigureAwait(false);
                    return;
                }

                string pattern = string.Join(" ", args.Skip(1)).Trim().Trim('"');
                var (removed, updated) = engine.RemoveAffinityRoute(player, pattern);
                if (removed && _bridge.IsPluginReady(player))
                {
                    await _bridge.SendCustomAffinitiesAsync(player, updated).ConfigureAwait(false);
                }

                await ReplyAsync(player, removed ? $"Removed custom affinity for '{pattern}'." : $"No custom affinity found for '{pattern}'.").ConfigureAwait(false);
                break;
            }
            case "clear":
            {
                IReadOnlyList<CustomAffinityRouteRule> updated = engine.ClearAffinityRoutes(player);
                if (_bridge.IsPluginReady(player))
                {
                    await _bridge.SendCustomAffinitiesAsync(player, updated).ConfigureAwait(false);
                }

                await ReplyAsync(player, "Cleared custom stash affinity routes for this session.").ConfigureAwait(false);
                break;
            }
            default:
            {
                IReadOnlyList<CustomAffinityRouteRule> routes = engine.GetEffectiveAffinityRoutes(player);
                if (routes.Count == 0)
                {
                    await ReplyAsync(player, "No custom affinity routes configured. Add one with /stashqol affinity add <Class> <tabIndex> or in settings.json.").ConfigureAwait(false);
                    return;
                }

                string summary = string.Join(", ", routes.Select(r => $"{r.Pattern}={r.TabIndex}"));
                await ReplyAsync(player, $"Custom affinity routes: {summary}.").ConfigureAwait(false);
                break;
            }
        }
    }

    private Task SendToastAsync(
        Player player,
        string feature,
        string title,
        string message,
        string severity,
        int affectedCount = 0,
        bool requiresConfirmation = false,
        int? pendingTabIndex = null) =>
        _bridge.SendToastAsync(player, new StashQolToastNotification(
            feature,
            title,
            message,
            severity,
            affectedCount,
            requiresConfirmation,
            pendingTabIndex));

    private static Task ReplyAsync(Player player, string message) =>
        Client.For(player).SendChat($"[Stash QoL] {message}");

    private static StashQolSettings LoadSettings(IModContext mod)
    {
        try
        {
            RawSettings raw = mod.Settings<RawSettings>();
            List<CustomAffinityRouteRule> routes = [];
            if (raw.CustomAffinityRoutes is { Count: > 0 } configured)
            {
                foreach (string entry in configured)
                {
                    if (CustomAffinityMatcher.TryParseEntry(entry, out CustomAffinityRouteRule rule))
                    {
                        routes.RemoveAll(r => r.Pattern.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase));
                        routes.Add(rule);
                    }
                    else if (!string.IsNullOrWhiteSpace(entry))
                    {
                        mod.Log($"Ignoring invalid customAffinityRoutes entry '{entry}' (expected 'Pattern=TabIndex').");
                    }
                }
            }

            return new StashQolSettings(
                MaxRegexRolls: Math.Clamp(raw.MaxRegexRolls, 1, StashQolProtocol.MaxRegexRollsHardCap),
                VendorAllRequiresConfirmation: raw.VendorAllRequiresConfirmation,
                BulkUseMaxActions: Math.Clamp(raw.BulkUseMaxActions, 1, StashQolProtocol.MaxBulkUseHardCap),
                PobAutoApplyOnLevelUp: raw.PobAutoApplyOnLevelUp,
                UpgradeCorruptedMaps: raw.UpgradeCorruptedMaps,
                CustomAffinityRoutes: routes);
        }
        catch (Exception ex)
        {
            mod.Log($"Using default settings ({ex.Message}).");
            return new StashQolSettings();
        }
    }

    private static StatDescriptions? TryLoadStatDescriptions(Action<string> log)
    {
        try
        {
            return StatDescriptions.Load();
        }
        catch (Exception ex)
        {
            log($"StatDescriptions unavailable: {ex.Message}");
            return null;
        }
    }
}
