namespace GameServer.Modules.PhreciaAscendancies.Classes.ArchitectOfChaos;

/// <summary>The Phrecia Inquisitor; its node stats have their consumers in Game.</summary>
internal static class ArchitectOfChaosClass
{
    internal static PhreciaClass Descriptor { get; } = new("Inquisitor", "Architect of Chaos", "Game_VERIFIED_ARCHITECT_OF_CHAOS",
        () => VerifiedPhreciaGraph.RequireInstalled("Architect of Chaos"));
}
