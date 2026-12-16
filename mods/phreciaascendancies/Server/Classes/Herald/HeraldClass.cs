namespace GameServer.Modules.PhreciaAscendancies.Classes.Herald;

/// <summary>The Phrecia Elementalist; its node stats have their consumers in Game.</summary>
internal static class HeraldClass
{
    internal static PhreciaClass Descriptor { get; } = new("Elementalist", "Herald",
        () => VerifiedPhreciaGraph.RequireInstalled("Herald"));
}
