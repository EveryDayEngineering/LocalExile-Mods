using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.StashQol.Client;

public sealed partial class StashQolClientMod
{
    private readonly Dictionary<string, ISlotAttachment> railSlots = new(StringComparer.Ordinal);
    private ISlotAttachment? vendorSlot;
    private IUiControl? vendorRoot;
    private IButton? vendorButton;
    private IDisposable? vendorTip;
    private UiRect vendorPlacedRect;
    private readonly HashSet<string> failed = [];
    private Guid? saleRequest;
    private long saleExpiry;
    private string? saleToken, salePreview;

    private readonly record struct Layout(nint Hud, nint Stash, float Scale, float Left, float Right)
    {
        public bool FitsDialog => Right - Left >= 848;
        public float DialogX => (Left + Right - 800) * .5f;
    }

    private Layout? measured, placed;

    private void Invalidate()
    {
        measured = placed = null;
        if (dialog is { IsOpen: true }) dialog.Visible = false;
    }

    private Layout? Measure()
    {
        var screens = Game.Screens;
        if (screens.GetPanelControl(GamePanel.Stash) is not { Visible: true, NativeHandle: not 0 } panel ||
            screens.GetPanelControl(GamePanel.Hud) is not { Visible: true, NativeHandle: not 0 } hud) return null;
        var viewport = Game.Camera.GetState();
        if (viewport.ViewportWidth < 320 || viewport.ViewportHeight < 200) return null;
        float scale = viewport.ViewportHeight / 1600f;
        if (!(scale > 0)) return null;
        if (!screens.TryGetPanelExteriorBounds(GamePanel.Stash, out var extBounds) ||
            extBounds.Width <= 0 || extBounds.Height <= 0 || extBounds.X < -1 || extBounds.Y < -1) return null;
        float left = extBounds.X + extBounds.Width;
        float right = viewport.ViewportWidth / scale;
        if (screens.IsPanelOpen(GamePanel.Inventory))
        {
            if (screens.GetPanelControl(GamePanel.Inventory) is not { Visible: true, Rect: var inventory } ||
                inventory.Width <= 0 || inventory.Height <= 0) return null;
            right = Math.Min(right, inventory.X);
        }
        if (!(right > left)) return null;
        return new(hud.NativeHandle, panel.NativeHandle, scale, left, right);
    }

    private void Frame(float elapsed)
    {
        if (!loaded) return;
        if (settings is null || Selected() is not { } active)
        {
            if (tab is not null) ResetUi();
            else HideRailSlots();
            return;
        }
        var name = Game.Player.GetIdentity()?.CharacterName;
        if (name is not null && character is not null && name != character)
        {
            Disconnected(null);
            return;
        }
        character = name ?? character;
        if (tab != active)
        {
            ResetUi();
            tab = active;
        }
        if (saleRequest.HasValue && Environment.TickCount64 >= saleExpiry) CancelSale();
        if (failed.Contains(StashQolProtocol.VendorButtonUiPath)) return;
        try
        {
            EnsureRailSlots();
            if (dialog is { IsOpen: true } window)
            {
                HideRailSlots();
                var next = Measure();
                if (next != measured)
                {
                    if (measured is Layout old && next is Layout live && (old.Hud != live.Hud || old.Stash != live.Stash))
                        ResetUi();
                    Invalidate();
                    measured = next;
                    return;
                }
                if (next is not Layout layout) return;
                if (!layout.FitsDialog) { CloseDialog(); Warn("Collapse the tab list to make room."); }
                else if (placed != layout || !At(window.Rect, MathF.Round(layout.DialogX), 420))
                {
                    PositionDialog(window, layout);
                    placed = layout;
                }
                return;
            }

            SyncRailSlots(active);
            SyncVendorControls(active);
        }
        catch (Exception ex) { FailUi(dialog?.SourcePath ?? StashQolProtocol.VendorButtonUiPath, ex); }
    }

    private void FailUi(string path, Exception ex)
    {
        failed.Add(path);
        context.Logger.Error($"Could not mount {path}", ex);
        ResetUi();
        Warn("Stash rail unavailable. Use /stashqol help.");
    }

    private IUiWindow Mount(Layout layout, string path, string id)
    {
        var hud = Game.Screens.GetPanelControl(GamePanel.Hud);
        if (hud is null || hud.NativeHandle != layout.Hud) throw new InvalidOperationException("HUD changed.");
        var window = Game.Ui.CreateWindowInto(hud, path, id);
        if (!window.IsOpen || window.NativeHandle == 0 || window.NativeHandle == hud.NativeHandle ||
            window.Children.Count == 0 || window.Children.Any(child => child.NativeHandle == 0))
        {
            if (window.IsOpen && window.NativeHandle != hud.NativeHandle) window.Close();
            throw new InvalidOperationException("Incomplete native window.");
        }
        return window;
    }

    private static bool At(UiRect rect, float x, float y) => rect.Width > 0 && rect.Height > 0 &&
        Math.Abs(rect.X - x) <= 1.5f && Math.Abs(rect.Y - y) <= 1.5f;

    private static void Place(IUiControl control, float x, float y, float width, float height)
    {
        float rx = MathF.Round(x), ry = MathF.Round(y), rw = MathF.Round(width), rh = MathF.Round(height);
        control.Visible = true;
        control.SetSize(rw, rh);
        control.UpdateLayout();
        if (!control.MoveTo(rx, ry) || !At(control.Rect, rx, ry) ||
            Math.Abs(control.Rect.Width - rw) > 2f || Math.Abs(control.Rect.Height - rh) > 2f)
            throw new InvalidOperationException($"Cannot position {control.Id} safely (target=({rx},{ry},{rw},{rh}), actual={control.Rect}).");
    }

    private static readonly (string Id, int Order, string Title, string Detail)[] IconActions =
    [
        ("Deposit", 10, "Deposit All · Uses affinities first", "Move eligible inventory stacks. This tab takes the remainder."),
        ("Sort", 20, "Sort inventory", "Pack the main inventory. Use /stashqol sort expanded for both bags."),
        ("Regex", 30, "Regex Roller", "Choose an item and set a pattern and spending limit."),
        ("Pob", 40, "Import Path of Building", "Review a passive plan for this character and manage level-up allocation."),
        ("UpgradeMaps", 50, "Upgrade maps · 3 to 1", "Combine ordinary map keys up to tier 16. Special keys stay put."),
        ("UpgradeOils", 55, "Upgrade oils · 3 to 1", "Combine oil stacks up to Golden Oil. Crafting slots stay untouched."),
    ];

    private static bool Sellable(StashIdentity? selected) =>
        selected is not null && (StashTabType)selected.Type is not (StashTabType.Map or StashTabType.Unique);

    private TooltipContent Tooltip(string id, string title, string detail)
    {
        string hint = id switch
        {
            "Vendor" when !Sellable(tab) => "Collection tabs cannot be sold.",
            "Vendor" when salePreview is not null => salePreview,
            "Vendor" => Game.Screens.ActiveStashTab?.Name + (settings?.VendorAllRequiresConfirmation == true
                ? " · Click to preview the sale." : " · Sells immediately without confirmation."),
            "UpgradeMaps" => (Game.Screens.ActiveStashTab?.MapTier is int tier ? $"Tier {tier}" : "All ordinary tiers") +
                (settings?.UpgradeCorruptedMaps == true ? " · Includes corrupted maps." : " · Skips corrupted maps."),
            "Regex" => $"Server limit · {settings?.MaxRegexRolls} rolls",
            "Pob" => $"{settings?.PlanNodes} planned nodes",
            _ => Game.Screens.ActiveStashTab?.Name ?? ""
        };
        return TooltipContent.FromLines(title, [new(detail), new(hint, "rgb(227,194,146)")],
            titleColor: id == "Vendor" ? "rgb(242,121,103)" : "rgb(227,194,146)");
    }

    private void EnsureRailSlots()
    {
        if (railSlots.Count > 0 || vendorSlot is not null) return;
        foreach (var (id, order, title, detail) in IconActions)
        {
            string actionId = id;
            string art = "Art/2DArt/UIImages/InGame/StashQol" + id;
            var attachment = Game.Screens.RegisterSlotIconButton(
                ScreenSlot.StashExteriorRail,
                id: $"stashqol.{id.ToLowerInvariant()}",
                normalSprite: art + "Normal",
                onClick: () => Activate(actionId),
                hoverSprite: art + "Hover",
                pressedSprite: art + "Down",
                options: new SlotAttachmentOptions(Order: order),
                tooltip: () => Tooltip(actionId, title, detail));
            attachment.Visible = false;
            railSlots[id] = attachment;
        }

        vendorSlot = Game.Screens.RegisterSlot(
            ScreenSlot.StashExteriorRail,
            id: "stashqol.vendor",
            virtualUiPath: StashQolProtocol.VendorButtonUiPath,
            options: new SlotAttachmentOptions(Order: 60));
        vendorSlot.Visible = false;
        vendorSlot.Mounted += BindVendor;
        vendorSlot.Unmounted += UnbindVendor;
        if (vendorSlot.Control is { } control) BindVendor(control);
    }

    private void BindVendor(IUiControl root)
    {
        UnbindVendor();
        vendorRoot = root;
        vendorPlacedRect = default;
        var button = root.Require<IButton>("Vendor");
        vendorButton = button;
        button.Clicked += OnVendorClicked;
        vendorTip = Game.Tooltips.AttachTooltip(button, () =>
            Tooltip("Vendor", "Vendor All", "Sell eligible items in this tab. This cannot be undone."));
        SyncVendorControls(tab);
    }

    private void UnbindVendor()
    {
        var button = vendorButton;
        var tip = vendorTip;
        vendorButton = null;
        vendorTip = null;
        vendorRoot = null;
        vendorPlacedRect = default;
        if (button is not null)
        {
            try { button.Clicked -= OnVendorClicked; }
            catch (ObjectDisposedException) { }
        }
        tip?.Dispose();
    }

    private void OnVendorClicked() => Activate("Vendor");

    private void SyncRailSlots(StashIdentity selected)
    {
        foreach (var (id, slot) in railSlots)
        {
            bool show = id switch
            {
                "UpgradeMaps" => selected.Type == (int)StashTabType.Map,
                "UpgradeOils" => selected.Type == (int)StashTabType.Blight,
                _ => true
            };
            if (slot.Visible != show) slot.Visible = show;
        }

        if (vendorSlot is not null && !vendorSlot.Visible) vendorSlot.Visible = true;
    }

    private void SyncVendorControls(StashIdentity? selected)
    {
        if (vendorRoot is not { NativeHandle: not 0 } root) return;
        UiRect r = root.Rect;
        if (r.Width > 0 && r.Height > 0)
        {
            var btn = root.Require<IButton>("Vendor");
            bool needsLayout = !At(vendorPlacedRect, r.X, r.Y)
                || Math.Abs(r.Width - vendorPlacedRect.Width) > 1f
                || Math.Abs(r.Height - vendorPlacedRect.Height) > 1f
                || !At(btn.Rect, r.X, r.Y)
                || Math.Abs(btn.Rect.Width - r.Width) > 1.5f
                || Math.Abs(btn.Rect.Height - r.Height) > 1.5f;
            if (needsLayout)
            {
                foreach (string childId in new[] { "Vendor", "disabled", "armed", "confirm" })
                {
                    var child = root.Require<IUiControl>(childId);
                    child.SetSize(r.Width, r.Height);
                    child.UpdateLayout();
                    if (child.NativeHandle != 0 && (!At(child.Rect, r.X, r.Y)))
                        child.MoveTo(r.X, r.Y);
                }
                root.UpdateLayout();
                vendorPlacedRect = r;
            }
        }

        bool canSell = Sellable(selected);
        root.Require<IButton>("Vendor").Enabled = canSell;
        root.Require<IUiControl>("disabled").Visible = !canSell;
        ShowSaleState();
    }

    private void HideRailSlots()
    {
        foreach (var slot in railSlots.Values)
            if (slot.Visible) slot.Visible = false;
        if (vendorSlot is not null && vendorSlot.Visible) vendorSlot.Visible = false;
    }

    private void CloseRail() => HideRailSlots();

    private void DisposeRail()
    {
        UnbindVendor();
        if (vendorSlot is not null)
        {
            vendorSlot.Mounted -= BindVendor;
            vendorSlot.Unmounted -= UnbindVendor;
            vendorSlot.Dispose();
            vendorSlot = null;
        }
        foreach (var slot in railSlots.Values) slot.Dispose();
        railSlots.Clear();
    }

    private void ShowSaleState()
    {
        if (vendorRoot is not { NativeHandle: not 0 } root) return;
        root.Require<IUiControl>("armed").Visible = root.Require<IUiControl>("confirm").Visible = saleToken is not null;
    }

    private void CancelSale()
    {
        saleRequest = null;
        salePreview = saleToken = null;
        ShowSaleState();
    }

    private void Activate(string id)
    {
        if (!loaded || settings is null || dialog is not null || tab is null || Selected() != tab) return;
        if (id != "Vendor") CancelSale();
        switch (id)
        {
            case "Deposit": context.Net.Send(new DepositAllRequest(tab)); break;
            case "Sort": context.Net.Send(new InventorySortRequest(false)); break;
            case "Regex":
                if (Measure() is Layout regexLayout) OpenDialog(regexLayout, regex: true);
                break;
            case "Pob":
                if (Measure() is Layout pobLayout) OpenDialog(pobLayout, regex: false);
                break;
            case "UpgradeMaps" when tab.Type == (int)StashTabType.Map:
                int? tier = Game.Screens.ActiveStashTab?.MapTier;
                if (tier is < 1 or > 15) { Warn("Select an ordinary tier from 1 to 15."); break; }
                context.Net.Send(new UpgradeMapTiersRequest(tab, tier, settings.UpgradeCorruptedMaps));
                break;
            case "UpgradeOils" when tab.Type == (int)StashTabType.Blight:
                context.Net.Send(new UpgradeBlightOilsRequest(tab, null));
                break;
            case "Vendor" when Sellable(tab):
                if (saleRequest.HasValue && saleToken is null && Environment.TickCount64 < saleExpiry) break;
                string? token = Environment.TickCount64 < saleExpiry ? saleToken : null;
                CancelSale();
                saleRequest = Guid.NewGuid();
                saleExpiry = Environment.TickCount64 + 1000 * StashQolProtocol.ConfirmationSeconds;
                context.Net.Send(new VendorAllRequest(tab, token, saleRequest.Value));
                break;
        }
    }
}
