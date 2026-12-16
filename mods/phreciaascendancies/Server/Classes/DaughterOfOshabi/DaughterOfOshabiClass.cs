namespace GameServer.Modules.PhreciaAscendancies.Classes.DaughterOfOshabi;

/// <summary>The Phrecia Pathfinder; its node stats have their consumers in Game.</summary>
internal static class DaughterOfOshabiClass
{
    internal static PhreciaClass Descriptor { get; } = new("Pathfinder", "Daughter of Oshabi",
        () => VerifiedPhreciaGraph.RequireInstalled("Daughter of Oshabi"));
}
