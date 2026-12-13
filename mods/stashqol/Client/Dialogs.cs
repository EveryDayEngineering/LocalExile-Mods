using System.Globalization;
using System.Text.RegularExpressions;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.StashQol.Client;

public sealed partial class StashQolClientMod
{
    private IUiWindow? dialog;
    private string? feature;
    private readonly List<(IUiControl Control, UiRect Local)> children = [];
    private bool choosing;
    private CaptureRequest? capturedTarget;
    private CaptureNotification? approval;
    private string currency = StashQolProtocol.ChaosOrbMetadata;
    private string payload = "";
    private int previewOffset;
    private string? pending;
    private bool pasting;

    private static (float, float) Pair(IUiControl control, string key)
    {
        var parts = control.GetProperty(key)?.Split(',') ?? [];
        if (parts.Length != 2) throw new InvalidOperationException($"Missing {key} on {control.Id}.");
        return (float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    private void PositionDialog(IUiWindow window, Layout layout)
    {
        Place(window, layout.DialogX, 420, 800, 760);
        // Retain original .ui offsets. MoveTo changes the live location property on centred controls.
        foreach (var (child, r) in children)
            Place(child, layout.DialogX + r.X, 420 + r.Y, r.Width, r.Height);
    }

    private void OpenDialog(Layout layout, bool regex)
    {
        string path = regex ? StashQolProtocol.RegexRollerUiPath : StashQolProtocol.PobImportUiPath;
        if (!layout.FitsDialog) { Warn("Collapse the tab list to make room for the dialog."); return; }
        if (failed.Contains(path)) { Warn("Panel unavailable. Use /stashqol status."); return; }
        try
        {
            Invalidate();
            CloseRail();
            feature = regex ? "regex" : "pob";
            var win = Mount(layout, path, regex ? StashQolProtocol.RegexRollerWindowId : StashQolProtocol.PobImportWindowId);
            dialog = win;
            win.Closed += () => { if (dialog == win) CloseDialog(); };
            foreach (var child in win.Children)
            {
                var (x, y) = Pair(child, "location");
                var (w, h) = Pair(child, "size");
                children.Add((child, new(x, y, w, h)));
            }
            win.Require<IButton>("close").Clicked += CloseDialog;
            if (regex) ConfigureRegex(win);
            else ConfigurePlan(win);
            PositionDialog(win, layout);
            measured = placed = layout;
        }
        catch (Exception ex) { FailUi(path, ex); }
    }

    private void CloseDialog()
    {
        var old = dialog;
        dialog = null;
        feature = pending = null;
        children.Clear();
        ClearCapture();
        payload = "";
        previewOffset = 0;
        if (old is { IsOpen: true }) old.Close();
        Invalidate();
    }

    private static string Fit(string value, int width) => value.Length <= width ? value : value[..(width - 1)] + "…";

    private void Status(string message)
    {
        if (dialog is not { IsOpen: true } w) return;
        int split = message.Length > 50 ? message.LastIndexOf(' ', 50) : message.Length;
        if (split <= 0) split = Math.Min(50, message.Length);
        w.Require<ILabel>("status").Text = message[..split];
        w.Require<ILabel>("detail").Text = Fit(message[split..].TrimStart(), 50);
    }

    private void Key(KeyEventArgs e)
    {
        if (!loaded || dialog is not { IsOpen: true, Visible: true } || !e.IsDown || e.Handled) return;
        if (e.VirtualKey == 0x1B)
        {
            e.Handled = true;
            CloseDialog();
        }
        else if (feature == "pob" && e.VirtualKey == 'V' && e.Modifiers == KeyModifiers.Control &&
            !Game.Screens.IsPanelOpen(GamePanel.ChatBox))
        {
            e.Handled = true;
            if (!e.IsRepeat) Paste();
        }
    }

    private void Mouse(MouseEventArgs e)
    {
        if (!loaded || dialog is not { IsOpen: true, Visible: true } w || e.Handled || placed is not Layout l) return;
        float x = e.X / l.Scale - l.DialogX, y = e.Y / l.Scale - 420;
        if (feature == "pob" && e.Kind == InputEventKind.Wheel && x is >= 40 and <= 760 && y is >= 196 and <= 416)
        {
            e.Handled = true;
            Preview(previewOffset - Math.Sign(e.WheelDelta) * LineWidth);
            return;
        }
        if (!choosing || e.Button != MouseButton.Left || e.Kind != InputEventKind.Down ||
            x is >= 0 and <= 800 && y is >= 0 and <= 760 || tab is null || Selected() != tab ||
            Game.Hover.RefreshHoveredItem() is not { ItemId: > 0 } item) return;
        e.Handled = true;
        if (Game.Hover.RefreshCursorItem() is { Mode: CursorMode.HoldingItem })
        {
            Status("Put the held item down first.");
            return;
        }
        // A currency click selects the recipe only. It must never reach the game's use-item handler.
        if (RollingCurrency(item.MetadataPath))
        {
            currency = item.MetadataPath;
            w.Require<ILabel>("currency").Text = Fit(item.BaseName, 32);
            Status("Now click the item you want to roll.");
            return;
        }
        choosing = false;
        capturedTarget = new(tab, Locate(item), currency, Guid.NewGuid());
        Status("Checking the item and available currency…");
        context.Net.Send(capturedTarget);
    }

    private static bool RollingCurrency(string path) => path is StashQolProtocol.ChaosOrbMetadata
        or "Metadata/Items/Currency/CurrencyRerollMagic" or "Metadata/Items/Currency/CurrencyUpgradeToRare"
        or "Metadata/Items/Currency/CurrencyUpgradeToMagic" or "Metadata/Items/Currency/CurrencyAddModToMagic"
        or "Metadata/Items/Currency/CurrencyConvertToNormal" or "Metadata/Items/Currency/CurrencyUpgradeMagicToRare"
        or "Metadata/Items/Currency/CurrencyAddModToRare" or "Metadata/Items/Currency/CurrencyRemoveMod"
        or "Metadata/Items/Currency/CurrencyRerollSocketColours" or "Metadata/Items/Currency/CurrencyRerollSocketNumbers"
        or "Metadata/Items/Currency/CurrencyRerollSocketLinks";

    private void ClearCapture()
    {
        approval = null;
        capturedTarget = null;
        choosing = false;
        currency = StashQolProtocol.ChaosOrbMetadata;
    }

    private void ConfigureRegex(IUiWindow w)
    {
        var pattern = w.Require<ITextBox>("pattern");
        var limit = w.Require<ITextBox>("limit");
        pattern.MaxLength = 257; // Keep one overflow character to reject a truncated pattern.
        limit.MaxLength = 4;
        pattern.Text = "";
        limit.Text = Math.Min(20, settings!.MaxRegexRolls).ToString(CultureInfo.InvariantCulture);
        SetChecked(w.Require<ICheckBox>("ignoreCase"), true);
        SetChecked(w.Require<ICheckBox>("fullCard"), false);
        w.Require<ILabel>("target").Text = "Choose an item to roll";
        w.Require<ILabel>("currency").Text = "Chaos Orb";
        w.Require<IButton>("cancel").Clicked += CloseDialog;
        w.Require<IButton>("choose").Clicked += () =>
        {
            ClearCapture();
            choosing = true;
            w.Require<ILabel>("target").Text = "Waiting for your selection";
            w.Require<ILabel>("currency").Text = "Chaos Orb";
            RefreshBudget();
            Status("Click an item to use Chaos Orbs. To change currency, click its stack before the target.");
        };
        w.Require<IButton>("roll").Clicked += Roll;
        limit.TextChanged += _ => RefreshBudget();
        pattern.TextChanged += _ => RefreshBudget();
        RefreshBudget();
        Status("Enter a regular expression above and choose an item.");
    }

    private static void SetChecked(ICheckBox box, bool value)
    {
        // Read native state first. LECE can reuse a hidden control from a previous mount.
        if (box.IsChecked != value) box.IsChecked = value;
    }

    private void Captured(CaptureNotification note)
    {
        if (feature != "regex" || dialog is not { IsOpen: true } w || capturedTarget?.RequestId != note.RequestId ||
            capturedTarget.Tab != Selected()) return;
        approval = note;
        w.Require<ILabel>("target").Text = Fit(note.Name, 31);
        w.Require<ILabel>("currency").Text = $"{note.Currency} · {note.Available} available";
        RefreshBudget();
        Status("An existing match costs nothing.");
    }

    private void RefreshBudget()
    {
        if (feature != "regex" || dialog is not { IsOpen: true } w || settings is null) return;
        int.TryParse(w.Require<ITextBox>("limit").Text, out int limit);
        int spend = Math.Clamp(limit, 0, Math.Min(settings.MaxRegexRolls, approval?.Available ?? 0));
        w.Require<ILabel>("cap").Text = $"Server limit · {settings.MaxRegexRolls}";
        w.Require<ILabel>("preview").Text = approval is null ? "Choose a target to check the cost."
            : $"Maximum spend · {spend} × {approval.Currency}";
        w.Require<IButton>("roll").Enabled = approval is not null && limit > 0 &&
            !string.IsNullOrWhiteSpace(w.Require<ITextBox>("pattern").Text);
    }

    private void Roll()
    {
        if (dialog is not { IsOpen: true } w || settings is null || capturedTarget is not { } captured ||
            approval is null || captured.Tab != Selected()) return;
        string pattern = w.Require<ITextBox>("pattern").Text;
        if (pattern.Length > 256) { Status("Use a pattern of 256 characters or fewer."); return; }
        if (string.IsNullOrWhiteSpace(pattern) || !int.TryParse(w.Require<ITextBox>("limit").Text, out int n) || n < 1)
        {
            Status("Enter a pattern and a positive roll limit.");
            return;
        }
        bool ignore = w.Require<ICheckBox>("ignoreCase").IsChecked;
        try { _ = new Regex(pattern, RegexOptions.CultureInvariant | (ignore ? RegexOptions.IgnoreCase : 0),
            TimeSpan.FromMilliseconds(StashQolProtocol.RegexTimeoutMilliseconds)); }
        catch (ArgumentException) { Status("Invalid regular expression. Check the pattern."); return; }
        var request = new RollUntilRegexRequest(captured.Tab, captured.Target, approval.Revision,
            captured.CurrencyMetadataPath, pattern, Math.Min(n, settings.MaxRegexRolls), ignore,
            w.Require<ICheckBox>("fullCard").IsChecked);
        ClearCapture();
        RefreshBudget();
        w.Require<ILabel>("target").Text = "Choose again to roll another item";
        w.Require<ILabel>("currency").Text = "";
        Status("Checking for a match…");
        context.Net.Send(request);
    }

    // LECE TextBox is single-line. Keep the full pasted code outside the native edit buffer and
    // scroll a bounded four-line view. A typed edit replaces the pasted payload.
    private const int LineWidth = 42;

    private void ConfigurePlan(IUiWindow w)
    {
        var box = w.Require<ITextBox>("payload");
        box.MaxLength = StashQolProtocol.MaxPobCharacters;
        box.Text = "";
        box.TextChanged += value =>
        {
            if (pasting) return;
            payload = value;
            pending = null;
            Preview(0);
        };
        w.Require<IButton>("paste").Clicked += Paste;
        w.Require<IButton>("import").Clicked += () => PlanAction("import");
        w.Require<IButton>("clear").Clicked += () => PlanAction("clear");
        w.Require<IButton>("toggle").Clicked += () => PlanAction("toggle");
        w.Require<ICheckBox>("autoApply").CheckedChanged += _ => pending = null;
        RefreshPlan();
        Preview(0);
        Status("Paste with Ctrl+V or type a node list. Scroll the preview with the mouse wheel.");
    }

    private void RefreshPlan()
    {
        if (feature != "pob" || dialog is not { IsOpen: true } w || settings is null) return;
        pending = null;
        var auto = w.Require<ICheckBox>("autoApply");
        auto.IsEnabled = settings.PobAutoApplyOnLevelUp;
        SetChecked(auto, settings.PlanAutoApply && settings.PobAutoApplyOnLevelUp);
        w.Require<IButton>("toggle").Enabled = settings.PobAutoApplyOnLevelUp && settings.PlanNodes > 0;
        w.Require<IButton>("clear").Enabled = settings.PlanNodes > 0;
        w.Require<ILabel>("summary").Text = $"{settings.PlanNodes} planned nodes · " +
            (!settings.PobAutoApplyOnLevelUp ? "Auto-apply disabled by server" : settings.PlanAutoApply ? "Auto-apply on" : "Auto-apply off");
    }

    private void Paste()
    {
        if (dialog is not { IsOpen: true } w) return;
        string value = Game.Clipboard.GetText()?.Trim() ?? "";
        if (value.Length is 0 or > StashQolProtocol.MaxPobCharacters)
        {
            pending = null;
            payload = "";
            w.Require<ITextBox>("payload").Text = "";
            Preview(0);
            Status("Paste a non-empty plan of up to 1,048,576 characters.");
            return;
        }
        pasting = true;
        try { w.Require<ITextBox>("payload").Text = ""; }
        finally { pasting = false; }
        payload = value;
        pending = null;
        Preview(0);
        Status($"Pasted {value.Length:N0} characters. Scroll to review.");
    }

    private void Preview(int offset)
    {
        if (dialog is not { IsOpen: true } w) return;
        previewOffset = Math.Clamp(offset, 0, Math.Max(payload.Length - 4 * LineWidth, 0));
        for (int i = 0; i < 4; i++)
        {
            int start = Math.Min(payload.Length, previewOffset + i * LineWidth);
            w.Require<ILabel>("line" + i).Text = payload.Substring(start, Math.Min(LineWidth, payload.Length - start))
                .Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        }
        w.Require<IButton>("import").Enabled = !string.IsNullOrWhiteSpace(payload);
    }

    private void PlanAction(string action)
    {
        if (settings is null || dialog is not { IsOpen: true } w || Selected() != tab) return;
        if (action == "import" && string.IsNullOrWhiteSpace(payload)) { Status("Enter a plan first."); return; }
        if (settings.PlanNodes > 0 && action != "toggle" && pending != action)
        {
            pending = action;
            Status(action == "clear" ? "Click Clear plan again to forget the saved plan. Allocated points stay spent."
                : "Click Import plan again to replace the saved plan and spend available points.");
            return;
        }
        pending = null;
        bool auto = settings.PobAutoApplyOnLevelUp && w.Require<ICheckBox>("autoApply").IsChecked;
        switch (action)
        {
            case "clear": context.Net.Send(new PobClearPlanRequest(true)); break;
            case "toggle": context.Net.Send(new PobToggleAutoApplyRequest(auto)); break;
            case "import": context.Net.Send(new PobImportRequest(payload, auto, true)); break;
        }
    }
}
