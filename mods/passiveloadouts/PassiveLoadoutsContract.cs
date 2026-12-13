namespace LocalExile.Mods.PassiveLoadouts;

/// <summary>Shared by the server and the LECE client half of <c>passiveloadouts</c>: the channel and its messages, sent as
/// camel-case JSON in LECE's <c>NMOD</c> envelope (message type = the record's name).</summary>
public static class PassiveLoadoutsProtocol
{
    public const string ModId = "passiveloadouts";
    public const string ChannelName = ModId;
    public const int Count = 3;
    public const int MaxNameLength = 32;

    public static bool ValidName(string name) =>
        name.Length is > 0 and <= MaxNameLength && name == name.Trim()
        && name.Any(char.IsLetter) && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')
        && name.Split(' ')[0].ToLowerInvariant() is not ("list" or "rename");
}

/// <summary>Client to server: send me the loadouts (the passive tree window opened).</summary>
public sealed record LoadoutsRequest;

/// <summary>Client to server: switch to loadout <see cref="Index"/> (0-based).</summary>
public sealed record LoadoutSwitch(int Index);

/// <summary>Client to server: rename loadout <see cref="Index"/> (0-based) to <see cref="Name"/>.</summary>
public sealed record LoadoutRename(int Index, string Name);

/// <summary>Server to client: the loadouts' names in order and the active one (0-based), after every change and on request;
/// <see cref="Message"/> is the last action's outcome when there is one.</summary>
public sealed record LoadoutsState(int Active, IReadOnlyList<string> Names, string? Message = null);
