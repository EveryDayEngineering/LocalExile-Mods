using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using static LocalExile.Mods.LootTools.LootToolsProtocol;

namespace LocalExile.Mods.LootTools.Client;

public sealed partial class LootToolsClientMod
{
    const GamePanel BlockingPanels = GamePanel.LeftSide | GamePanel.Stash | GamePanel.GuildStash | GamePanel.TradeStash
        | GamePanel.Vendor | GamePanel.VendorBuy | GamePanel.VendorSell | GamePanel.PlayerTrade | GamePanel.CharacterSheet
        | GamePanel.NpcDialogue | GamePanel.PassiveTree | GamePanel.AtlasPassiveTree | GamePanel.MapDevice
        | GamePanel.CraftingBench | GamePanel.DeathScreen | GamePanel.EscapeMenu | GamePanel.CurrencyExchange
        | GamePanel.TradeMarket | GamePanel.DynamicCraftingBench | GamePanel.MercenaryEncounter;

    ISlotAttachment? _slot;
    IButton[] _icons = [];
    readonly List<IDisposable> _tips = [];
    long _nextLayout;
    long _flyoutUntil;
    float _viewportHeight;
    bool _railFailed;
    bool _idolsOpen;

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
        _idolsOpen = false;
    }

    void UpdateRail(IGameServices game, IUiControl hud, long now)
    {
        if (_railFailed) return;
        var camera = game.Camera.GetState();
        if (camera.ViewportWidth < 320 || camera.ViewportHeight < 200) return;
        float scale = 1600f / camera.ViewportHeight;
        float side = MathF.Round(Math.Clamp(MathF.Round(40 + camera.ViewportHeight / 180f), 44, 48) * scale);
        float gap = MathF.Round(6 * scale), inset = MathF.Round(12 * scale);
        float pitch = side + gap, barWidth = 5 * pitch - gap;

        try
        {
            // Slot dimensions are fixed at registration. Re-register only for a resolution change.
            if (_slot is null || camera.ViewportHeight != _viewportHeight)
            {
                ReleaseRail();
                _viewportHeight = camera.ViewportHeight;
                // Reserve width + tall column ahead of LECE's transient toast slot (order -100)
                // so toasts wrap cleanly left of the horizontal toolbar without displacing it.
                _slot = game.Screens.RegisterSlot(ScreenSlot.HudTopRight, RailId, RailUiPath,
                    new SlotAttachmentOptions(Order: -110, Width: barWidth + inset, Height: 600f, Spacing: gap));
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

            if (now >= _nextLayout)
            {
                _nextLayout = now + 80;
                _idolsOpen = hud.Find("idols_board_panel") is { Visible: true };
            }

            // Hide cleanly whenever a left-side/modal panel (Stash, Vendor, Idols Board, Passive Tree, etc.) is open.
            if ((game.Screens.ActivePanels & BlockingPanels) != 0 || _idolsOpen)
            {
                if (rail.Visible) rail.Visible = false;
                return;
            }

            float width = camera.ViewportWidth * scale;
            bool rightOpen = game.Screens.IsPanelOpen(GamePanel.Inventory) || game.Screens.IsPanelOpen(GamePanel.RightSide);
            float rightEdge = width;
            if (rightOpen)
            {
                if (game.Screens.GetPanelControl(GamePanel.Inventory) is { Visible: true, Rect: { X: > 0, Width: > 0 } invRect })
                    rightEdge = Math.Min(rightEdge, invRect.X);
                if (game.Screens.GetPanelControl(GamePanel.RightSide) is { Visible: true, Rect: { X: > 0, Width: > 0 } rsRect })
                    rightEdge = Math.Min(rightEdge, rsRect.X);
                if (rightEdge >= width)
                    rightEdge = width - 986f;
            }

            // Never use GamePanel.Minimap.Rect.X (it tracks the full gameplay viewport and shifts to Stash.Width).
            // Subtract PoE's verified 420 VU corner minimap width whenever the minimap is active.
            bool minimapVisible = game.Screens.IsPanelOpen(GamePanel.Minimap);
            float right = rightEdge - (minimapVisible ? 420f : 0f) - inset;
            float minRight = inset + side, maxRight = width - inset;
            if (maxRight <= minRight || right < minRight)
            {
                if (rail.Visible) rail.Visible = false;
                return;
            }
            right = Math.Clamp(right, minRight, maxRight);

            // Lay out horizontally at the top beside the minimap (stays well above the combat quest tracker).
            // Collapse to the single Settings gear when Inventory is open or viewport is narrow; hover expands leftward.
            bool collapsed = rightOpen || right < barWidth + inset;
            if (collapsed && game.Hover.HoveredControl is { } hover && _icons.Any(i => i.NativeHandle == hover.NativeHandle))
                _flyoutUntil = now + 650;
            bool flyout = collapsed && now < _flyoutUntil && right >= barWidth + inset;
            bool showAll = !collapsed || flyout;
            float railWidth = showAll ? barWidth : side;
            var target = new UiRect(MathF.Round(right - railWidth), MathF.Round(inset), MathF.Round(railWidth), MathF.Round(side));
            if (!Place(rail, target))
            {
                rail.Visible = false;
                return;
            }
            var rect = rail.Rect;
            for (int i = 0; i < _icons.Length; ++i)
            {
                IButton icon = _icons[i];
                if (!showAll && i != 4)
                {
                    if (icon.Visible) icon.Visible = false;
                    continue;
                }
                float x = MathF.Round(rect.X + (showAll ? pitch * i : 0));
                float y = MathF.Round(rect.Y);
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
