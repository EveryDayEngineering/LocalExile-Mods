using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using static LocalExile.Mods.LootTools.LootToolsProtocol;

namespace LocalExile.Mods.LootTools.Client;

public sealed partial class LootToolsClientMod
{
    ISlotAttachment? _slot;
    IButton[] _icons = [];
    readonly List<IDisposable> _tips = [];
    long _nextLayout;
    long _flyoutUntil;
    float _viewportHeight;
    bool _railFailed;

    void ReleaseRail()
    {
        UnmountRail();
        if (_slot is not { } slot) return;
        _slot = null;
        slot.Unmounted -= UnmountRail;
        slot.Dispose();
    }

    void UnmountRail()
    {
        foreach (var tip in _tips) tip.Dispose();
        _tips.Clear();
        _icons = [];
        _flyoutUntil = _nextLayout = 0;
    }

    void UpdateRail(IGameServices game, IUiControl hud, long now)
    {
        if (_railFailed || now < _nextLayout) return;
        _nextLayout = now + 160;
        var camera = game.Camera.GetState();
        if (camera.ViewportWidth < 320 || camera.ViewportHeight < 200) return;
        float scale = 1600f / camera.ViewportHeight;
        float side = MathF.Round(Math.Clamp(MathF.Round(40 + camera.ViewportHeight / 180), 44, 48) * scale);
        float gap = MathF.Round(6 * scale), inset = MathF.Round(12 * scale);
        float pitch = side + gap, height = 5 * pitch - gap;

        try
        {
            // Slot dimensions are fixed at registration. Re-register only for a resolution change.
            if (_slot is null || camera.ViewportHeight != _viewportHeight)
            {
                ReleaseRail();
                _viewportHeight = camera.ViewportHeight;
                // Keep the rail ahead of LECE's transient toast slot (order -100) so a toast
                // cannot push a button into a new column between mouse-down and mouse-up.
                _slot = game.Screens.RegisterSlot(ScreenSlot.HudTopRight, RailId, RailUiPath,
                    new SlotAttachmentOptions(Order: -110, Width: side, Height: height, Spacing: gap + Math.Max(0, inset - 16)));
                _slot.Unmounted += UnmountRail;
            }
            if (_slot.Control is not { NativeHandle: not 0 } rail) return;
            if (_icons.Length == 0)
            {
                _icons = [.. _tools.Select(t => Live<IButton>(rail, "rail_" + t.Icon.ToLowerInvariant()))];
                for (int i = 0; i < _tools.Length; ++i)
                {
                    var tool = _tools[i];
                    _icons[i].Clicked += tool.Run;
                    _tips.Add(game.Tooltips.AttachTooltip(_icons[i], () => Tooltip(tool)));
                }
            }

            var map = game.Screens.GetPanelControl(GamePanel.Minimap);
            var quests = hud.Find("quest_tracker");
            var slot = _slot.ComputedRect;
            float width = camera.ViewportWidth * scale;
            float right = width - inset;
            float top = slot.Y <= 16 ? inset : slot.Y;
            bool collapsed = game.Screens.IsPanelOpen(GamePanel.Inventory) || game.Screens.IsPanelOpen(GamePanel.RightSide);
            if (map is { Visible: true, Rect: { X: > 0, Width: > 0 } mapRect } && mapRect.X < width)
                right = mapRect.X - inset;
            else
                right = Math.Min(right, width - 2560 + slot.X + slot.Width);

            if (collapsed && game.Screens.GetPanelControl(GamePanel.RightSide) is { Rect.X: > 0 } panel)
                right = Math.Min(right, panel.Rect.X - inset);
            float minRight = inset + side, maxRight = width - inset;
            if (maxRight <= minRight) return;
            right = Math.Clamp(right, minRight, maxRight);
            if (quests is { Visible: true, Rect: { Width: > 0, Height: > 0 } q }
                && q.X < right && q.X + q.Width > right - side && q.Y < top + height && q.Y + q.Height > top)
                collapsed = true;

            // Keep the gear clickable when a side panel pushes the map inward. Hover reveals the other actions.
            if (collapsed && game.Hover.HoveredControl is { } hover && _icons.Any(i => i.NativeHandle == hover.NativeHandle))
                _flyoutUntil = now + 650;
            bool flyout = collapsed && now < _flyoutUntil && right >= height + inset;
            float railWidth = flyout ? height : side;
            var target = new UiRect(MathF.Round(right - railWidth), MathF.Round(top), MathF.Round(railWidth), MathF.Round(collapsed ? side : height));
            if (!Place(rail, target))
            {
                rail.Visible = false;
                return;
            }
            var rect = rail.Rect;
            for (int i = 0; i < _icons.Length; ++i)
            {
                IButton icon = _icons[i];
                if (collapsed && !flyout && i != 4)
                {
                    if (icon.Visible) icon.Visible = false;
                    continue;
                }
                float x = MathF.Round(rect.X + (flyout ? pitch * i : 0));
                float y = MathF.Round(rect.Y + (collapsed ? 0 : pitch * i));
                if (!Place(icon, new(x, y, side, side))) icon.Visible = false;
            }
        }
        catch (Exception ex)
        {
            _railFailed = true;
            _context?.Logger.Warn($"Loot Tools toolbar unavailable: {ex.Message}");
            ReleaseRail();
        }
    }

    static bool Place(IUiControl control, UiRect target)
    {
        if (!control.Visible) control.Visible = true;
        UiRect rect = control.Rect;
        if (Math.Abs(rect.Width - target.Width) >= 1f || Math.Abs(rect.Height - target.Height) >= 1f)
        {
            control.SetSize(target.Width, target.Height);
            control.UpdateLayout();
            rect = control.Rect;
        }
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        return (Math.Abs(rect.X - target.X) <= 1f && Math.Abs(rect.Y - target.Y) <= 1f)
            || control.MoveTo(target.X, target.Y);
    }
}
