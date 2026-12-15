using System.Runtime.InteropServices;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Addresses;
using LocalExile.Client.Sdk.Raw;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Protocol;
using LocalExile.Mods.Mercenaries326;

namespace Mercenaries326.Client;

/// <summary>LECE client half. Both official hook chains remain dormant until a current-session reply.</summary>
public sealed class Mercenaries326ClientMod : IClientMod, IDisposable
{
    /// <summary>Optional Address Library symbol name for <c>GetPlayerAscendancyRow</c>.</summary>
    public const string GetPlayerAscendancyRowSymbol = "components.get_player_ascendancy_row";

    /// <summary>Verified shared 3.29.3c / 3.29.3d <c>.text</c> RVA of <c>GetPlayerAscendancyRow</c>.</summary>
    public const ulong GetPlayerAscendancyRowRva = 0x242D3F0UL;

    /// <summary>
    /// Verified 16-byte Win64 prologue of <c>GetPlayerAscendancyRow</c> (zero <c>.rdata</c> operands; identical on 3.29.3c &amp; 3.29.3d).
    /// </summary>
    public const string GetPlayerAscendancyRowExpectedBytes = "488bc448895810488970205557415648";

    /// <summary>Optional Address Library symbol name for <c>CanMercenaryEquipItem</c>.</summary>
    public const string CanMercenaryEquipItemSymbol = "items.can_mercenary_equip_item";

    /// <summary>Verified shared 3.29.3c / 3.29.3d <c>.text</c> RVA of <c>CanMercenaryEquipItem</c>.</summary>
    public const ulong CanMercenaryEquipItemRva = 0x2480D70UL;

    /// <summary>
    /// Verified 20-byte Win64 prologue of <c>CanMercenaryEquipItem</c> (zero <c>.rdata</c> operands; identical on 3.29.3c &amp; 3.29.3d).
    /// </summary>
    public const string CanMercenaryEquipItemExpectedBytes = "48895c2408488974241848897c24204889542410";

    /// <summary>
    /// Encoded 3.29 Player class byte for Scion (<c>Characters.IntegerId = 0</c>) + Luminary (<c>Ascendancy.ClassNo = 3</c>):
    /// <c>0 | ((3 &amp; 3) &lt;&lt; 6) = 0xC0</c>.
    /// </summary>
    public const byte ScionLuminaryClassByte = 0xC0;

    /// <summary><c>Inventories._row</c> for <c>BodyArmour1</c> (<c>r8d == 1</c> in <c>CanMercenaryEquipItem</c>).</summary>
    public const uint BodyArmourSlotId = 1u;

    private IClientContext? _context;
    private readonly List<IDisposable> _subscriptions = [];
    private ExilePanel? _panel;
    private IDisposable? _ascendancyHook;
    private IDisposable? _canEquipHook;
    private nint _luminaryClassBytePtr;
    private volatile ExileStateSync? _state;
    private volatile string? _session;
    private volatile bool _unloading;
    private volatile bool _rosterDirty;
    private volatile bool _goldChanged;
    private bool _inArea;
    private bool _exileRequested;

    // LECE resets the handshake on a live-to-live socket swap, even without a Disconnected event.
    public bool IsServerEnabled => !_unloading && _state is { Enabled: true } state
        && state.Session == _session && _context?.Net.IsHandshakeComplete == true;

    public bool IsUniqueBodyArmourAllowed => IsServerEnabled && !_rosterDirty
        && _state is { AllowUniqueBodyArmour: true, PermanentRoster: true };

    /// <summary>Whether both native pre-hooks are currently armed.</summary>
    public bool HooksInstalled => _ascendancyHook is not null && _canEquipHook is not null;

    /// <inheritdoc/>
    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        try
        {
            _panel = new ExilePanel(context, Confirm);
            _subscriptions.Add(context.Net.OnGameThread<ExileStateSync>(OnStateSync));
            _subscriptions.Add(context.Net.OnGameThread<ExileStateRequest>(_ => Refresh()));
            _subscriptions.Add(context.Game.PacketObserver.ObserveRulesetPackets(0xa2, _ => _rosterDirty = true));
            _subscriptions.Add(context.Game.PacketObserver.ObserveServerPackets(0x026e, _ => _goldChanged = true));
            context.Net.HandshakeCompleted += OnHandshake;
            var lifecycle = context.Game.Lifecycle;
            lifecycle.Connected += OnConnected;
            lifecycle.Disconnected += OnExit;
            lifecycle.AreaEntered += OnAreaEntered;
            lifecycle.AreaLeft += OnExit;
            lifecycle.Frame += OnFrame;
            context.Game.Screens.HudChanged += OnHudChanged;
            context.Game.Screens.ScreenChanged += OnScreenChanged;
            _inArea = lifecycle.CurrentAreaId is not null || context.Game.Screens.IsInGame;
            InstallHooks(context);
            Refresh();
        }
        catch
        {
            CleanupResources();
            throw;
        }
    }

    private void InstallHooks(IClientContext context)
    {
        if (!TryResolveTarget(
                context.Addresses,
                GetPlayerAscendancyRowSymbol,
                GetPlayerAscendancyRowRva,
                GetPlayerAscendancyRowExpectedBytes,
                out nint ascendancyAddr,
                out string ascendancyBytes) ||
            !TryResolveTarget(
                context.Addresses,
                CanMercenaryEquipItemSymbol,
                CanMercenaryEquipItemRva,
                CanMercenaryEquipItemExpectedBytes,
                out nint canEquipAddr,
                out string canEquipBytes))
        {
            context.Logger.Warn(
                $"Unsupported client build '{context.Addresses.BuildVersion}' ({context.Addresses.Build}); " +
                "mercenaries326 native hooks skipped.");
            return;
        }

        IRawMemory raw = context.Raw;
        nint classByteBuf = Marshal.AllocHGlobal(1);
        Marshal.WriteByte(classByteBuf, ScionLuminaryClassByte);
        Volatile.Write(ref _luminaryClassBytePtr, classByteBuf);

        _ascendancyHook = raw.InstallHookChain(ascendancyAddr, ascendancyBytes, HookPhase.Pre, OnGetPlayerAscendancyRowPre);
        _canEquipHook = raw.InstallHookChain(canEquipAddr, canEquipBytes, HookPhase.Pre, OnCanMercenaryEquipItemPre);
    }

    /// <inheritdoc/>
    public void Unload() => CleanupResources();

    /// <inheritdoc/>
    public void Dispose() => CleanupResources();

    private void OnStateSync(ExileStateSync state)
    {
        if (_unloading || !_inArea || _context?.Net.IsHandshakeComplete != true || _session is null
            || state.Session != _session || state.Generation <= (_state?.Generation ?? 0)
            || state.Exiled is not { Length: <= ExileRules.Limit }) return;
        bool hadOffer = _state?.Offer is not null;
        _state = state;
        bool encounterOpen = _context.Game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter);
        if (IsServerEnabled && encounterOpen && state.Offer is not null)
        {
            _exileRequested = false;
            _panel?.Update(state);
            return;
        }
        _panel?.Hide();
        // When the server accepts an Exile duel (via UI or /merc326 exile), the encounter moves out
        // of Stage.Talk (Offer becomes null). Dismiss the stock EncounterMercenaryLoadout window via
        // Control::SetVisible(false) so the client immediately sends C->S 0x01d4 0 and unpauses the duel.
        if (encounterOpen && (hadOffer || _exileRequested) && state.Offer is null)
        {
            _exileRequested = false;
            if (_context.Game.Screens.GetPanelControl(GamePanel.MercenaryEncounter) is { Visible: true } encounter)
                encounter.Visible = false;
        }
        else if (state.Offer is null)
        {
            _exileRequested = false;
        }
    }

    private void Refresh()
    {
        if (_unloading || !_inArea || _context is not { Net.IsHandshakeComplete: true } context) return;
        _session ??= Guid.NewGuid().ToString("N");
        context.Net.Send(new ExileStateRequest(_session));
    }

    private void Confirm(ExileStateSync snapshot, byte? replace)
    {
        if (!IsServerEnabled || snapshot != _state || snapshot.Offer is not { Refusal: null } offer
            || _context is not { } context || !context.Game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter)) return;
        _exileRequested = true;
        context.Net.Send(new ExileRequest(snapshot.Session, snapshot.Generation, offer.AttributeMask, offer.WagerCost, replace));
    }

    private void Invalidate()
    {
        _session = null;
        _state = null;
        _rosterDirty = false;
        _goldChanged = false;
        _exileRequested = false;
        _panel?.Hide();
    }

    private void OnConnected() => Invalidate();

    private void OnExit(string? reason)
    {
        _inArea = false;
        Invalidate();
    }

    private void OnAreaEntered(AreaEventArgs area)
    {
        _inArea = true;
        Invalidate();
        Refresh();
    }

    private void OnHudChanged(HudChangedEventArgs hud)
    {
        _inArea = hud.NewHud != 0;
        Invalidate();
        Refresh();
    }

    private void OnHandshake(ServerHandshake handshake)
    {
        // Revoke immediately, even if the notification arrived on a transport thread.
        _session = null;
        _state = null;
        _context?.Scheduler.RunOnGameThread(() =>
        {
            if (_unloading) return;
            Invalidate();
            Refresh();
        });
    }

    private void OnScreenChanged(ScreenChangedEventArgs change)
    {
        if (change.Panel != GamePanel.MercenaryEncounter) return;
        _panel?.Hide();
        if (change.IsOpen) Refresh(); // Met -> Talk happens on interaction, after the spawn snapshot.
    }

    private void OnFrame(float delta)
    {
        if (_session is not null && _context?.Net.IsHandshakeComplete != true) Invalidate();
        bool refresh = false;
        if (_goldChanged)
        {
            _goldChanged = false;
            refresh = IsServerEnabled && _context!.Game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter);
        }
        if (_rosterDirty)
        {
            if (_state is { } state) _state = state with { PermanentRoster = false };
            _rosterDirty = false;
            refresh = true;
        }
        if (refresh) Refresh();
        _panel?.Tick();
    }

    private void OnGetPlayerAscendancyRowPre(HookContext ctx)
    {
        if (!IsServerEnabled) return;
        nint classBytePtr = Volatile.Read(ref _luminaryClassBytePtr);
        if (classBytePtr != nint.Zero)
        {
            ctx.Args[0] = unchecked((ulong)classBytePtr);
        }
    }

    private void OnCanMercenaryEquipItemPre(HookContext ctx)
    {
        if (!IsUniqueBodyArmourAllowed || (uint)ctx.Args[2] != BodyArmourSlotId || _context is not { } context
            || context.Game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter)) return;

        // Compare LECE's item identity with the call arguments. Never read a possibly unrelated native pointer.
        var hover = context.Game.Hover;
        nint entity;
        string path;
        if (hover.CursorItem is { Mode: CursorMode.HoldingItem, Rarity: ItemRarity.Unique, IsIdentified: true } held)
            (entity, path) = (held.EntityHandle, held.MetadataPath);
        else if (hover.CursorItem is null && hover.HoveredItem is { Rarity: ItemRarity.Unique, IsIdentified: true } item)
            (entity, path) = (item.EntityHandle, item.MetadataPath);
        else return;

        if (entity != 0 && (ctx.Args[0] == (ulong)entity || ctx.Args[1] == (ulong)entity)
            && path.StartsWith("Metadata/Items/Armours/BodyArmours/", StringComparison.OrdinalIgnoreCase))
            ctx.Args[2] = 0;
    }

    private void CleanupResources()
    {
        _unloading = true;
        _session = null;
        _state = null;
        IClientContext? context = Interlocked.Exchange(ref _context, null);
        if (context is null) return;
        context.Net.HandshakeCompleted -= OnHandshake;
        var lifecycle = context.Game.Lifecycle;
        lifecycle.Connected -= OnConnected;
        lifecycle.Disconnected -= OnExit;
        lifecycle.AreaEntered -= OnAreaEntered;
        lifecycle.AreaLeft -= OnExit;
        lifecycle.Frame -= OnFrame;
        context.Game.Screens.HudChanged -= OnHudChanged;
        context.Game.Screens.ScreenChanged -= OnScreenChanged;

        // Remove native hooks FIRST so no callback can ever read _luminaryClassBytePtr after it is freed.
        Interlocked.Exchange(ref _canEquipHook, null)?.Dispose();
        Interlocked.Exchange(ref _ascendancyHook, null)?.Dispose();

        nint classByteBuf = Interlocked.Exchange(ref _luminaryClassBytePtr, nint.Zero);
        if (classByteBuf != nint.Zero)
        {
            Marshal.FreeHGlobal(classByteBuf);
        }
        _panel?.Dispose();
        _panel = null;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    private static bool TryResolveTarget(
        IAddressLibrary addresses,
        string symbolName,
        ulong fallbackRva,
        string fallbackExpectedBytes,
        out nint targetAddress,
        out string expectedBytes)
    {
        if (addresses.TryGetEntry(symbolName, out AddressEntry? entry) &&
            entry is { IsVerified: true } &&
            addresses.TryResolveAddress(symbolName, out nint resolved) &&
            resolved != nint.Zero)
        {
            targetAddress = resolved;
            expectedBytes = string.IsNullOrWhiteSpace(entry.ExpectedBytes)
                ? fallbackExpectedBytes
                : entry.ExpectedBytes;
            return true;
        }

        if (addresses.Build is ClientBuildId.Build3293d or ClientBuildId.Build3293c &&
            addresses.ImageBase != nint.Zero)
        {
            targetAddress = unchecked((nint)((ulong)addresses.ImageBase + fallbackRva));
            expectedBytes = fallbackExpectedBytes;
            return true;
        }

        targetAddress = nint.Zero;
        expectedBytes = string.Empty;
        return false;
    }
}
