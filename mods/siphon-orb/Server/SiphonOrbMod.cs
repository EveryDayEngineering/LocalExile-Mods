using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.SiphonOrb;

/// <summary>
/// LocalExile Gateway <see cref="IMod"/> entry point for <c>siphon-orb</c> (Orb of Siphoning):
/// <list type="bullet">
///   <item>Registers <b>Orb of Siphoning</b> and <b>Charged Orb of Siphoning</b> into <see cref="ItemCatalog"/>
///   via runtime overlays (<see cref="ItemCatalog.RegisterOverlay"/>) and optionally enters the natural currency
///   drop pool via <see cref="DropDataProvider.Default"/> (<see cref="DropPoolCategory.Currency"/>).</item>
///   <item>Intercepts <c>C→S 0x0071</c> (<see cref="InstanceItems.UseItemOnId"/>) and <c>C→S 0x0072</c>
///   (<see cref="InstanceItems.UseItemTypeOnId"/>) strictly for our two custom <c>TypeHash</c>es.</item>
///   <item>Drives the native LECE <c>SiphonPicker.ui</c> modal over <c>HostRuleset 0xA0</c> with a graceful
///   <c>/siphon pick &lt;1..N&gt;</c> / <c>/siphon cancel</c> chat fallback for vanilla 3.29 clients.</item>
/// </list>
/// </summary>
public sealed class SiphonOrbMod : IMod, IDisposable
{
    private static readonly IReadOnlyList<string> StandardCurrencyComponents = ["Base", "Usable", "Stack"];
    private static readonly IReadOnlyList<string> ModBearingCurrencyComponents = ["Base", "Usable", "Stack", "LocalStats", "Mods"];

    private sealed record PendingSession(
        string SessionToken,
        SiphonPickerMode Mode,
        uint CurrencyInventoryId,
        uint CurrencyItemId,
        uint TargetInventoryId,
        uint TargetItemId,
        StoredAffix? StoredAffix,
        IReadOnlyList<SiphonAffixOption> Options);

    private sealed class PlayerSessionSlot
    {
        public PendingSession? Current;
    }

    private readonly List<IDisposable> _handles = [];
    private readonly ConditionalWeakTable<Player, PlayerSessionSlot> _pending = new();
    private NativeBridgeProtocol? _bridge;
    private SiphonAffixService? _affixService;
    private SiphonSettings _settings = SiphonSettings.Default;
    private long _sessionCounter;
    private bool _disposed;

    public void Load(IModContext mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        string owner = mod.Manifest.Id;
        _settings = SiphonSettings.Load(mod);
        _affixService = new SiphonAffixService(TryLoadStatDescriptions(mod.Log));
        _bridge = new NativeBridgeProtocol(HandleBridgeSelectAffixAsync, HandleBridgeCancelPickerAsync);

        // 1. Register both custom currencies into LocalExile's shared ItemCatalog runtime overlays.
        RegisterCatalogOverlayIfAbsent(
            owner,
            SiphonProtocol.EmptyOrbBaseId,
            SiphonProtocol.EmptyOrbDisplayName,
            SiphonProtocol.EmptyOrbTypeHash,
            SiphonProtocol.EmptyOrbVisualId,
            SiphonProtocol.EmptyOrbVisualHash16,
            SiphonProtocol.EmptyOrbMaxStack,
            StandardCurrencyComponents,
            mod.Log);

        RegisterCatalogOverlayIfAbsent(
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

        // 3. Hook HostRuleset 0xA0 bridge, currency-use packets (0x0071 & 0x0072), disconnect cleanup, and /siphon command.
        _handles.Add(GameEvents.Packet(InstanceRulesets.ActionId).Add(owner, HandleRulesetActionAsync));
        _handles.Add(GameEvents.Packet(InstanceItems.UseItemOnId).Add(owner, HandleUseItemOnAsync));
        _handles.Add(GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(owner, HandleUseItemTypeOnAsync));
        _handles.Add(GameEvents.PlayerLeaving.Add(owner, OnPlayerLeavingAsync));
        _handles.Add(GameEvents.Command(
            owner,
            "siphon",
            "/siphon [give [1..20] | pick <1..N> | cancel | help] (Orb of Siphoning)",
            HandleCommandAsync));

        mod.Log(
            $"[siphon-orb] Loaded Orb of Siphoning (Empty=0x{SiphonProtocol.EmptyOrbTypeHash:X8}, Charged=0x{SiphonProtocol.ChargedOrbTypeHash:X8}, NaturalDrops={_settings.EnableNaturalDrops}, Weight={_settings.DropWeight}, MinAreaLevel={_settings.MinAreaLevel}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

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

    private void RegisterCatalogOverlayIfAbsent(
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
        if (items is not null && (items.ById(baseItemTypeId) is not null || items.ByHash(typeHash) is not null))
            return;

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

    private Task<bool> HandleRulesetActionAsync(Player player, byte[] message) =>
        _bridge is { } bridge
            ? bridge.TryHandleRulesetActionAsync(player, message)
            : Task.FromResult(false);

    private Task OnPlayerLeavingAsync(Player player, string _)
    {
        if (player.Closed)
        {
            ClearPending(player);
            _bridge?.Remove(player);
        }

        return Task.CompletedTask;
    }

    private async Task<bool> HandleUseItemOnAsync(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemOnLength)
            return false;

        InstanceItems.UseItemOn use = InstanceItems.ReadUseItemOn(message);
        ItemLocation? currencyLoc = SiphonAffixService.LocateItem(
            Game.ItemsOf(player),
            Game.StashOf(player),
            use.InventoryId,
            use.ItemId);

        if (currencyLoc is null)
            return false;

        uint typeHash = currencyLoc.Item.TypeHash;
        if (typeHash == SiphonProtocol.EmptyOrbTypeHash)
        {
            await HandleEmptyOrbUsedAsync(player, use.InventoryId, use.ItemId, use.TargetInventoryId, use.TargetId)
                .ConfigureAwait(false);
            return true;
        }

        if (typeHash == SiphonProtocol.ChargedOrbTypeHash)
        {
            await HandleChargedOrbUsedAsync(player, use.InventoryId, use.ItemId, use.TargetInventoryId, use.TargetId)
                .ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task<bool> HandleUseItemTypeOnAsync(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemTypeOnLength)
            return false;

        InstanceItems.UseItemTypeOn use = InstanceItems.ReadUseItemTypeOn(message);
        if (use.TypeHash != SiphonProtocol.EmptyOrbTypeHash && use.TypeHash != SiphonProtocol.ChargedOrbTypeHash)
            return false;

        (uint InventoryId, uint ItemId)? stack = SiphonAffixService.LocateCurrencyStack(
            Game.ItemsOf(player),
            Game.StashOf(player),
            use.TypeHash);

        if (stack is null)
            return true; // Claim custom currency Shift-repeat even when depleted.

        if (use.TypeHash == SiphonProtocol.EmptyOrbTypeHash)
        {
            await HandleEmptyOrbUsedAsync(player, stack.Value.InventoryId, stack.Value.ItemId, use.TargetInventoryId, use.TargetId)
                .ConfigureAwait(false);
        }
        else
        {
            await HandleChargedOrbUsedAsync(player, stack.Value.InventoryId, stack.Value.ItemId, use.TargetInventoryId, use.TargetId)
                .ConfigureAwait(false);
        }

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

        ItemLocation? targetLoc = SiphonAffixService.LocateItem(
            Game.ItemsOf(player),
            Game.StashOf(player),
            targetInventoryId,
            targetItemId);
        if (targetLoc is null)
        {
            await TellPlayerAsync(player, "Orb of Siphoning: Target item could not be found.").ConfigureAwait(false);
            return;
        }

        if (targetLoc.IsWorn)
        {
            await TellPlayerAsync(player, "Orb of Siphoning: Unequip the item before siphoning a modifier.").ConfigureAwait(false);
            return;
        }

        ItemAffixView view = affixService.InspectItem(
            targetInventoryId,
            targetItemId,
            targetLoc.Item,
            Game.ItemsFor(player),
            Game.RollsFor(player));

        if (SiphonAffixService.ValidateStealTarget(view) is { } reason)
        {
            await TellPlayerAsync(player, $"Orb of Siphoning: {reason}").ConfigureAwait(false);
            return;
        }

        var options = view.Affixes.Select(a => new SiphonAffixOption(
            Index: a.Index,
            ModId: a.ModId,
            DisplayName: a.DisplayName,
            StatText: a.StatText,
            IsPrefix: a.IsPrefix,
            IsSuffix: a.IsSuffix,
            Group: a.Group,
            Tier: a.Tier,
            RolledValues: [.. a.RolledValues],
            Selectable: !a.IsFractured,
            DisabledReason: a.IsFractured ? "Fractured modifier cannot be siphoned." : null)).ToList();

        var session = new PendingSession(
            SessionToken: NextSessionToken(),
            Mode: SiphonPickerMode.Steal,
            CurrencyInventoryId: currencyInventoryId,
            CurrencyItemId: currencyItemId,
            TargetInventoryId: targetInventoryId,
            TargetItemId: targetItemId,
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
        AccountStash stash = Game.StashOf(player);
        ItemCatalog catalog = Game.ItemsFor(player);

        ItemLocation? currencyLoc = SiphonAffixService.LocateItem(inventories, stash, currencyInventoryId, currencyItemId);
        if (currencyLoc is null)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: Orb could not be found.").ConfigureAwait(false);
            return;
        }

        StoredAffix? stored = affixService.ReadStoredAffix(currencyLoc.Item, catalog);
        if (stored is null)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: This orb has no stored modifier.").ConfigureAwait(false);
            return;
        }

        ItemLocation? targetLoc = SiphonAffixService.LocateItem(inventories, stash, targetInventoryId, targetItemId);
        if (targetLoc is null)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: Destination item could not be found.").ConfigureAwait(false);
            return;
        }

        if (targetLoc.IsWorn)
        {
            await TellPlayerAsync(player, "Charged Orb of Siphoning: Unequip the destination item before imbuing.").ConfigureAwait(false);
            return;
        }

        ItemAffixView view = affixService.InspectItem(targetInventoryId, targetItemId, targetLoc.Item, catalog, Game.RollsFor(player));
        if (SiphonAffixService.ValidateStealTarget(view) is { } reason)
        {
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: {reason}").ConfigureAwait(false);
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
            string why = options.FirstOrDefault()?.DisabledReason ?? "No compatible modifier slot on target item.";
            await TellPlayerAsync(player, $"Charged Orb of Siphoning: Cannot imbue onto {view.ItemName} — {why}").ConfigureAwait(false);
            return;
        }

        var session = new PendingSession(
            SessionToken: NextSessionToken(),
            Mode: SiphonPickerMode.Imbue,
            CurrencyInventoryId: currencyInventoryId,
            CurrencyItemId: currencyItemId,
            TargetInventoryId: targetInventoryId,
            TargetItemId: targetItemId,
            StoredAffix: stored,
            Options: options);
        SetPending(player, session);

        await DispatchPickerAsync(player, session, view).ConfigureAwait(false);
    }

    private Task HandleBridgeSelectAffixAsync(Player player, string sessionToken, int affixIndex) =>
        HandleAffixSelectionAsync(player, sessionToken, affixIndex);

    private Task HandleBridgeCancelPickerAsync(Player player, string sessionToken) =>
        HandleCancelPickerAsync(player, sessionToken);

    private async Task HandleAffixSelectionAsync(Player player, string sessionToken, int affixIndex)
    {
        if (_affixService is not { } affixService)
            return;

        PendingSession? pending = GetPending(player);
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

        if (pending.Mode == SiphonPickerMode.Steal)
        {
            StealCommitResult commit = await affixService.CommitStealAsync(
                player,
                pending.CurrencyInventoryId,
                pending.CurrencyItemId,
                pending.TargetInventoryId,
                pending.TargetItemId,
                affixIndex).ConfigureAwait(false);

            ClearPending(player);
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
                pending.CurrencyInventoryId,
                pending.CurrencyItemId,
                pending.TargetInventoryId,
                pending.TargetItemId,
                affixIndex,
                _settings).ConfigureAwait(false);

            ClearPending(player);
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
        SiphonPickerMode mode = SiphonPickerMode.Steal;
        PendingSession? existing = GetPending(player);
        if (existing is not null && string.Equals(existing.SessionToken, sessionToken, StringComparison.Ordinal))
        {
            mode = existing.Mode;
            ClearPending(player);
        }

        const string msg = "Orb of Siphoning cancelled. No orbs were consumed.";
        await NotifyResultAsync(player, sessionToken, success: false, mode, msg, closePicker: true).ConfigureAwait(false);
    }

    private async Task HandleCommandAsync(Player player, string[] args)
    {
        string sub = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "help";
        switch (sub)
        {
            case "give":
            {
                ushort count = (ushort)_settings.DefaultGrantCount;
                if (args.Length > 1 && ushort.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort parsed))
                    count = Math.Clamp(parsed, (ushort)1, SiphonProtocol.EmptyOrbMaxStack);

                (_, string message) = await SiphonAffixService.GrantEmptyOrbsAsync(player, count).ConfigureAwait(false);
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

                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int oneBased) || oneBased < 1)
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
                PendingSession? pending = GetPending(player);
                if (pending is null)
                {
                    await TellPlayerAsync(player, "No active Orb of Siphoning selection to cancel.").ConfigureAwait(false);
                    return;
                }

                await HandleCancelPickerAsync(player, pending.SessionToken).ConfigureAwait(false);
                return;
            }

            default:
            {
                await TellPlayerAsync(
                    player,
                    $"Orb of Siphoning: /siphon give [1..20] (default {_settings.DefaultGrantCount}) — grant empty orbs | Right-click Empty Orb -> click Magic/Rare item to steal a mod into a Charged Orb | Right-click Charged Orb -> click Magic/Rare item to replace a mod | Vanilla fallback: /siphon pick <1..N> or /siphon cancel.")
                    .ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task DispatchPickerAsync(Player player, PendingSession pending, ItemAffixView view)
    {
        if (_bridge is { } bridge && bridge.IsPluginReady(player))
        {
            string prompt = pending.Mode == SiphonPickerMode.Steal
                ? "Select an explicit modifier to siphon into a Charged Orb."
                : "Select a compatible modifier to replace with the stored modifier.";

            var openMsg = new OpenSiphonPicker(
                SessionToken: pending.SessionToken,
                Mode: pending.Mode,
                CurrencyInventoryId: pending.CurrencyInventoryId,
                CurrencyItemId: pending.CurrencyItemId,
                TargetInventoryId: pending.TargetInventoryId,
                TargetItemId: pending.TargetItemId,
                TargetItemName: view.ItemName,
                TargetBaseType: view.BaseType,
                TargetRarity: view.Rarity.ToString(),
                StoredAffix: pending.StoredAffix?.ToDto(),
                Affixes: pending.Options,
                PromptText: prompt);

            await bridge.SendOpenPickerAsync(player, openMsg).ConfigureAwait(false);
            return;
        }

        var sb = new StringBuilder();
        if (pending.Mode == SiphonPickerMode.Steal)
        {
            sb.Append(CultureInfo.InvariantCulture, $"[Orb of Siphoning] Select a modifier to steal from {view.ItemName}: ");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"[Charged Orb of Siphoning] Stored: [{pending.StoredAffix?.SlotTag}] {pending.StoredAffix?.DisplayText}. Replace on {view.ItemName}: ");
        }

        for (int i = 0; i < pending.Options.Count; i++)
        {
            SiphonAffixOption opt = pending.Options[i];
            if (i > 0) sb.Append(" | ");
            if (opt.Selectable)
                sb.Append(CultureInfo.InvariantCulture, $"({i + 1}) [{opt.SlotTag}] {opt.StatText}");
            else
                sb.Append(CultureInfo.InvariantCulture, $"({i + 1}) [LOCKED] {opt.StatText}");
        }

        sb.Append(" — Type '/siphon pick <number>' or '/siphon cancel'.");
        await TellPlayerAsync(player, sb.ToString()).ConfigureAwait(false);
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

    private void ClearPending(Player player)
    {
        if (_pending.TryGetValue(player, out PlayerSessionSlot? slot))
            slot.Current = null;
    }

    private string NextSessionToken() =>
        $"siphon-{Interlocked.Increment(ref _sessionCounter).ToString(CultureInfo.InvariantCulture)}";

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
