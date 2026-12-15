using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Extend;

namespace LocalExile.Mods.SiphonOrb.Client;

/// <summary>
/// LECE client half of <c>siphon-orb</c> (Orb of Siphoning).
/// Registers embedded pure-C# PoE 3.29 DX10 RGBA8 <c>.dds</c> + <c>.dds.header</c> icons and <c>.it</c> fallbacks
/// via <see cref="IFileOverlayService"/>, declares append-only content rows resolving merged row indices dynamically
/// from <see cref="IContentRegistry.TryResolveRow"/> (zero hardcoded appended row indices), and drives the native
/// 1120x1120 VU Recombinator-style <c>SiphonPicker.ui</c> modal cleanly to the left of Inventory over
/// <c>HostRuleset 0xA0</c> (<see cref="IClientContext.Net"/>).
/// </summary>
public sealed class SiphonClientMod : IClientMod
{
    private const float PickerDefaultWidthVu = 1120f;
    private const float PickerDefaultHeightVu = 1120f;
    private const float MinPanelGapVu = 24f;
    private const float ScreenMarginVu = 16f;
    private const uint StashFirstInventoryId = 0x0800u;
    private const int VkEscape = 0x1B;

    // Shared 3.29.3d palette (packed 0xRRGGBBAA).
    private const uint ColorGoldRgba = 0xE3C292FFu;
    private const uint ColorBoneRgba = 0xE8DFD0FFu;
    private const uint ColorMutedRgba = 0xB7AB98FFu;
    private const uint ColorModBlueRgba = 0x8888FFFFu;
    private const uint ColorLockedStatRgba = 0x8E868EFFu;
    private const uint ColorErrorRgba = 0xF27967FFu;
    private const uint ColorSuccessRgba = 0xA4DD7CFFu;

    private const string FallbackEmptyOrbIt =
        "version 3\r\nextends \"Metadata/Items/Currency/StackableCurrency\"\r\n";

    private const string FallbackChargedOrbIt =
        "version 3\r\nextends \"Metadata/Items/Currency/StackableCurrency\"\r\n\r\n" +
        "Base\r\n{\r\n}\r\n\r\n" +
        "LocalStats\r\n{\r\n}\r\n\r\n" +
        "Mods\r\n{\r\n" +
        "\tstat_description_list = \"Metadata/StatDescriptions/stat_descriptions.txt\"\r\n" +
        "\tmod_stat_description_list = \"Metadata/StatDescriptions/advanced_mod_stat_descriptions.txt\"\r\n" +
        "\tenable_rarity = \"normal\"\r\n" +
        "\tenable_rarity = \"magic\"\r\n" +
        "\tenable_rarity = \"rare\"\r\n" +
        "\tenable_rarity = \"unique\"\r\n" +
        "}\r\n";

    private readonly List<IDisposable> _windowDisposables = [];
    private IClientContext? _context;
    private IUiWindow? _window;
    private OpenSiphonPicker? _activePicker;
    private SiphonResultNotification? _lastResult;
    private int _selectedAffixIndex = -1;
    private int _page;
    private int _openCount;
    private bool _submissionInFlight;
    private bool _needsLayoutSettle;
    private nint _mountedHud;
    // A failed native mount can fault inside the client before the chat fallback runs.
    // Do not keep entering that path for every orb used on the same HUD.
    private nint _failedHud;
    private static readonly GamePanel[] StashPanels = Enum.GetValues<GamePanel>()
        .Where(panel => panel == GamePanel.Stash || panel.ToString() is "GuildStash" or "TradeStash").ToArray();
    private bool _unloading;

    public IUiWindow? Window => _window;
    public OpenSiphonPicker? ActivePicker => _activePicker;
    public SiphonResultNotification? LastResult => _lastResult;
    public int SelectedAffixIndex => _selectedAffixIndex;
    public int OpenCount => _openCount;
    public bool IsSubmissionInFlight => _submissionInFlight;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _unloading = false;
        _submissionInFlight = false;
        _needsLayoutSettle = false;
        _failedHud = 0;
        _page = 0;
        _context = context;
        IGameServices game = context.Game;

        // 1. Register pure-C# generated DX10 RGBA8 .dds + .dds.header icon files (external overrides win if present).
        RegisterEmbeddedIcons(context, game);

        // 2. Ensure both .it metadata scripts are always resolvable via IFileOverlayService.
        if (!game.Files.Exists(SiphonProtocol.EmptyOrbItPath))
        {
            context.TrackDisposable(game.Files.RegisterVirtualTextFile(
                SiphonProtocol.EmptyOrbItPath,
                FallbackEmptyOrbIt,
                priority: 50));
        }

        if (!game.Files.Exists(SiphonProtocol.ChargedOrbItPath))
        {
            context.TrackDisposable(game.Files.RegisterVirtualTextFile(
                SiphonProtocol.ChargedOrbItPath,
                FallbackChargedOrbIt,
                priority: 50));
        }

        // 3. Declare append-only content entries using dynamically resolved merged row indices (SO-10).
        RegisterDynamicDatDeclarations(context, game);

        // 4. Subscribe to typed Server <-> Client messages over context.Net (HostRuleset 0xA0),
        //    marshaling callbacks onto the game thread via IModScheduler.
        context.TrackDisposable(context.Net.On<OpenSiphonPicker>(
            picker => DispatchOnGameThread(() => HandleOpenPicker(picker))));
        context.TrackDisposable(context.Net.On<SiphonResultNotification>(
            result => DispatchOnGameThread(() => HandleResultNotification(result))));

        // 5. Escape key cancels an active picker cleanly without toggling the pause menu.
        context.TrackDisposable(game.Input.OnKey(OnKey, priority: -10));

        // 6. Lifecycle & screen subscriptions: close stale pickers on zone/HUD/disconnect transitions (SO-09)
        //    and maintain safe left-of-Inventory positioning across panel changes.
        game.Lifecycle.Disconnected += OnDisconnected;
        game.Lifecycle.AreaLeft += OnAreaLeft;
        game.Lifecycle.Frame += OnFrame;
        game.Screens.ScreenChanged += OnScreenChanged;
    }

    public void Unload()
    {
        _unloading = true;
        TryCancel();
        if (_context is { } context)
        {
            IGameServices game = context.Game;
            game.Lifecycle.Disconnected -= OnDisconnected;
            game.Lifecycle.AreaLeft -= OnAreaLeft;
            game.Lifecycle.Frame -= OnFrame;
            game.Screens.ScreenChanged -= OnScreenChanged;
            try { game.Tooltips.HideTooltip(); }
            catch { }
        }

        ReleaseWindow(closeNative: true);
        _activePicker = null;
        _lastResult = null;
        _selectedAffixIndex = -1;
        _page = 0;
        _submissionInFlight = false;
        _needsLayoutSettle = false;
        _failedHud = 0;
        _context = null;
    }

    /// <summary>Selects a modifier row in the currently visible page of the open picker.</summary>
    public bool SelectRow(int visibleSlotIndex)
    {
        if (_activePicker is null || _submissionInFlight || (uint)visibleSlotIndex >= SiphonProtocol.MaxPickerAffixRows)
            return false;

        int dataIndex = (_page * SiphonProtocol.MaxPickerAffixRows) + visibleSlotIndex;
        if (dataIndex < 0 || dataIndex >= _activePicker.Affixes.Count)
            return false;

        SiphonAffixOption option = _activePicker.Affixes[dataIndex];
        if (!option.Selectable)
        {
            _selectedAffixIndex = -1;
            RefreshRowStates();
            UpdateStatusText(option.DisabledReason ?? "That modifier cannot be selected.", ColorErrorRgba);
            return false;
        }

        _selectedAffixIndex = option.Index;
        RefreshRowStates();
        return true;
    }

    /// <summary>Submits the currently selected modifier to the server (guarded against double-clicks while in-flight).</summary>
    public bool ConfirmSelection()
    {
        if (_context is null || _activePicker is null || _submissionInFlight)
            return false;

        if (_selectedAffixIndex < 0)
        {
            UpdateStatusText("Select an eligible modifier above before confirming.", ColorErrorRgba);
            SetConfirmEnabled(false);
            return false;
        }

        SiphonAffixOption? chosen = _activePicker.Affixes.FirstOrDefault(a => a.Index == _selectedAffixIndex);
        if (chosen is null || !chosen.Selectable)
        {
            UpdateStatusText(chosen?.DisabledReason ?? "Selected modifier is no longer valid.", ColorErrorRgba);
            SetConfirmEnabled(false);
            return false;
        }

        _submissionInFlight = true;
        SetConfirmEnabled(false);
        UpdateStatusText(
            _activePicker.Mode == SiphonPickerMode.Steal
                ? $"Siphoning [{chosen.SlotTag}] {TruncateText(chosen.StatText, 56)}..."
                : $"Imbuing stored modifier over [{chosen.SlotTag}] {TruncateText(chosen.StatText, 50)}...",
            ColorGoldRgba);

        try
        {
            _context.Net.Send(new SelectSiphonAffixRequest(_activePicker.SessionToken, _selectedAffixIndex));
            return true;
        }
        catch (Exception)
        {
            CloseSessionLocally();
            return false;
        }
    }

    /// <summary>Cancels the active picker session without consuming any orb.</summary>
    public void CancelPicker()
    {
        TryCancel();
        CloseSessionLocally();
    }

    private void TryCancel()
    {
        if (_context is null || _activePicker is not { } active || _submissionInFlight)
            return;
        try { _context.Net.Send(new CancelSiphonPicker(active.SessionToken)); }
        catch (Exception) { } // The transport can already be gone during teardown.
    }

    private static void RegisterDynamicDatDeclarations(IClientContext context, IGameServices game)
    {
        bool hasEmptyVis = game.Content.TryResolveRow("ItemVisualIdentity", SiphonProtocol.EmptyOrbVisualPatchKey, out ContentRowEntry? emptyVis);
        bool hasChargedVis = game.Content.TryResolveRow("ItemVisualIdentity", SiphonProtocol.ChargedOrbVisualPatchKey, out ContentRowEntry? chargedVis);
        bool hasEmptyBase = game.Content.TryResolveRow("BaseItemTypes", SiphonProtocol.EmptyOrbPatchKey, out ContentRowEntry? emptyBase);
        bool hasChargedBase = game.Content.TryResolveRow("BaseItemTypes", SiphonProtocol.ChargedOrbPatchKey, out ContentRowEntry? chargedBase);

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "ItemVisualIdentity",
            EntryKey: SiphonProtocol.EmptyOrbVisualPatchKey,
            Fields: new Dictionary<string, object?>
            {
                ["Id"] = SiphonProtocol.EmptyOrbVisualId,
                ["DDSFile"] = SiphonProtocol.EmptyOrbIconPath,
                ["HASH16"] = emptyVis?.Hash16 ?? SiphonProtocol.EmptyOrbVisualHash16,
            })));

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "ItemVisualIdentity",
            EntryKey: SiphonProtocol.ChargedOrbVisualPatchKey,
            Fields: new Dictionary<string, object?>
            {
                ["Id"] = SiphonProtocol.ChargedOrbVisualId,
                ["DDSFile"] = SiphonProtocol.ChargedOrbIconPath,
                ["HASH16"] = chargedVis?.Hash16 ?? SiphonProtocol.ChargedOrbVisualHash16,
            })));

        var emptyBaseFields = new Dictionary<string, object?>
        {
            ["Id"] = SiphonProtocol.EmptyOrbBaseId,
            ["Name"] = SiphonProtocol.EmptyOrbDisplayName,
            ["HASH32"] = emptyBase?.Hash32 ?? SiphonProtocol.EmptyOrbTypeHash,
        };
        if (hasEmptyVis && emptyVis is not null)
            emptyBaseFields["ItemVisualIdentity"] = emptyVis.RowIndex;

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "BaseItemTypes",
            EntryKey: SiphonProtocol.EmptyOrbPatchKey,
            Fields: emptyBaseFields)));

        var chargedBaseFields = new Dictionary<string, object?>
        {
            ["Id"] = SiphonProtocol.ChargedOrbBaseId,
            ["Name"] = SiphonProtocol.ChargedOrbDisplayName,
            ["HASH32"] = chargedBase?.Hash32 ?? SiphonProtocol.ChargedOrbTypeHash,
        };
        if (hasChargedVis && chargedVis is not null)
            chargedBaseFields["ItemVisualIdentity"] = chargedVis.RowIndex;

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "BaseItemTypes",
            EntryKey: SiphonProtocol.ChargedOrbPatchKey,
            Fields: chargedBaseFields)));

        var emptyCurrencyFields = new Dictionary<string, object?>
        {
            ["StackSize"] = SiphonProtocol.EmptyOrbMaxStack,
            ["CurrencyUseType"] = 2,
            ["Action"] = SiphonProtocol.MagicOrRareTargetAction,
        };
        if (hasEmptyBase && emptyBase is not null)
            emptyCurrencyFields["BaseItemTypesKey"] = emptyBase.RowIndex;

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "CurrencyItems",
            EntryKey: SiphonProtocol.EmptyOrbCurrencyPatchKey,
            Fields: emptyCurrencyFields)));

        var chargedCurrencyFields = new Dictionary<string, object?>
        {
            ["StackSize"] = SiphonProtocol.ChargedOrbMaxStack,
            ["CurrencyUseType"] = 2,
            ["Action"] = SiphonProtocol.MagicOrRareTargetAction,
        };
        if (hasChargedBase && chargedBase is not null)
            chargedCurrencyFields["BaseItemTypesKey"] = chargedBase.RowIndex;

        context.TrackDisposable(game.Content.DeclareDatRow(new DatRowDeclaration(
            TableName: "CurrencyItems",
            EntryKey: SiphonProtocol.ChargedOrbCurrencyPatchKey,
            Fields: chargedCurrencyFields)));
    }

    private static void RegisterEmbeddedIcons(IClientContext context, IGameServices game)
    {
        bool needEmptyDds = !game.Files.Exists(SiphonProtocol.EmptyOrbIconPath);
        bool needEmptyHeader = !game.Files.Exists(SiphonProtocol.EmptyOrbIconHeaderPath);
        if (needEmptyDds || needEmptyHeader)
        {
            SiphonOrbIconAssets.DdsIconPair empty = SiphonOrbIconAssets.BuildEmptyOrbIcon();
            if (needEmptyDds)
            {
                context.TrackDisposable(game.Files.RegisterVirtualFile(
                    SiphonProtocol.EmptyOrbIconPath,
                    empty.DdsBytes,
                    priority: 50));
            }

            if (needEmptyHeader)
            {
                context.TrackDisposable(game.Files.RegisterVirtualFile(
                    SiphonProtocol.EmptyOrbIconHeaderPath,
                    empty.HeaderBytes,
                    priority: 50));
            }
        }

        bool needChargedDds = !game.Files.Exists(SiphonProtocol.ChargedOrbIconPath);
        bool needChargedHeader = !game.Files.Exists(SiphonProtocol.ChargedOrbIconHeaderPath);
        if (needChargedDds || needChargedHeader)
        {
            SiphonOrbIconAssets.DdsIconPair charged = SiphonOrbIconAssets.BuildChargedOrbIcon();
            if (needChargedDds)
            {
                context.TrackDisposable(game.Files.RegisterVirtualFile(
                    SiphonProtocol.ChargedOrbIconPath,
                    charged.DdsBytes,
                    priority: 50));
            }

            if (needChargedHeader)
            {
                context.TrackDisposable(game.Files.RegisterVirtualFile(
                    SiphonProtocol.ChargedOrbIconHeaderPath,
                    charged.HeaderBytes,
                    priority: 50));
            }
        }
    }

    private void OnDisconnected(string? _) => DispatchOnGameThread(() =>
    {
        _failedHud = 0;
        EndArea();
    });
    private void OnAreaLeft(string _) => DispatchOnGameThread(EndArea);

    private void EndArea()
    {
        ReleaseWindow(closeNative: true);
        CloseSessionLocally();
    }

    private bool HasLiveHud() => _mountedHud != 0
        && _context?.Game.Screens.GetPanelControl(GamePanel.Hud)?.NativeHandle == _mountedHud;

    private void OnScreenChanged(ScreenChangedEventArgs args)
    {
        if (_unloading || _activePicker is null || !HasLiveHud() || _window is not { IsOpen: true, Visible: true })
            return;

        if (args.Panel is GamePanel.Inventory or GamePanel.Hud || StashPanels.Contains(args.Panel))
        {
            PositionWindowSafely();
        }
    }

    private void OnFrame(float _)
    {
        if (_unloading || _window is null || _activePicker is null)
            return;
        if (!HasLiveHud())
        {
            ReleaseWindow(closeNative: false);
            CancelPicker();
            return;
        }
        if (!_needsLayoutSettle)
            return;

        _needsLayoutSettle = false;
        if (_activePicker is not null && _window is { IsOpen: true, Visible: true })
        {
            PositionWindowSafely();
        }
    }

    private void OnKey(KeyEventArgs args)
    {
        if (_unloading || !args.IsDown || args.IsRepeat || args.IsTextInputFocused)
            return;

        if (args.VirtualKey == VkEscape && _activePicker is not null && HasLiveHud() && _window is { IsOpen: true, Visible: true })
        {
            args.Handled = true;
            CancelPicker();
        }
    }

    private void DispatchOnGameThread(Action action)
    {
        IClientContext? context = _context;
        if (_unloading || context is null)
            return;

        if (context.Scheduler.IsOnGameThread)
        {
            action();
            return;
        }

        context.Scheduler.RunOnGameThread(() =>
        {
            if (_unloading || !ReferenceEquals(_context, context))
                return;
            action();
        });
    }

    private void HandleOpenPicker(OpenSiphonPicker picker)
    {
        if (_unloading || _context is null)
            return;

        if (picker is null || !SiphonProtocol.ValidToken(picker.SessionToken)
            || picker.Mode is not (SiphonPickerMode.Steal or SiphonPickerMode.Imbue)
            || (picker.Mode == SiphonPickerMode.Imbue) != (picker.StoredAffix is not null)
            || picker.Affixes is not { Count: > 0 and <= SiphonProtocol.MaxAffixes }
            || picker.Affixes.Where((a, i) => a is null || a.Index != i || a.StatText is not { Length: <= 4096 }
                || a.DisplayName is { Length: > 512 } || a.DisabledReason is { Length: > 1024 }).Any()
            || picker.TargetItemName is not { Length: <= 512 } || picker.TargetBaseType is not { Length: <= 512 }
            || picker.PromptText is { Length: > 1024 } || picker.StoredAffix is { StatText: not { Length: <= 4096 } })
            return;

        _activePicker = picker;
        _selectedAffixIndex = -1; // Deliberate choice: never pre-select a modifier on open.
        _submissionInFlight = false;
        _page = 0;
        _openCount++;

        if (!EnsureWindowLoaded() || _window is not { IsOpen: true })
        {
            // Keep this offer available to /siphon pick.
            CloseSessionLocally();
            try { _context.Net.Send(new SelectSiphonAffixRequest(picker.SessionToken, SiphonProtocol.PickerUnavailable)); }
            catch (Exception) { } // The transport may already be gone during teardown.
            return;
        }

        _window.Visible = false;
        _window.SetProperty("siphon_mode", picker.Mode.ToString());
        _window.SetProperty("siphon_session", picker.SessionToken);
        _window.SetProperty("siphon_target_item", picker.TargetItemName);

        bool isImbue = picker.Mode == SiphonPickerMode.Imbue;
        bool isMagic = string.Equals(picker.TargetRarity, "Magic", StringComparison.OrdinalIgnoreCase);

        SetLabel("title_label", isImbue ? "Charged Orb of Siphoning" : "Orb of Siphoning");
        SetLabel("subtitle_label", string.IsNullOrWhiteSpace(picker.PromptText)
            ? "Select an explicit modifier below to siphon into a Charged Orb of Siphoning."
            : picker.PromptText);

        SetVisible("steal_orb_box", !isImbue);
        SetVisible("stored_mod_box", isImbue && picker.StoredAffix is not null);

        if (isImbue && picker.StoredAffix is { } stored)
        {
            string storedSlot = stored.SlotTag.ToUpperInvariant();
            string tierPart = stored.Tier > 0 ? $"  T{stored.Tier}" : string.Empty;
            SetLabel("stored_mod_title", $"STORED {storedSlot}{tierPart} - CHOOSE A COMPATIBLE MODIFIER BELOW TO REPLACE");
            SetLabel("stored_mod_label", FormatStoredAffixLine(stored));
        }
        else
        {
            SetLabel("stored_mod_label", "(None)");
        }

        SetVisible("item_header_rare", !isMagic);
        SetVisible("item_header_magic", isMagic);
        SetVisible("item_sep_rare_pic", !isMagic);
        SetVisible("item_sep_magic_pic", isMagic);

        string displayName = string.IsNullOrWhiteSpace(picker.TargetItemName) ? picker.TargetBaseType : picker.TargetItemName;
        string displayBase = string.IsNullOrWhiteSpace(picker.TargetBaseType) ? displayName : picker.TargetBaseType;
        if (isMagic)
        {
            SetLabel("item_magic_name_label", displayName);
        }
        else
        {
            SetLabel("item_rare_name_label", displayName);
            SetLabel("item_rare_base_label", displayBase);
        }

        if (_window.Find<IButton>("confirm_button") is { } confirmBtn)
        {
            confirmBtn.Text = isImbue ? "Replace Modifier" : "Siphon Modifier";
        }

        SetLabel("cost_label", isImbue
            ? "Consumes 1 Charged Orb of Siphoning -> replaces chosen modifier on item"
            : "Consumes 1 Empty Orb of Siphoning -> creates 1 Charged Orb in inventory");

        SetConfirmEnabled(false);
        RefreshRowStates();

        _window.Visible = true;
        PositionWindowSafely();
        _needsLayoutSettle = true;
    }

    private void HandleResultNotification(SiphonResultNotification result)
    {
        if (_unloading || _context is null)
            return;

        // Verify session token so delayed responses from an earlier picker never close or mutate a newer picker (SO-09).
        if (_activePicker is null || result is null || result.Message is not { Length: <= 8192 }
            || !string.Equals(_activePicker.SessionToken, result.SessionToken, StringComparison.Ordinal))
        {
            return;
        }

        if (!HasLiveHud())
        {
            EndArea();
            return;
        }

        _lastResult = result;
        _submissionInFlight = false;

        if (_window is { IsOpen: true } window)
        {
            window.SetProperty("siphon_last_result", result.Message);
            UpdateStatusText(result.Message, result.Success ? ColorSuccessRgba : ColorErrorRgba);
        }

        if (result.ClosePicker)
        {
            CloseSessionLocally();
        }
        else
        {
            bool stillHasSelection = _selectedAffixIndex >= 0
                && _activePicker.Affixes.Any(a => a.Index == _selectedAffixIndex && a.Selectable);
            SetConfirmEnabled(stillHasSelection);
        }
    }

    private static bool HasBoundPickerControls(IUiWindow window)
    {
        bool Bound<T>(string id) where T : class, IUiControl =>
            window.Find<T>(id) is { NativeHandle: not 0 };

        if (!window.IsOpen || window.NativeHandle == 0
            || !Bound<IButton>("confirm_button") || !Bound<IButton>("cancel_button")
            || !Bound<ILabel>("status_label") || !Bound<ILabel>("stored_mod_label")
            || !Bound<ILabel>("item_rare_name_label") || !Bound<ILabel>("item_rare_base_label")
            || !Bound<ILabel>("item_magic_name_label"))
            return false;

        for (int row = 0; row < SiphonProtocol.MaxPickerAffixRows; row++)
        {
            if (!Bound<IButton>($"affix_btn_{row}") || !Bound<ILabel>($"affix_label_{row}"))
                return false;
        }
        return true;
    }

    private bool EnsureWindowLoaded()
    {
        if (_unloading || _context is null)
            return false;

        if (HasLiveHud() && _window is { IsOpen: true })
            return true;

        ReleaseWindow(closeNative: false);
        IUiWindow loaded;
        try
        {
            // Use only the live HUD. A root captured in a previous area is unsafe.
            if (_context.Game.Screens.GetPanelControl(GamePanel.Hud) is not { Visible: true, NativeHandle: not 0 } hud)
                return false;
            if (_failedHud == hud.NativeHandle)
                return false;
            _failedHud = hud.NativeHandle;
            loaded = _context.Game.Ui.CreateWindowInto(hud, SiphonProtocol.PickerUiPath, SiphonProtocol.PickerWindowId);
            // Never hide or close the parent, or touch a tree whose HUD has been replaced.
            if (loaded.NativeHandle == hud.NativeHandle ||
                _context.Game.Screens.GetPanelControl(GamePanel.Hud)?.NativeHandle != hud.NativeHandle)
                return false;
        }
        catch
        {
            return false;
        }

        // LECE can return an open managed tree even when native creation failed.
        // Check every reusable row so a later page cannot display a placeholder.
        if (!HasBoundPickerControls(loaded))
        {
            try { loaded.Close(); }
            catch { }
            return false;
        }

        _mountedHud = _failedHud;
        _failedHud = 0;
        _window = loaded;
        _window.Closed += OnWindowClosed;

        for (int i = 0; i < SiphonProtocol.MaxPickerAffixRows; i++)
        {
            int slotIndex = i;
            if (_window.Find<IButton>($"affix_btn_{slotIndex}") is { } btn)
            {
                btn.Clicked += () => SelectRow(slotIndex);
                try
                {
                    _windowDisposables.Add(_context.Game.Tooltips.AttachTooltip(btn, () => BuildRowTooltip(slotIndex)));
                }
                catch
                {
                    // Optional tooltip binding failure must never break row clicks.
                }
            }
        }

        if (_window.Find<IButton>("confirm_button") is { } confirmBtn)
            confirmBtn.Clicked += () => ConfirmSelection();

        if (_window.Find<IButton>("cancel_button") is { } cancelBtn)
            cancelBtn.Clicked += CancelPicker;

        if (_window.Find<IButton>("close_button") is { } closeBtn)
            closeBtn.Clicked += CancelPicker;

        if (_window.Find<IButton>("page_prev_button") is { } prevBtn)
            prevBtn.Clicked += () => ChangePage(-1);

        if (_window.Find<IButton>("page_next_button") is { } nextBtn)
            nextBtn.Clicked += () => ChangePage(+1);

        return true;
    }

    private void ChangePage(int delta)
    {
        if (_activePicker is null || _submissionInFlight)
            return;

        int pageCount = Math.Max(1, (_activePicker.Affixes.Count + SiphonProtocol.MaxPickerAffixRows - 1) / SiphonProtocol.MaxPickerAffixRows);
        int next = Math.Clamp(_page + delta, 0, pageCount - 1);
        if (next == _page)
            return;

        _page = next;
        _selectedAffixIndex = -1;
        RefreshRowStates();
    }

    private void OnWindowClosed()
    {
        ReleaseWindow(closeNative: false);

        if (!_unloading) TryCancel();
        CloseSessionLocally();
    }

    private void ReleaseWindow(bool closeNative)
    {
        for (int i = _windowDisposables.Count - 1; i >= 0; i--)
        {
            try { _windowDisposables[i].Dispose(); }
            catch { }
        }
        _windowDisposables.Clear();

        if (_window is { } window)
        {
            _window = null;
            window.Closed -= OnWindowClosed;
            if (closeNative && HasLiveHud())
            {
                try { window.Close(); }
                catch { }
            }
        }
        _mountedHud = 0;
    }

    private void PositionWindowSafely()
    {
        if (_context is null || !HasLiveHud() || _window is not { IsOpen: true } window)
            return;

        IGameServices game = _context.Game;
        UiRect winRect = window.Rect;
        float winW = winRect.Width > 1f ? winRect.Width : PickerDefaultWidthVu;
        float winH = winRect.Height > 1f ? winRect.Height : PickerDefaultHeightVu;

        UiRect hudRect = game.Screens.GetPanelControl(GamePanel.Hud)?.Rect ?? default;
        if (hudRect.Width <= 1f || hudRect.Height <= 1f)
            hudRect = game.Ui.GetRootControl()?.Rect ?? default;

        float screenW = hudRect.Width > 1f ? hudRect.Width : 2844.44f;
        float screenH = hudRect.Height > 1f ? hudRect.Height : 1600f;

        bool invOpen = game.Screens.IsPanelOpen(GamePanel.Inventory);
        UiRect invRect = invOpen ? (game.Screens.GetPanelControl(GamePanel.Inventory)?.Rect ?? default) : default;
        bool hasInv = invOpen && invRect.Width > 1f;

        UiRect stashRect = default;
        foreach (GamePanel panel in StashPanels)
        {
            if (!game.Screens.IsPanelOpen(panel)) continue;
            stashRect = game.Screens.GetPanelControl(panel)?.Rect ?? default;
            if (stashRect.Width > 1f) break;
        }
        bool hasStash = stashRect.Width > 1f;

        float maxX = Math.Max(ScreenMarginVu, screenW - winW - ScreenMarginVu);
        float maxY = Math.Max(ScreenMarginVu, screenH - winH - ScreenMarginVu);
        float targetY = Math.Clamp((screenH - winH) / 2f, ScreenMarginVu, maxY);
        float targetX;

        if (hasInv && !hasStash)
        {
            // Center in the free world rectangle to the left of Inventory, reserving >= 24 VU clearance.
            float freeWidth = invRect.X;
            float centered = (freeWidth - winW) / 2f;
            float rightLimit = Math.Max(ScreenMarginVu, invRect.X - winW - MinPanelGapVu);
            targetX = Math.Clamp(centered, ScreenMarginVu, Math.Min(rightLimit, maxX));
        }
        else if (hasInv && hasStash)
        {
            float stashRight = stashRect.X + stashRect.Width;
            float gap = invRect.X - stashRight;
            if (gap >= winW + (2f * MinPanelGapVu))
            {
                targetX = stashRight + ((gap - winW) / 2f);
            }
            else if (_activePicker is { TargetInventoryId: >= StashFirstInventoryId })
            {
                // Keep source item in Stash unobstructed when possible.
                targetX = Math.Clamp(stashRight + MinPanelGapVu, ScreenMarginVu, maxX);
            }
            else
            {
                // Keep source item in Inventory unobstructed.
                targetX = Math.Clamp(invRect.X - winW - MinPanelGapVu, ScreenMarginVu, maxX);
            }
        }
        else if (hasStash)
        {
            float stashRight = stashRect.X + stashRect.Width;
            float freeRight = Math.Max(0f, screenW - stashRight);
            float centered = stashRight + ((freeRight - winW) / 2f);
            float leftLimit = Math.Min(maxX, stashRight + MinPanelGapVu);
            targetX = Math.Clamp(centered, leftLimit, maxX);
        }
        else
        {
            targetX = Math.Clamp((screenW - winW) / 2f, ScreenMarginVu, maxX);
        }

        // SetPosition is relative to the parent's layout. Measure its origin
        // using the public API available in the release build's SDK.
        window.SetPosition(0, 0);
        window.UpdateLayout();
        UiRect origin = window.Rect;
        window.SetPosition(MathF.Round(targetX - origin.X), MathF.Round(targetY - origin.Y));
        window.UpdateLayout();
    }

    private void RefreshRowStates()
    {
        if (_window is not { IsOpen: true } || _activePicker is null)
            return;

        IReadOnlyList<SiphonAffixOption> affixes = _activePicker.Affixes;
        int pageCount = Math.Max(1, (affixes.Count + SiphonProtocol.MaxPickerAffixRows - 1) / SiphonProtocol.MaxPickerAffixRows);
        _page = Math.Clamp(_page, 0, pageCount - 1);
        int startIndex = _page * SiphonProtocol.MaxPickerAffixRows;

        bool showPaging = pageCount > 1;
        SetVisible("page_prev_button", showPaging && _page > 0);
        SetVisible("page_next_button", showPaging && _page < pageCount - 1);
        SetVisible("page_label", showPaging);
        if (showPaging)
            SetLabel("page_label", $"{_page + 1}/{pageCount}");

        for (int i = 0; i < SiphonProtocol.MaxPickerAffixRows; i++)
        {
            int dataIndex = startIndex + i;
            IUiControl? rowFrame = _window.Find<IUiControl>($"affix_row_{i}");
            IButton? btn = _window.Find<IButton>($"affix_btn_{i}");
            ILabel? tagLabel = _window.Find<ILabel>($"affix_tag_{i}");
            ILabel? statLabel = _window.Find<ILabel>($"affix_label_{i}");
            ILabel? stateLabel = _window.Find<ILabel>($"affix_state_{i}");

            if (dataIndex < affixes.Count)
            {
                SiphonAffixOption opt = affixes[dataIndex];
                bool isSelected = opt.Selectable && opt.Index == _selectedAffixIndex;

                if (rowFrame is not null)
                    rowFrame.Visible = true;
                if (btn is not null)
                {
                    btn.Visible = true;
                    btn.SetProperty("siphon_state", !opt.Selectable ? "locked" : isSelected ? "selected" : "default");
                }

                SetVisible($"affix_base_bg_{i}", opt.Selectable && !isSelected);
                SetVisible($"affix_sel_bg_{i}", isSelected);
                SetVisible($"affix_sel_border_{i}", isSelected);
                SetVisible($"affix_sel_border_inner_{i}", isSelected);
                SetVisible($"affix_lock_bg_{i}", !opt.Selectable);

                // Native checkbox glyph conveys selection without replacing the affix's real display name.
                SetVisible($"affix_check_unchecked_{i}", opt.Selectable && !isSelected);
                SetVisible($"affix_check_{i}", isSelected);

                if (tagLabel is not null)
                {
                    tagLabel.Visible = true;
                    tagLabel.Text = FormatSlotBadge(opt);
                    SetLabelColor(tagLabel, opt.Selectable ? ColorGoldRgba : ColorErrorRgba);
                }

                if (statLabel is not null)
                {
                    statLabel.Visible = true;
                    statLabel.Text = opt.StatText;
                    SetLabelColor(statLabel, opt.Selectable ? ColorModBlueRgba : ColorLockedStatRgba);
                }

                if (stateLabel is not null)
                {
                    stateLabel.Visible = true;
                    stateLabel.Text = FormatAffixNameOrLock(opt);
                    uint nameRgba = !opt.Selectable ? ColorErrorRgba : isSelected ? ColorGoldRgba : ColorMutedRgba;
                    SetLabelColor(stateLabel, nameRgba);
                }
            }
            else
            {
                if (rowFrame is not null)
                    rowFrame.Visible = false;
                if (btn is not null)
                    btn.Visible = false;
                SetVisible($"affix_base_bg_{i}", false);
                SetVisible($"affix_sel_bg_{i}", false);
                SetVisible($"affix_sel_border_{i}", false);
                SetVisible($"affix_sel_border_inner_{i}", false);
                SetVisible($"affix_lock_bg_{i}", false);
                SetVisible($"affix_check_unchecked_{i}", false);
                SetVisible($"affix_check_{i}", false);
                if (tagLabel is not null)
                    tagLabel.Visible = false;
                if (statLabel is not null)
                    statLabel.Visible = false;
                if (stateLabel is not null)
                    stateLabel.Visible = false;
            }
        }

        _window.SetProperty("siphon_selected_index", _selectedAffixIndex.ToString(CultureInfo.InvariantCulture));

        SiphonAffixOption? selected = affixes.FirstOrDefault(a => a.Index == _selectedAffixIndex && a.Selectable);
        bool canConfirm = selected is not null && !_submissionInFlight;
        SetConfirmEnabled(canConfirm);

        if (_submissionInFlight)
            return;

        string itemShort = TruncateText(
            string.IsNullOrWhiteSpace(_activePicker.TargetItemName) ? _activePicker.TargetBaseType : _activePicker.TargetItemName,
            28);

        if (selected is not null)
        {
            if (_activePicker.Mode == SiphonPickerMode.Steal)
            {
                string chosenShort = TruncateText(selected.StatText, 56);
                UpdateStatusText($"Remove {chosenShort} from {itemShort}", ColorBoneRgba);
            }
            else
            {
                string chosenShort = TruncateText(selected.StatText, 36);
                string storedShort = TruncateText(_activePicker.StoredAffix?.StatText ?? "stored modifier", 36);
                UpdateStatusText($"Replace {chosenShort} with {storedShort}", ColorBoneRgba);
            }
        }
        else if (affixes.All(a => !a.Selectable))
        {
            UpdateStatusText(
                _activePicker.Mode == SiphonPickerMode.Imbue
                    ? "No compatible modifiers on this item can be replaced by the stored modifier."
                    : "No eligible modifiers on this item can be siphoned.",
                ColorErrorRgba);
        }
        else
        {
            UpdateStatusText(
                _activePicker.Mode == SiphonPickerMode.Imbue
                    ? "Select a compatible modifier above to preview the replacement."
                    : "Select an explicit modifier above to preview the siphon.",
                ColorMutedRgba);
        }
    }

    private TooltipContent? BuildRowTooltip(int visibleSlotIndex)
    {
        if (_activePicker is null || !HasLiveHud() || _window is not { IsOpen: true, Visible: true })
            return null;

        int dataIndex = (_page * SiphonProtocol.MaxPickerAffixRows) + visibleSlotIndex;
        if (dataIndex < 0 || dataIndex >= _activePicker.Affixes.Count)
            return null;

        SiphonAffixOption opt = _activePicker.Affixes[dataIndex];
        string tierPart = opt.Tier > 0 ? $" (Tier {opt.Tier})" : string.Empty;
        string header = string.IsNullOrWhiteSpace(opt.DisplayName)
            ? $"{opt.SlotTag}{tierPart}"
            : $"{opt.DisplayName} - {opt.SlotTag}{tierPart}";

        var lines = new List<TooltipLine>
        {
            new(opt.StatText, "rgb(136, 136, 255)", RgbaColor: ColorModBlueRgba),
        };

        if (!opt.Selectable)
        {
            lines.Add(new TooltipLine(
                opt.DisabledReason ?? "This modifier cannot be selected.",
                "rgb(242, 121, 103)",
                RgbaColor: ColorErrorRgba));
        }
        else if (opt.Index == _selectedAffixIndex)
        {
            lines.Add(new TooltipLine(
                _activePicker.Mode == SiphonPickerMode.Imbue
                    ? "Selected for replacement. Click Replace Modifier to confirm."
                    : "Selected to siphon. Click Siphon Modifier to confirm.",
                "rgb(164, 221, 124)",
                RgbaColor: ColorSuccessRgba));
        }
        else
        {
            lines.Add(new TooltipLine(
                _activePicker.Mode == SiphonPickerMode.Imbue
                    ? "Click to choose this modifier to replace."
                    : "Click to choose this modifier to siphon.",
                "rgb(183, 171, 152)",
                RgbaColor: ColorMutedRgba));
        }

        return TooltipContent.FromLines(header, lines, ItemRarity.Rare, "rgb(227, 194, 146)");
    }

    private void CloseSessionLocally()
    {
        _activePicker = null;
        _selectedAffixIndex = -1;
        _submissionInFlight = false;
        _needsLayoutSettle = false;
        _page = 0;

        if (_context is not null)
        {
            try { _context.Game.Tooltips.HideTooltip(); }
            catch { }
        }

        if (HasLiveHud() && _window is { IsOpen: true } window)
        {
            window.Visible = false;
        }
    }

    private void SetConfirmEnabled(bool enabled)
    {
        if (_window is { IsOpen: true } window && window.Find<IButton>("confirm_button") is { } confirmBtn)
        {
            confirmBtn.Enabled = enabled;
            confirmBtn.IsEnabled = enabled;
        }
    }

    private void SetLabel(string id, string text)
    {
        if (_window is { IsOpen: true } window && window.Find<ILabel>(id) is { } label)
            label.Text = text;
    }

    private void SetVisible(string id, bool visible)
    {
        if (_window is { IsOpen: true } window && window.Find<IUiControl>(id) is { } control)
            control.Visible = visible;
    }

    private void UpdateStatusText(string text, uint rgbaColor)
    {
        if (_window is { IsOpen: true } window && window.Find<ILabel>("status_label") is { } label)
        {
            label.Text = text;
            SetLabelColor(label, rgbaColor);
        }
    }

    private static void SetLabelColor(ILabel label, uint rgbaColor) =>
        label.ForegroundColor = $"rgb( {rgbaColor >> 24}, {(rgbaColor >> 16) & 255}, {(rgbaColor >> 8) & 255} )";

    private static string FormatSlotBadge(SiphonAffixOption opt)
    {
        if (!opt.Selectable)
            return "LOCKED";

        string tag = opt.IsPrefix ? "PREFIX" : opt.IsSuffix ? "SUFFIX" : "MOD";
        return opt.Tier > 0 ? $"{tag}  T{opt.Tier}" : tag;
    }

    private static string FormatAffixNameOrLock(SiphonAffixOption opt)
    {
        if (!opt.Selectable)
            return ShortenDisabledReason(opt.DisabledReason);

        return string.IsNullOrWhiteSpace(opt.DisplayName) ? string.Empty : opt.DisplayName;
    }

    private static string ShortenDisabledReason(string? disabledReason)
    {
        if (string.IsNullOrWhiteSpace(disabledReason))
            return "Incompatible";
        if (disabledReason.Contains("Fractured", StringComparison.OrdinalIgnoreCase))
            return "Fractured";
        if (disabledReason.Contains("already has", StringComparison.OrdinalIgnoreCase) ||
            disabledReason.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ||
            disabledReason.Contains("family", StringComparison.OrdinalIgnoreCase) ||
            disabledReason.Contains("group", StringComparison.OrdinalIgnoreCase))
            return "Same family";
        if (disabledReason.Contains("Cross-slot", StringComparison.OrdinalIgnoreCase) ||
            disabledReason.Contains("Prefix", StringComparison.OrdinalIgnoreCase) ||
            disabledReason.Contains("Suffix", StringComparison.OrdinalIgnoreCase))
            return "Slot limit";
        return disabledReason.Length <= 22 ? disabledReason : disabledReason[..21].TrimEnd() + ".";
    }

    private static string FormatStoredAffixLine(SiphonStoredAffixDto stored)
    {
        string namePart = string.IsNullOrWhiteSpace(stored.DisplayName) ? string.Empty : $"  ({stored.DisplayName})";
        return $"{stored.StatText}{namePart}";
    }

    private static string TruncateText(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length <= maxChars)
            return text;
        return text[..(maxChars - 3)].TrimEnd() + "...";
    }
}
