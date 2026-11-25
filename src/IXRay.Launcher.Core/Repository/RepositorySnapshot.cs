using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;

namespace IXRay.Launcher.Core.Repository;

public sealed class RepositorySnapshot
{
    public DateTimeOffset FetchedAt { get; set; }
    public PlatformsRoot Platforms { get; set; } = new();
    public PackagesRoot Packages { get; set; } = new();
    public BuildsRoot Builds { get; set; } = new();
}

public sealed record RepositoryResult(RepositorySnapshot? Snapshot, LocalizedText Text, bool FromCache = false)
{
    public string Message => Text.ToString();
}
