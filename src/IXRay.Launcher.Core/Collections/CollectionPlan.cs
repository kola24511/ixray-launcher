using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Collections;

public sealed record CollectionPackage(PackageInfo Package, PackageVersion Version, PackagePlatform Platform, InstalledAddon? Existing)
{
    public bool NeedsPayload => Existing is null || Existing.Version != Version.Version;
}
public sealed record CollectionPlan(string BuildId, string Name, string Version, IReadOnlyList<CollectionPackage> Packages);
