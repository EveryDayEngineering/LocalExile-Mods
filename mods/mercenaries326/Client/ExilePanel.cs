using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Mods.Mercenaries326;

namespace Mercenaries326.Client;

internal sealed class ExilePanel : IDisposable
{
    const string Path = "Metadata/UI/Mods/Mercenaries326/";
    const float Width = 186, Height = 58;
    const float DialogWidth = 880, DialogHeight = 496;
    readonly IClientContext _context;
    readonly Action<ExileStateSync, byte?> _send;
    readonly IDisposable _escape;
    ISlotAttachment? _slot;
    IButton? _button;
    IDisposable? _tooltip;
    IUiControl[] _faces = [];
    IUiWindow? _dialog;
    ExileStateSync? _snapshot;
    UiRect _lastPanel;
    int _face, _unresolved;
    bool _failed, _pending;

    public ExilePanel(IClientContext context, Action<ExileStateSync, byte?> send)
    {
        _context = context;
        _send = send;
        _escape = context.Game.Input.OnKey(key =>
        {
            if (key.VirtualKey != 0x1B || !key.IsDown || _dialog is null) return;
            key.Handled = true;
            CloseDialog();
        });
    }

    public void Update(ExileStateSync state)
    {
        if (_failed) return;
        if (!state.Enabled || state.Offer is null)
        {
            Hide();
            return;
        }
        if (_snapshot?.Offer != state.Offer || !_snapshot.Exiled.SequenceEqual(state.Exiled)) CloseDialog();
        _snapshot = state;
        _pending = false;
        try
        {
            if (_slot is null)
            {
                _slot = _context.Game.Screens.RegisterSlot(ScreenSlot.MercenaryEncounterActions, "mercenaries326.exile",
                    Path + "Exile.ui", new SlotAttachmentOptions(Width: Width, Height: Height, Spacing: 12));
                _slot.Mounted += Mount;
                _slot.Unmounted += Detach;
                if (_slot.Control is { } mounted) Mount(mounted);
            }
            if (_button is not null) _button.Enabled = state.Offer.Refusal is null;
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    void Mount(IUiControl root)
    {
        try
        {
            if (root is not IUiWindow { IsOpen: true } || root.NativeHandle == 0)
                throw new InvalidOperationException("Missing native action frame.");
            _button = root.Require<IButton>("exile");
            if (_button.NativeHandle == 0) throw new InvalidOperationException("Missing native Exile button.");
            _button.SetSize(Width, Height);
            _faces = [root.Require<IUiControl>("faceNormal"), root.Require<IUiControl>("faceHover"), root.Require<IUiControl>("faceDown")];
            _button.Clicked += OpenDialog;
            _tooltip = _context.Game.Tooltips.AttachTooltip(_button, Tooltip);
            _button.Enabled = _snapshot?.Offer is { Refusal: null };
            Tick();
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    public void Tick()
    {
        if (_button is null || _slot?.Control is not { } root || _snapshot?.Offer is null) return;
        var game = _context.Game;
        if (!game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter))
        {
            Hide();
            return;
        }

        // The 3.29 row has only ~129 units between Rematch and Hire, and its buttons overhang the
        // main panel's bottom edge by ~20 VU. Measure visible children so EXILE clears the whole
        // stock row cleanly with visible separation.
        var panelControl = game.Screens.GetPanelControl(GamePanel.MercenaryEncounter);
        UiRect panel = panelControl?.Rect ?? default;
        float footerBottom = panel.Y + panel.Height;
        if (panelControl is not null && panel.Width > 0 && panel.Height > 0)
        {
            foreach (var child in panelControl.GetChildren())
            {
                if (!child.Visible || child.NativeHandle == 0 || child.NativeHandle == root.NativeHandle) continue;
                var cr = child.Rect;
                if (cr.Height > 0 && cr.Width > 0 && cr.X >= panel.X - 40 && cr.X + cr.Width <= panel.X + panel.Width + 40
                    && cr.Y + cr.Height <= panel.Y + panel.Height + 120)
                    footerBottom = Math.Max(footerBottom, cr.Y + cr.Height);
            }
        }
        float x = MathF.Round(panel.X + (panel.Width - Width) / 2f);
        float y = MathF.Round(Math.Max(footerBottom + 14f, panel.Y + panel.Height + 30f));
        if (y + Height > 1588)
        {
            x = MathF.Round(panel.X + panel.Width + 12f);
            y = MathF.Round(panel.Y + panel.Height - Height - 12f);
        }
        var position = root.Rect;
        if (panel != _lastPanel || _lastPanel == default || Math.Abs(position.X - x) > 1 || Math.Abs(position.Y - y) > 1)
        {
            root.Visible = true;
            if (panel.Width < Width || panel.Height < Height || !root.MoveTo(x, y)
                || _button.Rect is not { Width: > 0, Height: > 0 })
            {
                root.Visible = false;
                if (++_unresolved >= 3) Fail("Could not measure the encounter footer.");
                return;
            }
            _lastPanel = panel;
            _unresolved = 0;
            if (_dialog is { IsOpen: true } dialog && !CenterDialog(dialog)) CloseDialog();
        }

        var hovered = game.Hover.HoveredControl;
        int face = hovered?.NativeHandle == _button.NativeHandle && _button.Enabled
            ? game.Input.IsMouseButtonDown(MouseButton.Left) ? 2 : 1
            : 0;
        if (face == _face) return;
        _faces[_face].Visible = false;
        _faces[face].Visible = true;
        _face = face;
    }

    TooltipContent? Tooltip()
    {
        if (_snapshot is not { Offer: { } offer } state || _dialog is not null) return null;
        string attr = ExileRules.Name(offer.AttributeMask);
        var lines = new List<TooltipLine>
        {
            new(offer.IsWarrantCall ? $"{offer.DisplayName} (Warrant)" : offer.DisplayName),
            new($"Wager {offer.WagerCost:N0} gold", "rgb(255, 213, 115)"),
            new($"Win to exclude {attr} for {ExileRules.Duration} natural encounters."),
            new("No hire, temporary recruit, item or Warrant."),
            new("Warrant calls bypass exclusions and do not count."),
            new($"Active exiles ({state.Exiled.Length}/{ExileRules.Limit})", "rgb(227, 194, 146)")
        };
        foreach (var entry in state.Exiled) lines.Add(new(entry.ToString()));
        if (offer.Refusal is { } reason) lines.Add(new(reason, "rgb(242, 121, 103)"));
        else if (ExileRules.NeedsReplacement(state.Exiled, offer.AttributeMask))
            lines.Add(new("Choose an exile to replace before starting the duel."));
        else if (state.Exiled.Any(e => e.AttributeMask == offer.AttributeMask))
            lines.Add(new("Victory refreshes the existing exile."));
        return TooltipContent.FromLines($"Exile {attr}", lines, titleColor: "rgb(227, 194, 146)");
    }

    void OpenDialog()
    {
        if (_pending || _dialog is not null || _snapshot is not { Offer: { Refusal: null } offer } state) return;
        var game = _context.Game;
        if (!game.Screens.IsPanelOpen(GamePanel.MercenaryEncounter)) return;
        try
        {
            var hud = game.Screens.GetPanelControl(GamePanel.Hud) ?? throw new InvalidOperationException("HUD unavailable.");
            var dialog = _dialog = game.Ui.CreateWindowInto(hud, Path + "ConfirmExile.ui", "mercenaries326.confirm");
            if (!dialog.IsOpen || dialog.NativeHandle == 0) throw new InvalidOperationException("Missing confirmation frame.");
            dialog.Closed += () => { if (_dialog == dialog) _dialog = null; };
            var confirm = dialog.Require<IButton>("confirm");
            var cancel = dialog.Require<IButton>("cancel");
            var slots = Enumerable.Range(0, ExileRules.Limit).Select(i => dialog.Require<IButton>($"slot{i}")).ToArray();
            bool full = ExileRules.NeedsReplacement(state.Exiled, offer.AttributeMask);
            bool refresh = state.Exiled.Any(e => e.AttributeMask == offer.AttributeMask);
            byte? replace = null;
            dialog.Require<ILabel>("name").Text = offer.DisplayName;
            dialog.Require<ILabel>("wager").Text = $"Wager {offer.WagerCost:N0} gold. Defeat forfeits the wager.";
            dialog.Require<ILabel>("consequence").Text =
                $"Win to {(refresh ? "renew" : "exile")} {ExileRules.Name(offer.AttributeMask)} for {ExileRules.Duration} natural encounters.";
            var prompt = dialog.Require<ILabel>("prompt");
            prompt.Text = full ? "Choose an exile to replace on victory" : $"Active exiles ({state.Exiled.Length}/{ExileRules.Limit})";
            confirm.Enabled = !full;
            confirm.SetSize(252, 58);
            cancel.SetSize(252, 58);
            cancel.Clicked += CloseDialog;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                slot.SetSize(254, 56);
                slot.Enabled = full;
                slot.Text = i < state.Exiled.Length
                    ? $"{ExileRules.Name(state.Exiled[i].AttributeMask)} ({state.Exiled[i].RemainingEncounters})" : "Empty";
                if (!full) continue;
                var entry = state.Exiled[i];
                slot.Clicked += () =>
                {
                    replace = entry.AttributeMask;
                    prompt.Text = $"Victory replaces {ExileRules.Name(entry.AttributeMask)}";
                    foreach (var choice in slots) choice.Enabled = choice != slot;
                    confirm.Enabled = true;
                };
            }
            confirm.Clicked += () =>
            {
                if (_dialog != dialog || _pending || _snapshot is not { } latest || (full && !replace.HasValue)) return;
                CloseDialog();
                _pending = true;
                if (_button is not null) _button.Enabled = false;
                _send(latest, replace);
            };
            dialog.SetSize(DialogWidth, DialogHeight);
            if (!CenterDialog(dialog))
                throw new InvalidOperationException("Could not center the confirmation.");
            if (dialog.Rect is not { Width: > 0, Height: > 0 } || confirm.NativeHandle == 0 || cancel.NativeHandle == 0
                || slots.Any(s => s.NativeHandle == 0)) throw new InvalidOperationException("Incomplete confirmation layout.");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    bool CenterDialog(IUiWindow dialog) => dialog.MoveTo(
        MathF.Round(_lastPanel.X + (_lastPanel.Width - DialogWidth) / 2f),
        MathF.Round(_lastPanel.Y + (_lastPanel.Height - DialogHeight) / 2f));

    void CloseDialog()
    {
        var dialog = _dialog;
        _dialog = null;
        if (dialog is { IsOpen: true }) dialog.Dispose();
    }

    void Detach()
    {
        CloseDialog();
        _tooltip?.Dispose();
        _tooltip = null;
        if (_button is not null) _button.Clicked -= OpenDialog;
        _button = null;
        _faces = [];
        _face = _unresolved = 0;
        _lastPanel = default;
    }

    public void Hide()
    {
        _snapshot = null;
        _pending = false;
        Detach();
        if (_slot is null) return;
        _slot.Mounted -= Mount;
        _slot.Unmounted -= Detach;
        _slot.Dispose();
        _slot = null;
    }

    void Fail(string reason)
    {
        _failed = true;
        _context.Logger.Warn($"Exile controls unavailable. Use /merc326 exile. {reason}");
        Hide();
    }

    public void Dispose()
    {
        Hide();
        _escape.Dispose();
    }
}
