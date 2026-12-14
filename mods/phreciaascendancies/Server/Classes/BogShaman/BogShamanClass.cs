namespace GameServer.Modules.PhreciaAscendancies.Classes.BogShaman;

/// <summary>The Phrecia Necromancer; its node stats and granted skill have their consumers in Game.</summary>
internal static class BogShamanClass
{
    internal static PhreciaClass Descriptor { get; } = new("Necromancer", "Bog Shaman", "Game_VERIFIED_BOG_SHAMAN",
        () => VerifiedPhreciaGraph.RequireInstalled("Bog Shaman"));
}
