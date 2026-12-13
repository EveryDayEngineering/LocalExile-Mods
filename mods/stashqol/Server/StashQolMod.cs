using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.StashQol;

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
        "/stashqol [deposit [tab] | sort [expanded] | vendor <tab> [confirm] | maps [tab] [tier] | oils [tab] [stopTier] | affinity [list|add <pattern> <tab>|remove <pattern>|clear] | status | help]";

    private readonly NativeBridgeProtocol bridge = new();
    private readonly CancellationTokenSource lifetime = new();
    private StashQolEngine engine = null!;
    private StashQolSettings settings = null!;

    public void Load(IModContext mod)
    {
        settings = LoadSettings(mod);
        engine = new(settings, lifetime.Token);
        string id = mod.Manifest.Id;
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, (p, packet) => bridge.Handle(p, packet, Sync, Dispatch));
        GameEvents.AreaTick.Add(id, GameEvents.Always((p, _) => bridge.Replay(p, Sync)));
        GameEvents.PlayerLeaving.Add(id, (p, _) =>
        {
            bridge.Remove(p);
            engine.Forget(p);
            return Task.CompletedTask;
        });
        GameEvents.LevelUp.Add(id, LevelUp);
        GameEvents.Command(id, "stashqol", CommandUsage, HandleCommand);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        bridge.Clear();
        engine.Clear();
        lifetime.Dispose();
    }

    private Task Sync(Player p) => bridge.Ready(p) && !lifetime.IsCancellationRequested
        ? bridge.Send(p, engine.Sync(p), QolJson.Default.CustomAffinitySyncNotification)
        : Task.CompletedTask;

    private Task Toast(Player p, StashQolToastNotification note) =>
        bridge.Send(p, note, QolJson.Default.StashQolToastNotification);

    private async Task Dispatch(Player p, string type, string json)
    {
        if (lifetime.IsCancellationRequested || p.Closed || p.LeavingArea) return;
        var dto = QolJson.Default;
        T Read<T>(JsonTypeInfo<T> info) => JsonSerializer.Deserialize(json, info) ?? throw new JsonException();
        string feature = type switch
        {
            nameof(CaptureRequest) or nameof(RollUntilRegexRequest) => "regex",
            nameof(PobImportRequest) or nameof(PobClearPlanRequest) or nameof(PobToggleAutoApplyRequest) => "pob",
            nameof(VendorAllRequest) => "vendor",
            _ => "stash"
        };
        try
        {
            if (type == nameof(VendorAllRequest))
            {
                await Toast(p, await engine.Vendor(p, Read(dto.VendorAllRequest)));
                return;
            }
            if (type == nameof(CaptureRequest))
            {
                await bridge.Send(p, engine.CaptureTarget(p, Read(dto.CaptureRequest)), dto.CaptureNotification);
                return;
            }
            string result = type switch
            {
                nameof(DepositAllRequest) => await engine.Deposit(p, Read(dto.DepositAllRequest).Tab),
                nameof(InventorySortRequest) => await engine.Sort(p, Read(dto.InventorySortRequest)),
                nameof(UpgradeMapTiersRequest) => await engine.UpgradeMaps(p, Read(dto.UpgradeMapTiersRequest)),
                nameof(UpgradeBlightOilsRequest) => await engine.UpgradeOils(p, Read(dto.UpgradeBlightOilsRequest)),
                nameof(RollUntilRegexRequest) => await engine.RollUntilMatch(p, Read(dto.RollUntilRegexRequest)),
                nameof(BulkUseRequest) => await engine.BulkUse(p, Read(dto.BulkUseRequest)),
                nameof(PobImportRequest) => await engine.Import(p, Read(dto.PobImportRequest)),
                nameof(PobToggleAutoApplyRequest) => engine.Toggle(p, Read(dto.PobToggleAutoApplyRequest).Enabled),
                nameof(PobClearPlanRequest) => StashQolEngine.ClearPlan(p, Read(dto.PobClearPlanRequest)),
                _ => throw new JsonException()
            };
            if (feature == "pob") await Sync(p);
            await Toast(p, new(feature, "Stash QoL", result));
        }
        catch (JsonException) { await Toast(p, new(feature, "Stash QoL", "Invalid request. Check the client version.", "Error")); }
        catch (Refusal ex) { await Toast(p, new(feature, "Stash QoL", ex.Message, "Warning")); }
    }

    private async Task LevelUp(Player p, int previous, int current)
    {
        string? result;
        try { result = await engine.LevelUp(p, previous, current); }
        catch (Refusal ex) { result = ex.Message; }
        if (result is null) return;
        if (bridge.Ready(p)) await Toast(p, new("pob", "PoB Auto-Apply", result));
        else await Reply(p, result);
    }

    private static Task Reply(Player player, string message) => Client.For(player).SendChat($"[Stash QoL] {message}");

    private async Task HandleCommand(Player p, string[] args)
    {
        int? Number(int index) => args.Length <= index ? null :
            ushort.TryParse(args[index], out var value) ? value : throw new Refusal("Expected a non-negative number.");
        string sub = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
        try
        {
            string message;
            switch (sub)
            {
                case "deposit" when args.Length <= 2:
                    message = await engine.Deposit(p, engine.ChatTab(p, Number(1)));
                    break;
                case "sort" when args.Length == 1 || args is [_, "expanded"]:
                    message = await engine.Sort(p, new(args.Length == 2));
                    break;
                case "vendor" when args.Length == 2 || args is [_, _, "confirm"]:
                    var vendor = new VendorAllRequest(engine.ChatTab(p, Number(1)), args.Length == 3 ? "confirm" : null, Guid.NewGuid());
                    message = (await engine.Vendor(p, vendor, chat: true)).Message;
                    break;
                case "maps" when args.Length <= 3:
                    message = await engine.UpgradeMaps(p, new(engine.ChatTab(p, Number(1), StashRules.Map),
                        Number(2), settings.UpgradeCorruptedMaps));
                    break;
                case "oils":
                    bool hasTab = args.Length > 1 && ushort.TryParse(args[1], out _);
                    int start = hasTab ? 2 : 1;
                    message = await engine.UpgradeOils(p, new(engine.ChatTab(p, hasTab ? Number(1) : null, StashRules.Blight),
                        args.Length > start ? string.Join(' ', args.Skip(start)) : null));
                    break;
                case "affinity":
                    switch (args.ElementAtOrDefault(1)?.ToLowerInvariant() ?? "list")
                    {
                        case "add" when args.Length >= 4:
                            engine.EditRoutes(p, string.Join(' ', args[2..^1]).Trim('"'), (ushort)Number(args.Length - 1)!.Value);
                            break;
                        case "remove" when args.Length >= 3:
                            engine.EditRoutes(p, string.Join(' ', args[2..]).Trim('"'), null);
                            break;
                        case "clear" when args.Length == 2: engine.EditRoutes(p, null, null); break;
                        case "list": break;
                        default: throw new Refusal(CommandUsage);
                    }
                    await Sync(p);
                    var routes = engine.Routes(p);
                    message = routes.Count == 0 ? "No custom affinities." :
                        string.Join(", ", routes.Select(r => $"{r.Pattern}={r.TabIndex}"));
                    break;
                case "status":
                    var sync = engine.Sync(p);
                    message = $"LECE {(bridge.Ready(p) ? "connected" : "offline")}. Regex cap {sync.MaxRegexRolls}, " +
                        $"bulk cap {sync.BulkUseMaxActions}, vendor confirm {sync.VendorAllRequiresConfirmation}, " +
                        $"corrupted maps {sync.UpgradeCorruptedMaps}, {sync.Routes.Count} affinities, " +
                        $"PoB {sync.PlanNodes} nodes, auto-apply {sync.PlanAutoApply}.";
                    break;
                default: message = CommandUsage; break;
            }
            await Reply(p, message);
        }
        catch (Refusal ex) { await Reply(p, ex.Message); }
    }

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

}
