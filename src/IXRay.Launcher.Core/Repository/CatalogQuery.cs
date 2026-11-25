using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Repository;

public static class CatalogQuery
{
    public static bool SupportsGame(IEnumerable<string> ids, string gameId)
        => ids.Where(id => !string.IsNullOrWhiteSpace(id)).SelectMany(id => id.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Any(id => string.Equals(id, gameId, StringComparison.OrdinalIgnoreCase));

    public static bool PackageSupportsGame(PackageInfo package, string gameId)
        => package.SupportedGameIds.Count > 0
            ? SupportsGame(package.SupportedGameIds, gameId)
            : package.Versions.Any(version => PackagePlatformResolver.VersionSupportsGame(package, version, gameId));

    public static PackageVersion? LatestPackageVersion(PackageInfo package, string gameId, string engineVersion)
        => CompatiblePackageVersions(package, gameId, engineVersion).FirstOrDefault();

    public static IEnumerable<PackageVersion> CompatiblePackageVersions(PackageInfo package, string gameId, string engineVersion)
        => PackageVersionsForGame(package, gameId)
            .Where(version => EngineCompatibilityService.SupportsEngine(version.EngineSupport ?? package.EngineSupport, engineVersion));

    public static IEnumerable<PackageVersion> PackageVersionsForGame(PackageInfo package, string gameId)
        => package.Versions
            .Where(version => PackagePlatformResolver.VersionSupportsGame(package, version, gameId))
            .OrderByDescending(version => version.Version, VersionComparer.Instance);

    public static BuildVersion? LatestBuildVersion(BuildInfo build, string engineVersion)
        => build.Versions
            .Where(version => EngineCompatibilityService.SupportsEngine(version.EngineSupport ?? build.EngineSupport, engineVersion))
            .OrderBy(version => version.Version, VersionComparer.Instance).LastOrDefault();

    public static bool IsNewerVersion(string candidate, string installed)
        => VersionComparer.Instance.Compare(candidate, installed) > 0;

    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();
        public int Compare(string? left, string? right)
            => Version.TryParse(left, out var leftVersion) && Version.TryParse(right, out var rightVersion)
                ? leftVersion.CompareTo(rightVersion)
                : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
