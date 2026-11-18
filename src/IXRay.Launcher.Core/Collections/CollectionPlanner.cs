using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Repository;

namespace IXRay.Launcher.Core.Collections;

public static class CollectionPlanner
{
    public static CollectionPlan Create(GameProfile profile, BuildInfo build, string version, IReadOnlyList<PackageInfo> catalog,
        string engineVersion, IReadOnlyList<InstalledAddon> installed)
    {
        if (string.IsNullOrWhiteSpace(build.Id) || string.IsNullOrWhiteSpace(engineVersion)
            || !CatalogQuery.SupportsGame(build.SupportedGameIds, profile.GameId))
            throw new IOException("Сборка не поддерживает игру профиля или движок не выбран");
        var selected = build.Versions.FirstOrDefault(v => v.Version == version)
            ?? throw new IOException("Версия сборки отсутствует в каталоге: " + version);
        if (!EngineCompatibilityService.SupportsEngine(selected.EngineSupport ?? build.EngineSupport, engineVersion))
            throw new IOException("Сборка несовместима с выбранной версией движка");
        if (selected.Packages.Count == 0) throw new IOException("В сборке не указаны аддоны");
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in selected.Packages)
        {
            if (string.IsNullOrWhiteSpace(reference.Id)) throw new IOException("В сборке указан пустой ID аддона");
            if (pins.TryGetValue(reference.Id, out var prior) && prior != reference.Version)
                throw new IOException("В сборке указаны разные версии одного аддона: " + reference.Id);
            pins[reference.Id] = reference.Version;
        }
        var states = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CollectionPackage>();
        void Visit(string id)
        {
            if (states.TryGetValue(id, out var state))
            {
                if (state == 1) throw new IOException("Циклическая зависимость аддонов: " + id);
                return;
            }
            states[id] = 1;
            var package = catalog.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new IOException("В каталоге не найден аддон сборки или зависимость: " + id);
            if (!CatalogQuery.PackageSupportsGame(package, profile.GameId))
                throw new IOException("Аддон сборки не поддерживает игру профиля: " + id);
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
            if (payloadVersion is null) throw new IOException("Нет требуемой совместимой версии аддона: " + id + " " + (pinned ?? ""));
            if (existing is not null && ((existing.Version != payloadVersion.Version && existing.Origin != "collection:" + build.Id) || !existing.GameId.Equals(profile.GameId, StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"Конфликт версий: {id}, в профиле {existing.Version}, сборке требуется {payloadVersion.Version}. Существующие файлы сохранены.");
            var platform = PackagePlatformResolver.ResolveForGame(package, payloadVersion, profile.GameId)!;
            foreach (var dependency in platform.Dependencies) Visit(dependency);
            result.Add(new(package, payloadVersion, platform, existing));
            states[id] = 2;
        }
        foreach (var reference in selected.Packages) Visit(reference.Id);
        return new(build.Id, build.Name, selected.Version, result);
    }
}
