using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.SiphonOrb;

/// <summary>
/// LocalExile Gateway <see cref="IMod"/> entry point for <c>siphon-orb</c> (Orb of Siphoning):
/// <list type="bullet">
///   <item>Registers <b>Orb of Siphoning</b> and <b>Charged Orb of Siphoning</b> into <see cref="ItemCatalog"/>
///   via runtime overlays (<see cref="ItemCatalog.RegisterOverlay"/>) and optionally enters the natural currency
///   drop pool via <see cref="DropDataProvider.Default"/> (<see cref="DropPoolCategory.Currency"/>), gated so
///   custom items never drop or spawn for clients lacking the required LECE <c>siphon-orb</c> plugin.</item>
///   <item>Intercepts <c>C→S 0x0071</c> (<see cref="InstanceItems.UseItemOnId"/>) and <c>C→S 0x0072</c>
///   (<see cref="InstanceItems.UseItemTypeOnId"/>) strictly for our two custom <c>TypeHash</c>es, enforcing full
///   LocalExile currency-use guards and immutable item/currency fingerprints across picker confirmation.</item>
///   <item>Drives the native LECE <c>SiphonPicker.ui</c> modal over <c>HostRuleset 0xA0</c> with
///   <c>GatewayBridgeBus</c> AppDomain coordination, plus <c>/siphon purge</c> for safe pre-uninstall save cleanup.</item>
/// </list>
/// </summary>
public sealed class SiphonOrbMod : IMod, IDisposable
{
    private static readonly IReadOnlyList<string> StandardCurrencyComponents = ["Base", "Usable", "Stack"];
    private static readonly IReadOnlyList<string> ModBearingCurrencyComponents = ["Base", "Usable", "Stack", "LocalStats", "Mods"];
    private static readonly TimeSpan PurgeConfirmWindow = TimeSpan.FromSeconds(30);

    private sealed record PendingSession(
        string SessionToken,
        SiphonPickerMode Mode,
        ItemLocation CurrencyFingerprint,
        ItemLocation TargetFingerprint,
        string TargetName,
        StoredAffix? StoredAffix,
        IReadOnlyList<SiphonAffixOption> Options)
    {
        public int ChatPromptSent;
    }

    private sealed record PendingPurge(
        DateTimeOffset ExpiresAtUtc,
        PurgeScanSummary Scan);

    private sealed class PlayerSessionSlot
    {
        public PendingSession? Current;
        public PendingPurge? Purge;
    }

    private readonly List<IDisposable> _handles = [];
    private readonly ConditionalWeakTable<Player, PlayerSessionSlot> _pending = new();
    private NativeBridgeProtocol? _bridge;
    private SiphonAffixService? _affixService;
    private SiphonSettings _settings = SiphonSettings.Default;
    private CancellationTokenSource? _stopping;
    private volatile bool _disposed;

    public void Load(IModContext mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        string owner = mod.Manifest.Id;
        _settings = SiphonSettings.Load(mod);
        _stopping = CancellationTokenSource.CreateLinkedTokenSource(mod.Lifetime.Stopping);
        _affixService = new SiphonAffixService(TryLoadStatDescriptions(mod.Log), _stopping.Token);
        _bridge = new NativeBridgeProtocol(HandleBridgeSelectAffixAsync, HandleBridgeCancelPickerAsync);

        // 1. Register both custom currencies into LocalExile's shared ItemCatalog runtime overlays.
        RegisterCatalogOverlay(
            owner,
            SiphonProtocol.EmptyOrbBaseId,
            SiphonProtocol.EmptyOrbDisplayName,
            SiphonProtocol.EmptyOrbTypeHash,
            SiphonProtocol.EmptyOrbVisualId,
            SiphonProtocol.EmptyOrbVisualHash16,
            SiphonProtocol.EmptyOrbMaxStack,
            StandardCurrencyComponents,
            mod.Log);

        RegisterCatalogOverlay(
            owner,
            SiphonProtocol.ChargedOrbBaseId,
            SiphonProtocol.ChargedOrbDisplayName,
            SiphonProtocol.ChargedOrbTypeHash,
            SiphonProtocol.ChargedOrbVisualId,
            SiphonProtocol.ChargedOrbVisualHash16,
            SiphonProtocol.ChargedOrbMaxStack,
            ModBearingCurrencyComponents,
            mod.Log);

        // 2. Register Empty Orb of Siphoning into LocalExile's natural currency drop pool if enabled.
        if (_settings.EnableNaturalDrops)
        {
            var entry = new DropPoolEntry(
                DropPoolCategory.Currency,
                SiphonProtocol.EmptyOrbBaseId,
                _settings.DropWeight)
            {
                MinAreaLevel = _settings.MinAreaLevel,
                MaxAreaLevel = _settings.MaxAreaLevel,
                Sources = _settings.ResolveSources(),
                Monsters = _settings.ResolveMonsterRarity(),
            };

            _handles.Add(DropDataProvider.Default.RegisterOverlay(owner, entry));
        }

        // 3. Gate natural drops so Siphon Orbs never drop in instances containing a client without LECE siphon-orb.
        _handles.Add(GameEvents.Drops.Add(owner, OnDropRoll));
        _handles.Add(GameEvents.ChestDrops.Add(owner, OnChestDrops));

        // 4. Hook HostRuleset 0xA0 bridge, currency-use packets (0x0071 & 0x0072), inventory invalidation,
        //    area/disconnect cleanup, and /siphon commands.
        _handles.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(owner, HandleRulesetActionAsync));
        _handles.Add(GameEvents.Packet(InstanceItems.UseItemOnId).Add(owner, HandleUseItemOnAsync));
        _handles.Add(GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(owner, HandleUseItemTypeOnAsync));
        _handles.Add(GameEvents.InventoryChanged.Add(owner, OnInventoryChangedAsync));
        _handles.Add(GameEvents.PlayerLeaving.Add(owner, OnPlayerLeavingAsync));
        _handles.Add(GameEvents.TransferResolved.Add(owner, OnTransferResolvedAsync));
        _handles.Add(GameEvents.Command(
            owner,
            "siphon",
            "/siphon [give [1..20] | pick <1..N> | cancel | purge [confirm] | help] (Orb of Siphoning)",
            HandleCommandAsync));

        mod.Log(
            $"[siphon-orb] Loaded Orb of Siphoning v{mod.Manifest.Version} (Empty=0x{SiphonProtocol.EmptyOrbTypeHash:X8}, Charged=0x{SiphonProtocol.ChargedOrbTypeHash:X8}, NaturalDrops={_settings.EnableNaturalDrops}, Weight={_settings.DropWeight}, MinAreaLevel={_settings.MinAreaLevel}, AllowCrossClassImbue={_settings.AllowCrossClassImbue}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping?.Cancel();
        _stopping?.Dispose();

        for (int i = _handles.Count - 1; i >= 0; i--)
        {
            try { _handles[i].Dispose(); }
            catch { }
        }
        _handles.Clear();

        _pending.Clear();
        _bridge?.Clear();
        _bridge = null;
        _affixService = null;
    }

    // Verify via ClientTables (not MergedContentSnapshot) so this assembly compiles and passes
    // ModLoadContext.Precompile on LocalExile 0.8.0-beta as well as hosts with merged catalogs.
    private static bool IsMergedOrbRow(ItemCatalog.BaseType type, string visualIdentityId)
    {
        var baseTypes = ClientTables.TableOrNull("BaseItemTypes");
        if (baseTypes?.Row(type.Row) is not { } row
            || !string.Equals(row.TextOrNull("Id"), type.Id, StringComparison.Ordinal)
            || row.UIntOrNull("HASH32") != type.Hash)
            return false;

        int visualRow = row.IntOrNull("ItemVisualIdentity") ?? -1;
        var visuals = ClientTables.TableOrNull("ItemVisualIdentity");
        if (visuals?.Row(visualRow) is not { } visual
            || !string.Equals(visual.TextOrNull("Id"), visualIdentityId, StringComparison.Ordinal)
            || visual.IntOrNull("HASH16") is not int visHash
            || (ushort)visHash != type.VisualIdentity)
            return false;

        // Stock BaseItemTypes entries are listed in item_types; merged .datpatch appends are not.
        var itemTypes = ClientTables.TableOrNull("item_types");
        return itemTypes is not null && itemTypes.HasColumn("type") && itemTypes.First("type", type.Id) is null;
    }

    private void RegisterCatalogOverlay(
        string owner,
        string baseItemTypeId,
        string displayName,
        uint typeHash,
        string visualIdentityId,
        ushort visualHash16,
        ushort maxStack,
        IReadOnlyList<string> components,
        Action<string> log)
    {
        ItemCatalog? items = Program.Items;
        var byId = items?.ById(baseItemTypeId);
        var byHash = items?.ByHash(typeHash);
        if (byId is not null || byHash is not null)
        {
            // A merged table can already contain our currency cloned from a plain stack.
            // Keep its row and visuals, but include the stored modifier on charged orbs.
            if (byId is null || !ReferenceEquals(byId, byHash) || byId.Id != baseItemTypeId
                || byId.Hash != typeHash || byId.Class != SiphonProtocol.StackableCurrencyClassName
                || byId.Width != 1 || byId.Height != 1 || byId.VisualIdentity != visualHash16
                || byId.MaxStack != maxStack)
                throw new InvalidOperationException($"Conflicting Siphon Orb base: {baseItemTypeId}");
            if (byId.Components is not null && byId.Components.SequenceEqual(components)) return;
            if (!IsMergedOrbRow(byId, visualIdentityId))
                throw new InvalidOperationException($"Unverified Siphon Orb row: {baseItemTypeId}");
            var corrected = byId with { Components = components };
            _handles.Add(ItemCatalog.RegisterOverlay(owner, corrected, new ItemCatalog.BaseTypeOverlayOptions(
                VisualIdentityId: visualIdentityId, CurrencyAction: SiphonProtocol.MagicOrRareTargetAction)));
            log($"[siphon-orb] Restored {displayName} components on merged row {byId.Row}: {string.Join(", ", components)}");
            return;
        }

        var baseType = new ItemCatalog.BaseType(
            Row: -1,
            Id: baseItemTypeId,
            Name: displayName,
            Hash: typeHash,
            Width: 1,
            Height: 1,
            VisualIdentity: visualHash16,
            Components: components,
            MaxCharges: 0,
            Class: SiphonProtocol.StackableCurrencyClassName,
            Stance: 0xFF,
            DropLevel: 1,
            MaxStack: maxStack,
            FullStackRow: -1)
        {
            GroundSize = 1,
            ModDomain = SiphonProtocol.CurrencyModDomain,
            ClassRow = SiphonProtocol.StackableCurrencyClassRow,
            Unmodifiable = false,
            CanBeFractured = false,
            CanBeMirrored = false,
            CanBeCorrupted = false,
        };

        var options = new ItemCatalog.BaseTypeOverlayOptions(
            VisualIdentityId: visualIdentityId,
            CurrencyAction: SiphonProtocol.MagicOrRareTargetAction);

        _handles.Add(ItemCatalog.RegisterOverlay(owner, baseType, options));
        log($"[siphon-orb] Registered ItemCatalog overlay '{displayName}' (Id={baseItemTypeId}, HASH32=0x{typeHash:X8}, VisualHASH16=0x{visualHash16:X4}, Stack={maxStack}).");
    }

    private static bool IsSiphonOrbHash(uint typeHash) =>
        typeHash is SiphonProtocol.EmptyOrbTypeHash or SiphonProtocol.ChargedOrbTypeHash;

    private bool IsClientPluginReady(Player player) =>
        _bridge is { } bridge && bridge.IsPluginReady(player);

    private bool CanDropSiphonOrbForInstance(Player player)
    {
        if (!IsClientPluginReady(player))
            return false;

        InstanceState? instance = player.Instance;
        if (instance is null)
            return true;

        Player[] peers = instance.PlayersSnapshot;
        for (int i = 0; i < peers.Length; i++)
        {
            Player peer = peers[i];
            if (!peer.Closed && !peer.LeavingArea && !IsClientPluginReady(peer))
                return false;
        }

        return true;
    }

    private void OnDropRoll(DropRoll roll)
    {
        if (CanDropSiphonOrbForInstance(roll.Player))
            return;

        roll.Weights.Items[SiphonProtocol.EmptyOrbBaseId] = 0;
        roll.Weights.Items[SiphonProtocol.ChargedOrbBaseId] = 0;
        roll.AddTransform(static drops => drops.RemoveAll(d => IsSiphonOrbHash(d.Item.TypeHash)));
    }

    private void OnChestDrops(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        if (drops.Count == 0 || CanDropSiphonOrbForInstance(player))
            return;

        drops.RemoveAll(d => IsSiphonOrbHash(d.Item.TypeHash));
    }

    private Task<bool> HandleRulesetActionAsync(Player player, byte[] message) =>
        _bridge is { } bridge
            ? bridge.TryHandleRulesetActionAsync(player, message)
            : Task.FromResult(false);

    private Task OnPlayerLeavingAsync(Player player, string reason)
    {
        // Always invalidate pending picker/purge state immediately, but retain shared GatewayBus handshake
        // readiness across failed transfers (Travel.cs resumes the same connection on refusal).
        ClearPending(player);
        TakePendingPurge(player);
        if (player.Closed || player.TransferAccepted)
            _bridge?.Remove(player);
        return Task.CompletedTask;
    }

    private Task OnTransferResolvedAsync(Player player, PendingTransfer transfer, ControlResponse response)
    {
        if (response.Ok || player.TransferAccepted)
            _bridge?.Remove(player);
        return Task.CompletedTask;
    }

    private async Task OnInventoryChangedAsync(Player player, byte changedRow)
    {
        if (_affixService is null)
            return;

        if (!_pending.TryGetValue(player, out PlayerSessionSlot? slot) || slot.Current is not { } pending)
            return;

        PlayerInventories inventories = Game.ItemsOf(player);
        ItemCatalog catalog = Game.ItemsFor(player);

        ItemLocation? liveCurrency = SiphonAffixService.LocateItem(
            player,
            inventories,
            pending.CurrencyFingerprint.InventoryId,
            pending.CurrencyFingerprint.ItemId,
            out _);

        ItemLocation? liveTarget = SiphonAffixService.LocateItem(
            player,
            inventories,
            pending.TargetFingerprint.InventoryId,
            pending.TargetFingerprint.ItemId,
            out _);

        bool stillValid = liveCurrency is not null
            && liveTarget is not null
            && pending.CurrencyFingerprint.Matches(liveCurrency)
            && pending.TargetFingerprint.Matches(liveTarget)
            && SiphonAffixService.ValidateUseEligibility(player, inventories, liveCurrency, liveTarget, catalog) is null;

        if (stillValid)
            return;

        if (!ReferenceEquals(Interlocked.CompareExchange(ref slot.Current, null, pending), pending))
            return;
        await NotifyResultAsync(
            player,
            pending.SessionToken,
            success: false,
            pending.Mode,
            "Orb of Siphoning closed because the orb or target item moved or changed.",
            closePicker: true).ConfigureAwait(false);
    }

    private async Task<bool> HandleUseItemOnAsync(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemOnLength)
            return false;

        InstanceItems.UseItemOn use = InstanceItems.ReadUseItemOn(message);
        uint? peekedHash = SiphonAffixService.TryPeekItemTypeHash(player, use.InventoryId, use.ItemId);
        if (peekedHash is null)
        {
            // Game.Locate falls back to the character-wide item ID on a row
            // mismatch. Never let a forged row turn our orb into vanilla currency.
            var items = Game.ItemsOf(player);
            return items.RowOf(use.ItemId) is byte row
                && items.Items(row).Any(i => i.Id == use.ItemId && IsSiphonOrbHash(i.Item.TypeHash));
        }
        if (!IsSiphonOrbHash(peekedHash.Value))
            return false;

        if (peekedHash.Value == SiphonProtocol.EmptyOrbTypeHash)
        {
            await HandleEmptyOrbUsedAsync(player, use.InventoryId, use.ItemId, use.TargetInventoryId, use.TargetId)
                .ConfigureAwait(false);
            return true;
        }

        await HandleChargedOrbUsedAsync(player, use.InventoryId, use.ItemId, use.TargetInventoryId, use.TargetId)
            .ConfigureAwait(false);
        return true;
    }

    private async Task<bool> HandleUseItemTypeOnAsync(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemTypeOnLength)
            return false;

        InstanceItems.UseItemTypeOn use = InstanceItems.ReadUseItemTypeOn(message);
        if (!IsSiphonOrbHash(use.TypeHash))
            return false;

        if (use.TypeHash == SiphonProtocol.ChargedOrbTypeHash)
        {
            // Disallow Shift-repeat for single-use Charged Orbs so we never silently consume a different orb
            // holding another stored modifier.
            await TellPlayerAsync(
                player,
                "Charged Orb of Siphoning: Shift-repeat is disabled because each Charged Orb stores a unique modifier. Right-click the specific Charged Orb you want to use.")
                .ConfigureAwait(false);
            return true;
        }

        (uint InventoryId, uint ItemId)? stack = SiphonAffixService.LocateEmptyOrbForRepeat(
            player,
            use.TargetInventoryId,
            use.TargetId);

        if (stack is null)
            return true; // Claim custom currency Shift-repeat even when depleted or blocked.

        await HandleEmptyOrbUsedAsync(player, stack.Value.InventoryId, stack.Value.ItemId, use.TargetInventoryId, use.TargetId)
            .ConfigureAwait(false);
        return true;
    }

    private async Task HandleEmptyOrbUsedAsync(
        Player player,
        uint currencyInventoryId,
        uint currencyItemId,
        uint targetInventoryId,
        uint targetItemId)
    {
        if (_affixService is not { } affixService)
            return;

        PlayerInventories inventories = Game.ItemsOf(player);
        ItemCatalog catalog = Game.ItemsFor(player);

        ItemLocation? currencyLoc = SiphonAffixService.LocateItem(
            player, inventories, currencyInventoryId, currencyItemId, out string? curRefusal);
        if (currencyLoc is null)
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {curRefusal ?? "Orb could not be found."}").ConfigureAwait(false);
            return;
        }

        if (currencyLoc.Item.TypeHash != SiphonProtocol.EmptyOrbTypeHash || currencyLoc.Item.StackSize < 1)
        {
            await TellPlayerAsync(player, "Orb of Siphoning: Selected item is no longer an Empty Orb of Siphoning.").ConfigureAwait(false);
            return;
        }

        ItemLocation? targetLoc = SiphonAffixService.LocateItem(
            player, inventories, targetInventoryId, targetItemId, out string? targetRefusal);
        if (targetLoc is null)
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {targetRefusal ?? "Target item could not be found."}").ConfigureAwait(false);
            return;
        }

        if (SiphonAffixService.ValidateUseEligibility(player, inventories, currencyLoc, targetLoc, catalog) is { } eligibilityError)
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {eligibilityError}").ConfigureAwait(false);
            return;
        }

        ItemAffixView view = affixService.InspectItem(
            targetInventoryId,
            targetItemId,
            targetLoc.Item,
            catalog,
            Game.RollsFor(player));

        if (SiphonAffixService.ValidateStealTarget(view) is { } reason)
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {reason}").ConfigureAwait(false);
            return;
        }

        var options = view.Affixes.Select(a =>
        {
            string? reason = a.LockedReason ?? SiphonAffixService.PreviewResult(targetLoc.Item, a.Index, catalog, Game.RollsFor(player));
            return new SiphonAffixOption(
                Index: a.Index,
                ModId: a.ModId,
                DisplayName: a.DisplayName,
                StatText: a.StatText,
                IsPrefix: a.IsPrefix,
                IsSuffix: a.IsSuffix,
                Group: a.Group,
                Tier: a.Tier,
                RolledValues: [.. a.RolledValues],
                Selectable: reason is null,
                DisabledReason: reason);
        }).ToList();
        if (options.All(o => !o.Selectable))
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {options[0].DisabledReason}").ConfigureAwait(false);
            return;
        }

        var session = new PendingSession(
            SessionToken: NextSessionToken(),
            Mode: SiphonPickerMode.Steal,
            CurrencyFingerprint: currencyLoc,
            TargetFingerprint: targetLoc,
            TargetName: view.ItemName,
            StoredAffix: null,
            Options: options);
        SetPending(player, session);

        await DispatchPickerAsync(player, session, view).ConfigureAwait(false);
    }

    private async Task HandleChargedOrbUsedAsync(
        Player player,
        uint currencyInventoryId,
        uint currencyItemId,
        uint targetInventoryId,
        uint targetItemId)
    {
        if (_affixService is not { } affixService)
            return;

        PlayerInventories inventories = Game.ItemsOf(player);
        ItemCatalog catalog = Game.ItemsFor(player);
        ItemRolls? rolls = Game.RollsFor(player);

        ItemLocation? currencyLoc = SiphonAffixService.LocateItem(
            player, inventories, currencyInventoryId, currencyItemId, out string? curRefusal);
        if (currencyLoc is null)
        {
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {curRefusal ?? "Orb could not be found."}").ConfigureAwait(false);
            return;
        }

        if (currencyLoc.Item.TypeHash != SiphonProtocol.ChargedOrbTypeHash || currencyLoc.Item.StackSize < 1)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: Selected item is no longer a Charged Orb of Siphoning.").ConfigureAwait(false);
            return;
        }

        StoredAffix? stored = affixService.ReadStoredAffix(currencyLoc.Item, catalog);
        if (stored is null || stored.ModHash16 == 0)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: This orb has no stored modifier.").ConfigureAwait(false);
            return;
        }

        ItemLocation? targetLoc = SiphonAffixService.LocateItem(
            player, inventories, targetInventoryId, targetItemId, out string? targetRefusal);
        if (targetLoc is null)
        {
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {targetRefusal ?? "Destination item could not be found."}").ConfigureAwait(false);
            return;
        }

        if (SiphonAffixService.ValidateUseEligibility(player, inventories, currencyLoc, targetLoc, catalog) is { } eligibilityError)
        {
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {eligibilityError}").ConfigureAwait(false);
            return;
        }

        ItemAffixView view = affixService.InspectItem(targetInventoryId, targetItemId, targetLoc.Item, catalog, rolls);
        if (SiphonAffixService.ValidateStealTarget(view) is { } reason)
        {
            string imbueReason = reason.Replace("siphoned", "replaced", StringComparison.OrdinalIgnoreCase)
                .Replace("siphoning", "imbuing", StringComparison.OrdinalIgnoreCase);
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {imbueReason}").ConfigureAwait(false);
            return;
        }

        if (SiphonAffixService.ValidateImbueItemCompatibility(
                player,
                targetLoc.Item,
                stored,
                catalog,
                rolls,
                _settings.AllowCrossClassImbue) is { } compatError)
        {
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {compatError}").ConfigureAwait(false);
            return;
        }

        var options = new List<SiphonAffixOption>(view.Affixes.Count);
        foreach (AffixSnapshot affix in view.Affixes)
        {
            (bool allowed, string? disabledReason) = SiphonAffixService.CanReplaceAffix(
                view,
                affix.Index,
                stored,
                _settings.AllowCrossSlotReplacement);

            if (allowed)
            {
                disabledReason = SiphonAffixService.PreviewResult(targetLoc.Item, affix.Index, catalog, rolls, stored);
                allowed = disabledReason is null;
            }

            options.Add(new SiphonAffixOption(
                Index: affix.Index,
                ModId: affix.ModId,
                DisplayName: affix.DisplayName,
                StatText: affix.StatText,
                IsPrefix: affix.IsPrefix,
                IsSuffix: affix.IsSuffix,
                Group: affix.Group,
                Tier: affix.Tier,
                RolledValues: [.. affix.RolledValues],
                Selectable: allowed,
                DisabledReason: disabledReason));
        }

        if (options.All(o => !o.Selectable))
        {
            string why = options.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.DisabledReason))?.DisabledReason
                ?? "No compatible modifier slot on target item.";
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: Cannot imbue onto {view.ItemName} - {why}").ConfigureAwait(false);
            return;
        }

        var session = new PendingSession(
            SessionToken: NextSessionToken(),
            Mode: SiphonPickerMode.Imbue,
            CurrencyFingerprint: currencyLoc,
            TargetFingerprint: targetLoc,
            TargetName: view.ItemName,
            StoredAffix: stored,
            Options: options);
        SetPending(player, session);

        await DispatchPickerAsync(player, session, view).ConfigureAwait(false);
    }

    private Task HandleBridgeSelectAffixAsync(Player player, string sessionToken, int affixIndex)
    {
        if (affixIndex != SiphonProtocol.PickerUnavailable)
            return HandleAffixSelectionAsync(player, sessionToken, affixIndex);

        PendingSession? pending = GetPending(player);
        return pending is not null && pending.SessionToken == sessionToken
            ? ShowChatPickerAsync(player, pending)
            : Task.CompletedTask;
    }

    private Task HandleBridgeCancelPickerAsync(Player player, string sessionToken) =>
        HandleCancelPickerAsync(player, sessionToken);

    private async Task HandleAffixSelectionAsync(Player player, string sessionToken, int affixIndex)
    {
        if (_affixService is not { } affixService)
            return;

        PlayerSessionSlot slot = _pending.GetOrCreateValue(player);

        PendingSession? pending = slot.Current;
        if (pending is null || !string.Equals(pending.SessionToken, sessionToken, StringComparison.Ordinal))
        {
            const string staleMsg = "Siphon session expired or invalid. Right-click the orb again.";
            await NotifyResultAsync(player, sessionToken, success: false, SiphonPickerMode.Steal, staleMsg, closePicker: true)
                .ConfigureAwait(false);
            return;
        }

        SiphonAffixOption? chosenOption = pending.Options.FirstOrDefault(o => o.Index == affixIndex);
        if (chosenOption is null || !chosenOption.Selectable)
        {
            string err = chosenOption?.DisabledReason ?? $"Invalid modifier selection ({affixIndex}).";
            await NotifyResultAsync(player, sessionToken, success: false, pending.Mode, err, closePicker: false)
                .ConfigureAwait(false);
            return;
        }

        // Claim once before the first mutation or await. A cancel, invalidation
        // or a newer picker may already have replaced this exact session.
        if (_disposed || !ReferenceEquals(Interlocked.CompareExchange(ref slot.Current, null, pending), pending))
            return;

        if (pending.Mode == SiphonPickerMode.Steal)
        {
            StealCommitResult commit = await affixService.CommitStealAsync(
                player,
                pending.CurrencyFingerprint,
                pending.TargetFingerprint,
                affixIndex).ConfigureAwait(false);

            if (!commit.Success || commit.StolenAffix is null)
            {
                await NotifyResultAsync(player, sessionToken, success: false, SiphonPickerMode.Steal,
                    commit.Error ?? "Failed to siphon modifier.", closePicker: true).ConfigureAwait(false);
                return;
            }

            string okMsg = $"Siphoned [{commit.StolenAffix.SlotTag}] {commit.StolenAffix.DisplayText} into a Charged Orb of Siphoning!";
            await NotifyResultAsync(
                player,
                sessionToken,
                success: true,
                SiphonPickerMode.Steal,
                okMsg,
                resultingStored: commit.StolenAffix.ToDto(),
                createdChargedItemId: commit.CreatedChargedItemId,
                closePicker: true).ConfigureAwait(false);
        }
        else
        {
            ImbueCommitResult commit = await affixService.CommitImbueAsync(
                player,
                pending.CurrencyFingerprint,
                pending.TargetFingerprint,
                affixIndex,
                _settings).ConfigureAwait(false);

            if (!commit.Success || commit.AppliedAffix is null)
            {
                await NotifyResultAsync(player, sessionToken, success: false, SiphonPickerMode.Imbue,
                    commit.Error ?? "Failed to imbue modifier.", closePicker: true).ConfigureAwait(false);
                return;
            }

            string replacedText = commit.ReplacedAffix?.StatText ?? "previous modifier";
            string okMsg = $"Imbued [{commit.AppliedAffix.SlotTag}] {commit.AppliedAffix.DisplayText} (replaced {replacedText})!";
            await NotifyResultAsync(
                player,
                sessionToken,
                success: true,
                SiphonPickerMode.Imbue,
                okMsg,
                resultingStored: commit.AppliedAffix.ToDto(),
                closePicker: true).ConfigureAwait(false);
        }
    }

    private async Task HandleCancelPickerAsync(Player player, string sessionToken)
    {
        PendingSession? existing = GetPending(player);
        if (existing is null || !string.Equals(existing.SessionToken, sessionToken, StringComparison.Ordinal))
            return;

        if (!_pending.TryGetValue(player, out var slot)
            || !ReferenceEquals(Interlocked.CompareExchange(ref slot.Current, null, existing), existing))
            return;
        SiphonPickerMode mode = existing.Mode;

        const string msg = "Orb of Siphoning cancelled. No orbs were consumed.";
        await NotifyResultAsync(player, sessionToken, success: false, mode, msg, closePicker: true).ConfigureAwait(false);
    }

    private async Task HandleCommandAsync(Player player, string[] args)
    {
        if (_disposed || _affixService is not { } service) return;
        string sub = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "help";
        switch (sub)
        {
            case "give":
            {
                if (!IsClientPluginReady(player))
                {
                    await TellPlayerAsync(
                        player,
                        "Orb of Siphoning requires the LECE client plugin (siphon-orb). Install and enable it via Waypoint before spawning Orbs of Siphoning.")
                        .ConfigureAwait(false);
                    return;
                }

                ushort count = (ushort)_settings.DefaultGrantCount;
                if (args.Length > 2 || (args.Length == 2 &&
                    (!ushort.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out count)
                        || count is 0 or > SiphonProtocol.EmptyOrbMaxStack)))
                {
                    await TellPlayerAsync(player, "Usage: /siphon give [1..20]").ConfigureAwait(false);
                    return;
                }

                (_, string message) = await service.GrantEmptyOrbsAsync(player, count).ConfigureAwait(false);
                await TellPlayerAsync(player, message).ConfigureAwait(false);
                return;
            }

            case "pick":
            case "select":
            {
                PendingSession? active = GetPending(player);
                if (active is null)
                {
                    await TellPlayerAsync(player, "No active Orb of Siphoning selection. Right-click an Orb of Siphoning and left-click a Magic or Rare item first.")
                        .ConfigureAwait(false);
                    return;
                }

                if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int oneBased) || oneBased < 1)
                {
                    await TellPlayerAsync(player, $"Usage: /siphon pick <1..{active.Options.Count}> (or /siphon cancel)")
                        .ConfigureAwait(false);
                    return;
                }

                await HandleAffixSelectionAsync(player, active.SessionToken, oneBased - 1).ConfigureAwait(false);
                return;
            }

            case "cancel":
            {
                bool hadPurge = TakePendingPurge(player) is not null;
                PendingSession? pending = GetPending(player);
                if (pending is not null)
                {
                    await HandleCancelPickerAsync(player, pending.SessionToken).ConfigureAwait(false);
                    return;
                }

                await TellPlayerAsync(
                    player,
                    hadPurge
                        ? "Orb of Siphoning purge cancelled. No items were removed."
                        : "No active Orb of Siphoning selection to cancel.")
                    .ConfigureAwait(false);
                return;
            }

            case "purge":
            case "uninstall-purge":
            {
                bool confirmed = args.Length == 2
                    && string.Equals(args[1].Trim(), "confirm", StringComparison.OrdinalIgnoreCase);

                if (!confirmed)
                {
                    PurgeScanSummary scan = SiphonAffixService.ScanSiphonOrbs(player);
                    if (scan.TotalCount == 0)
                    {
                        TakePendingPurge(player);
                        await TellPlayerAsync(
                            player,
                            "Orb of Siphoning purge scan: 0 Empty and 0 Charged Orbs found on this character or in accessible stashes. Check any other characters on your account before disabling siphon-orb.")
                            .ConfigureAwait(false);
                        return;
                    }

                    SetPendingPurge(player, new PendingPurge(
                        DateTimeOffset.UtcNow + PurgeConfirmWindow,
                        scan));

                    var where = new List<string>(4);
                    if (scan.InventoryCount > 0) where.Add($"Inventory: {scan.InventoryCount}");
                    if (scan.PersonalStashCount > 0) where.Add($"Personal Stash: {scan.PersonalStashCount}");
                    if (scan.GuildStashCount > 0) where.Add($"Guild Stash: {scan.GuildStashCount}");
                    if (scan.TradeStashCount > 0) where.Add($"Merchant Stash: {scan.TradeStashCount}");

                    await TellPlayerAsync(
                        player,
                        $"Orb of Siphoning purge scan found {scan.EmptyCount} Empty and {scan.ChargedCount} Charged Orb(s) ({string.Join(", ", where)}). Run '/siphon purge confirm' within 30 seconds to permanently delete them before disabling siphon-orb, or '/siphon cancel' to abort.")
                        .ConfigureAwait(false);
                    return;
                }

                PendingPurge? armed = TakePendingPurge(player);
                if (armed is null || DateTimeOffset.UtcNow > armed.ExpiresAtUtc)
                {
                    await TellPlayerAsync(
                        player,
                        "No active purge confirmation (or it expired). Run '/siphon purge' first to review what will be removed, then '/siphon purge confirm'.")
                        .ConfigureAwait(false);
                    return;
                }

                if (ClearPending(player) is { } openSession)
                {
                    await NotifyResultAsync(
                        player,
                        openSession.SessionToken,
                        success: false,
                        openSession.Mode,
                        "Siphon Picker closed for purge.",
                        closePicker: true).ConfigureAwait(false);
                }

                PurgeCommitResult purged = await service.PurgeSiphonOrbsAsync(player, armed.Scan).ConfigureAwait(false);
                await TellPlayerAsync(player, purged.Message).ConfigureAwait(false);
                return;
            }

            default:
            {
                await TellPlayerAsync(
                    player,
                    $"Orb of Siphoning: /siphon give [1..20] (default {_settings.DefaultGrantCount}) | Right-click Empty Orb -> Magic/Rare item to steal a mod | Right-click Charged Orb -> Magic/Rare item to replace a mod | /siphon purge [confirm] removes all Siphon Orbs before uninstalling the mod | /siphon cancel aborts an open prompt.")
                    .ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task DispatchPickerAsync(Player player, PendingSession pending, ItemAffixView view)
    {
        if (_settings.ChatCharacters?.Contains(player.Character.Name, StringComparer.OrdinalIgnoreCase) != true
            && _bridge is { } bridge && bridge.IsPluginReady(player))
        {
            string prompt = pending.Mode == SiphonPickerMode.Steal
                ? "Select an explicit modifier below to siphon into a Charged Orb of Siphoning."
                : "Select a compatible explicit modifier below to replace with the stored modifier.";

            var openMsg = new OpenSiphonPicker(
                SessionToken: pending.SessionToken,
                Mode: pending.Mode,
                CurrencyInventoryId: pending.CurrencyFingerprint.InventoryId,
                CurrencyItemId: pending.CurrencyFingerprint.ItemId,
                TargetInventoryId: pending.TargetFingerprint.InventoryId,
                TargetItemId: pending.TargetFingerprint.ItemId,
                TargetItemName: view.ItemName,
                TargetBaseType: view.BaseType,
                TargetRarity: view.Rarity.ToString(),
                StoredAffix: pending.StoredAffix?.ToDto(),
                Affixes: pending.Options,
                PromptText: prompt);

            await bridge.SendOpenPickerAsync(player, openMsg).ConfigureAwait(false);
            return;
        }

        await ShowChatPickerAsync(player, pending).ConfigureAwait(false);
    }

    private async Task ShowChatPickerAsync(Player player, PendingSession pending)
    {
        if (Interlocked.Exchange(ref pending.ChatPromptSent, 1) != 0)
            return;

        string header = pending.Mode == SiphonPickerMode.Steal
            ? $"[Orb of Siphoning] Select a modifier to steal from {pending.TargetName}:"
            : $"[Charged Orb of Siphoning] Stored: [{pending.StoredAffix?.SlotTag}] {pending.StoredAffix?.DisplayText}. Replace on {pending.TargetName}:";
        await TellPlayerAsync(player, header).ConfigureAwait(false);
        foreach (SiphonAffixOption opt in pending.Options)
        {
            if (!ReferenceEquals(GetPending(player), pending)) return;
            string tag = opt.Selectable ? opt.SlotTag : "LOCKED";
            await TellPlayerAsync(player, $"({opt.Index + 1}) [{tag}] {opt.StatText}").ConfigureAwait(false);
        }

        if (ReferenceEquals(GetPending(player), pending))
            await TellPlayerAsync(player, "Type '/siphon pick <number>' or '/siphon cancel'.").ConfigureAwait(false);
    }

    private async Task NotifyResultAsync(
        Player player,
        string sessionToken,
        bool success,
        SiphonPickerMode mode,
        string message,
        SiphonStoredAffixDto? resultingStored = null,
        uint? createdChargedItemId = null,
        bool closePicker = true)
    {
        if (_bridge is { } bridge && bridge.IsPluginReady(player))
        {
            var note = new SiphonResultNotification(
                SessionToken: sessionToken,
                Success: success,
                Mode: mode,
                Message: message,
                ResultingStoredAffix: resultingStored,
                CreatedChargedItemId: createdChargedItemId,
                ClosePicker: closePicker);
            await bridge.SendResultAsync(player, note).ConfigureAwait(false);
        }

        await TellPlayerAsync(player, message).ConfigureAwait(false);
    }

    private static Task TellPlayerAsync(Player player, string message) =>
        player.Closed ? Task.CompletedTask : Client.For(player).SendChat(message);

    private PendingSession? GetPending(Player player) =>
        _pending.TryGetValue(player, out PlayerSessionSlot? slot) ? slot.Current : null;

    private void SetPending(Player player, PendingSession session) =>
        _pending.GetOrCreateValue(player).Current = session;

    private PendingSession? ClearPending(Player player) =>
        _pending.TryGetValue(player, out var slot) ? Interlocked.Exchange(ref slot.Current, null) : null;

    private PendingPurge? TakePendingPurge(Player player) =>
        _pending.TryGetValue(player, out var slot) ? Interlocked.Exchange(ref slot.Purge, null) : null;

    private void SetPendingPurge(Player player, PendingPurge purge) =>
        _pending.GetOrCreateValue(player).Purge = purge;

    private string NextSessionToken() =>
        $"siphon-{Guid.NewGuid():N}";

    private static StatDescriptions? TryLoadStatDescriptions(Action<string> log)
    {
        try
        {
            return StatDescriptions.Load();
        }
        catch (Exception ex)
        {
            log($"[siphon-orb] StatDescriptions unavailable, falling back to humanized stat names: {ex.Message}");
            return null;
        }
    }
}
