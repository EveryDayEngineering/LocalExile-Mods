namespace LocalExile.Mods.Mercenaries326;

// A fresh client nonce binds replies to this HUD/connection. Generation orders snapshots across hot reloads.
public sealed record ExileStateRequest(string Session);
public sealed record ExileRequest(string Session, long Generation, byte AttributeMask, uint WagerCost, byte? Replace);
public sealed record ExileStateSync(string Session, long Generation, bool Enabled, bool AllowUniqueBodyArmour,
    bool PermanentRoster, ExileOffer? Offer, ExileEntry[] Exiled);
public sealed record ExileOffer(string DisplayName, byte AttributeMask, uint WagerCost, bool IsWarrantCall, string? Refusal);
public sealed record ExileEntry(byte AttributeMask, byte RemainingEncounters)
{
    public override string ToString() => $"{ExileRules.Name(AttributeMask)} ({RemainingEncounters} left)";
}

public static class ExileRules
{
    public const byte Duration = 10;
    public const int Limit = 3;

    // The game encodes the all-attribute class as zero. Only null means no selection.
    public static string Name(byte mask) => mask switch
    {
        0 => "Str/Dex/Int", 1 => "Str", 2 => "Dex", 3 => "Str/Dex",
        4 => "Int", 5 => "Str/Int", 6 => "Dex/Int", _ => "Unknown"
    };

    public static bool NeedsReplacement(ExileEntry[] entries, byte mask) =>
        entries.Length >= Limit && !entries.Any(e => e.AttributeMask == mask);
}
