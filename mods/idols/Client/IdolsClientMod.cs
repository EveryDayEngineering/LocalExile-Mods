using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace GameServer.Modules.Idols.Client;

/// <summary>
/// Optional LECE client half for the official <c>idols</c> mod:
/// renders the real, persistent, server-authoritative 32-cell Phrecia Idol Board
/// (6×6 <see cref="IUiItemGrid"/> with 4 locked corners, backed by <c>MapRelics1</c> row 89).
/// Activates its HUD button only when connected to a league running the <c>idols</c> server half.
/// </summary>
public sealed class IdolsClientMod : IClientMod
{
    private const string EmbeddedFallbackUi = """
        // Phrecia Idol Board — Embedded fallback layout when loose overlay is not mounted.

        <DEFINITIONS>

        begin Frame
        	id = idols_board_panel;
        	size = 720, 620;
        	visible = true;

        	begin Label
        		id = title_label;
        		location = 44, 0;
        		size = 632, 42;
        		text = "Phrecia Idol Board";
        	end

        	begin BasicButton
        		id = close_button;
        		location = 672, 2;
        		size = 40, 40;
        	end

        	begin Label
        		id = board_summary_label;
        		location = 12, 48;
        		size = 696, 22;
        		text = "32-Cell Idol Board: 0 / 32 active cells (0 Idols, 4 corners locked)";
        	end

        	begin Label
        		id = mods_summary_label;
        		location = 12, 72;
        		size = 696, 20;
        		text = "Active Map Modifiers: none placed (hover for full list)";
        	end

        	begin Frame
        		id = board_host;
        		location = 20, 108;
        		size = 680, 396;
        	end

        	begin BasicButton
        		id = refresh_button;
        		location = 20, 518;
        		size = 216, 40;
        	end

        	begin BasicButton
        		id = migrate_button;
        		location = 252, 518;
        		size = 216, 40;
        	end

        	begin BasicButton
        		id = close_footer_button;
        		location = 484, 518;
        		size = 216, 40;
        	end

        	begin Label
        		id = status_label;
        		location = 20, 572;
        		size = 680, 28;
        		text = "Ready. Press Alt+I or type /idols to toggle.";
        	end
        end
        """;

    private readonly List<IDisposable> _registrations = [];
    private readonly List<IDisposable> _panelTooltipBindings = [];
    private readonly Dictionary<uint, PlacedIdolItem> _placedIdols = [];
    private readonly List<InventoryIdolItem> _inventoryIdols = [];

    private IClientContext? _context;
    private ISlotAttachment? _hudButtonAttachment;
    private IUiWindow? _panelWindow;
    private IUiItemGrid? _idolGrid;
    private IScrollableFrame? _inventoryScrollFrame;
    private IListBox? _inventoryListBox;
    private ILabel? _selectedInventoryLabel;
    private IButton? _quickPlaceButton;
    private IButton? _migrateButton;
    private ILabel? _migrateButtonLabel;
    private ILabel? _activeModsLabel;

    private bool _boardAvailable;
    private bool _unloading;
    private bool _syncingInventoryList;
    private uint? _selectedInventoryItemId;
    private int _legacyPanelCount;
    private string[] _activeModSummary = [];

    public IUiWindow? PanelWindow => _panelWindow;
    public IUiItemGrid? IdolGrid => _idolGrid;
    public bool IsBoardAvailable => _boardAvailable;
    public int PlacedIdolCount => _placedIdols.Count;
    public int OccupiedCellCount => IdolBoardGeometry.CountOccupiedCells(_placedIdols.Values);

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        _boardAvailable = false;
        _placedIdols.Clear();
        _inventoryIdols.Clear();
        _selectedInventoryItemId = null;
        _legacyPanelCount = 0;
        _activeModSummary = [];

        IGameServices game = context.Game;
        EnsureVirtualUiFallback(context, game);

        // Alt+I keybind (only toggles when the active league has the idols server half enabled).
        Track(context, game.Input.Keybinds.Register(
            IdolBoardProtocol.TogglePanelKeybindId,
            "Toggle Phrecia Idol Board",
            KeyChord.FromKey('I', KeyModifiers.Alt),
            OnToggleKeybind,
            allowWhenTextInputFocused: false,
            suppressGameInput: true));

        // Typed RPC handlers on channel "idols".
        Track(context, context.Net.On<IdolBoardStateSync>(
            sync => DispatchOnGameThread(() => HandleBoardSync(sync)),
            IdolBoardProtocol.StateSyncMessageType));

        Track(context, context.Net.On<IdolBoardToast>(
            toast => DispatchOnGameThread(() => HandleServerToast(toast)),
            IdolBoardProtocol.ToastMessageType));

        game.Lifecycle.AreaEntered += OnAreaEntered;
        game.Lifecycle.Disconnected += OnDisconnected;
        game.Screens.PreGameScreenChanged += OnPreGameScreenChanged;

        context.Logger.Info("idols LECE client loaded (32-cell Phrecia Idol Board).");
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is { } ctx)
        {
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.Disconnected -= OnDisconnected;
            ctx.Game.Screens.PreGameScreenChanged -= OnPreGameScreenChanged;
            try
            {
                ctx.Game.Tooltips.HideTooltip();
            }
            catch
            {
                // Ignore bridge teardown errors during unload.
            }
        }

        ClosePanel();
        DetachHudButton();

        for (int i = _registrations.Count - 1; i >= 0; i--)
        {
            try
            {
                _registrations[i].Dispose();
            }
            catch
            {
                // Ignore individual teardown errors during unload.
            }
        }

        _registrations.Clear();
        _placedIdols.Clear();
        _inventoryIdols.Clear();
        _selectedInventoryItemId = null;
        _legacyPanelCount = 0;
        _activeModSummary = [];
        _boardAvailable = false;
        _context = null;
    }

    public void TogglePanel()
    {
        if (_unloading || !_boardAvailable || _context is null)
        {
            return;
        }

        DispatchOnGameThread(() =>
        {
            if (_unloading || !_boardAvailable)
            {
                return;
            }

            if (_panelWindow is { IsOpen: true })
            {
                ClosePanel();
            }
            else
            {
                OpenPanel(requestSync: true);
            }
        });
    }

    public void OpenPanel(bool requestSync = true)
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        DispatchOnGameThread(() =>
        {
            if (_unloading || _context is null)
            {
                return;
            }

            if (_panelWindow is { IsOpen: true })
            {
                _panelWindow.Visible = true;
                RefreshPanelVisuals();
                if (requestSync)
                {
                    RequestSync();
                }
                return;
            }

            IUiWindow window = ctx.Game.Ui.Load(IdolBoardProtocol.PanelUiPath, IdolBoardProtocol.PanelWindowId);
            _panelWindow = window;
            window.Closed += () =>
            {
                if (ReferenceEquals(_panelWindow, window))
                {
                    ClearPanelControlReferences();
                }
            };

            if (window.Find<IButton>("close_button") is { } closeBtn)
            {
                closeBtn.Clicked += ClosePanel;
            }

            if (window.Find<IButton>("close_footer_button") is { } closeFooterBtn)
            {
                closeFooterBtn.Clicked += ClosePanel;
            }

            if (window.Find<IButton>("refresh_button") is { } refreshBtn)
            {
                refreshBtn.Clicked += RequestSync;
            }

            _migrateButton = window.Find<IButton>("migrate_button");
            _migrateButtonLabel = window.Find<ILabel>("migrate_label");
            if (_migrateButton is not null)
            {
                _migrateButton.Clicked += RequestMigrateLegacy;
            }

            IUiControl boardHost = window.Find("board_host") ?? window;
            BuildBoardContents(ctx.Game, boardHost);

            if (window.Find<ILabel>("mods_summary_label") is { } modsSummaryLabel)
            {
                IDisposable summaryTip = ctx.Game.Tooltips.AttachTooltip(modsSummaryLabel, BuildActiveModifiersTooltip);
                _panelTooltipBindings.Add(summaryTip);
            }

            RefreshPanelVisuals();
            if (requestSync)
            {
                RequestSync();
            }
        });
    }

    public void ClosePanel()
    {
        DisposePanelTooltips();

        IUiItemGrid? grid = _idolGrid;
        _idolGrid = null;
        if (grid is not null)
        {
            try
            {
                grid.Dispose();
            }
            catch
            {
                // Ignore if parent window already destroyed the grid.
            }
        }

        IUiWindow? window = _panelWindow;
        ClearPanelControlReferences();

        if (window is { IsOpen: true })
        {
            window.Close();
        }
    }

    public void RequestSync()
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        DispatchOnGameThread(() =>
        {
            if (_unloading || _context is null)
            {
                return;
            }

            ctx.Net.Send(new SyncIdolBoardRequest(), IdolBoardProtocol.SyncRequestType);
        });
    }

    private void RequestPlaceSelectedAt(int col, int row)
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        InventoryIdolItem? selected = GetSelectedInventoryIdol();
        if (selected is null)
        {
            SetPanelStatus("Select an Idol from your inventory list on the right first.");
            return;
        }

        if (!IdolBoardGeometry.CanPlace(col, row, selected.Width, selected.Height, _placedIdols.Values, out string reason))
        {
            SetPanelStatus(reason);
            ctx.Game.Toasts.Show("Idol Board", reason, ToastSeverity.Warning);
            return;
        }

        ctx.Net.Send(
            new PlaceIdolRequest(selected.SourceInventoryId, selected.ItemId, col, row),
            IdolBoardProtocol.PlaceRequestType);
    }

    private void RequestQuickPlaceSelected()
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        InventoryIdolItem? selected = GetSelectedInventoryIdol();
        if (selected is null)
        {
            SetPanelStatus("No Idol in your inventory to place.");
            return;
        }

        (int Col, int Row)? free = IdolBoardGeometry.FindFirstFreeCell(selected.Width, selected.Height, _placedIdols.Values);
        if (free is null)
        {
            string reason = $"No free space on the 32-cell board for {selected.Name} ({selected.Width}x{selected.Height}).";
            SetPanelStatus(reason);
            ctx.Game.Toasts.Show("Idol Board", reason, ToastSeverity.Warning);
            return;
        }

        ctx.Net.Send(
            new PlaceIdolRequest(selected.SourceInventoryId, selected.ItemId, free.Value.Col, free.Value.Row),
            IdolBoardProtocol.PlaceRequestType);
    }

    private void RequestRemoveIdol(uint itemId)
    {
        if (_unloading || _context is not { } ctx || itemId == 0)
        {
            return;
        }

        ctx.Net.Send(new RemoveIdolRequest(itemId), IdolBoardProtocol.RemoveRequestType);
    }

    private void RequestMigrateLegacy()
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        if (_legacyPanelCount <= 0)
        {
            SetPanelStatus("No Idols in the 4x5 Atlas side panel to migrate.");
            return;
        }

        ctx.Net.Send(new MigrateLegacyIdolsRequest(), IdolBoardProtocol.MigrateLegacyRequestType);
    }

    private void BuildBoardContents(IGameServices game, IUiControl boardHost)
    {
        // Left: 6x6 IUiItemGrid with 4 locked corners -> exact 32 active Phrecia Idol cells.
        IUiItemGrid grid = game.Ui.CreateItemGrid(
            boardHost,
            new UiItemGridOptions(
                Columns: IdolBoardGeometry.Columns,
                Rows: IdolBoardGeometry.Rows,
                CellSize: 48f,
                CellPadding: 2f,
                CellBackgroundTexture: "Art/2DArt/UIImages/InGame/CellBg.dds",
                ShowTooltipsOnHover: true),
            id: "idol_board_grid");
        grid.SetPosition(16f, 20f);
        _idolGrid = grid;

        (int Col, int Row)[] corners = [(0, 0), (5, 0), (0, 5), (5, 5)];
        foreach ((int col, int row) in corners)
        {
            if (grid.Find($"cell_{col}_{row}") is { } cornerFrame)
            {
                cornerFrame.SetProperty("blocked", "true");
                cornerFrame.SetProperty("corner_locked", "true");
                if (cornerFrame.Find<IButton>($"cell_btn_{col}_{row}") is { } cornerBtn)
                {
                    cornerBtn.Enabled = false;
                    cornerBtn.IsEnabled = false;
                }

                ILabel lockMark = game.Ui.CreateLabel(cornerFrame, "X", $"corner_lock_{col}_{row}");
                lockMark.SetPosition(0f, 0f);
                lockMark.SetSize(48f, 48f);
                lockMark.ForegroundColor = "rgb(140, 72, 72)";
            }
        }

        grid.CellClicked += OnGridCellClicked;
        grid.CellRightClicked += OnGridCellRemoveRequested;
        grid.CellCtrlClicked += OnGridCellRemoveRequested;

        ILabel gridHint = game.Ui.CreateLabel(
            boardHost,
            "Click empty cell: place selected Idol | Click placed Idol: return to bag",
            "idol_grid_hint");
        gridHint.SetPosition(16f, 332f);
        gridHint.SetSize(310f, 44f);
        gridHint.ForegroundColor = "rgb(176, 186, 202)";

        // Right: Real inventory Idol selector + Quick Place + Active Modifiers tooltip target.
        IUiControl sidePanel = game.Ui.CreateFrame(boardHost, "idol_sidebar");
        sidePanel.SetPosition(336f, 14f);
        sidePanel.SetSize(330f, 368f);

        ILabel invHeader = game.Ui.CreateLabel(sidePanel, "Inventory Idols (hover for mods):", "inv_idols_header");
        invHeader.SetPosition(6f, 4f);
        invHeader.SetSize(318f, 22f);
        invHeader.ForegroundColor = "rgb(236, 202, 142)";

        IScrollableFrame scrollFrame = game.Ui.CreateScrollableFrame(sidePanel, "inv_idols_scroll");
        scrollFrame.SetPosition(6f, 30f);
        scrollFrame.SetSize(318f, 198f);
        _inventoryScrollFrame = scrollFrame;

        IListBox listBox = game.Ui.CreateListBox(scrollFrame.ContentContainer, "inv_idols_listbox");
        listBox.SetPosition(0f, 0f);
        listBox.SetSize(300f, 192f);
        listBox.SelectionChanged += OnInventorySelectionChanged;
        _inventoryListBox = listBox;

        ILabel selectedLabel = game.Ui.CreateLabel(sidePanel, "Selected: None", "selected_inv_label");
        selectedLabel.SetPosition(6f, 236f);
        selectedLabel.SetSize(318f, 24f);
        selectedLabel.ForegroundColor = "rgb(212, 222, 236)";
        _selectedInventoryLabel = selectedLabel;

        IButton quickPlaceBtn = game.Ui.CreateButton(sidePanel, "Quick Place Selected Idol", "quick_place_button");
        quickPlaceBtn.SetPosition(6f, 266f);
        quickPlaceBtn.SetSize(318f, 36f);
        quickPlaceBtn.Clicked += RequestQuickPlaceSelected;
        _quickPlaceButton = quickPlaceBtn;

        ILabel activeModsLabel = game.Ui.CreateLabel(
            sidePanel,
            "Active Modifiers: hover to inspect combined map stats",
            "active_mods_hover_label");
        activeModsLabel.SetPosition(6f, 312f);
        activeModsLabel.SetSize(318f, 48f);
        activeModsLabel.ForegroundColor = "rgb(166, 224, 188)";
        _activeModsLabel = activeModsLabel;

        IDisposable activeModsTip = game.Tooltips.AttachTooltip(activeModsLabel, BuildActiveModifiersTooltip);
        _panelTooltipBindings.Add(activeModsTip);
    }

    private void OnGridCellClicked(UiGridCellEventArgs args)
    {
        if (_unloading || _context is null)
        {
            return;
        }

        if (IdolBoardGeometry.IsCornerBlocked(args.Col, args.Row))
        {
            SetPanelStatus($"Corner cell ({args.Col}, {args.Row}) is locked on the 32-cell Idol Board.");
            return;
        }

        if (args.Item is not null && uint.TryParse(args.Item.ItemId, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint placedId))
        {
            RequestRemoveIdol(placedId);
            return;
        }

        RequestPlaceSelectedAt(args.Col, args.Row);
    }

    private void OnGridCellRemoveRequested(UiGridCellEventArgs args)
    {
        if (_unloading || args.Item is null)
        {
            return;
        }

        if (uint.TryParse(args.Item.ItemId, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint placedId))
        {
            RequestRemoveIdol(placedId);
        }
    }

    private void OnInventorySelectionChanged(int selectedIndex)
    {
        if (_unloading || _syncingInventoryList)
        {
            return;
        }

        if (selectedIndex >= 0 && selectedIndex < _inventoryIdols.Count)
        {
            _selectedInventoryItemId = _inventoryIdols[selectedIndex].ItemId;
        }
        else
        {
            _selectedInventoryItemId = null;
        }

        UpdateSelectedInventoryLabel();
    }

    private void HandleBoardSync(IdolBoardStateSync sync)
    {
        if (_unloading || sync is null)
        {
            return;
        }

        EnsureBoardActivated();

        _placedIdols.Clear();
        foreach (PlacedIdolItem idol in sync.Placed ?? [])
        {
            _placedIdols[idol.ItemId] = idol;
        }

        _inventoryIdols.Clear();
        if (sync.Inventory is { Length: > 0 })
        {
            _inventoryIdols.AddRange(sync.Inventory);
        }

        if (_selectedInventoryItemId is uint prevId && !_inventoryIdols.Any(i => i.ItemId == prevId))
        {
            _selectedInventoryItemId = null;
        }

        if (_selectedInventoryItemId is null && _inventoryIdols.Count > 0)
        {
            _selectedInventoryItemId = _inventoryIdols[0].ItemId;
        }

        _legacyPanelCount = Math.Max(0, sync.LegacyPanelCount);
        _activeModSummary = sync.ActiveModSummary ?? [];

        if (sync.OpenPanel)
        {
            OpenPanel(requestSync: false);
        }
        else
        {
            RefreshPanelVisuals();
        }

        if (!string.IsNullOrWhiteSpace(sync.StatusMessage))
        {
            SetPanelStatus(sync.StatusMessage);
        }
    }

    private void HandleServerToast(IdolBoardToast toast)
    {
        if (_unloading || _context is not { } ctx || toast is null)
        {
            return;
        }

        ToastSeverity severity = (toast.Severity ?? "Info").ToUpperInvariant() switch
        {
            "SUCCESS" => ToastSeverity.Success,
            "WARNING" => ToastSeverity.Warning,
            "ERROR" => ToastSeverity.Error,
            _ => ToastSeverity.Info,
        };

        ctx.Game.Toasts.Show(toast.Title, toast.Message, severity);
        SetPanelStatus(toast.Message);
    }

    private void EnsureBoardActivated()
    {
        if (_boardAvailable || _unloading || _context is not { } ctx)
        {
            return;
        }

        _boardAvailable = true;
        if (_hudButtonAttachment is null)
        {
            _hudButtonAttachment = ctx.Game.Screens.RegisterSlotButton(
                ScreenSlot.HudTopRight,
                IdolBoardProtocol.SlotOpenPanelId,
                "Idol Board",
                TogglePanel,
                new SlotAttachmentOptions(
                    Order: 60,
                    Width: 96f,
                    Height: 26f,
                    Tooltip: "Open the 32-Cell Phrecia Idol Board (Alt+I or /idols)."));
        }
    }

    private void DetachHudButton()
    {
        if (_hudButtonAttachment is not null)
        {
            try
            {
                _hudButtonAttachment.Dispose();
            }
            catch
            {
                // Ignore teardown errors.
            }
            _hudButtonAttachment = null;
        }
    }

    private void RefreshPanelVisuals()
    {
        SyncGridVisuals();
        SyncInventoryListVisuals();
        UpdateSummaryControls();
    }

    private void SyncGridVisuals()
    {
        if (_idolGrid is not { } grid)
        {
            return;
        }

        grid.Clear();
        foreach (PlacedIdolItem idol in _placedIdols.Values.OrderBy(i => i.Row).ThenBy(i => i.Col))
        {
            ItemRarity rarity = ToRarity(idol.Rarity);
            List<TooltipLine> lines = BuildIdolTooltipLines(
                idol.Name,
                idol.BaseName,
                rarity,
                idol.Width,
                idol.Height,
                idol.Identified,
                idol.ModLines,
                $"Placed at ({idol.Col}, {idol.Row}) — click to return to inventory");

            grid.PlaceItem(new UiGridItem(
                ItemId: idol.ItemId.ToString(CultureInfo.InvariantCulture),
                Col: idol.Col,
                Row: idol.Row,
                Width: idol.Width,
                Height: idol.Height,
                IconPath: idol.IconPath,
                StackSize: 1,
                Rarity: rarity,
                Title: idol.Name,
                TooltipLines: lines,
                Tag: idol));
        }
    }

    private void SyncInventoryListVisuals()
    {
        if (_inventoryListBox is null || _inventoryScrollFrame is null || _context is not { } ctx)
        {
            return;
        }

        // Rebuild only list-item tooltip bindings (keep panel-level summary tooltip bindings alive).
        DisposeListItemTooltips();
        _syncingInventoryList = true;
        try
        {
            _inventoryListBox.ClearItems();

            const float rowHeight = 26f;
            int selectedIdx = -1;

            for (int i = 0; i < _inventoryIdols.Count; i++)
            {
                InventoryIdolItem item = _inventoryIdols[i];
                if (_selectedInventoryItemId == item.ItemId)
                {
                    selectedIdx = i;
                }

                string idTag = item.Identified ? string.Empty : " [Unid]";
                string caption = $"{item.Name} ({item.Width}x{item.Height}){idTag}";
                ILabel rowLabel = ctx.Game.Ui.CreateLabel(
                    _inventoryScrollFrame.ContentContainer,
                    caption,
                    $"inv_idol_row_{item.ItemId}_{i}");
                rowLabel.SetPosition(4f, i * rowHeight);
                rowLabel.SetSize(294f, rowHeight);
                rowLabel.ForegroundColor = RarityColor(ToRarity(item.Rarity));

                InventoryIdolItem captured = item;
                IDisposable tipSub = ctx.Game.Tooltips.AttachTooltip(rowLabel, () =>
                {
                    ItemRarity rarity = ToRarity(captured.Rarity);
                    List<TooltipLine> lines = BuildIdolTooltipLines(
                        captured.Name,
                        captured.BaseName,
                        rarity,
                        captured.Width,
                        captured.Height,
                        captured.Identified,
                        captured.ModLines,
                        "Select, then click an empty cell on the board or Quick Place");
                    return TooltipContent.FromLines(captured.Name, lines, rarity);
                });
                _listRowTooltipBindings.Add(tipSub);

                _inventoryListBox.InsertItem(i, rowLabel, userData: item.ItemId);
            }

            if (selectedIdx >= 0)
            {
                _inventoryListBox.SelectedIndex = selectedIdx;
            }

            float contentHeight = _inventoryIdols.Count * rowHeight;
            float maxScroll = Math.Max(0f, contentHeight - 192f);
            _inventoryScrollFrame.SetMaxScrollOffset(maxScroll);
            _inventoryScrollFrame.UpdateContentBounds();
        }
        finally
        {
            _syncingInventoryList = false;
        }

        UpdateSelectedInventoryLabel();
    }

    private readonly List<IDisposable> _listRowTooltipBindings = [];

    private void UpdateSelectedInventoryLabel()
    {
        InventoryIdolItem? selected = GetSelectedInventoryIdol();
        if (_selectedInventoryLabel is not null)
        {
            _selectedInventoryLabel.Text = selected is not null
                ? $"Selected: {selected.Name} ({selected.Width}x{selected.Height})"
                : _inventoryIdols.Count == 0
                    ? "No Idols in inventory."
                    : "Selected: None";
        }

        if (_quickPlaceButton is not null)
        {
            bool canQuickPlace = selected is not null;
            _quickPlaceButton.Enabled = canQuickPlace;
            _quickPlaceButton.IsEnabled = canQuickPlace;
        }
    }

    private void UpdateSummaryControls()
    {
        if (_panelWindow is not { IsOpen: true } window)
        {
            return;
        }

        int occupied = OccupiedCellCount;
        if (window.Find<ILabel>("board_summary_label") is { } boardSummary)
        {
            string legacySuffix = _legacyPanelCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $" | Legacy 4x5 panel: {_legacyPanelCount}")
                : string.Empty;
            boardSummary.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"32-Cell Idol Board: {occupied} / {IdolBoardGeometry.ActiveCellCount} active cells ({_placedIdols.Count} Idol(s), 4 corners locked){legacySuffix}");
        }

        if (window.Find<ILabel>("mods_summary_label") is { } modsSummary)
        {
            modsSummary.Text = _activeModSummary.Length > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Active Map Modifiers ({_activeModSummary.Length}): {_activeModSummary[0]}")
                : "Active Map Modifiers: none placed (identify Idols for mods to apply)";
        }

        if (_activeModsLabel is not null)
        {
            _activeModsLabel.Text = _activeModSummary.Length > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Active Map Modifiers: {_activeModSummary.Length} line(s) active (hover to view all)")
                : "Active Map Modifiers: none active yet";
        }

        if (_migrateButton is not null)
        {
            bool hasLegacy = _legacyPanelCount > 0;
            _migrateButton.Enabled = hasLegacy;
            _migrateButton.IsEnabled = hasLegacy;
        }

        if (_migrateButtonLabel is not null)
        {
            _migrateButtonLabel.Text = _legacyPanelCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Migrate 4x5 -> 32-Cell ({_legacyPanelCount})")
                : "No 4x5 Idols to Migrate";
        }
    }

    private TooltipContent BuildActiveModifiersTooltip()
    {
        if (_activeModSummary.Length == 0)
        {
            return TooltipContent.FromLines(
                "Active Idol Map Modifiers",
                [new TooltipLine("Place identified Idols on the 32-cell board to apply their modifiers to every map you open.", "rgb(190, 198, 212)")],
                ItemRarity.Normal);
        }

        List<TooltipLine> lines = new(_activeModSummary.Length);
        foreach (string mod in _activeModSummary)
        {
            lines.Add(new TooltipLine(mod, "rgb(136, 136, 255)"));
        }

        return TooltipContent.FromLines("Active Idol Map Modifiers", lines, ItemRarity.Rare);
    }

    private InventoryIdolItem? GetSelectedInventoryIdol()
    {
        if (_selectedInventoryItemId is uint id)
        {
            foreach (InventoryIdolItem item in _inventoryIdols)
            {
                if (item.ItemId == id)
                {
                    return item;
                }
            }
        }

        return _inventoryIdols.Count > 0 ? _inventoryIdols[0] : null;
    }

    private void SetPanelStatus(string message)
    {
        if (_panelWindow is { IsOpen: true } window && window.Find<ILabel>("status_label") is { } statusLabel)
        {
            statusLabel.Text = message;
        }
    }

    private void OnToggleKeybind()
    {
        if (_unloading || !_boardAvailable || _context is not { } ctx || ctx.Game.Input.IsTextInputFocused)
        {
            return;
        }

        TogglePanel();
    }

    private void OnAreaEntered(AreaEventArgs _)
    {
        DispatchOnGameThread(() =>
        {
            if (_unloading)
            {
                return;
            }

            if (_panelWindow is { IsOpen: true } && _boardAvailable)
            {
                RequestSync();
            }
        });
    }

    private void OnPreGameScreenChanged(PreGameScreenChangedEventArgs args)
    {
        if (_unloading)
        {
            return;
        }

        if (args.Current != PreGameScreen.InGame)
        {
            ResetSessionState();
        }
    }

    private void OnDisconnected(string? _) => DispatchOnGameThread(ResetSessionState);

    private void ResetSessionState()
    {
        if (_unloading)
        {
            return;
        }

        ClosePanel();
        DetachHudButton();
        _boardAvailable = false;
        _placedIdols.Clear();
        _inventoryIdols.Clear();
        _selectedInventoryItemId = null;
        _legacyPanelCount = 0;
        _activeModSummary = [];
    }

    private void ClearPanelControlReferences()
    {
        DisposePanelTooltips();
        _panelWindow = null;
        _idolGrid = null;
        _inventoryScrollFrame = null;
        _inventoryListBox = null;
        _selectedInventoryLabel = null;
        _quickPlaceButton = null;
        _migrateButton = null;
        _migrateButtonLabel = null;
        _activeModsLabel = null;
    }

    private void DisposePanelTooltips()
    {
        DisposeListItemTooltips();
        foreach (IDisposable binding in _panelTooltipBindings)
        {
            try { binding.Dispose(); } catch { }
        }
        _panelTooltipBindings.Clear();
    }

    private void DisposeListItemTooltips()
    {
        foreach (IDisposable binding in _listRowTooltipBindings)
        {
            try { binding.Dispose(); } catch { }
        }
        _listRowTooltipBindings.Clear();
    }

    private void Track(IClientContext context, IDisposable resource)
    {
        _registrations.Add(resource);
        context.TrackDisposable(resource);
    }

    private void DispatchOnGameThread(Action action)
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        if (ctx.Scheduler.IsOnGameThread)
        {
            action();
        }
        else
        {
            ctx.Scheduler.RunOnGameThread(() =>
            {
                if (!_unloading && _context is not null)
                {
                    action();
                }
            });
        }
    }

    private void EnsureVirtualUiFallback(IClientContext context, IGameServices game)
    {
        if (game.Files.Exists(IdolBoardProtocol.PanelUiPath))
        {
            return;
        }

        string diskPath = Path.Combine(
            context.ModDirectory,
            "client-assets",
            "Metadata",
            "UI",
            "Mods",
            "Idols",
            "IdolsBoardPanel.ui");
        string content = File.Exists(diskPath)
            ? File.ReadAllText(diskPath)
            : EmbeddedFallbackUi;
        Track(context, game.Files.RegisterVirtualTextFile(IdolBoardProtocol.PanelUiPath, content, priority: 50));
    }

    private static List<TooltipLine> BuildIdolTooltipLines(
        string name,
        string baseName,
        ItemRarity rarity,
        int width,
        int height,
        bool identified,
        string[] modLines,
        string footerHint)
    {
        List<TooltipLine> lines = [];
        if (!string.IsNullOrWhiteSpace(baseName) && !string.Equals(name, baseName, StringComparison.Ordinal))
        {
            lines.Add(new TooltipLine(baseName, RarityColor(rarity)));
        }

        string idText = identified ? "Identified" : "Unidentified";
        lines.Add(new TooltipLine($"{rarity} Idol | {width}x{height} | {idText}", "rgb(185, 195, 210)"));

        foreach (string modLine in modLines ?? [])
        {
            if (string.IsNullOrWhiteSpace(modLine)) continue;
            string color = !identified && modLine.StartsWith("Unidentified", StringComparison.OrdinalIgnoreCase)
                ? "rgb(210, 82, 82)"
                : "rgb(136, 136, 255)";
            lines.Add(new TooltipLine(modLine, color));
        }

        lines.Add(new TooltipLine(footerHint, "rgb(160, 224, 168)"));
        return lines;
    }

    private static ItemRarity ToRarity(int rarity) =>
        Enum.IsDefined((ItemRarity)rarity) ? (ItemRarity)rarity : ItemRarity.Normal;

    private static string RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Unique => "rgb(175, 96, 37)",
        ItemRarity.Rare => "rgb(255, 255, 119)",
        ItemRarity.Magic => "rgb(136, 136, 255)",
        _ => "rgb(210, 210, 210)",
    };
}
