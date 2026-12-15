using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Addresses;
using LocalExile.Client.Sdk.Raw;
using LocalExile.Client.Sdk.Engine;

namespace Crucible.Client;

/// <summary>
/// LECE client plugin for the <c>crucible</c> dual mod (Path of Exile 3.29.3c &amp; 3.29.3d).
/// <para>
/// Restores the native 3.21 Crucible Forge popup conversation that GGG removed from <c>CrucibleRules</c> (<c>0x89</c>)
/// in 3.29 while keeping every UI widget, sound, click-and-hold channel trigger, and KB/M Orb of Scouring confirmation
/// dialog intact inside <c>Game.exe</c>:
/// <list type="number">
/// <item><description><c>CrucibleRules::HandlePacket</c> (<c>RVA 0x1682B90</c>) and <c>CrucibleRules::~CrucibleRules</c>
/// (<c>RVA 0x16829C0</c>): track the live area's <c>CrucibleRules*</c> safely so server messages can dispatch the
/// removed listener vtable slots <c>slot 1</c> (<c>OnItemSelected</c>), <c>slot 4</c> (<c>OnXpPreview</c>), and
/// <c>slot 6</c> (<c>OnCompleted</c> item highlight) on the game thread.</description></item>
/// <item><description><c>CrucibleWeaponSelect::OnWeaponClick</c> (<c>RVA 0x03E6630</c>) and
/// <c>CrucibleTreePage::OnBackClick</c> (<c>RVA 0x03E8540</c>): forward Page 0 weapon picks (equipped slots plus the
/// Page 0 MainInventory slot) and Page 1 Back clicks to the server over <c>HostRuleset 0xA0</c>.</description></item>
/// <item><description><c>CrucibleTree::OnNodeMouseDown</c> (<c>RVA 0x03F7BF0</c>): forward selectable branch picks in
/// <see cref="HookPhase.Pre"/> (before the client starts native click-and-hold <c>crucible_channel</c>), while leaving
/// allocated nodes (<c>state == 6</c>) untouched so native KB/M Orb of Scouring unallocation (<c>C→S 0x0116</c>) runs
/// natively inside the Forge popup.</description></item>
/// </list>
/// Stays completely dormant on servers without <c>crucible</c>, and restores all hooks cleanly on disconnect or unload.
/// </para>
/// </summary>
public sealed class CrucibleClientMod : IClientMod, IDisposable
{
    public const string StateMessageType = "CruciblePopupState";
    public const string ItemSyncMessageType = "CruciblePopupItemSync";
    public const string XpPreviewMessageType = "CruciblePopupXpPreview";
    public const string CompletedMessageType = "CruciblePopupCompleted";
    public const string SelectItemMessageType = "CruciblePopupSelectItem";
    public const string SelectNodeMessageType = "CruciblePopupSelectNode";

    // Verified shared 3.29.3c / 3.29.3d RVAs and zero-RIP-relative prologues.
    public const ulong CrucibleRulesHandlePacketRva = 0x1682B90UL;
    public const string CrucibleRulesHandlePacketBytes = "48895c240848896c24185657415441564157";

    public const ulong CrucibleRulesDtorRva = 0x16829C0UL;
    public const string CrucibleRulesDtorBytes = "48895c24084889742410574883ec208bfa488bf1";

    public const ulong WeaponSelectOnClickRva = 0x03E6630UL;
    public const string WeaponSelectOnClickBytes = "48895c2410574883ec3048c744242814000000";

    public const ulong TreePageOnBackClickRva = 0x03E8540UL;
    public const string TreePageOnBackClickBytes = "48895c2408574883ec30488bfa488bd9488b81e8";

    public const ulong TreeOnNodeMouseDownRva = 0x03F7BF0UL;
    public const string TreeOnNodeMouseDownBytes = "48895c2410488974241848897c24205541544155";

    const uint CrucibleRulesetId = 0x89u;
    const int ListenerListOffset = 0x18;
    const int VectorADirectBeginOffset = 0xA0;
    const int VectorADirectEndOffset = 0xA8;
    const int VectorBHandleBeginOffset = 0x08;
    const int VectorBHandleEndOffset = 0x10;
    const int MaxListenersPerVector = 64;

    const int SlotOnItemSelected = 1;
    const int SlotOnXpPreview = 4;
    const int SlotOnCompleted = 6;

    // Verified struct offsets (shared 3.29.3c & 3.29.3d).
    const int SlotWidgetInventoryIdOffset = 0x668;
    const int SlotWidgetItemIdOffset = 0x66C;
    const int TreePageBackButtonOffset = 0x2E8;
    const int ControlFlagsOffset = 0x1E8;
    const int ControlVisibleBit = 11;
    const int TreeInteractiveModeOffset = 0x2B5;
    const int TreeHasTreeOffset = 0x780;
    const int TreeColumnStatesBeginOffset = 0x6C0;
    const int TreeColumnStatesEndOffset = 0x6C8;
    const int NodeColumnOffset = 0x2B0;
    const int NodeRowOffset = 0x2B4;
    const int NodeStateOffset = 0x2EC;

    public sealed record CruciblePopupState(bool Enabled);
    public sealed record CruciblePopupItemSync(uint InventoryId, uint ItemId);
    public sealed record CruciblePopupXpPreview(int Experience);
    public sealed record CruciblePopupCompleted(uint InventoryId, uint ItemId);
    public sealed record CruciblePopupSelectItem(uint InventoryId, uint ItemId);
    public sealed record CruciblePopupSelectNode(int Column, int Row);

    public sealed record CruciblePopupChannel(ushort Sequence);
    public sealed record CruciblePopupButton(ushort Sequence, bool Held);

    private IDisposable? _channelSub;
    private IDisposable? _mouseSub;
    private bool _leftDown;
    private ushort? _channelSequence;
    private IClientContext? _context;
    private IRawMemory? _raw;

    private IDisposable? _stateSub;
    private IDisposable? _itemSyncSub;
    private IDisposable? _xpPreviewSub;
    private IDisposable? _completedSub;

    private IDisposable? _rulesHandleHook;
    private IDisposable? _rulesDtorHook;
    private IDisposable? _weaponClickHook;
    private IDisposable? _backClickHook;
    private IDisposable? _nodeMouseDownHook;

    private nint _crucibleRulesPtr;
    private nint _crucibleRulesVtable;

    private readonly object _pendingGate = new();
    private ulong? _pendingItemPacked;
    private int? _pendingXpPreview;
    private ulong? _pendingCompletedPacked;

    private volatile bool _serverEnabled;
    private volatile bool _unloading;

    public bool IsServerEnabled => _serverEnabled;

    public bool HooksInstalled =>
        _rulesHandleHook is not null
        && _rulesDtorHook is not null
        && _weaponClickHook is not null
        && _backClickHook is not null
        && _nodeMouseDownHook is not null;

    /// <inheritdoc/>
    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        _serverEnabled = false;
        Volatile.Write(ref _crucibleRulesPtr, nint.Zero);
        Volatile.Write(ref _crucibleRulesVtable, nint.Zero);
        ClearPending();

        if (!TryResolveRva(context.Addresses, CrucibleRulesHandlePacketRva, out nint handlePacketAddr)
            || !TryResolveRva(context.Addresses, CrucibleRulesDtorRva, out nint rulesDtorAddr)
            || !TryResolveRva(context.Addresses, WeaponSelectOnClickRva, out nint weaponClickAddr)
            || !TryResolveRva(context.Addresses, TreePageOnBackClickRva, out nint backClickAddr)
            || !TryResolveRva(context.Addresses, TreeOnNodeMouseDownRva, out nint nodeMouseDownAddr))
        {
            context.Logger.Warn(
                $"Unsupported client build '{context.Addresses.BuildVersion}' ({context.Addresses.Build}); " +
                "crucible native Forge popup hooks skipped.");
            return;
        }

        IRawMemory raw;
        try
        {
            raw = context.Raw;
        }
        catch (RawAccessDeniedException ex)
        {
            context.Logger.Error(
                "crucible requires nativeClient.rawAccess=true in mod.json to restore the native Forge popup.",
                ex);
            throw;
        }
        _raw = raw;

        try
        {
            _mouseSub = context.Game.Input.OnMouse(OnMouse, allowWhenTextInputFocused: true);
            _channelSub = context.Net.On<CruciblePopupChannel>(OnChannel, nameof(CruciblePopupChannel));
            _stateSub = context.Net.On<CruciblePopupState>(OnPopupState, StateMessageType);
            _itemSyncSub = context.Net.On<CruciblePopupItemSync>(OnItemSync, ItemSyncMessageType);
            _xpPreviewSub = context.Net.On<CruciblePopupXpPreview>(OnXpPreview, XpPreviewMessageType);
            _completedSub = context.Net.On<CruciblePopupCompleted>(OnCompleted, CompletedMessageType);

            context.Game.Lifecycle.AreaLeft += OnAreaLeft;
            context.Game.Lifecycle.Disconnected += OnDisconnected;

            _rulesHandleHook = raw.InstallHookChain(
                handlePacketAddr, CrucibleRulesHandlePacketBytes, HookPhase.Pre, OnCrucibleRulesHandlePacketPre);
            _rulesDtorHook = raw.InstallHookChain(
                rulesDtorAddr, CrucibleRulesDtorBytes, HookPhase.Pre, OnCrucibleRulesDtorPre);
            _weaponClickHook = raw.InstallHookChain(
                weaponClickAddr, WeaponSelectOnClickBytes, HookPhase.Pre, OnWeaponClickPre);
            _backClickHook = raw.InstallHookChain(
                backClickAddr, TreePageOnBackClickBytes, HookPhase.Pre, OnBackClickPre);
            _nodeMouseDownHook = raw.InstallHookChain(
                nodeMouseDownAddr, TreeOnNodeMouseDownBytes, HookPhase.Pre, OnNodeMouseDownPre);

            context.Logger.Info(
                $"crucible native Forge popup hooks armed on {context.Addresses.BuildVersion}; dormant until server sync.");
        }
        catch (Exception ex)
        {
            context.Logger.Error("Failed to arm crucible Forge popup hooks; cleaning up.", ex);
            CleanupResources();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Unload() => CleanupResources();

    /// <inheritdoc/>
    public void Dispose() => CleanupResources();

    // Predictive skill repeats can pause for over a second with the button still down.
    // Reply once at channel start (including a tap already released), then only on mouse-up.
    private void OnChannel(CruciblePopupChannel channel) => EnqueueOrDispatch(() =>
    {
        if (!_serverEnabled || _context is not { } context) return;
        _channelSequence = _leftDown ? channel.Sequence : null;
        context.Net.Send(new CruciblePopupButton(channel.Sequence, _leftDown), nameof(CruciblePopupButton));
    });

    private void OnMouse(MouseEventArgs e)
    {
        if (e.Button != MouseButton.Left || _unloading) return;
        if (e.Kind == InputEventKind.Down) _leftDown = true;
        if (e.Kind != InputEventKind.Up) return;
        _leftDown = false;
        if (_channelSequence is not ushort sequence) return;
        _channelSequence = null;
        _context?.Net.Send(new CruciblePopupButton(sequence, false), nameof(CruciblePopupButton));
    }

    private void OnPopupState(CruciblePopupState state)
    {
        if (_unloading || state is null) return;
        bool changed = _serverEnabled != state.Enabled;
        _serverEnabled = state.Enabled;
        if (!state.Enabled) ClearPending();
        if (changed)
            _context?.Logger.Info($"crucible Forge popup bridge state: enabled={state.Enabled}.");
    }

    private void OnItemSync(CruciblePopupItemSync sync)
    {
        if (_unloading || sync is null) return;
        _serverEnabled = true;
        ulong packed = PackItem(sync.InventoryId, sync.ItemId);
        EnqueueOrDispatch(() =>
        {
            if (Volatile.Read(ref _crucibleRulesPtr) == nint.Zero)
            {
                lock (_pendingGate) _pendingItemPacked = packed;
                return;
            }
            DispatchListenerSlot(SlotOnItemSelected, packed);
        });
    }

    private void OnXpPreview(CruciblePopupXpPreview preview)
    {
        if (_unloading || preview is null) return;
        _serverEnabled = true;
        int xp = Math.Max(0, preview.Experience);
        EnqueueOrDispatch(() =>
        {
            if (Volatile.Read(ref _crucibleRulesPtr) == nint.Zero)
            {
                lock (_pendingGate) _pendingXpPreview = xp;
                return;
            }
            DispatchListenerSlot(SlotOnXpPreview, unchecked((uint)xp));
        });
    }

    private void OnCompleted(CruciblePopupCompleted completed)
    {
        if (_unloading || completed is null) return;
        _serverEnabled = true;
        ulong packed = PackItem(completed.InventoryId, completed.ItemId);
        if (packed == 0) return;
        EnqueueOrDispatch(() =>
        {
            if (Volatile.Read(ref _crucibleRulesPtr) == nint.Zero)
            {
                lock (_pendingGate) _pendingCompletedPacked = packed;
                return;
            }
            DispatchListenerSlot(SlotOnCompleted, packed);
        });
    }

    private void EnqueueOrDispatch(Action action)
    {
        IClientContext? context = _context;
        if (context is null || _unloading) return;
        context.Scheduler.RunOnGameThread(() =>
        {
            if (!_unloading) action();
        });
    }

    private void OnAreaLeft(string _)
    {
        Volatile.Write(ref _crucibleRulesPtr, nint.Zero);
        ClearPending();
    }

    private void OnDisconnected(string? reason)
    {
        bool wasEnabled = _serverEnabled;
        _serverEnabled = false;
        Volatile.Write(ref _crucibleRulesPtr, nint.Zero);
        ClearPending();
        if (wasEnabled)
            _context?.Logger.Info($"crucible Forge popup bridge returned to dormant mode on disconnect ({reason ?? "none"}).");
    }

    private void OnCrucibleRulesHandlePacketPre(HookContext ctx)
    {
        if (_unloading || _raw is not { } raw) return;
        nint rules = unchecked((nint)ctx.Args[0]);
        if (rules == nint.Zero) return;

        Volatile.Write(ref _crucibleRulesPtr, rules);
        if (Volatile.Read(ref _crucibleRulesVtable) == nint.Zero)
        {
            try
            {
                nint vt = raw.Read<nint>(rules);
                if (vt != nint.Zero) Volatile.Write(ref _crucibleRulesVtable, vt);
            }
            catch { }
        }

        bool hasPending;
        lock (_pendingGate)
        {
            hasPending = _pendingItemPacked.HasValue || _pendingXpPreview.HasValue || _pendingCompletedPacked.HasValue;
        }
        if (hasPending)
            EnqueueOrDispatch(FlushPendingOnGameThread);
    }

    private void FlushPendingOnGameThread()
    {
        if (_unloading || Volatile.Read(ref _crucibleRulesPtr) == nint.Zero) return;
        ulong? itemPacked;
        int? xpPreview;
        ulong? completedPacked;
        lock (_pendingGate)
        {
            itemPacked = _pendingItemPacked;
            xpPreview = _pendingXpPreview;
            completedPacked = _pendingCompletedPacked;
            _pendingItemPacked = null;
            _pendingXpPreview = null;
            _pendingCompletedPacked = null;
        }
        if (itemPacked is ulong ip) DispatchListenerSlot(SlotOnItemSelected, ip);
        if (xpPreview is int xp) DispatchListenerSlot(SlotOnXpPreview, unchecked((uint)xp));
        if (completedPacked is ulong cp) DispatchListenerSlot(SlotOnCompleted, cp);
    }

    private void OnCrucibleRulesDtorPre(HookContext ctx)
    {
        nint dying = unchecked((nint)ctx.Args[0]);
        if (dying != nint.Zero && Volatile.Read(ref _crucibleRulesPtr) == dying)
        {
            Interlocked.CompareExchange(ref _crucibleRulesPtr, nint.Zero, dying);
            ClearPending();
        }
    }

    private void OnWeaponClickPre(HookContext ctx)
    {
        if (_unloading || !_serverEnabled || _raw is not { } raw || _context is not { } context) return;
        nint slotWidget = unchecked((nint)ctx.Args[1]);
        if (slotWidget == nint.Zero) return;

        try
        {
            uint invId = raw.Read<uint>(slotWidget + SlotWidgetInventoryIdOffset);
            uint itemId = raw.Read<uint>(slotWidget + SlotWidgetItemIdOffset);
            if (invId == 0 || itemId == 0) return;
            context.Net.Send(new CruciblePopupSelectItem(invId, itemId), SelectItemMessageType);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"crucible OnWeaponClick failed: {ex.Message}");
        }
    }

    private void OnBackClickPre(HookContext ctx)
    {
        if (_unloading || !_serverEnabled || _raw is not { } raw || _context is not { } context) return;
        nint page1 = unchecked((nint)ctx.Args[0]);
        if (page1 == nint.Zero) return;

        try
        {
            nint backBtn = raw.Read<nint>(page1 + TreePageBackButtonOffset);
            if (backBtn == nint.Zero) return;
            uint flags = raw.Read<uint>(backBtn + ControlFlagsOffset);
            if (((flags >> ControlVisibleBit) & 1u) == 0u) return;
            context.Net.Send(new CruciblePopupSelectItem(0u, 0u), SelectItemMessageType);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"crucible OnBackClick failed: {ex.Message}");
        }
    }

    private void OnNodeMouseDownPre(HookContext ctx)
    {
        if (_unloading || !_serverEnabled || _raw is not { } raw || _context is not { } context) return;
        nint tree = unchecked((nint)ctx.Args[0]);
        nint node = unchecked((nint)ctx.Args[1]);
        if (tree == nint.Zero || node == nint.Zero) return;

        try
        {
            if (raw.Read<byte>(tree + TreeInteractiveModeOffset) != 1) return;

            // Only selectable / pending / in-progress states (2, 3, 5). State 6 (allocated) passes through
            // untouched so native KB/M Orb of Scouring unallocation confirmation (C->S 0x0116) runs cleanly.
            byte nodeState = raw.Read<byte>(node + NodeStateOffset);
            if (nodeState is not (2 or 3 or 5)) return;

            // Unrevealed weapons (hasTree == 0) only start native click-and-hold channel on the central node.
            if (raw.Read<byte>(tree + TreeHasTreeOffset) == 0) return;

            int col = raw.Read<int>(node + NodeColumnOffset);
            int row = raw.Read<int>(node + NodeRowOffset);
            if (col is < 0 or >= 5 || row < 0 || row > col) return;

            nint colBegin = raw.Read<nint>(tree + TreeColumnStatesBeginOffset);
            nint colEnd = raw.Read<nint>(tree + TreeColumnStatesEndOffset);
            if (colBegin == nint.Zero || colEnd <= colBegin) return;
            long colCount = (long)(colEnd - colBegin) >> 3;
            if (col >= colCount) return;

            // Mirror 0x1403f7f88: skip already-allocated columns.
            if (raw.Read<byte>(colBegin + (col * 8) + 4) != 0) return;

            context.Net.Send(new CruciblePopupSelectNode(col, row), SelectNodeMessageType);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"crucible OnNodeMouseDown failed: {ex.Message}");
        }
    }

    private void DispatchListenerSlot(int slotIndex, ulong arg)
    {
        if (_unloading || _raw is not { } raw) return;
        nint rules = Volatile.Read(ref _crucibleRulesPtr);
        if (rules == nint.Zero) return;

        try
        {
            if (raw.Read<uint>(rules + 0x08) != CrucibleRulesetId) return;
            nint expectedVt = Volatile.Read(ref _crucibleRulesVtable);
            if (expectedVt != nint.Zero && raw.Read<nint>(rules) != expectedVt) return;

            nint list = rules + ListenerListOffset;
            List<nint> listeners = new(8);

            // Vector A: direct listener pointers at [list + 0xA0..0xA8].
            CollectDirectListeners(raw, list + VectorADirectBeginOffset, list + VectorADirectEndOffset, listeners);
            // Vector B: indirect handle pointers at [list + 0x08..0x10], where listener = *(nint*)handle.
            CollectHandleListeners(raw, list + VectorBHandleBeginOffset, list + VectorBHandleEndOffset, listeners);

            Span<NativeCallArgument> callArgs = stackalloc NativeCallArgument[3];
            callArgs[1] = NativeCallArgument.FromInt(rules);
            callArgs[2] = NativeCallArgument.FromUInt64(arg);

            foreach (nint listener in listeners)
            {
                if (_unloading) return;
                nint lvt = raw.Read<nint>(listener);
                if (lvt == nint.Zero) continue;
                nint fn = raw.Read<nint>(lvt + (slotIndex * 8));
                if (fn == nint.Zero || IsTrivialRetStub(raw, fn)) continue;

                callArgs[0] = NativeCallArgument.FromInt(listener);
                raw.CallEx(fn, callArgs);
            }
        }
        catch (Exception ex)
        {
            _context?.Logger.Warn($"crucible listener slot {slotIndex} dispatch failed: {ex.Message}");
        }
    }

    private static void CollectDirectListeners(IRawMemory raw, nint beginField, nint endField, List<nint> target)
    {
        nint begin = raw.Read<nint>(beginField);
        nint end = raw.Read<nint>(endField);
        long count = ValidatePointerRange(begin, end);
        for (long i = 0; i < count; i++)
        {
            nint listener = raw.Read<nint>(begin + (nint)(i * 8));
            if (listener != nint.Zero && !target.Contains(listener))
                target.Add(listener);
        }
    }

    private static void CollectHandleListeners(IRawMemory raw, nint beginField, nint endField, List<nint> target)
    {
        nint begin = raw.Read<nint>(beginField);
        nint end = raw.Read<nint>(endField);
        long count = ValidatePointerRange(begin, end);
        for (long i = 0; i < count; i++)
        {
            nint handle = raw.Read<nint>(begin + (nint)(i * 8));
            if (handle == nint.Zero) continue;
            nint listener = raw.Read<nint>(handle);
            if (listener != nint.Zero && !target.Contains(listener))
                target.Add(listener);
        }
    }

    private static long ValidatePointerRange(nint begin, nint end)
    {
        if (begin == nint.Zero || end <= begin) return 0;
        long bytes = (long)(end - begin);
        if ((bytes & 7) != 0) return 0;
        long count = bytes >> 3;
        return count <= MaxListenersPerVector ? count : 0;
    }

    private static bool IsTrivialRetStub(IRawMemory raw, nint fn)
    {
        byte b0 = raw.Read<byte>(fn);
        if (b0 == 0xC3) return true; // ret
        return b0 == 0xC2 && raw.Read<ushort>(fn + 1) == 0; // ret 0 (0x1400f1180)
    }

    private static ulong PackItem(uint inventoryId, uint itemId) =>
        ((ulong)inventoryId << 32) | itemId;

    private void ClearPending()
    {
        _channelSequence = null;
        _leftDown = false;
        lock (_pendingGate)
        {
            _pendingItemPacked = null;
            _pendingXpPreview = null;
            _pendingCompletedPacked = null;
        }
    }

    private void CleanupResources()
    {
        _unloading = true;
        _serverEnabled = false;
        Volatile.Write(ref _crucibleRulesPtr, nint.Zero);
        Volatile.Write(ref _crucibleRulesVtable, nint.Zero);
        ClearPending();

        IClientContext? context = Interlocked.Exchange(ref _context, null);
        if (context is not null)
        {
            try { context.Game.Lifecycle.AreaLeft -= OnAreaLeft; } catch { }
            try { context.Game.Lifecycle.Disconnected -= OnDisconnected; } catch { }
        }

        // Remove native hooks before dropping SDK subscriptions/raw reference.
        Interlocked.Exchange(ref _nodeMouseDownHook, null)?.Dispose();
        Interlocked.Exchange(ref _backClickHook, null)?.Dispose();
        Interlocked.Exchange(ref _weaponClickHook, null)?.Dispose();
        Interlocked.Exchange(ref _rulesDtorHook, null)?.Dispose();
        Interlocked.Exchange(ref _rulesHandleHook, null)?.Dispose();

        Interlocked.Exchange(ref _mouseSub, null)?.Dispose();
        Interlocked.Exchange(ref _channelSub, null)?.Dispose();
        Interlocked.Exchange(ref _completedSub, null)?.Dispose();
        Interlocked.Exchange(ref _xpPreviewSub, null)?.Dispose();
        Interlocked.Exchange(ref _itemSyncSub, null)?.Dispose();
        Interlocked.Exchange(ref _stateSub, null)?.Dispose();

        _raw = null;
    }

    private static bool TryResolveRva(IAddressLibrary addresses, ulong rva, out nint address)
    {
        if (addresses.Build is ClientBuildId.Build3293d or ClientBuildId.Build3293c
            && addresses.ImageBase != nint.Zero)
        {
            address = unchecked((nint)((ulong)addresses.ImageBase + rva));
            return true;
        }

        address = nint.Zero;
        return false;
    }
}
