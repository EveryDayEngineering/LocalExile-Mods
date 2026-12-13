using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.StashQol.Client;

public sealed partial class StashQolClientMod
{
    private IUiWindow? rail;
    private readonly List<IDisposable> tips = [];
    private readonly HashSet<string> failed = [];
    private Guid? saleRequest;
    private long saleExpiry;
    private string? saleToken, salePreview;
    private readonly record struct Layout(nint Hud, nint Stash, float Scale, float Left, float Right, float Top, float Face)
    {
        public float X => MathF.Round(Left * Scale) + 6;
        public float Y => MathF.Round((Top + 200) * Scale);
        public float Row(int index) => Y + index * (Face + 6) + (index == 5 ? 8 : 0);
        public bool Fits => X + Face + 6 <= Right * Scale && Row(5) + Face + 6 <= 1300 * Scale;
        public bool FitsDialog => Right - Left >= 848;
        public float DialogX => (Left + Right - 800) * .5f;
    }
    private Layout? measured, placed;

    private void Invalidate()
    {
        measured = placed = null;
        if (rail is { IsOpen: true }) rail.Visible = false;
        if (dialog is { IsOpen: true }) dialog.Visible = false;
    }

    // The drawer isn't a GamePanel. Inspect live stock children inside StashPanel and sibling/HUD
    // popups geometrically adjoining Stash's right edge, never item grids or our own controls.
    private static bool IsModOrIgnored(IUiControl control, HashSet<nint> ignored)
    {
        if (control.NativeHandle == 0 || ignored.Contains(control.NativeHandle)) return true;
        string id = control.Id;
        return id.Length > 0 && (
            id.StartsWith("stashqol_", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("loottools_", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("idols_", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("__slot_", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("toast", StringComparison.OrdinalIgnoreCase));
    }

    private float ExteriorEdge(IUiControl panel, IUiControl hud, UiRect stash)
    {
        float edge = stash.X + stash.Width, right = edge;
        var children = panel.GetChildren();
        if (children.Count == 0) return float.NaN;

        var ignored = new HashSet<nint>();
        if (rail is { NativeHandle: not 0 }) ignored.Add(rail.NativeHandle);
        if (dialog is { NativeHandle: not 0 }) ignored.Add(dialog.NativeHandle);
        foreach (var other in new[] { GamePanel.Inventory, GamePanel.RightSide, GamePanel.Minimap })
            if (Game.Screens.GetPanelControl(other) is { NativeHandle: not 0 } ctrl && ctrl.NativeHandle != panel.NativeHandle)
                ignored.Add(ctrl.NativeHandle);

        var visited = new HashSet<nint> { panel.NativeHandle };
        int budget = 800;

        void WalkInside(IUiControl child, int depth)
        {
            if (budget <= 0 || IsModOrIgnored(child, ignored) || !visited.Add(child.NativeHandle) || !child.Visible) return;
            budget--;
            var r = child.Rect;
            float end = r.X + r.Width;
            bool overlapsVertically = r.Height >= 150 && r.Y < stash.Y + stash.Height && r.Y + r.Height > stash.Y;
            bool rightAttached = r.Width is >= 80 and <= 640 && r.X >= edge - 64 && r.X <= edge + 96 && end > edge + 24 && end <= edge + 640;
            bool extendedWrapper = r.X >= stash.X - 8 && r.Width <= stash.Width + 640 && r.Height <= stash.Height + 64 && end > edge + 24 && end <= edge + 640;
            if (overlapsVertically && (rightAttached || extendedWrapper))
                right = Math.Max(right, end);

            if (depth <= 0 || child.Tag == 0xc004u) return;
            string id = child.Id;
            if (id.Contains("inventory", StringComparison.OrdinalIgnoreCase) || id.Contains("grid", StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var part in child.GetChildren())
                WalkInside(part, depth - 1);
        }

        foreach (var child in children) WalkInside(child, 8);

        // Some stock layouts mount the expanded tab list drawer as a sibling of StashPanel or on InGameUI / UI root.
        int extBudget = 600;
        void WalkExternal(IUiControl node, int depth)
        {
            if (extBudget <= 0 || IsModOrIgnored(node, ignored) || !visited.Add(node.NativeHandle) || !node.Visible) return;
            extBudget--;
            var r = node.Rect;
            float end = r.X + r.Width;
            if (r.Width is >= 80 and <= 560 && r.Height >= 150 &&
                r.Y >= stash.Y - 24 && r.Y < stash.Y + stash.Height &&
                r.X >= edge - 48 && r.X <= edge + 64 &&
                end > edge + 24 && end <= edge + 600)
            {
                right = Math.Max(right, end);
            }
            if (depth <= 0 || node.Tag == 0xc004u) return;
            string id = node.Id;
            if (id.Contains("inventory", StringComparison.OrdinalIgnoreCase) || id.Contains("grid", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("chat", StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var part in node.GetChildren())
                WalkExternal(part, depth - 1);
        }

        var roots = new List<IUiControl>(3);
        if (panel.Parent is { NativeHandle: not 0 } parent) roots.Add(parent);
        if (hud.NativeHandle != 0 && roots.All(x => x.NativeHandle != hud.NativeHandle)) roots.Add(hud);
        if (hud.Parent is { NativeHandle: not 0 } hudParent && roots.All(x => x.NativeHandle != hudParent.NativeHandle)) roots.Add(hudParent);
        foreach (var root in roots)
            foreach (var sibling in root.GetChildren())
                WalkExternal(sibling, 4);

        return right;
    }

    private Layout? Measure()
    {
        var screens = Game.Screens;
        if (screens.GetPanelControl(GamePanel.Stash) is not { Visible: true, NativeHandle: not 0 } panel ||
            screens.GetPanelControl(GamePanel.Hud) is not { Visible: true, NativeHandle: not 0 } hud) return null;
        var viewport = Game.Camera.GetState();
        if (viewport.ViewportWidth < 320 || viewport.ViewportHeight < 200) return null;
        float scale = viewport.ViewportHeight / 1600f;
        var stash = panel.Rect;
        if (!(scale > 0 && stash.Width > 0 && stash.Height > 0 &&
            stash.X >= -1 && stash.Y >= -1)) return null;
        float left = ExteriorEdge(panel, hud, stash), right = viewport.ViewportWidth / scale;
        if (screens.IsPanelOpen(GamePanel.Inventory))
        {
            if (screens.GetPanelControl(GamePanel.Inventory) is not { Visible: true, Rect: var inventory } ||
                inventory.Width <= 0 || inventory.Height <= 0) return null;
            right = Math.Min(right, inventory.X);
        }
        if (!(right > left)) return null;
        return new(hud.NativeHandle, panel.NativeHandle, scale, left, right, stash.Y,
            Math.Clamp(MathF.Round(40 + viewport.ViewportHeight / 180), 44, 48));
    }

    private void Frame(float elapsed)
    {
        if (!loaded) return;
        if (settings is null || Selected() is not { } active)
        {
            if (tab is not null) ResetUi();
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
        if (failed.Contains(StashQolProtocol.RailUiPath)) return;
        try
        {
            var next = Measure();
            if (next != measured)
            {
                if (measured is Layout old && next is Layout live && (old.Hud != live.Hud || old.Stash != live.Stash))
                    ResetUi();
                Invalidate();
                measured = next;
                return; // Wait for a second matching read before enabling any input.
            }
            if (next is not Layout layout || !layout.Fits) return;
            if (dialog is { IsOpen: true } window)
            {
                if (!layout.FitsDialog) { CloseDialog(); Warn("Collapse the tab list to make room."); }
                else if (placed != layout || !At(window.Rect, MathF.Round(layout.DialogX), 420))
                {
                    PositionDialog(window, layout);
                    placed = layout;
                }
                return;
            }
            if (rail is not { IsOpen: true }) CreateRail(layout);
            if (rail is null) return;
            if (placed != layout || !At(rail.Rect, MathF.Round((layout.X - 6) / layout.Scale), MathF.Round((layout.Y - 3) / layout.Scale)) ||
                !At(rail.Require<IButton>("Deposit").Rect, MathF.Round(layout.X / layout.Scale), MathF.Round(layout.Y / layout.Scale)) ||
                !At(rail.Require<IButton>("Vendor").Rect, MathF.Round(layout.X / layout.Scale), MathF.Round(layout.Row(5) / layout.Scale)))
            {
                PlaceRail(rail, active, layout);
                placed = layout;
            }
        }
        catch (Exception ex) { FailUi(dialog?.SourcePath ?? StashQolProtocol.RailUiPath, ex); }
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

    private static readonly (string Id, int Row, string Title, string Detail)[] Actions =
    [
        ("Deposit", 0, "Deposit All · Uses affinities first", "Move eligible inventory stacks. This tab takes the remainder."),
        ("Sort", 1, "Sort inventory", "Pack the main inventory. Use /stashqol sort expanded for both bags."),
        ("Regex", 2, "Regex Roller", "Choose an item and set a pattern and spending limit."),
        ("Pob", 3, "Import Path of Building", "Review a passive plan for this character and manage level-up allocation."),
        ("UpgradeMaps", 4, "Upgrade maps · 3 to 1", "Combine ordinary map keys up to tier 16. Special keys stay put."),
        ("UpgradeOils", 4, "Upgrade oils · 3 to 1", "Combine oil stacks up to Golden Oil. Crafting slots stay untouched."),
        ("Vendor", 5, "Vendor All", "Sell eligible items in this tab. This cannot be undone.")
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

    private void CreateRail(Layout layout)
    {
        var root = Mount(layout, StashQolProtocol.RailUiPath, "stashqol_rail");
        rail = root;
        root.Closed += () => { if (root == rail) CloseRail(); };
        foreach (var (id, _, title, detail) in Actions)
        {
            var button = root.Require<IButton>(id);
            button.Clicked += () => { if (rail == root && root.IsOpen && root.Visible) Activate(id); };
            tips.Add(Game.Tooltips.AttachTooltip(button, () => Tooltip(id, title, detail)));
        }
    }

    private void PlaceRail(IUiWindow root, StashIdentity selected, Layout l)
    {
        void Pixel(IUiControl c, float x, float y, float w, float h) =>
            Place(c, MathF.Round(x / l.Scale), MathF.Round(y / l.Scale), MathF.Round(w / l.Scale), MathF.Round(h / l.Scale));
        float b = l.Face, height = l.Row(5) - l.Y + b + 6;
        Pixel(root, l.X - 6, l.Y - 3, b + 9, height);
        Pixel(root.Require<IUiControl>("join"), l.X - 6, l.Y + b / 4, 8, b / 2);
        Pixel(root.Require<IUiControl>("back"), l.X - 3, l.Y - 3, b + 6, height);
        foreach (var (id, row, _, _) in Actions)
        {
            var button = root.Require<IButton>(id);
            bool show = id switch
            {
                "UpgradeMaps" => selected.Type == (int)StashTabType.Map,
                "UpgradeOils" => selected.Type == (int)StashTabType.Blight,
                _ => true
            };
            button.Enabled = show && (id != "Vendor" || Sellable(selected));
            if (show) Pixel(button, l.X, l.Row(row), b, b);
            else button.Visible = false;
        }
        Pixel(root.Require<IUiControl>("disabled"), l.X, l.Row(5), b, b);
        Pixel(root.Require<IUiControl>("armed"), l.X - 1, l.Row(5) - 1, b + 2, b + 2);
        Pixel(root.Require<IUiControl>("confirm"), l.X, l.Row(5), b, b);
        root.Require<IUiControl>("disabled").Visible = !Sellable(selected);
        ShowSaleState();
    }

    private void CloseRail()
    {
        var old = rail;
        rail = null;
        foreach (var tip in tips) tip.Dispose();
        tips.Clear();
        if (old is { IsOpen: true }) old.Close();
    }

    private void ShowSaleState()
    {
        if (rail is not { IsOpen: true }) return;
        rail.Require<IUiControl>("armed").Visible = rail.Require<IUiControl>("confirm").Visible = saleToken is not null;
    }

    private void CancelSale()
    {
        saleRequest = null;
        salePreview = saleToken = null;
        ShowSaleState();
    }

    private void Activate(string id)
    {
        if (!loaded || settings is null || dialog is not null || tab is null || Selected() != tab ||
            placed is not Layout layout || Measure() != layout) return;
        if (id != "Vendor") CancelSale();
        switch (id)
        {
            case "Deposit": context.Net.Send(new DepositAllRequest(tab)); break;
            case "Sort": context.Net.Send(new InventorySortRequest(false)); break;
            case "Regex": OpenDialog(layout, regex: true); break;
            case "Pob": OpenDialog(layout, regex: false); break;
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
