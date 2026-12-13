using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.PassiveLoadouts.Client;

/// <summary>
/// LECE client half of <c>passiveloadouts</c>: a tab per loadout across the top of the passive skill tree window
/// (<see cref="ScreenSlot.PassiveTreeHeader"/>), the active one in brackets, and an inline rename control.
/// A click asks the server (the mod's channel); the server switches, saves, redraws the tree and answers with the
/// loadouts again. Without this half the server's /tree command does the same.
/// </summary>
public sealed class PassiveLoadoutsClientMod : IClientMod
{
    const int MaxTabs = PassiveLoadoutsProtocol.Count;
    const int MaxNameLength = PassiveLoadoutsProtocol.MaxNameLength;
    const float Spacing = 6f;
    const int RenameBoxWidth = 240;
    // SetPosition places each tab's centre relative to PassiveTitleBar's centre (1600-high virtual space; the title
    // bar is 163 tall and its stock controls end at Y = 123, so RowY = 61 puts the 34-high tabs at Y = 126..160,
    // inside the title bar's bounds and clear of every stock control).
    const float RowCentreX = 0f;
    const float RowY = 61f;
    // Inventory panel tabs: stacked vertically in the empty space between the helmet and offhand slots (above the amulet).
    const float InvTabWidth = 120f;
    const float InvTabHeight = 28f;
    const float InvSpacing = 4f;
    const float InvColumnX = 152f;
    const float InvTargetTopY = 166f;

    IClientContext? _context;
    readonly List<ISlotAttachment> _tabs = [];
    readonly List<ISlotAttachment> _invTabs = [];
    LoadoutsState? _state;
    int? _renaming;
    IDisposable? _renameOverlay;
    ITextBox? _renameBox;
    Action<string>? _onSubmitted;
    long _renameSeq;
    bool _unloading;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        context.TrackDisposable(context.Net.On<LoadoutsState>(state => OnGameThread(() => Show(state))));
        context.Game.Screens.ScreenChanged += OnScreenChanged;
        // A reload while a panel is open: ask now.
        if (context.Game.Screens.IsInGame) context.Net.Send(new LoadoutsRequest());
        context.Logger.Info("Passive Loadouts client loaded (tabs on passive tree and inventory).");
    }

    public void Unload()
    {
        _unloading = true;
        if (_context is { } ctx) ctx.Game.Screens.ScreenChanged -= OnScreenChanged;
        Clear();
        ClearInventoryTabs();
        _state = null;
        _renaming = null;
        _context = null;
    }

    void OnScreenChanged(ScreenChangedEventArgs e)
    {
        if (e.Panel == GamePanel.Inventory)
        {
            if (e.IsOpen) _context?.Net.Send(new LoadoutsRequest());
            return;
        }
        if (e.Panel != GamePanel.PassiveTree) return;
        if (e.IsOpen)
        {
            _renaming = null;
            _context?.Net.Send(new LoadoutsRequest());
        }
        else if (_renaming is not null)
        {
            _renaming = null;
            OnGameThread(Render);
        }
    }

    void OnGameThread(Action action)
    {
        if (_unloading || _context is not { } ctx) return;
        if (ctx.Scheduler.IsOnGameThread) { action(); return; }
        ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) action(); });
    }

    void UnbindBox()
    {
        if (_renameBox is not null && _onSubmitted is not null) _renameBox.Submitted -= _onSubmitted;
        _onSubmitted = null;
        _renameBox = null;
    }

    void Clear()
    {
        UnbindBox();
        foreach (var tab in _tabs) tab.Dispose();
        _tabs.Clear();
        _renameOverlay?.Dispose();
        _renameOverlay = null;
    }

    void ClearInventoryTabs()
    {
        foreach (var tab in _invTabs) tab.Dispose();
        _invTabs.Clear();
    }

    static float WidthOf(string text) => Math.Clamp(text.Length * 15f + 36f, 64f, 260f);

    /// <summary>The tabs again, from the server's loadouts: removed and registered anew, so names, order and the active
    /// mark always match it.</summary>
    void Show(LoadoutsState state)
    {
        if (_context is null || state?.Names is not { Count: MaxTabs } || (uint)state.Active >= MaxTabs
            || state.Names.Any(n => n is null || !PassiveLoadoutsProtocol.ValidName(n))) return;
        bool same = _state is { } old && old.Active == state.Active && old.Names.SequenceEqual(state.Names);
        if (same && _renameOverlay is null && _renaming is null && _tabs.Count > 0 && _invTabs.Count > 0) return;
        _state = state;
        _renaming = null;
        Render();
        RenderInventoryTabs();
    }

    void SubmitRename(int index, string? rawText)
    {
        if (_context is not { } ctx || _state is not { } state || _renaming != index) return;
        string trimmed = (rawText ?? "").Trim();
        _renaming = null;
        if (trimmed.Length == 0 || (index >= 0 && index < state.Names.Count && trimmed == state.Names[index]))
        {
            ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) Render(); });
            return;
        }
        ctx.Net.Send(new LoadoutRename(index, trimmed));
        ctx.Scheduler.RunOnGameThread(() => { if (!_unloading && _renameOverlay is not null) Render(); });
    }

    void Render()
    {
        if (_context is not { } ctx || _state is not { } state) return;
        Clear();
        var screens = ctx.Game.Screens;

        if (_renaming is int ren && ren >= 0 && ren < state.Names.Count)
        {
            long seq = ++_renameSeq;
            string virtualPath = $"Metadata/UI/Mods/PassiveLoadouts/Rename_{seq}.ui";
            string uiSource =
                "// Passive Loadouts rename input\n" +
                "<DEFINITIONS>\n\n" +
                "begin Frame\n" +
                $"\tid = slot_passiveloadouts_rename_{seq};\n" +
                $"\tsize = {RenameBoxWidth}, 34;\n" +
                "\tvisible = true;\n" +
                "\tmouse_enabled = true;\n\n" +
                "\tbegin TextBox\n" +
                "\t\tid = name_box;\n" +
                "\t\tlocation = 0, 0;\n" +
                $"\t\tsize = {RenameBoxWidth}, 34;\n" +
                "\t\tfont = Fonts.Normal;\n" +
                "\t\tforeground_colour = rgb( 245, 245, 245 );\n" +
                "\t\tbackground_colour = argb( 230, 8, 9, 13 );\n" +
                "\t\tpixel_border_colour = rgb( 120, 96, 68 );\n" +
                "\t\tcaret_colour = Colours.White;\n" +
                "\tend\n" +
                "end\n";
            _renameOverlay = ctx.Game.Files.RegisterVirtualTextFile(virtualPath, uiSource, priority: 100);

            const float saveW = 88f, cancelW = 104f;
            float totalW = RenameBoxWidth + Spacing + saveW + Spacing + cancelW;
            float left = RowCentreX - totalW / 2f;

            void BindBox(IUiControl control)
            {
                control.SetPosition(left + RenameBoxWidth / 2f, RowY);
                if (control.Find<ITextBox>("name_box") is { } box)
                {
                    UnbindBox();
                    box.MaxLength = MaxNameLength;
                    box.Text = state.Names[ren];
                    _renameBox = box;
                    _onSubmitted = text => SubmitRename(ren, text);
                    box.Submitted += _onSubmitted;
                }
            }

            var boxSlot = screens.RegisterSlot(ScreenSlot.PassiveTreeHeader, "passiveloadouts.rename", virtualPath,
                new SlotAttachmentOptions(Order: 100, Width: RenameBoxWidth, Height: 34f, Spacing: Spacing));
            boxSlot.Mounted += BindBox;
            if (boxSlot.Control is { } mountedBox) BindBox(mountedBox);
            _tabs.Add(boxSlot);

            float saveCenter = left + RenameBoxWidth + Spacing + saveW / 2f;
            var saveSlot = screens.RegisterSlotButton(ScreenSlot.PassiveTreeHeader, "passiveloadouts.rename.save", "Save",
                () => SubmitRename(ren, _renameBox?.Text),
                new SlotAttachmentOptions(Order: 101, Width: saveW, Height: 34f, Spacing: Spacing));
            saveSlot.Mounted += c => c.SetPosition(saveCenter, RowY);
            if (saveSlot.Control is { } mountedSave) mountedSave.SetPosition(saveCenter, RowY);
            _tabs.Add(saveSlot);

            float cancelCenter = left + RenameBoxWidth + Spacing + saveW + Spacing + cancelW / 2f;
            var cancelSlot = screens.RegisterSlotButton(ScreenSlot.PassiveTreeHeader, "passiveloadouts.rename.cancel", "Cancel",
                () =>
                {
                    _renaming = null;
                    ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) Render(); });
                },
                new SlotAttachmentOptions(Order: 102, Width: cancelW, Height: 34f, Spacing: Spacing));
            cancelSlot.Mounted += c => c.SetPosition(cancelCenter, RowY);
            if (cancelSlot.Control is { } mountedCancel) mountedCancel.SetPosition(cancelCenter, RowY);
            _tabs.Add(cancelSlot);
            return;
        }

        var items = new List<(string Id, string Text, float Width, Action Click)>();
        int shown = Math.Min(state.Names.Count, MaxTabs);
        for (int i = 0; i < shown; i++)
        {
            int index = i;
            bool active = i == state.Active;
            string text = active ? $"[ {state.Names[i]} ]" : state.Names[i];
            Action click = active
                ? () =>
                {
                    _renaming = index;
                    ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) Render(); });
                }
                : () => { if (_state is { } s && index != s.Active) ctx.Net.Send(new LoadoutSwitch(index)); };
            items.Add(($"passiveloadouts.tab{i}", text, WidthOf(text), click));
        }

        if (items.Count == 0) return;
        float totalWidth = items.Sum(it => it.Width) + Spacing * (items.Count - 1);
        float x = RowCentreX - totalWidth / 2f;
        for (int i = 0; i < items.Count; i++)
        {
            var (id, text, width, click) = items[i];
            var tab = screens.RegisterSlotButton(ScreenSlot.PassiveTreeHeader, id, text, click,
                new SlotAttachmentOptions(Order: 100 + i, Width: width, Height: 34f, Spacing: Spacing));
            float centerX = x + width / 2f;
            tab.Mounted += control => control.SetPosition(centerX, RowY);
            if (tab.Control is { } mounted) mounted.SetPosition(centerX, RowY);
            _tabs.Add(tab);
            x += width + Spacing;
        }
    }

    void RenderInventoryTabs()
    {
        if (_context is not { } ctx || _state is not { } state) return;
        ClearInventoryTabs();
        int shown = Math.Min(state.Names.Count, MaxTabs);
        if (shown == 0) return;

        var screens = ctx.Game.Screens;

        static void PlaceInInventory(IUiControl control, float centerX, float targetTopY)
        {
            float cy = -440f;
            if (control.Parent is { Rect: var pr } && pr.Height > 0f)
            {
                float top = Math.Max(pr.Y + 4f, targetTopY);
                cy = top + InvTabHeight / 2f - (pr.Y + pr.Height / 2f);
            }
            control.SetPosition(centerX, cy);
        }

        for (int i = 0; i < shown; i++)
        {
            int index = i;
            bool active = i == state.Active;
            string name = state.Names[i];
            if (name.Length > 10) name = name[..9] + "..";
            string text = active ? $"[{name}]" : name;
            float topY = InvTargetTopY + i * (InvTabHeight + InvSpacing);

            var tab = screens.RegisterSlotButton(ScreenSlot.InventoryToolbar, $"passiveloadouts.inv.tab{i}", text,
                () => { if (_state is { } s && index != s.Active) ctx.Net.Send(new LoadoutSwitch(index)); },
                new SlotAttachmentOptions(Order: 100 + i, Width: InvTabWidth, Height: InvTabHeight, Spacing: InvSpacing));
            tab.Mounted += control => PlaceInInventory(control, InvColumnX, topY);
            if (tab.Control is { } mounted) PlaceInInventory(mounted, InvColumnX, topY);
            _invTabs.Add(tab);
        }
    }
}
