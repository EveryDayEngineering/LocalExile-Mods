using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using static LocalExile.Mods.LootTools.LootToolsProtocol;

namespace LocalExile.Mods.LootTools.Client;

public sealed partial class LootToolsClientMod
{
    readonly List<ISlotAttachment> _railButtons = [];
    bool _railFailed;

    void EnsureRail(IGameServices game)
    {
        if (_railFailed || _railButtons.Count > 0) return;
        try
        {
            for (int i = 0; i < _tools.Length; i++)
            {
                Tool tool = _tools[i];
                string art = "Art/2DArt/UIImages/InGame/LootTools" + tool.Icon;
                _railButtons.Add(game.Screens.RegisterSlotIconButton(
                    ScreenSlot.HudIconBar,
                    id: $"{ModId}.{tool.Icon.ToLowerInvariant()}",
                    normalSprite: art + "Normal",
                    onClick: tool.Run,
                    hoverSprite: art + "Hover",
                    pressedSprite: art + "Down",
                    options: new SlotAttachmentOptions(Order: (i + 1) * 10),
                    tooltip: () => Tooltip(tool)));
            }
        }
        catch (Exception ex)
        {
            _railFailed = true;
            _context?.Logger.Warn($"Loot Tools toolbar unavailable: {ex.Message}");
            ReleaseRail();
        }
    }

    void ReleaseRail()
    {
        foreach (var button in _railButtons) button.Dispose();
        _railButtons.Clear();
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
