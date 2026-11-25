using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Repository;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Collections;

public static class CollectionPlanner
{
    public static CollectionPlan Create(GameProfile profile, BuildInfo build, string version, IReadOnlyList<PackageInfo> catalog,
        string engineVersion, IReadOnlyList<InstalledAddon> installed)
    {
        if (string.IsNullOrWhiteSpace(build.Id) || string.IsNullOrWhiteSpace(engineVersion)
            || !CatalogQuery.SupportsGame(build.SupportedGameIds, profile.GameId))
            throw L("CollectionGameOrEngineRequired").AsException(message => new IOException(message));
        var selected = build.Versions.FirstOrDefault(v => v.Version == version)
            ?? throw (L("CollectionVersionMissing") + version).AsException(message => new IOException(message));
        if (!EngineCompatibilityService.SupportsEngine(selected.EngineSupport ?? build.EngineSupport, engineVersion))
            throw L("CollectionEngineMismatch").AsException(message => new IOException(message));
        if (selected.Packages.Count == 0) throw L("TheCollectionDoesNotListAnyAddOns").AsException(message => new IOException(message));
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in selected.Packages)
        {
            if (string.IsNullOrWhiteSpace(reference.Id)) throw L("TheCollectionContainsAnEmptyAddOnId").AsException(message => new IOException(message));
            if (pins.TryGetValue(reference.Id, out var prior) && prior != reference.Version)
                throw (L("CollectionConflictingVersionPins") + reference.Id).AsException(message => new IOException(message));
            pins[reference.Id] = reference.Version;
        }
        var states = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CollectionPackage>();
        void Visit(string id)
        {
            if (states.TryGetValue(id, out var state))
            {
                if (state == 1) throw (L("CircularAddOnDependency") + id).AsException(message => new IOException(message));
                return;
            }
            states[id] = 1;
            var package = catalog.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw (L("CollectionAddOnMissing") + id).AsException(message => new IOException(message));
            if (!CatalogQuery.PackageSupportsGame(package, profile.GameId))
                throw (L("CollectionAddOnGameMismatch") + id).AsException(message => new IOException(message));
            var existing = installed.FirstOrDefault(a => a.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase));
            bool Compatible(PackageVersion candidate) => PackagePlatformResolver.VersionSupportsGame(package, candidate, profile.GameId)
                && EngineCompatibilityService.SupportsEngine(candidate.EngineSupport ?? package.EngineSupport, engineVersion);
            PackageVersion? payloadVersion;
            if (pins.TryGetValue(id, out var pinned) && !string.IsNullOrWhiteSpace(pinned))
                payloadVersion = package.Versions.FirstOrDefault(v => v.Version == pinned && Compatible(v));
            else
                payloadVersion = existing is null ? null : package.Versions.FirstOrDefault(v => v.Version == existing.Version && Compatible(v));
            payloadVersion ??= pins.TryGetValue(id, out pinned) && !string.IsNullOrWhiteSpace(pinned) ? null
                : CatalogQuery.LatestPackageVersion(package, profile.GameId, engineVersion);
            if (payloadVersion is null) throw (L("RequiredAddOnVersionUnavailable") + id + " " + (pinned ?? "")).AsException(message => new IOException(message));
            if (existing is not null && ((existing.Version != payloadVersion.Version && existing.Origin != "collection:" + build.Id) || !existing.GameId.Equals(profile.GameId, StringComparison.OrdinalIgnoreCase)))
                throw L("CollectionVersionConflict", id, existing.Version, payloadVersion.Version).AsException(message => new IOException(message));
            var platform = PackagePlatformResolver.ResolveForGame(package, payloadVersion, profile.GameId)!;
            foreach (var dependency in platform.Dependencies) Visit(dependency);
            result.Add(new(package, payloadVersion, platform, existing));
            states[id] = 2;
        }
        foreach (var reference in selected.Packages) Visit(reference.Id);
        return new(build.Id, build.Name, selected.Version, result);
    }
}
