using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace GameServer.Modules.Idols.Client;

public sealed class IdolsClientMod : IClientMod
{
    const string Art = "Art/2DArt/UIImages/InGame/IdolBoard";
    const GamePanel Competing = GamePanel.LeftSide | GamePanel.Stash | GamePanel.GuildStash | GamePanel.TradeStash
        | GamePanel.Vendor | GamePanel.VendorBuy | GamePanel.VendorSell | GamePanel.PlayerTrade | GamePanel.CharacterSheet
        | GamePanel.NpcDialogue | GamePanel.PassiveTree | GamePanel.AtlasPassiveTree | GamePanel.MapDevice
        | GamePanel.CraftingBench | GamePanel.DeathScreen | GamePanel.EscapeMenu | GamePanel.CurrencyExchange
        | GamePanel.TradeMarket | GamePanel.DynamicCraftingBench | GamePanel.MercenaryEncounter;

    IClientContext _context = null!;
    IGameServices Game => _context.Game;
    readonly List<IDisposable> _subscriptions = [];
    IdolBoardStateSync? _state;
    BoardView? _view;
    BoardInput? _input;
    ISlotAttachment? _hud;
    IHudMenuEntry? _menu;
    IDisposable? _toggle, _suppressHudBar;
    bool _boardAvailable, _unloading, _failed, _openedInventory, _paired;
    float _pendingSeconds, _checkBag;
    bool _pending;
    nint _inventoryHandle;

    public void Load(IClientContext context)
    {
        _context = context;
        _unloading = _failed = false;
        _subscriptions.Add(context.Net.OnGameThread<IdolBoardStateSync>(Apply, IdolBoardProtocol.StateSyncMessageType));
        _subscriptions.Add(context.Net.OnGameThread<IdolBoardToast>(Toast, IdolBoardProtocol.ToastMessageType));
        Game.Lifecycle.AreaEntered += Entered;
        Game.Lifecycle.AreaLeft += Left;
        Game.Lifecycle.Disconnected += Left;
        Game.Screens.HudChanged += HudChanged;
        Game.Screens.PreGameScreenChanged += ScreenChanged;
        Game.Lifecycle.Frame += Frame;
        _subscriptions.Add(Game.Input.OnMouse(Mouse));
        _subscriptions.Add(Game.Input.OnKey(Key));

        // LECE builds the menu from registered rows before the first in-game packet.
        // Reserve the row while no HUD is visible. Remove it on entry until authorized.
        if (!Game.Screens.IsInGame) ReserveMenu();
        RequestSync();
    }

    public void Unload()
    {
        _unloading = true;
        Game.Lifecycle.AreaEntered -= Entered;
        Game.Lifecycle.AreaLeft -= Left;
        Game.Lifecycle.Disconnected -= Left;
        Game.Screens.HudChanged -= HudChanged;
        Game.Screens.PreGameScreenChanged -= ScreenChanged;
        Game.Lifecycle.Frame -= Frame;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
        Reset();
        _view?.Dispose();
        _view = null;
    }

    void HudChanged(HudChangedEventArgs e)
    {
        _input?.Cancel();
        _input = null;
        _suppressHudBar?.Dispose();
        _suppressHudBar = null;
        _openedInventory = _paired = false;
        _inventoryHandle = 0;
        if (_view is not null && (e.OldHud != 0 || !_view.IsLiveFor(e.NewHud)))
        {
            // LECE releases windows embedded under a freed InGameUI; drop native handles without closing into freed memory.
            _view.Dispose(nativeFreed: e.OldHud != 0);
            _view = null;
        }
        _failed = false;
    }

    void ScreenChanged(PreGameScreenChangedEventArgs e)
    {
        if (e.Current == PreGameScreen.InGame)
        {
            if (!_boardAvailable)
            {
                ReleaseMenu();
                RequestSync();
            }
            return;
        }
        Reset();
        if (e.Current is PreGameScreen.SelectCharacter or PreGameScreen.CreateCharacter) ReserveMenu();
    }

    void Entered(AreaEventArgs _)
    {
        if (!_boardAvailable) ReleaseMenu();
        RequestSync();
    }

    void Left(string? _) => Reset();

    void Reset()
    {
        _boardAvailable = false;
        Close();
        if (_view is not null)
        {
            nint liveHud = Game.Screens.GetPanelControl(GamePanel.Hud)?.NativeHandle ?? 0;
            if (!Game.Screens.IsInGame || liveHud == 0 || liveHud != _view.HudHandle)
            {
                _view.Dispose(nativeFreed: true);
                _view = null;
                _failed = false;
            }
        }
        _state = null;
        _pending = false;
        _toggle?.Dispose();
        _toggle = null;
        ReleaseMenu();
        ReleaseHud();
    }

    void ReserveMenu() => _menu ??= Game.Screens.RegisterHudMenuEntry("board", "Idol Board", Art + "Normal",
        Toggle, Art + "Hover", Art + "Down");

    void ReleaseMenu()
    {
        _menu?.Dispose();
        _menu = null;
    }

    void EnsureHud()
    {
        _hud ??= Game.Screens.RegisterSlotIconButton(
            ScreenSlot.HudIconBar,
            IdolBoardProtocol.SlotOpenPanelId,
            Art + "Normal",
            Toggle,
            Art + "Hover",
            Art + "Down",
            new SlotAttachmentOptions(Order: 100),
            tooltip: () =>
            {
                string? key = Game.Input.Keybinds.Entries.FirstOrDefault(k => k.Id == IdolBoardProtocol.TogglePanelKeybindId)?.CurrentChord.ToString();
                return TooltipContent.FromLines($"Idol Board · {key ?? "Alt+I"}",
                    [new($"{_state?.OccupiedCells ?? 0} of {IdolBoardGeometry.ActiveCellCount} cells used")]);
            });
    }

    void ReleaseHud()
    {
        _hud?.Dispose();
        _hud = null;
    }

    void Apply(IdolBoardStateSync sync)
    {
        if (_unloading) return;
        if (!sync.Available)
        {
            Reset();
            return;
        }
        if (!Game.Screens.IsInGame) return;
        _state = sync;
        if (!_boardAvailable)
        {
            _boardAvailable = true;
            _toggle = Game.Input.Keybinds.Register(IdolBoardProtocol.TogglePanelKeybindId, "Toggle Phrecia Idol Board",
                KeyChord.FromKey('I', KeyModifiers.Alt), Toggle, allowWhenTextInputFocused: false, suppressGameInput: true);
            ReserveMenu();
            EnsureHud();
        }
        if (sync.StatusMessage.Length != 0 || _pendingSeconds >= 4) _pending = false;
        if (sync.OpenPanel && _input is null) Open(refresh: false);
        else if (_input is not null) WithView(() => _input.Apply(sync));
    }

    void Toast(IdolBoardToast toast)
    {
        if (!_boardAvailable || _unloading) return;
        var severity = toast.Severity switch
        {
            "Warning" => ToastSeverity.Warning,
            "Error" => ToastSeverity.Error,
            "Success" => ToastSeverity.Success,
            _ => ToastSeverity.Info
        };
        Game.Toasts.Show(toast.Title, toast.Message, severity);
        if (_input is not null) _view?.Status(toast.Message, severity is ToastSeverity.Warning or ToastSeverity.Error);
    }

    void RequestSync()
    {
        // Load can run before any instance exists. AreaEntered retries on the new connection.
        if (!_unloading && _context.Net.Transport.IsConnected && (Game.Screens.IsInGame || Game.Lifecycle.IsConnected))
            _context.Net.Send(new SyncIdolBoardRequest(), IdolBoardProtocol.SyncRequestType);
    }

    void Send<T>(T message)
    {
        if (_pending || _input is null || !_boardAvailable || !SafeToInteract()) return;
        _pending = true;
        _pendingSeconds = 0;
        _view!.Status("Moving Idols…");
        _context.Net.Send(message);
    }

    bool SafeToInteract() => (Game.Screens.ActivePanels & Competing) == 0 && !Game.Input.IsTextInputFocused
        && Game.Hover.RefreshCursorItem() is not { Mode: not CursorMode.Empty };

    void Toggle()
    {
        if (!_boardAvailable || _unloading || Game.Input.IsTextInputFocused) return;
        if (_input is null) Open(refresh: true);
        else Close();
    }

    void Open(bool refresh)
    {
        if (_state is null || !_boardAvailable || _failed) return;
        if ((Game.Screens.ActivePanels & Competing) != 0)
        {
            Game.Toasts.Show("Idol Board", "Close the other panel first.", ToastSeverity.Info);
            return;
        }

        WithView(() =>
        {
            var camera = Game.Camera.GetState();
            bool wide = WideEnough(camera);
            var inventory = Game.Screens.GetPanelControl(GamePanel.Inventory);
            bool open = Game.Screens.IsPanelOpen(GamePanel.Inventory);
            if ((!wide && open) || (Game.Screens.IsPanelOpen(GamePanel.RightSide) && !open))
            {
                Game.Toasts.Show("Idol Board", "Close the right panel to inspect the board.", ToastSeverity.Info);
                return;
            }

            if (Game.Screens.GetPanelControl(GamePanel.Hud) is not { Visible: true, NativeHandle: not 0 } hud)
                return;
            if (_view is not null && !_view.IsLiveFor(hud.NativeHandle))
            {
                _view.Dispose(nativeFreed: _view.HudHandle != hud.NativeHandle);
                _view = null;
            }
            _view ??= new BoardView(Game, hud, Close, Migrate);
            _view.Show();
            _suppressHudBar ??= Game.Screens.SuppressHudIconBar("idols_board");
            _input = new BoardInput(Game, _view, Send, Send, Send);
            _input.Apply(_state);
            _paired = false;
            if (wide && inventory is not null)
            {
                if (!open)
                {
                    _inventoryHandle = inventory.NativeHandle;
                    _openedInventory = true;
                    inventory.Visible = true;
                }
                if (!open || Game.Screens.IsPanelOpen(GamePanel.Cosmetics))
                    Game.Screens.SetInventoryCosmeticsTab(false);
                inventory.UpdateLayout();
            }
            if (refresh) RequestSync();
        });
    }

    void Close()
    {
        _input?.Cancel();
        _input = null;
        _suppressHudBar?.Dispose();
        _suppressHudBar = null;
        _view?.Hide();
        if (_openedInventory && Game.Screens.IsInGame && Game.Screens.GetPanelControl(GamePanel.Inventory) is { } inventory
            && inventory.NativeHandle == _inventoryHandle && (Game.Screens.ActivePanels & Competing) == 0)
            inventory.Visible = false;
        _openedInventory = _paired = false;
        _inventoryHandle = 0;
    }

    void Migrate()
    {
        if (_state is { LegacyPanelCount: > 0 } && _input is { Holding: false }) Send(new MigrateLegacyIdolsRequest());
    }

    void Key(KeyEventArgs e)
    {
        if (_input is null || e.Handled || !e.IsDown || e.IsRepeat || e.IsTextInputFocused) return;
        if (e.VirtualKey == 27)
        {
            e.Handled = true;
            if (_input.Holding) _input.Cancel();
            else Close();
        }
        else if (e.VirtualKey is 33 or 34 && !_input.Holding)
        {
            e.Handled = true;
            _view!.Scroll(e.VirtualKey == 33 ? -8 : 8);
        }
    }

    void Mouse(MouseEventArgs e)
    {
        if (_input is null || e.Handled || e.IsTextInputFocused || e.Kind is not (InputEventKind.Down or InputEventKind.Wheel)) return;
        if (_paired && !Game.Screens.IsPanelOpen(GamePanel.Inventory))
        {
            Close();
            return;
        }
        if (!SafeToInteract())
        {
            _input.Cancel();
            return;
        }
        WithView(() => _input.Mouse(e, _pending));
    }

    static bool WideEnough(CameraState camera) =>
        camera.ViewportHeight > 0 && camera.ViewportWidth * CameraState.VirtualUiHeight >= 2016 * camera.ViewportHeight;

    void Frame(float seconds)
    {
        if (!_boardAvailable || _unloading) return;
        if (_pending)
        {
            float previous = _pendingSeconds;
            _pendingSeconds += seconds;
            if (previous < 4 && _pendingSeconds >= 4)
            {
                if (_input is not null) _view?.Status("Waiting for a fresh board…");
                RequestSync();
            }
            else if (_pendingSeconds >= 10)
            {
                Reset();
                RequestSync();
                return;
            }
        }
        var camera = Game.Camera.GetState();
        if (_input is null || _state is null) return;
        var panels = Game.Screens.ActivePanels;
        bool hasBag = (panels & GamePanel.Inventory) != 0;
        if ((panels & (Competing | GamePanel.Cosmetics)) != 0 || (_paired && !hasBag) || (hasBag && !WideEnough(camera)))
        {
            Close();
            return;
        }
        if (camera.ViewportHeight <= 0 || Game.Input.IsTextInputFocused || Game.Hover.CursorItem is { Mode: not CursorMode.Empty })
        {
            _input.Cancel();
            return;
        }
        _paired |= hasBag;
        WithView(() =>
        {
            IUiControl? inventory = hasBag ? Game.Screens.GetPanelControl(GamePanel.Inventory) : null;
            if (inventory?.Rect is { Width: > 0, X: < 984 })
            {
                Close();
                return;
            }
            _input.Frame(camera, inventory);
            if (!_pending && !_input.Holding && inventory is not null && (_checkBag -= seconds) <= 0)
            {
                _checkBag = 0.5f;
                if (_input.BagChanged()) RequestSync();
            }
        });
    }

    void WithView(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            _failed = true;
            Close();
            _context.Logger.Error($"Idol Board UI unavailable: {ex.Message}");
            Game.Toasts.Show("Idol Board", "Board unavailable. Use /idols status.", ToastSeverity.Error);
        }
    }
}
