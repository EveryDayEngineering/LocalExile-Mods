using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.StashQol.Client;

public sealed partial class StashQolClientMod : IClientMod
{
    private IClientContext context = null!;
    private IGameServices Game => context.Game;
    private CustomAffinitySyncNotification? settings;
    private bool loaded;
    private string? character;
    private StashIdentity? tab;
    private const GamePanel Blocked = GamePanel.GuildStash | GamePanel.TradeStash | GamePanel.PlayerTrade |
        GamePanel.Vendor | GamePanel.VendorBuy | GamePanel.VendorSell | GamePanel.DeathScreen | GamePanel.EscapeMenu |
        GamePanel.TradeMarket | GamePanel.CraftingBench | GamePanel.DynamicCraftingBench | GamePanel.Cosmetics;

    public void Load(IClientContext client)
    {
        context = client;
        loaded = true;
        var game = Game;
        game.Screens.ScreenChanged += ScreenChanged;
        game.Screens.ActiveStashTabChanged += TabChanged;
        game.Screens.HudChanged += HudChanged;
        game.Screens.PreGameScreenChanged += PreGameChanged;
        game.Lifecycle.AreaLeft += AreaLeft;
        game.Lifecycle.Disconnected += Disconnected;
        game.Frame += Frame;
        client.TrackDisposable(game.Input.Keybinds.Register(StashQolProtocol.BulkUseKeybindId, "Bulk stack use",
            KeyChord.FromMouse(MouseButton.Right, KeyModifiers.Control | KeyModifiers.Shift),
            (Func<bool>)TryBulk, allowWhenTextInputFocused: false));
        client.TrackDisposable(game.Input.OnKey(Key, priority: 100, allowWhenTextInputFocused: true));
        client.TrackDisposable(game.Input.OnMouse(Mouse, priority: 100, allowWhenTextInputFocused: true));
        client.TrackDisposable(game.StashAffinity.RegisterRoute(StashQolProtocol.CustomAffinityRouteId, Route, priority: -5));
        Listen<StashQolToastNotification>(Notify);
        Listen<CaptureNotification>(Captured);
        Listen<CustomAffinitySyncNotification>(sync =>
        {
            settings = sync;
            CancelSale();
            RefreshPlan();
            RefreshBudget();
        });
    }

    private void Listen<T>(Action<T> receive)
    {
        var client = context;
        client.TrackDisposable(client.Net.On<T>(message =>
        {
            void Deliver()
            {
                if (loaded && client == context) receive(message);
            }
            if (client.Scheduler.IsOnGameThread) Deliver();
            else client.Scheduler.RunOnGameThread(Deliver);
        }));
    }

    public void Unload()
    {
        if (!loaded) return;
        loaded = false;
        Game.Frame -= Frame;
        Game.Lifecycle.Disconnected -= Disconnected;
        Game.Lifecycle.AreaLeft -= AreaLeft;
        Game.Screens.PreGameScreenChanged -= PreGameChanged;
        Game.Screens.HudChanged -= HudChanged;
        Game.Screens.ActiveStashTabChanged -= TabChanged;
        Game.Screens.ScreenChanged -= ScreenChanged;
        Disconnected(null);
        DisposeRail();
    }

    private void ScreenChanged(ScreenChangedEventArgs e)
    {
        if (e.Panel is GamePanel.Stash or GamePanel.Hud && !e.IsOpen || e.IsOpen && (e.Panel & Blocked) != 0)
            ResetUi();
        else if (e.Panel is GamePanel.Inventory or GamePanel.Stash) Invalidate();
    }

    private void TabChanged(ActiveStashTabChangedEventArgs _) => ResetUi();
    private void HudChanged(HudChangedEventArgs _) => ResetUi(newHud: true);
    private void AreaLeft(string _) => ResetUi(newHud: true);
    private void PreGameChanged(PreGameScreenChangedEventArgs e)
    {
        if (e.Current != PreGameScreen.InGame) Disconnected(null);
    }

    private void Disconnected(string? reason)
    {
        ResetUi(newHud: true);
        settings = null;
        character = null;
    }

    private void ResetUi(bool newHud = false)
    {
        tab = null;
        CancelSale();
        CloseDialog();
        CloseRail();
        if (newHud) failed.Clear();
    }

    private StashIdentity? Selected()
    {
        var screens = Game.Screens;
        if (!screens.IsInGame || !screens.IsPanelOpen(GamePanel.Stash) || (screens.ActivePanels & Blocked) != 0 ||
            screens.ActiveStashTab is not { IsGuild: false, IsRemoveOnly: false, Mode: StashMode.Personal,
                Id: > 0, Index: >= 0 } t || (t.Flags & 0x29) != 0 ||
            t.Type is StashTabType.Unknown or StashTabType.Folder || (int)t.Type == 2) return null;
        return new(t.Index, t.Id, (int)t.Type, (uint)t.Mode, t.Flags, t.IsRemoveOnly);
    }

    private StashAffinityRoute? Route(StashAffinityItemContext move)
    {
        if (!loaded || settings is not { Routes.Count: > 0 } sync || move.StashKind != StashKind.Personal ||
            Selected() is null) return null;
        var item = move.Item;
        foreach (var index in CustomAffinityMatcher.Matches(sync.Routes, item.MetadataPath, item.BaseName,
            sync.Classes.GetValueOrDefault(item.ItemClassId)))
            return new(index, ReplaceStockTargets: false);
        return null;
    }

    private static ItemLocation Locate(HoveredItemInfo item) =>
        new(item.InventoryId, item.ItemId, item.GridX, item.GridY, item.MetadataPath);

    // LECE suppresses the bound chord only when this callback accepts the actual hover and cursor.
    private bool TryBulk()
    {
        if (!loaded || settings is null || dialog is not null || !Game.Screens.IsInGame ||
            (Game.Screens.ActivePanels & Blocked) != 0) return false;
        var active = Selected();
        if (active is null && (Game.Screens.IsPanelOpen(GamePanel.Stash) ||
            !Game.Screens.IsPanelOpen(GamePanel.Inventory))) return false;
        if (Game.Hover.RefreshHoveredItem() is not { ItemId: > 0 } item) return false;
        ItemLocation? source = null;
        var cursor = Game.Hover.RefreshCursorItem();
        if (cursor is { Mode: CursorMode.UsingItem })
        {
            if (!StashQolProtocol.Targeted(cursor.MetadataPath) || cursor.SourceInventoryId == 0 ||
                cursor.SourceGridX < 0 || cursor.SourceGridY < 0 || cursor.MaxStackSize == 1 ||
                cursor.SourceInventoryId == item.InventoryId && cursor.SourceGridX == item.GridX &&
                cursor.SourceGridY == item.GridY) return false;
            source = new(cursor.SourceInventoryId, cursor.ItemId, cursor.SourceGridX, cursor.SourceGridY, cursor.MetadataPath);
        }
        else if (cursor is { Mode: not CursorMode.Empty } || !StashQolProtocol.SelfUse(item.MetadataPath) ||
            item.StackSize < 1 || item.MaxStackSize == 1) return false;
        context.Net.Send(new BulkUseRequest(Locate(item), source, active, settings.BulkUseMaxActions));
        return true;
    }

    private void Notify(StashQolToastNotification note)
    {
        if (note.ConfirmationToken is string token)
        {
            if (note.RequestId != saleRequest || tab is null || tab != Selected() || dialog is not null) return;
            saleToken = token;
            salePreview = note.Message;
            ShowSaleState();
        }
        else if (note.Feature == "vendor" && (note.RequestId is null || note.RequestId == saleRequest)) CancelSale();
        if (dialog is { IsOpen: true } && note.Feature == feature) Status(note.Message);
        Game.Toasts.Show(note.Title, note.Message, note.Severity switch
        {
            "Warning" => ToastSeverity.Warning,
            "Error" => ToastSeverity.Error,
            "Success" => ToastSeverity.Success,
            _ => ToastSeverity.Info
        });
    }

    private void Warn(string message) => Game.Toasts.Show("Stash QoL", message, ToastSeverity.Warning);
}
