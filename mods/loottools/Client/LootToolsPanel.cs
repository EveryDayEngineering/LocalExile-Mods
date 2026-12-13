using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using static LocalExile.Mods.LootTools.LootToolsProtocol;

namespace LocalExile.Mods.LootTools.Client;

public sealed partial class LootToolsClientMod
{
    IUiWindow? _panel;
    bool _panelFailed;
    bool _syncing;
    bool _applying;
    long _applyDeadline;
    long _lastToggle;
    readonly List<IDisposable> _panelTips = [];
    readonly List<ButtonArt> _art = [];

    sealed class ButtonArt(IButton button, IUiControl[] caps)
    {
        int _state;

        public void Update(nint hover, bool pressed)
        {
            int next = hover == button.NativeHandle && button.Enabled ? (pressed ? 2 : 1) : 0;
            if (_state == next) return;
            caps[_state].Visible = false;
            caps[next].Visible = true;
            _state = next;
        }
    }

    static T Live<T>(IUiControl parent, string id) where T : class, IUiControl
    {
        var control = parent.Require<T>(id);
        if (control.NativeHandle == 0) throw new InvalidOperationException($"Missing native control '{id}'.");
        return control;
    }

    void TogglePanel()
    {
        if (_context is not { } ctx || !Ready) return;
        long now = Environment.TickCount64;
        if (now - _lastToggle < 180) return;
        _lastToggle = now;
        if (_panel is { IsOpen: true })
        {
            ClosePanel();
            return;
        }
        if (_panelFailed || ctx.Game.Screens.GetPanelControl(GamePanel.Hud) is not { } hud) return;
        IUiWindow? window = null;
        try
        {
            // The window is owned by the live HUD. Never mount a fallback or retry a partial native tree.
            window = ctx.Game.Ui.CreateWindowInto(hud, PanelUiPath);
            if (!window.IsOpen || window.NativeHandle == 0)
                throw new InvalidOperationException("The native window did not open.");
            window.SetSize(960, 880);
            window.UpdateLayout();
            if (window.Rect is not { Width: > 0, Height: > 0 })
                throw new InvalidOperationException("The native window has no bounds.");

            CentrePanel(ctx.Game, window);
            foreach (string id in new[] { "status_label", "limits_label", "area_status_label", "filter_name_label",
                "visible_items_label", "auto_merge_hint", "scope_merge_filter_hint" })
                Live<ILabel>(window, id);
            foreach (string id in new[] { "magnet", "pickup", "merge" })
            {
                Live<ILabel>(window, id + "_range");
                var input = Live<ITextBox>(window, id + "_radius_textbox");
                input.MaxLength = 2;
                input.TextChanged += _ => DraftChanged();
            }
            Live<ICheckBox>(window, "auto_merge_checkbox").CheckedChanged += _ => DraftChanged();
            Live<ICheckBox>(window, "scope_merge_filter_checkbox").CheckedChanged += _ => DraftChanged();
            Live<IButton>(window, "close_button").Clicked += ClosePanel;
            BindAction("magnet_now_button", 0);
            BindAction("pickup_now_button", 1);
            BindAction("merge_now_button", 2);
            BindAction("reload_filter_button", 3);
            BindButton("apply_settings_button", Apply);
            BindButton("cancel_button", ClosePanel);

            _panel = window;
            window.Closed += DetachPanel;
            SyncPanel();
            _nextRefresh = 0;

            void BindAction(string id, int index)
            {
                var tool = _tools[index];
                var button = BindButton(id, tool.Run);
                _panelTips.Add(ctx.Game.Tooltips.AttachTooltip(button, () => Tooltip(tool)));
            }

            IButton BindButton(string id, Action click)
            {
                var button = Live<IButton>(window, id);
                Live<ILabel>(window, id + "_caption");
                _art.Add(new(button, [Live<IUiControl>(window, id + "_normal"),
                    Live<IUiControl>(window, id + "_hover"), Live<IUiControl>(window, id + "_pressed")]));
                button.Clicked += click;
                return button;
            }
        }
        catch (Exception ex)
        {
            _panelFailed = true;
            ctx.Logger.Warn($"Loot Tools panel unavailable until reload: {ex.Message}");
            DetachPanel();
            if (window is { IsOpen: true }) window.Close();
            Show("Loot Tools", "Panel unavailable. Use /loottools help.", ToastSeverity.Warning);
        }
    }

    static void CentrePanel(IGameServices game, IUiWindow panel)
    {
        var view = game.Camera.GetState();
        if (view.ViewportHeight > 0 && view.ViewportWidth > 0)
            Place(panel, new(800f * view.ViewportWidth / view.ViewportHeight - 480, 360, 960, 880));
    }

    void ClosePanel()
    {
        var window = _panel;
        DetachPanel();
        if (window is { IsOpen: true } && _context?.Game.Screens.GetPanelControl(GamePanel.Hud)?.NativeHandle == _hudHandle)
            window.Close();
    }

    void DetachPanel()
    {
        if (_panel is { } panel) panel.Closed -= DetachPanel;
        _panel = null;
        foreach (var tip in _panelTips) tip.Dispose();
        _panelTips.Clear();
        _art.Clear();
        _applying = false;
    }

    void UpdateButtonArt(IGameServices game)
    {
        var hover = game.Hover.HoveredControl?.NativeHandle ?? 0;
        bool pressed = game.Input.IsMouseButtonDown(MouseButton.Left);
        foreach (var button in _art) button.Update(hover, pressed);
        if (_applying && Environment.TickCount64 >= _applyDeadline)
        {
            _applying = false;
            DraftChanged();
            Status("Server did not confirm changes. Try again.");
        }
    }

    void SyncPanel()
    {
        if (_panel is not { IsOpen: true } panel) return;
        var s = _state;
        _syncing = true;
        try
        {
            Field("magnet", s?.Preferences.MagnetRadius, s?.MaxMagnetRadius);
            Field("pickup", s?.Preferences.PickupRadius, s?.MaxPickupRadius);
            Field("merge", s?.Preferences.MergeRadius, s?.MaxMergeRadius);
            var auto = panel.Require<ICheckBox>("auto_merge_checkbox");
            var filter = panel.Require<ICheckBox>("scope_merge_filter_checkbox");
            auto.IsChecked = s?.Preferences.AutoMergeEnabled == true;
            filter.IsChecked = s?.Preferences.ScopeMergeToFilter == true;
            auto.IsEnabled = s is not null;
            filter.IsEnabled = s is { RequireFilter: false };
            panel.Require<ILabel>("auto_merge_hint").Text = s is null ? "" : $"Every {s.AutoMergeIntervalSeconds:0.##} s";
            panel.Require<ILabel>("scope_merge_filter_hint").Text = s?.RequireFilter == true ? "Server required" : "Manual and auto";
            panel.Require<ILabel>("limits_label").Text = s is null ? "Waiting for settings" : $"Up to {s.MaxBatchSize} items per action";
            SetApplyEnabled(false);
            Status(s is null ? "Waiting for server" : _applying ? "Settings applied." : "Ready");
            _applying = false;
        }
        finally { _syncing = false; }

        void Field(string id, int? value, int? maximum)
        {
            var input = panel.Require<ITextBox>(id + "_radius_textbox");
            input.Text = value?.ToString(CultureInfo.InvariantCulture) ?? "";
            input.IsEnabled = value.HasValue;
            panel.Require<ILabel>(id + "_range").Text = maximum.HasValue ? $"{MinRadiusCells}–{maximum} cells" : "";
        }
    }

    LootToolsPreferences? Draft()
    {
        if (_panel is not { IsOpen: true } panel || _state is not { } s) return null;
        if (!Read("magnet", s.MaxMagnetRadius, out int magnet) || !Read("pickup", s.MaxPickupRadius, out int pickup)
            || !Read("merge", s.MaxMergeRadius, out int merge)) return null;
        return new(magnet, pickup, merge, panel.Require<ICheckBox>("auto_merge_checkbox").IsChecked,
            s.RequireFilter || panel.Require<ICheckBox>("scope_merge_filter_checkbox").IsChecked);

        bool Read(string id, int max, out int value) =>
            int.TryParse(panel.Require<ITextBox>(id + "_radius_textbox").Text, NumberStyles.None,
                CultureInfo.InvariantCulture, out value) && value >= MinRadiusCells && value <= max;
    }

    void DraftChanged()
    {
        if (_syncing || _applying || _panel is null || _state is null) return;
        var draft = Draft();
        bool changed = draft is not null && draft != _state.Preferences;
        SetApplyEnabled(changed);
        Status(draft is null ? "Enter a radius within each range." : changed ? "Apply to save changes." : "Ready");
    }

    void SetApplyEnabled(bool enabled)
    {
        _panel!.Require<IButton>("apply_settings_button").Enabled = enabled;
        _panel.Require<ILabel>("apply_settings_button_caption").SetForegroundColorRgba(enabled ? 0xE8DFD0FF : 0x948B7DFF);
    }

    void Apply()
    {
        if (!Ready || _syncing || _applying || Draft() is not { } draft || draft == _state?.Preferences) return;
        _applying = true;
        _applyDeadline = Environment.TickCount64 + 5000;
        SetApplyEnabled(false);
        Status("Saving settings…");
        _context!.Net.Send(draft);
    }

    void RefreshHeader(IGameServices game)
    {
        if (_panel is not { IsOpen: true } panel) return;
        CentrePanel(game, panel);
        var area = game.Lifecycle.CurrentArea;
        string areaName = area?.AreaName is { Length: > 0 } name ? name :
            _state?.AreaName ?? _enteredArea ?? game.Lifecycle.CurrentAreaId ?? (game.Lifecycle.IsConnected ? "Entering area" : "Unavailable");
        string filter = _filterProblem ?? (_reloadRequested ? "Reloading" : FormatFilter(game.ItemFilter.GetState()));
        string? visible = BlockReason(game, needsFilter: true);
        if (visible is null && _state is { } state)
        {
            int radius = state.Preferences.MagnetRadius;
            visible = VisibleIds(game, radius) is { } ids
                ? $"{ids.Length} visible within {radius} cells" : "Waiting for your character";
        }
        panel.Require<ILabel>("filter_name_label").Text = "Filter · " + Fit(filter, 27);
        panel.Require<ILabel>("area_status_label").Text = "Area · " + Fit(areaName, 29);
        panel.Require<ILabel>("visible_items_label").Text = Fit(visible ?? "Waiting for loot", 37);
    }

    static string Fit(string text, int limit) => text.Length > limit ? text[..(limit - 1)] + "…" : text;

    void Status(string message)
    {
        if (_panel is { IsOpen: true } panel) panel.Require<ILabel>("status_label").Text = Fit(message, 54);
    }

    TooltipContent Tooltip(Tool tool)
    {
        string? reason = null;
        if (_context is { } ctx)
        {
            if (tool.Binding == TogglePanelKeybindId && _panelFailed) reason = "Use /loottools help.";
            else if (tool.Binding == FilterReloadKeybindId) reason = _reloadRequested ? "Reloading…" : null;
            else if (tool.Binding != TogglePanelKeybindId)
                reason = BlockReason(ctx.Game, tool.Binding != LootMergeKeybindId || _state?.Preferences.ScopeMergeToFilter == true);
        }
        return TooltipContent.FromLines(Caption(tool), reason is null ? [] : [new(reason)]);
    }
}
