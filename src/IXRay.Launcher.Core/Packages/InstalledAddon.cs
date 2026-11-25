using System.Text.Json.Serialization;
using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core.Packages;

public sealed record InstalledAddon
{
    public const string LocalOrigin = "local";

    public string PackageId { get; init; } = "";
    public string Version { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GitCommit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageSource? LocalGitSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SharedPayload { get; init; }
    public string GameId { get; init; } = "";
    public string FolderName { get; init; } = "";
    public string Origin { get; init; } = "manual";
    public List<string> ComponentFolders { get; init; } = [];
    public EngineSupport? EngineSupport { get; init; }
    public List<string> Dependencies { get; init; } = [];
    public List<string> Conflicts { get; init; } = [];
    public List<string> ConflictFolderNames { get; init; } = [];
    [JsonIgnore] public bool IsEnabled { get; init; }
    [JsonIgnore] public string Directory { get; init; } = "";
    internal string? StoredPackageId { get; init; }
    [JsonIgnore] internal string? SharedPayloadDirectory { get; init; }
    [JsonIgnore] public string ContentDirectory => SharedPayloadDirectory ?? Directory;

    public PackageInfo? ToLocalGitPackage()
        => Origin == LocalOrigin && LocalGitSource is { IsGit: true } source
            ? new PackageInfo
            {
                Id = PackageId, Name = FolderName,
                SupportedGameIds = [GameId],
                Versions = [new() { Version = Version, Platforms = [new() { GameId = GameId, Sources = [source] }] }]
            }
            : null;
}
