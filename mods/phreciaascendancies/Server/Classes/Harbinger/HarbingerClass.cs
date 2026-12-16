namespace GameServer.Modules.PhreciaAscendancies.Classes.Harbinger;

/// <summary>The Phrecia Occultist; its companion runtime is owned by the PhreciaAscendancies module.</summary>
internal static class HarbingerClass
{
    internal static PhreciaClass Descriptor { get; } = new("Occultist", "Harbinger",
        () => VerifiedPhreciaGraph.RequireInstalled("Harbinger"));

    internal static bool Matches(AscendancyIdentity identity) => Descriptor.Matches(identity);
}
