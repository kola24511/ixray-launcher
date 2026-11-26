using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record ProfileEngineScope
{
    public string DirectoryName { get; }

    public LocalizedText Label { get; }

    private ProfileEngineScope(string directoryName, LocalizedText label)
    {
        DirectoryName = directoryName;
        Label = label;
    }

    internal static bool IsEngineDirectoryName(string name)
        => Regex.IsMatch(name, @"\A(?:release|local|actions)-[a-z0-9][a-z0-9._-]{0,39}[a-z0-9]\z", RegexOptions.CultureInvariant);

    public static ProfileEngineScope? ForEngine(GameProfile profile, EngineRelease? release, LocalEngineBuild? localBuild)
    {
        if (profile.ActionsEngine is { } actions)
            return new("actions-" + Hash(actions.CacheKey), actions.DisplayName);
        if (localBuild is not null)
        {
            if (localBuild.GetGameFiles(profile.GameId) is null) return null;
            var label = SafeLabel(localBuild.Version);
            return new("local-" + (label is null ? "" : label + "-") + Hash(localBuild.Id + "\0" + localBuild.Version),
                L("LogEngineLocal", $"{localBuild.Name} {localBuild.Version}".Trim()));
        }
        if (release is null || release.GameId != profile.GameId) return null;
        return new("release-" + (SafeLabel(release.Tag) ?? Hash(release.Tag)), L("LogEngineRelease", release.Tag));
    }

    private static string? SafeLabel(string value)
        => Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,14}[A-Za-z0-9]\z", RegexOptions.CultureInvariant)
            ? value.ToLowerInvariant() : null;

    // Keep the path short for the engine's fixed-size path buffers.
    private static string Hash(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..20];
}
