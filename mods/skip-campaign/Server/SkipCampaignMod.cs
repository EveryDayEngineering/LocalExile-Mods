using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace LocalExile.Mods.SkipCampaign;

/// <summary>
/// LocalExile Gateway <see cref="IMod"/> entry point for <c>skip-campaign</c>:
/// <list type="bullet">
/// <item>Subscribes to <see cref="GameEvents.CharacterCreated"/> so characters created with the LECE
/// <c>Skip Campaign</c> option (<c>|nm:skip_campaign=1</c>) spawn directly in the configured town at endgame level
/// with <c>SuppressStartKit = true</c> and zero Twilight Strand flash.</item>
/// <item>Applies staged, idempotent one-time campaign progression on first <see cref="GameEvents.PlayerEntered"/>
/// (Kitava resistance penalties, Pantheon gods, Lilly Roth unlock, campaign passive/refund books, waypoints,
/// refund points, ascendancy trials &amp; quest tracker flags, and atomic receipt-guarded starting gold).</item>
/// <item>Coordinates <c>HostRuleset 0xA0</c> with <c>GatewayBridgeBus</c>, pushes configured destination metadata,
/// queues arrival notices by character GUID across area transitions, and provides <c>/skipcampaign [status|apply]</c>
/// as a graceful vanilla-client fallback.</item>
/// </list>
/// </summary>
public sealed class SkipCampaignMod : IMod, IDisposable
{
    sealed record RawSettings(
        bool Enabled = true,
        bool RequireLeagueCompletion = false,
        string StartingAreaId = SkipCampaignProtocol.DefaultStartingAreaId,
        int StartingLevel = SkipCampaignProtocol.DefaultStartingLevel,
        bool GrantCampaignPassiveBooks = true,
        bool GrantAscendancyTrials = true,
        long StartingGold = SkipCampaignProtocol.DefaultStartingGold,
        ushort RefundPoints = SkipCampaignProtocol.DefaultRefundPoints);

    readonly NativeBridgeProtocol _bridge;
    SkipCampaignHandler? _handler;
    bool _disposed;

    public SkipCampaignMod()
    {
        _bridge = new NativeBridgeProtocol(BuildConfigSync);
    }

    public void Load(IModContext mod)
    {
        SkipCampaignSettings settings = LoadSettings(mod);
        _handler = new SkipCampaignHandler(
            settings,
            new LocalExileEligibilitySource(),
            mod.Log,
            persistPending: PersistPendingRecord,
            resolveAreaDisplayName: ResolveAreaDisplayName);

        string id = mod.Manifest.Id;

        GameEvents.CharacterCreated.Add(id, OnCharacterCreated);
        GameEvents.PlayerEntered.Add(id, OnPlayerEntered);
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, HandleRulesetAction);
        GameEvents.Command(id, "skipcampaign",
            "/skipcampaign [status | apply] (Skip Campaign status and vanilla-client fallback)",
            HandleCommand);

        mod.Log($"Loaded Skip Campaign (enabled={settings.Enabled}, requireLeagueCompletion={settings.RequireLeagueCompletion}, start={settings.StartingAreaId} Lv.{settings.StartingLevel}, passiveBooks={settings.GrantCampaignPassiveBooks}, ascendancyTrials={settings.GrantAscendancyTrials}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bridge.Clear();
        _handler = null;
    }

    SkipCampaignConfigSync? BuildConfigSync()
    {
        if (_handler is not { } handler) return null;
        SkipCampaignSettings cfg = handler.Settings;
        return new SkipCampaignConfigSync(
            Enabled: cfg.Enabled,
            StartingAreaId: cfg.StartingAreaId,
            StartingAreaName: ResolveAreaDisplayName(cfg.StartingAreaId),
            StartingLevel: cfg.StartingLevel,
            RequireLeagueCompletion: cfg.RequireLeagueCompletion);
    }

    Task OnCharacterCreated(CharacterCreatedContext ctx)
    {
        if (_handler is not { } handler) return Task.CompletedTask;

        SkipCampaignCharacterCreatedEffect effect = handler.OnCharacterCreated(
            new SkipCampaignCharacterCreatedInput(
                Account: ctx.Account,
                CharacterId: ctx.CharacterId,
                CharacterName: ctx.Name,
                League: ctx.League,
                Hardcore: ctx.Hardcore,
                Ssf: ctx.Ssf,
                CreationOptions: ctx.CreationOptions));

        if (effect.Applied)
        {
            ctx.StartingAreaId = effect.StartingAreaId;
            ctx.StartingLevel = effect.StartingLevel;
            ctx.SuppressStartKit = effect.SuppressStartKit;
        }

        return Task.CompletedTask;
    }

    async Task OnPlayerEntered(Player player)
    {
        if (_handler is not { } handler) return;

        if (player.Character.Id is { } id && handler.TakeDenial(id) is { } denial)
        {
            await Client.For(player).SendChat($"[Skip Campaign] Not applied: {denial}").ConfigureAwait(false);
            await _bridge.EnsureConfigSyncedAsync(player).ConfigureAwait(false);
            return;
        }

        var adapter = new LocalExilePlayerWorldAdapter(player, Program.WorldOf(player));
        SkipCampaignFirstEnterResult result = await handler.OnFirstEnterAsync(adapter).ConfigureAwait(false);
        if (result.Applied && result.Notice is { } notice)
        {
            if (_bridge.IsPluginReady(player) && !player.LeavingArea)
            {
                await _bridge.SendAppliedNoticeAsync(player, notice).ConfigureAwait(false);
            }
            else
            {
                _bridge.QueueNotice(player.Character.Id, player.Character.Name, notice, deferChatSummary: false);
            }

            await Client.For(player).SendChat(FormatChatSummary(notice)).ConfigureAwait(false);
        }
        else
        {
            if (_bridge.TakeDeferredChatSummary(player) is { } deferredNotice)
            {
                await Client.For(player).SendChat(FormatChatSummary(deferredNotice)).ConfigureAwait(false);
            }

            await _bridge.TryDeliverQueuedNoticeAsync(player).ConfigureAwait(false);
        }

        await _bridge.EnsureConfigSyncedAsync(player).ConfigureAwait(false);
    }

    Task OnPlayerLeaving(Player player, string _)
    {
        _bridge.Remove(player, clearBus: player.Closed);
        return Task.CompletedTask;
    }

    Task<bool> HandleRulesetAction(Player player, byte[] message) =>
        _bridge.TryHandleRulesetActionAsync(player, message);

    async Task HandleCommand(Player player, string[] args)
    {
        if (_handler is not { } handler) return;

        string sub = args.Length > 0 ? args[0].Trim() : string.Empty;
        if (string.Equals(sub, "apply", StringComparison.OrdinalIgnoreCase))
        {
            var adapter = new LocalExilePlayerWorldAdapter(player, Program.WorldOf(player));
            SkipCampaignFirstEnterResult result = await handler.ApplyDirectAsync(adapter).ConfigureAwait(false);

            if (result.TravelRetried)
            {
                string destName = ResolveAreaDisplayName(result.TravelTargetAreaId ?? handler.Settings.StartingAreaId);
                await Client.For(player).SendChat($"[Skip Campaign] Retrying travel to {destName}...").ConfigureAwait(false);
                return;
            }

            if (!result.Applied)
            {
                string reason = result.TravelFailure ?? result.DenialReason ?? (result.AlreadyFinalized
                    ? "Campaign skip has already been applied to this character."
                    : "Campaign skip was not applied.");
                await Client.For(player).SendChat($"[Skip Campaign] {reason}").ConfigureAwait(false);
                return;
            }

            if (result.Notice is { } notice)
            {
                if (result.TravelInitiated || player.LeavingArea)
                {
                    // Destination travel is already in flight (LeavingArea == true): queue both the LECE
                    // toast and chat summary keyed by character GUID so they deliver cleanly after arrival.
                    _bridge.QueueNotice(player.Character.Id, player.Character.Name, notice, deferChatSummary: true);
                }
                else
                {
                    if (_bridge.IsPluginReady(player))
                    {
                        await _bridge.SendAppliedNoticeAsync(player, notice).ConfigureAwait(false);
                    }
                    else
                    {
                        _bridge.QueueNotice(player.Character.Id, player.Character.Name, notice, deferChatSummary: false, requireDestinationMatch: false);
                    }

                    await Client.For(player).SendChat(FormatChatSummary(notice)).ConfigureAwait(false);
                }
            }

            if (result.TravelFailure is { } travelFailure)
            {
                await Client.For(player).SendChat($"[Skip Campaign] {travelFailure}").ConfigureAwait(false);
            }

            return;
        }

        SkipCampaignSettings cfg = handler.Settings;
        var status = _bridge.StatusOf(player);
        string clientState = status is { HasSkipCampaignPlugin: true }
            ? "LECE plugin connected"
            : status is { HasNativeHost: true }
                ? "LECE host connected (skip-campaign client plugin not loaded)"
                : "vanilla client (use /skipcampaign apply)";
        var world = new LocalExilePlayerWorldAdapter(player, Program.WorldOf(player));
        string? pendingTravel = SkipCampaignHandler.GetPendingTravelArea(world);
        string charState = SkipCampaignHandler.IsPersistedFinalized(world)
            ? (pendingTravel is not null ? $"applied (travel pending to {ResolveAreaDisplayName(pendingTravel)})" : "applied")
            : "not applied";

        await Client.For(player).SendChat(string.Create(
            CultureInfo.InvariantCulture,
            $"[Skip Campaign] enabled={cfg.Enabled}, requireLeagueCompletion={cfg.RequireLeagueCompletion}, start={ResolveAreaDisplayName(cfg.StartingAreaId)} ({cfg.StartingAreaId}) Lv.{cfg.StartingLevel}, passiveBooks={cfg.GrantCampaignPassiveBooks}, ascendancyTrials={cfg.GrantAscendancyTrials}, gold={cfg.StartingGold:N0}, refunds={cfg.RefundPoints} | character: {charState} | client: {clientState}."))
            .ConfigureAwait(false);
    }

    static void PersistPendingRecord(SkipCampaignPendingGrant grant)
    {
        if (!Saves.IsOpen || string.IsNullOrWhiteSpace(grant.CharacterName)) return;
        string encoded = SkipCampaignHandler.EncodePendingRecord(grant);
        CharacterSaves.ChangeModuleData(grant.CharacterName.Trim(), SkipCampaignProtocol.PendingCharacterDataKey, _ => encoded);
    }

    static SkipCampaignSettings LoadSettings(IModContext mod)
    {
        try
        {
            RawSettings raw = mod.Settings<RawSettings>();
            return new SkipCampaignSettings
            {
                Enabled = raw.Enabled,
                RequireLeagueCompletion = raw.RequireLeagueCompletion,
                StartingAreaId = KnownTown(mod, raw.StartingAreaId),
                StartingLevel = Math.Clamp(raw.StartingLevel, 1, 100),
                GrantCampaignPassiveBooks = raw.GrantCampaignPassiveBooks,
                GrantAscendancyTrials = raw.GrantAscendancyTrials,
                StartingGold = Math.Clamp(raw.StartingGold, 0, 10_000_000),
                RefundPoints = (ushort)Math.Clamp(raw.RefundPoints, (ushort)0, (ushort)255),
            };
        }
        catch (Exception ex)
        {
            mod.Log($"Using default settings ({ex.Message}).");
            return SkipCampaignSettings.Default;
        }
    }

    // Auth ignores a starting area that is not one of its towns, by the Id's exact case.
    static string KnownTown(IModContext mod, string? areaId)
    {
        if (string.IsNullOrWhiteSpace(areaId)) return SkipCampaignProtocol.DefaultStartingAreaId;
        string trimmed = areaId.Trim();
        var town = WorldAreaTowns.Load(ClientTables.TableOrNull("WorldAreas"))
            .FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (town.Id is { } id) return id;
        mod.Log($"startingAreaId '{trimmed}' is not a known town; using {SkipCampaignProtocol.DefaultStartingAreaId}.");
        return SkipCampaignProtocol.DefaultStartingAreaId;
    }

    static string ResolveAreaDisplayName(string areaId)
    {
        if (string.IsNullOrWhiteSpace(areaId)) return SkipCampaignProtocol.FormatAreaDisplayName(null);
        string trimmed = areaId.Trim();
        if (ClientTables.TableOrNull("WorldAreas") is { } areas)
        {
            foreach (var row in areas)
            {
                if (string.Equals(row.Text("Id"), trimmed, StringComparison.OrdinalIgnoreCase) &&
                    row.Text("Name") is { Length: > 0 } name)
                {
                    return name;
                }
            }
        }

        return SkipCampaignProtocol.FormatAreaDisplayName(trimmed);
    }

    static string FormatChatSummary(SkipCampaignAppliedNotice notice)
    {
        string townName = !string.IsNullOrWhiteSpace(notice.StartingAreaName)
            ? notice.StartingAreaName
            : ResolveAreaDisplayName(notice.StartingAreaId);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[Skip Campaign] Lv.{notice.StartingLevel} in {townName}: {notice.QuestFlagsApplied} quest flags, {notice.WaypointsGranted} waypoints, {notice.RefundPoints} refund pts, +{notice.AscendancyPointsEarned} ascendancy pts, +{notice.GoldGranted:N0} gold.");
    }

    sealed class LocalExileEligibilitySource : ISkipCampaignEligibilitySource
    {
        public IReadOnlyList<SkipCampaignLeagueCharacterSnapshot> GetLeagueCharacters(
            string account,
            string league,
            bool includeDead = false)
        {
            return [.. CharacterSaves.GetLeagueCharacters(account, league, includeDead).Select(c =>
                new SkipCampaignLeagueCharacterSnapshot(
                    Id: c.Id,
                    Name: c.Name,
                    Level: c.Level,
                    League: c.League,
                    AreaId: c.AreaId,
                    LastTown: c.LastTown,
                    HardcoreDead: c.HardcoreDead,
                    PermanentlyDead: c.PermanentlyDead))];
        }
    }

    sealed class LocalExilePlayerWorldAdapter(Player player, IPlayerWorld world) : ISkipCampaignPlayerWorld
    {
        public Guid CharacterId => player.Character.Id ?? Guid.Empty;
        public string CharacterName => player.Character.Name ?? string.Empty;
        public string Account => player.Character.Account ?? string.Empty;
        public string League => player.Character.League ?? string.Empty;
        public string CurrentAreaId => player.Layout.Id ?? string.Empty;
        public int Level => player.Pools.Level;
        public uint Gold => world.Gold;
        public ushort RefundPoints => world.RefundPoints;
        public int AscendancyPointsEarned => player.Character.MainAscendancy.EarnedPoints;

        public bool HasQuestFlag(string flag, bool earnedOnly = false) =>
            world.HasQuestFlag(flag, earnedOnly);

        public bool CanApplyProgression(out string? refusalReason)
        {
            if (player.Closed)
            {
                refusalReason = "connection is closed";
                return false;
            }

            if (Game.HardcoreProgressBlocked(player))
            {
                refusalReason = "character has a recorded Hardcore death";
                return false;
            }

            if (player.PlayerLife == 0)
            {
                refusalReason = "character must be alive";
                return false;
            }

            if (player.LeavingArea || player.PendingTransfer is not null)
            {
                refusalReason = "area change is already in progress";
                return false;
            }

            if (!Saves.IsOpen || string.IsNullOrWhiteSpace(CharacterName))
            {
                refusalReason = "character save database is unavailable";
                return false;
            }

            refusalReason = null;
            return true;
        }

        public bool CanTravelTo(string areaId, out string? refusalReason)
        {
            if (player.Closed)
            {
                refusalReason = "connection is closed";
                return false;
            }

            if (Game.HardcoreProgressBlocked(player))
            {
                refusalReason = "character has a recorded Hardcore death";
                return false;
            }

            if (player.PlayerLife == 0)
            {
                refusalReason = "cannot change area while dead";
                return false;
            }

            if (player.LeavingArea || player.PendingTransfer is not null)
            {
                refusalReason = "area change is already in progress";
                return false;
            }

            if (AreaTransitionCatalog.HashOf(areaId) is not { } hash)
            {
                refusalReason = $"unknown destination area '{areaId}'";
                return false;
            }

            var probe = new PendingTransfer(hash, 0, false, AtSpawn: true);
            foreach (var check in GameEvents.TravelRefusal.For(player))
            {
                if (check(player, probe) is { } refusal)
                {
                    refusalReason = refusal;
                    return false;
                }
            }

            refusalReason = null;
            return true;
        }

        public Task<bool> SetLevelAsync(int level, string? reason = null, CancellationToken cancellationToken = default) =>
            world.SetLevelAsync(level, reason);

        public async Task<int> GrantCampaignFlagsAsync(IEnumerable<string> flags, bool reconcileImportedPoints,
            CancellationToken cancellationToken = default)
        {
            // Use the same gate and commit/publish split as Game.SetQuestFlags. PublishQuestFlags sends
            // 0x0033 for passive rewards, so the save and live budget must agree before publication.
            await player.Character.QuestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                bool shouldReconcile = reconcileImportedPoints && player.Character.ExtraPassivePoints > 0;
                ushort extra = player.Character.ExtraPassivePoints;
                Game.QuestFlagCommit? change = shouldReconcile
                    ? Saves.Atomically(() =>
                    {
                        int before = Game.QuestPassivePoints(player);
                        var committed = Game.CommitQuestFlags(player, flags);
                        if (committed is null) return null;

                        int added = Game.QuestPassivePoints(player) - before;
                        if (added > 0)
                        {
                            extra = (ushort)Math.Max(0, extra - added);
                            CharacterSaves.SetExtraPassivePoints(CharacterName, extra);
                        }
                        return committed;
                    })
                    : Game.CommitQuestFlags(player, flags);

                if (change is null) return 0;

                if (shouldReconcile)
                {
                    player.Character.ExtraPassivePoints = extra;
                }
                await Game.PublishQuestFlags(player, change).ConfigureAwait(false);
                return change.Changed.Count;
            }
            finally
            {
                player.Character.QuestGate.Release();
            }
        }

        public Task SetLeagueQuestFlagsAsync(IEnumerable<int> flags, CancellationToken cancellationToken = default) =>
            world.SetLeagueQuestFlagsAsync(flags, on: true);

        public Task<int> GrantWaypointsAsync(IEnumerable<string> areaIds, string? reason = null, CancellationToken cancellationToken = default) =>
            world.GrantWaypointsAsync(areaIds, reason);

        public Task<ushort> SetRefundPointsAsync(ushort points, CancellationToken cancellationToken = default) =>
            world.SetRefundPointsAsync(points);

        public Task<int> AwardAscendancyAsync(IEnumerable<string> awardKeys, CancellationToken cancellationToken = default) =>
            world.AwardAscendancyAsync(awardKeys);

        public async Task<(long GoldGranted, uint TotalGold, bool ReceiptConfirmed)> GrantGoldIdempotentlyAsync(
            long delta,
            Guid characterId,
            string receiptKey,
            string? reason = null,
            CancellationToken cancellationToken = default)
        {
            if (delta <= 0)
            {
                return (0L, world.Gold, true);
            }

            if (Game.HardcoreProgressBlocked(player) || !Saves.IsOpen || string.IsNullOrWhiteSpace(CharacterName))
            {
                return (0L, world.Gold, false);
            }

            var (granted, total) = Saves.Atomically(() =>
            {
                if (CharacterSaves.ModuleData(CharacterName, receiptKey) is { Length: > 0 })
                {
                    return (0L, Game.PersonalStashOf(player).Gold);
                }

                var stash = Game.PersonalStashOf(player);
                uint before = stash.Gold;
                uint after = stash.AddGold(delta);
                long actualAdded = Math.Max(0L, (long)after - before);
                string receipt = SkipCampaignHandler.EncodeGoldReceipt(characterId, actualAdded, DateTimeOffset.UtcNow);
                if (!CharacterSaves.ChangeModuleData(CharacterName, receiptKey, existing =>
                    string.IsNullOrEmpty(existing) ? receipt : null))
                {
                    throw new InvalidOperationException($"Failed to persist gold receipt '{receiptKey}' for '{CharacterName}'.");
                }

                return (actualAdded, after);
            });

            if (granted > 0 && !player.Closed && player.Connection.PlayerSent)
            {
                await Program.Send(player, InstanceEntities.Gold(total), $"0x02aa gold: {total} ({reason ?? "skip-campaign"})").ConfigureAwait(false);
            }

            return (granted, total, true);
        }

        public async Task<bool> TravelToAsync(string areaId, string reason, CancellationToken cancellationToken = default)
        {
            if (AreaTransitionCatalog.HashOf(areaId) is not { } hash)
            {
                return false;
            }

            bool refused = false;
            var transfer = new PendingTransfer(hash, 0, false, AtSpawn: true)
            {
                Done = response =>
                {
                    if (!response.Ok)
                    {
                        refused = true;
                    }
                }
            };

            bool started = await world.TravelToAsync(transfer, reason).ConfigureAwait(false);
            return started && !refused && (player.LeavingArea || ReferenceEquals(player.PendingTransfer, transfer));
        }

        public string? GetCharacterData(string key) =>
            world.CharacterData.Get(key);

        public bool ChangeCharacterData(string key, Func<string?, string?> change) =>
            world.CharacterData.Change(key, change);

        public bool RemoveCharacterData(string key) =>
            world.CharacterData.Remove(key);
    }
}
