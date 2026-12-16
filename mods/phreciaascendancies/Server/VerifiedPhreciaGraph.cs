using System.Security.Cryptography;
using GameServer.Data.Ggpk;

namespace GameServer.Modules.PhreciaAscendancies;

/// <summary>Read-only admission against the client's installed passive graphs. Never installs/replaces files. The mod's
/// LECE client half derives the combined graph from these same stock files at startup.</summary>
internal static class VerifiedPhreciaGraph
{
    internal const string Normal = "82D82CD3CD2DAD81606AF0DA9D18FCD53B2E92CF006550947D65A4F7E102DC32";
    internal const string OriginalPhrecia = "9A6D43A997BE44B53FC13FB6CED2E9F935AA11F8E4C4940CE8ECF9300A2FC1BC";
    internal const string Combined = "F2766B5A4618CDBE7E2993973B4D653F155F71BDFE0E5D063A425196CC93D638";
    // All implemented classes admit against the same reviewed graphs; className only names the refusal.
    internal static void Verify(ReadOnlySpan<byte> ordinary, ReadOnlySpan<byte> alternate, string className = "Gambler")
    {
        string alternateHash = Convert.ToHexString(SHA256.HashData(alternate));
        if (Convert.ToHexString(SHA256.HashData(ordinary)) != Normal
            || (alternateHash != OriginalPhrecia && alternateHash != Combined))
            throw new AscendancyRuleException($"{className} needs the reviewed 3.29.3c passive graphs. "
                + "Read-only verification failed; see Agents/docs/game/ascendancies.md");
    }

    /// <summary>Tests: the two graphs' bytes in place of the installed archive's (the admission is checked without the
    /// 66 GB Client/Content.ggpk). Null in production.</summary>
    internal static Func<(byte[] Ordinary, byte[] Alternate)>? InstalledGraphs;

    public static void RequireInstalled(string className = "Gambler")
    {
        if (InstalledGraphs is { } installed)
        {
            var (ordinary, alternate) = installed();
            Verify(ordinary, alternate, className);
            return;
        }
        try
        {
            // The client's own graph files as extracted (data/game-files.zip), hashed whole here.
            // Failure is a refusal, never a fallback to unverified exported JSON.
            Verify(GamePack.Default.Read("metadata/passiveskillgraph.psg"),
                GamePack.Default.Read("metadata/alternateskillgraphs/customascendancypassiveskillgraph.psg"), className);
        }
        catch (AscendancyRuleException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            throw new AscendancyRuleException($"{className} installed-graph verification failed: " + ex.Message);
        }
    }
}
