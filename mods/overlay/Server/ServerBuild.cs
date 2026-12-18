using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.Overlay;

internal sealed record ServerBuild(string Label, string Details)
{
    public static readonly ServerBuild Current = Read(typeof(Player).Assembly);

    static ServerBuild Read(Assembly gateway)
    {
        string config = gateway.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration is { Length: > 0 } name
            ? $"{name} configuration" : "unknown configuration";
        string version = gateway.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

        // Release packaging stamps <version>+<commit>. AssemblyVersion stays fixed for mod binding.
        Match release = Regex.Match(version, @"\A([0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?)\+([0-9a-f]{40})\z");
        if (release.Success)
            return new($"LocalExile {release.Groups[1].Value}", $"{config}  |  {release.Groups[2].Value}");

        // A development launcher may bind its checkout description to the exact Gateway it built.
        // Never infer a release from the SDK default (1.0.0) or the mod compatibility list.
        string? stamp = Environment.GetEnvironmentVariable("LOCALEXILE_PLAYTEST_BUILD");
        if (stamp is { Length: <= 200 } && gateway.Location.Length > 0)
        {
            string[] parts = stamp.Split('|');
            if (parts is [var hash, var commit, "clean" or "modified", var source]
                && Regex.IsMatch(commit, @"\A[0-9a-f]{40}\z")
                && Regex.IsMatch(source, @"\A[A-Za-z0-9_./# ()-]{1,64}\z")
                && MatchesGateway(gateway.Location, hash))
            {
                string modified = parts[2] == "modified" ? " (modified)" : "";
                return new($"LocalExile {source} @ {commit[..10]}{modified}", $"{config}  |  {parts[2]}  |  {commit}");
            }
        }
        return new("LocalExile (development build)", config);
    }

    static bool MatchesGateway(string path, string hash)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(file)) == hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
