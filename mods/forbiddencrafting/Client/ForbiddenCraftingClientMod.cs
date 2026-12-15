// Derived from Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/Client/SiphonClientMod.cs. Licensed under the Apache License, Version 2.0.
// Modified by Gerden for Forbidden Crafting: one window for all its siphoning orbs; items and icons from
// client-assets. See docs/SIPHON_ORIGIN.md.
using System.Globalization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Extend;

namespace LocalExile.Mods.ForbiddenCrafting.Client;

/// <summary>
/// LECE client half of Forbidden Crafting: the picker window of the Orbs of Siphoning, Implicit and Unique Siphoning. The items, their icons and
/// their table rows come from the mod's client-assets (datpatch and overlays), so this only drives the window.
/// The window and its handling are Siphon Orb 1.1.1's (SiphonClientMod), taken with its 1.1.1 fix: the window is
/// closed on leaving an area and forgotten on a disconnect, and every use loads a fresh one, since the game destroys
/// its native controls on an area change or relog.
/// </summary>
public sealed class ForbiddenCraftingClientMod : IClientMod
{
    IClientContext? _context;
    IUiWindow? _window;
    FcOpenPicker? _active;
    int _selected = -1;
    int _loadCount;
    bool _unloading;
    bool _langChecked;
    bool _isZh;

    string L(string en, string zh) => _isZh ? zh : en;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _unloading = false;
        _context = context;
        context.TrackDisposable(context.Net.On<FcOpenPicker>(p => DispatchOnGameThread(() => HandleOpenPicker(p))));
        context.TrackDisposable(context.Net.On<FcPickerResult>(r => DispatchOnGameThread(() => HandleResult(r))));
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;
        context.Game.Lifecycle.Disconnected += OnDisconnected;
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is not null)
        {
            _context.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            _context.Game.Lifecycle.Disconnected -= OnDisconnected;
        }
        CloseWindow("unload", touchNative: true);
        _context = null;
    }

    void OnAreaLeft(string _) => DispatchOnGameThread(() => CloseWindow("area left", touchNative: true));

    void OnDisconnected(string? _) => DispatchOnGameThread(() => CloseWindow("disconnected", touchNative: false));

    /// <summary>Closes and forgets the window (Siphon Orb 1.1.1's fix): never write to a window the game destroyed.</summary>
    void CloseWindow(string reason, bool touchNative)
    {
        var window = _window;
        _window = null;
        _active = null;
        _selected = -1;
        if (window is null) return;
        window.Closed -= OnWindowClosed;
        if (!touchNative) { Log($"picker window forgotten ({reason})"); return; }
        try
        {
            window.Visible = false;
            if (window.IsOpen) window.Close();
        }
        catch (Exception ex)
        {
            _context?.Logger.Warn($"[forbiddencrafting] closing the picker ({reason}) failed: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Log($"picker window closed ({reason})");
    }

    /// <summary>Loads the picker into the game's active UI root (GetRootControl). Ui.Load mounts under the control the
    /// game last loaded unparented instead, and using a unique item can leave that a piece that never shows. Ui.Load stays
    /// the fallback when there is no active root.</summary>
    IUiWindow LoadPicker(IUiService ui, string id)
    {
        if (ui.GetRootControl() is not { NativeHandle: not 0 } root) return ui.Load(FcProtocol.PickerUiPath, id);
        Log(string.Create(CultureInfo.InvariantCulture, $"picker window into the active UI root 0x{root.NativeHandle:X}"));
        return ui.CreateWindowInto(root, FcProtocol.PickerUiPath, id);
    }

    void DispatchOnGameThread(Action action)
    {
        var context = _context;
        if (_unloading || context is null) return;
        if (context.Scheduler.IsOnGameThread) { action(); return; }
        context.Scheduler.RunOnGameThread(() =>
        {
            if (_unloading || _context is null) return;
            action();
        });
    }

    void HandleOpenPicker(FcOpenPicker picker)
    {
        if (_unloading || _context is null) return;
        EnsureLanguage();
        _active = picker;
        _selected = picker.Options.FirstOrDefault(o => o.Selectable)?.Index ?? -1;
        Log($"picker {picker.SessionToken} ({picker.Mode}, {picker.Options.Count} implicit(s))");

        EnsureWindowLoaded();
        if (_window is not { IsOpen: true })
        {
            Log("the picker window did not open; the chat's /fc pick still works", warn: true);
            return;
        }

        bool replace = IsReplace(picker.Mode);
        bool unique = picker.Mode is FcPickerMode.UniqueSiphon or FcPickerMode.UniqueReplace;
        bool standard = picker.Mode is FcPickerMode.StandardSiphon or FcPickerMode.StandardReplace;
        string what = unique ? "UNIQUE MODIFIER" : standard ? "MODIFIER" : "IMPLICIT";
        string whatZh = unique ? "传奇词缀" : standard ? "词缀" : "固定词缀";
        bool magic = string.Equals(picker.TargetRarity, "Magic", StringComparison.OrdinalIgnoreCase);
        _window.Visible = true;

        string title = (replace, unique, standard) switch
        {
            (false, true, _) => L("Orb of Unique Siphoning", "传奇汲取石"),
            (true, true, _) => L("Charged Orb of Unique Siphoning", "充能传奇汲取石"),
            (false, _, true) => L(SiphonIdentity.EmptyName, "禁忌汲取石"),
            (true, _, true) => L("Charged " + SiphonIdentity.EmptyName, "充能禁忌汲取石"),
            (false, false, false) => L("Orb of Implicit Siphoning", "固定词缀汲取石"),
            (true, false, false) => L("Charged Orb of Implicit Siphoning", "充能固定词缀汲取石"),
        };
        SetLabel("title_label", title);
        SetLabel("steal_mode_header", L(
            $"CLICK {(unique || standard ? "A" : "AN")} {what} ON THE ITEM CARD TO SIPHON",
            $"点击下方物品卡片上的{whatZh}进行汲取"));
        SetLabel("subtitle_label", _isZh ? LocalizedPrompt(picker.Mode, picker.PromptText) : picker.PromptText);
        SetVisible("steal_orb_box", !replace);
        SetVisible("stored_mod_box", replace && picker.StoredText is not null);
        if (replace && picker.StoredText is { } stored)
        {
            SetLabel("stored_mod_title", standard
                ? L("IMBUE, REPLACING A MODIFIER", "灌注：替换一条词缀")
                : L($"THE ITEM IS AT ITS LIMIT — IMPLANT, REPLACING AN {what}", $"物品已达上限 — 植入并替换一条{whatZh}"));
            SetLabel("stored_mod_label", stored);
            SetLabel("stored_mod_hint", L(
                $"Click the {what.ToLowerInvariant()} on the item card below that the stored modifier replaces.",
                $"点击下方物品卡片上要被已存词缀替换的{whatZh}。"));
        }

        SetVisible("item_header_rare", !magic);
        SetVisible("item_header_magic", magic);
        SetVisible("item_sep_rare_pic", !magic);
        SetVisible("item_sep_magic_pic", magic);
        string name = string.IsNullOrWhiteSpace(picker.TargetItemName) ? picker.TargetBaseType : picker.TargetItemName;
        if (magic) SetLabel("item_magic_name_label", name);
        else
        {
            SetLabel("item_rare_name_label", name);
            SetLabel("item_rare_base_label", string.IsNullOrWhiteSpace(picker.TargetBaseType) ? name : picker.TargetBaseType);
        }
        if (_window.Find<IButton>("confirm_button") is { } confirm)
            confirm.Text = L((replace ? "Replace " : "Siphon ") + (unique || standard ? "Modifier" : "Implicit"), (replace ? "替换" : "汲取") + (unique || standard ? "词缀" : "固定词缀"));
        if (_window.Find<IButton>("cancel_button") is { } cancel)
            cancel.Text = L("Cancel", "取消");
        RefreshRows();
    }

    void HandleResult(FcPickerResult result)
    {
        if (_unloading || _context is null) return;
        if (_active?.SessionToken != result.SessionToken) return;
        if (_window is { IsOpen: true }) SetLabel("status_label", result.Message);
        if (result.ClosePicker) HideWindow();
    }

    void EnsureWindowLoaded()
    {
        if (_unloading || _context is null || _window is { IsOpen: true }) return;
        if (_window is { } stale) { stale.Closed -= OnWindowClosed; _window = null; }
        try
        {
            // A fresh id per load: re-using one would make Ui.Load replace a window that may be destroyed natively.
            _loadCount++;
            string id = string.Create(CultureInfo.InvariantCulture, $"{FcProtocol.PickerWindowId}_{_loadCount}");
            _window = LoadPicker(_context.Game.Ui, id);
        }
        catch (Exception ex)
        {
            _window = null;
            _context.Logger.Error($"[forbiddencrafting] Ui.Load('{FcProtocol.PickerUiPath}') failed; use /fc pick in chat.", ex);
            return;
        }
        _window.Closed += OnWindowClosed;
        for (int i = 0; i < FcProtocol.MaxPickerRows; i++)
        {
            int row = i;
            if (_window.Find<IButton>($"affix_btn_{row}") is { } button) button.Clicked += () => SelectRow(row);
        }
        if (_window.Find<IButton>("confirm_button") is { } confirm) confirm.Clicked += () => Confirm();
        if (_window.Find<IButton>("cancel_button") is { } cancel) cancel.Clicked += Cancel;
        if (_window.Find<IButton>("close_button") is { } close) close.Clicked += Cancel;
    }

    bool SelectRow(int row)
    {
        if (_active is null || row < 0 || row >= _active.Options.Count) return false;
        var option = _active.Options[row];
        if (!option.Selectable) { SetLabel("status_label", option.DisabledReason ?? L("That modifier cannot be chosen.", "该词缀无法选择。")); return false; }
        _selected = option.Index;
        RefreshRows();
        return true;
    }

    bool Confirm()
    {
        if (_context is null || _active is null) return false;
        if (_active.Options.FirstOrDefault(o => o.Index == _selected) is not { Selectable: true } chosen)
        {
            SetLabel("status_label", L("Click a modifier first.", "请先点击选择一条词缀。"));
            return false;
        }
        SetLabel("status_label", L(
            !IsReplace(_active.Mode) ? $"Siphoning {chosen.Text}..." : $"Replacing {chosen.Text}...",
            !IsReplace(_active.Mode) ? $"正在汲取 {chosen.Text}..." : $"正在替换 {chosen.Text}..."));
        _context.Net.Send(new FcSelectRequest(_active.SessionToken, _selected));
        return true;
    }

    void Cancel()
    {
        if (_context is not null && _active is { } active) _context.Net.Send(new FcCancelPicker(active.SessionToken));
        HideWindow();
    }

    void OnWindowClosed()
    {
        if (_window is { } closed) closed.Closed -= OnWindowClosed;
        _window = null;
        if (!_unloading && _context is not null && _active is { } active) _context.Net.Send(new FcCancelPicker(active.SessionToken));
        _active = null;
        _selected = -1;
    }

    void RefreshRows()
    {
        if (_window is not { IsOpen: true } || _active is null) return;
        bool replace = IsReplace(_active.Mode);
        var options = _active.Options;
        for (int i = 0; i < FcProtocol.MaxPickerRows; i++)
        {
            var frame = _window.Find<IUiControl>($"affix_row_{i}");
            var button = _window.Find<IButton>($"affix_btn_{i}");
            var label = _window.Find<ILabel>($"affix_label_{i}");
            bool shown = i < options.Count;
            if (frame is not null) frame.Visible = shown;
            if (button is not null) button.Visible = shown;
            if (label is not null) label.Visible = shown;
            SetVisible($"affix_tag_{i}", shown);
            SetVisible($"affix_state_{i}", shown);
            if (!shown)
            {
                SetVisible($"affix_sel_bg_{i}", false);
                SetVisible($"affix_sel_border_{i}", false);
                SetVisible($"affix_lock_bg_{i}", false);
                continue;
            }
            var option = options[i];
            bool selected = option.Selectable && option.Index == _selected;
            if (button is not null) button.Text = !option.Selectable ? L("Locked", "已锁定") : selected ? L("[SELECTED]", "[已选]") : L("Select", "选择");
            SetVisible($"affix_sel_bg_{i}", selected);
            SetVisible($"affix_sel_border_{i}", selected);
            SetVisible($"affix_lock_bg_{i}", !option.Selectable);
            // Orb of Siphoning's rows start with their slot ("[Prefix] ", "[Suffix] "), shown in the tag.
            var (tag, text) = SlotOf(option.Text, _active.Mode);
            SetLabel($"affix_tag_{i}", option.Selectable ? tag : L("LOCKED", "已锁定"));
            if (label is not null) label.Text = option.Selectable ? text : $"{text}  ({option.DisabledReason ?? L("locked", "已锁定")})";
            SetLabel($"affix_state_{i}", !option.Selectable ? L("LOCKED", "已锁定") : selected ? (replace ? L("REPLACE", "替换") : L("SELECTED", "已选")) : string.Empty);
        }
        var chosen = options.FirstOrDefault(o => o.Index == _selected);
        SetLabel("status_label", chosen is null
            ? L("Click a modifier on the item card, then confirm.", "请在物品卡片上点击一条词缀，然后点击确认。")
            : replace ? L($"Replace {Short(chosen.Text, 36)}  ->  {Short(_active.StoredText ?? "stored modifier", 36)}", $"将替换 {Short(chosen.Text, 36)}  ->  {Short(_active.StoredText ?? "已存词缀", 36)}")
            : L($"Siphon {Short(chosen.Text, 54)}  ->  Charged Orb", $"将汲取 {Short(chosen.Text, 54)}  ->  充能石"));
    }

    static bool IsReplace(FcPickerMode mode) => mode is FcPickerMode.Replace or FcPickerMode.UniqueReplace or FcPickerMode.StandardReplace;

    (string Tag, string Text) SlotOf(string text, FcPickerMode mode)
    {
        if (text.StartsWith("[Prefix] ", StringComparison.Ordinal)) return (L("PREFIX", "前缀"), text[9..]);
        if (text.StartsWith("[Suffix] ", StringComparison.Ordinal)) return (L("SUFFIX", "后缀"), text[9..]);
        return (mode is FcPickerMode.Siphon or FcPickerMode.Replace ? L("IMPLICIT", "固定") : L("MODIFIER", "词缀"), text);
    }

    void EnsureLanguage()
    {
        if (_langChecked || _context is null) return;
        try
        {
            IDatTableService tables = _context.Game.DatTables;
            string lang = tables.ActiveLanguage ?? string.Empty;
            if (!string.IsNullOrEmpty(lang))
            {
                if (lang.Contains("Chinese", StringComparison.OrdinalIgnoreCase)
                    || lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    _isZh = true;
                    _langChecked = true;
                    return;
                }
                // Community Chinese patches overwrite English client tables; leave explicit non-English
                // locales (such as Japanese or Korean) untouched instead of misclassifying Kanji as Chinese.
                if (!lang.Equals("English", StringComparison.OrdinalIgnoreCase)
                    && !lang.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                {
                    _langChecked = true;
                    return;
                }
            }

            IDatTable? baseTypes = tables.GetTable("BaseItemTypes");
            if (baseTypes is null) return;
            _langChecked = true;
            bool sawCjk = false;
            foreach (IDatRow row in baseTypes.Rows)
            {
                string? id = row.GetString("Id");
                if (id is null
                    || !id.StartsWith("Metadata/Items/Currency/", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("Metadata/Items/Currency/Mods/", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? name = row.GetString("Name");
                if (ContainsKanaOrHangul(name))
                {
                    _isZh = false;
                    return;
                }
                if (ContainsCjk(name)) sawCjk = true;
            }
            _isZh = sawCjk;
        }
        catch (Exception ex)
        {
            _context?.Logger.Warn($"[forbiddencrafting] language detection failed: {ex.Message}");
        }
    }

    static bool ContainsKanaOrHangul(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char ch in s)
        {
            if (ch is (>= '\u3040' and <= '\u30ff') or (>= '\uac00' and <= '\ud7af')) return true;
        }
        return false;
    }

    static bool ContainsCjk(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char ch in s)
        {
            if (ch >= '\u4e00' && ch <= '\u9fff') return true;
        }
        return false;
    }

    static string LocalizedPrompt(FcPickerMode mode, string fallback) => mode switch
    {
        FcPickerMode.Siphon => "提取选中的额外固定词缀至充能固定词缀汲取石。",
        FcPickerMode.Replace => "额外固定词缀已达上限，请选择要替换的固定词缀。",
        FcPickerMode.UniqueSiphon => "提取传奇外延词缀至充能传奇汲取石（原词缀将移除）。",
        FcPickerMode.UniqueReplace => "额外传奇词缀已达上限，请选择要替换的词缀。",
        FcPickerMode.StandardSiphon => "提取选中的外延词缀至充能禁忌汲取石。",
        FcPickerMode.StandardReplace => "请选择魔法或稀有物品上要被替换的词缀。",
        _ => fallback,
    };

    void HideWindow()
    {
        _active = null;
        _selected = -1;
        if (_window is { IsOpen: true } window) window.Visible = false;
    }

    void SetLabel(string id, string text)
    {
        if (_window is { IsOpen: true } window && window.Find<ILabel>(id) is { } label) label.Text = text;
    }

    void SetVisible(string id, bool visible)
    {
        if (_window is { IsOpen: true } window && window.Find<IUiControl>(id) is { } control) control.Visible = visible;
    }

    void Log(string message, bool warn = false)
    {
        if (_context?.Logger is not { } logger) return;
        if (warn) logger.Warn($"[forbiddencrafting] {message}");
        else logger.Info($"[forbiddencrafting] {message}");
    }

    static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 3)].TrimEnd() + "...";
}
