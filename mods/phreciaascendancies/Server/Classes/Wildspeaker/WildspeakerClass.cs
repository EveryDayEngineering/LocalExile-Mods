namespace GameServer.Modules.PhreciaAscendancies.Classes.Wildspeaker;

/// <summary>The Phrecia Raider; its node stats and granted skills have their consumers in Game.</summary>
internal static class WildspeakerClass
{
    internal static PhreciaClass Descriptor { get; } = new("Raider", "Wildspeaker", "Game_VERIFIED_WILDSPEAKER",
        () => VerifiedPhreciaGraph.RequireInstalled("Wildspeaker"));
}
