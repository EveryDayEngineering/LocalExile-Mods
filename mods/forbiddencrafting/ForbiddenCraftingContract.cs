// The picker messages follow Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/SiphonContract.cs. Licensed under the Apache License, Version 2.0. Modified by Gerden for
// Forbidden Crafting. See docs/SIPHON_ORIGIN.md.
namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// The messages between the server and client halves of Forbidden Crafting (LECE HostRuleset 0xA0, channel
/// "forbiddencrafting": the mod's id), compiled into both. The picker window and its messages follow Siphon Orb
/// 1.1.1's own; the chat (/fc pick, /fc cancel) stays the fallback whenever the window is missing.
/// </summary>
public static class FcProtocol
{
    public const string ModId = "forbiddencrafting";
    public const string ChannelName = "forbiddencrafting";
    public const string PickerUiPath = "Metadata/UI/Mods/forbiddencrafting/ImplicitPicker.ui";
    public const string PickerWindowId = "fc_implicit_picker_window";
    /// <summary>Rows the window has.</summary>
    public const int MaxPickerRows = 6;
}

/// <summary>What the picker's choice does.</summary>
public enum FcPickerMode
{
    /// <summary>Orb of Implicit Siphoning: the chosen implicit goes into a Charged Orb.</summary>
    Siphon = 0,

    /// <summary>Charged Orb of Implicit Siphoning at the item's limit: the chosen implicit is replaced.</summary>
    Replace = 1,

    /// <summary>Orb of Unique Siphoning: the chosen explicit of a unique goes into a Charged Orb (0.5.10).</summary>
    UniqueSiphon = 2,

    /// <summary>Charged Orb of Unique Siphoning at the item's limit: the chosen unique modifier is replaced (0.5.10).</summary>
    UniqueReplace = 3,

    /// <summary>Orb of Siphoning: the chosen explicit of a magic or rare item goes into a Charged Orb (0.5.13).</summary>
    StandardSiphon = 4,

    /// <summary>Charged Orb of Siphoning: the chosen explicit is replaced by the stored one (0.5.13).</summary>
    StandardReplace = 5,
}

/// <summary>One row of the picker: a modifier on the item; a locked one is shown with the reason and cannot be chosen.</summary>
public sealed record FcPickerOption(int Index, string Text, bool Selectable = true, string? DisabledReason = null);

/// <summary>Server -&gt; client: open the picker.</summary>
public sealed record FcOpenPicker(
    string SessionToken,
    FcPickerMode Mode,
    string TargetItemName,
    string TargetBaseType,
    string TargetRarity,
    string? StoredText,
    IReadOnlyList<FcPickerOption> Options,
    string PromptText);

/// <summary>Client -&gt; server: the player confirmed row <paramref name="Index"/> (0-based, as listed).</summary>
public sealed record FcSelectRequest(string SessionToken, int Index);

/// <summary>Client -&gt; server: the player closed the picker; nothing is spent.</summary>
public sealed record FcCancelPicker(string SessionToken);

/// <summary>Server -&gt; client: how the choice ended.</summary>
public sealed record FcPickerResult(string SessionToken, bool Success, string Message, bool ClosePicker = true);
