namespace LocalExile.Mods.DeathRecap;

/// <summary>Shared constants and wire records for <c>deathrecap</c>, compiled into both the server and the client DLL.</summary>
public static class DeathRecapProtocol
{
    public const string ModId = "deathrecap";
    public const string ChannelName = "deathrecap";

    public const string PanelUiPath = "Metadata/UI/Mods/DeathRecap/DeathSummary.ui";
    public const string PanelWindowId = "deathrecap_panel";
    public const string ToggleKeybindId = "deathrecap.toggle_panel";
    public const string ButtonUiPath = "Metadata/UI/Mods/DeathRecap/DeathRecapButton.ui";
    public const string ButtonWindowId = "deathrecap_button";

    /// <summary>Damage types in the order the panel lists them (as PoE2's Death Summary does).</summary>
    public static readonly string[] Types = ["Physical", "Fire", "Cold", "Lightning", "Chaos"];

    public const int AttackerRows = 4;

    public const string RecapNotificationType = nameof(DeathRecapNotification);
}

/// <summary>One damage type: what reached the player after mitigation, and what mitigation (armour, resistance, block,
/// suppression, damage taken modifiers) kept out of what landed from hits. <see cref="OverTime"/> is the part of
/// <see cref="Taken"/> that came over time (bleeding, poison, ignite, degens), with its sources ("Bleeding 1,234, ...").</summary>
public sealed record DeathRecapType(string Type, int Taken, int Mitigated, int OverTime = 0, string OverTimeSources = "");

/// <summary>One attacker: its name, hits landed, total damage taken from it and the per-type split
/// (<see cref="DeathRecapProtocol.Types"/> order).</summary>
public sealed record DeathRecapAttacker(string Name, int Hits, int Damage, int Physical, int Fire, int Cold, int Lightning, int Chaos);

/// <summary>Fetch the last recap on this connection, including after a mod reload.</summary>
public sealed record DeathRecapRequest;

/// <summary>Server-to-client: the recap of the player's last death.</summary>
public sealed record DeathRecapNotification(
    int TotalDamage,
    double Seconds,
    int Hits,
    IReadOnlyList<DeathRecapType> Types,
    IReadOnlyList<DeathRecapAttacker> Attackers,
    string KillingBlow,
    IReadOnlyList<DeathRecapDebuff> Debuffs,
    bool OpenPanel = false);

/// <summary>An ailment the player had at the last hit: its <see cref="Kind"/> (an icon key: Ignited, Chilled, Frozen,
/// Shocked, Bleeding, Poisoned), a display name, and the tooltip's lines (damage, stacks, time left).</summary>
public sealed record DeathRecapDebuff(string Kind, string Name, IReadOnlyList<string> Lines);
