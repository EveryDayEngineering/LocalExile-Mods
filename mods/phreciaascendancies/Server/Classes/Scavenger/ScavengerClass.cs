namespace GameServer.Modules.PhreciaAscendancies.Classes.Scavenger;

/// <summary>The Phrecia Scion; its node stats have their consumers in Game. Tabula Rasa has no stats in client data.</summary>
internal static class ScavengerClass
{
    internal static PhreciaClass Descriptor { get; } = new("Ascendant", "Scavenger", "Game_VERIFIED_SCAVENGER",
        () => VerifiedPhreciaGraph.RequireInstalled("Scavenger"));
}
