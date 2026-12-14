namespace GameServer.Modules.PhreciaAscendancies.Classes.ServantOfArakaali;

/// <summary>The Phrecia Assassin; its node stats and granted skills have their consumers in Game.</summary>
internal static class ServantOfArakaaliClass
{
    internal static PhreciaClass Descriptor { get; } = new("Assassin", "Servant of Arakaali", "Game_VERIFIED_SERVANT_OF_ARAKAALI",
        () => VerifiedPhreciaGraph.RequireInstalled("Servant of Arakaali"));
}
