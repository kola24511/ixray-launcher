using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record ActionsEngineBuild(string CacheKey, int RunNumber, string Commit, string Version)
{
    public LocalizedText DisplayName => L("SavedBuild", RunNumber, (Commit is { Length: > 7 } sha ? sha[..7] : Commit));
}

public static class CachedActionsEngine
{
    public static LocalEngineBuild Resolve(ActionsEngineBuild build, string dataDirectory)
    {
        if (build.CacheKey is not { } key || !Regex.IsMatch(key, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant))
            throw L("InvalidSavedBuildKey").AsException(message => new InvalidDataException(message));

        var path = Path.Combine(dataDirectory, "actions-engines", key);
        new ManagedFiles(dataDirectory).RequireOwned(Path.Combine(path, ".check"));
        if (!File.Exists(Path.Combine(path, "bin", "xrEngine.exe"))
            || !File.Exists(Path.Combine(path, "fsgame.ltx"))
            || !Directory.Exists(Path.Combine(path, "gamedata")))
            throw L("SavedBuildFilesNotFound").AsException(message => new InvalidDataException(message));

        return new LocalEngineBuild
        {
            Id = key,
            Name = build.DisplayName.ToString(),
            Version = build.Version,
            GameId = "cop",
            BinariesPath = path,
            GamedataPath = Path.Combine(path, "gamedata"),
            FsConfigPath = Path.Combine(path, "fsgame.ltx")
        };
    }
}
