namespace GameServer.Modules.PhreciaAscendancies.Classes.Puppeteer;

/// <summary>The Phrecia Hierophant; its node stats have their consumers in Game.</summary>
internal static class PuppeteerClass
{
    internal static PhreciaClass Descriptor { get; } = new("Hierophant", "Puppeteer", "Game_VERIFIED_PUPPETEER",
        () => VerifiedPhreciaGraph.RequireInstalled("Puppeteer"));
}
