namespace GameServer.Modules.PhreciaAscendancies;

/// <summary>A whole-class capability and its read-only installed-graph policy.</summary>
internal sealed record PhreciaClass(string Id, string Name, Action RequireInstalledGraph)
{
    // Only the reviewed revisions, never the whole catalog: a future graph bump must not silently admit unreviewed
    // client data. 3.29.3c ships the same PSG bytes as 3.29.3b, so both reviewed saves stay admitted.
    public bool Matches(AscendancyIdentity identity) =>
        identity.Family == PhreciaFamilyPolicy.Phrecia && AscendancyCatalog.IsKnownRevision(identity.Revision)
        && identity.Id == Id;

    public void RequirePlayable()
    {
        RequireInstalledGraph();
    }
}
