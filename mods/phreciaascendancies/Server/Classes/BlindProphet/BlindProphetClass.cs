namespace GameServer.Modules.PhreciaAscendancies.Classes.BlindProphet;

/// <summary>The Phrecia Trickster; its node stats and granted skill have their consumers in Game.</summary>
internal static class BlindProphetClass
{
    internal static PhreciaClass Descriptor { get; } = new("Trickster", "Blind Prophet", "Game_VERIFIED_BLIND_PROPHET",
        () => VerifiedPhreciaGraph.RequireInstalled("Blind Prophet"));
}
