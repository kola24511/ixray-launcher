using System.Text.Json;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Repository;
using SharpCompress.Common;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

public sealed class AddonService(HttpClient http, string dataDirectory)
{
    public const string ReceiptName = ".ixray-package.json";
    private readonly ManagedFiles files = new(dataDirectory);

    private (string Active, string Inactive) Paths(GameProfile profile)
    {
        var root = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var active = Path.Combine(root, "addons");
        var inactive = Path.Combine(root, "inactive-addons");
        files.RequireOwned(Path.Combine(active, ".check"));
        files.RequireOwned(Path.Combine(inactive, ".check"));
        return (active, inactive);
    }

    public IReadOnlyList<InstalledAddon> GetInstalled(GameProfile profile)
    {
        var profileRoot = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        if (new CollectionTransaction(dataDirectory, profileRoot).IsPending)
        {
            using var recoveryLease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        }
        var paths = Paths(profile);
        var result = new List<InstalledAddon>();
        foreach (var (root, enabled) in new[] { (paths.Active, true), (paths.Inactive, false) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!enabled && Path.GetFileName(directory).EndsWith(".preparing", StringComparison.OrdinalIgnoreCase)) continue;
                if (ReadInstalledAddon(directory, enabled) is not { } addon) continue;
                if (result.Any(item => item.PackageId.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)))
                    throw (L("DuplicateInstalledAddOn") + addon.PackageId).AsException(message => new IOException(message));
                result.Add(addon);
            }
        }
        return result;
    }

    internal InstalledAddon? ReadInstalledAddon(string directory, bool enabled)
    {
        var receipt = Path.Combine(directory, ReceiptName);
        if (!File.Exists(receipt)) return null;
        files.RequireOwned(receipt);
        if (File.GetAttributes(receipt).HasFlag(FileAttributes.ReparsePoint))
            throw L("TheAddOnRecordMustBeARegularFile").AsException(message => new IOException(message));
        InstalledAddon addon;
        try { addon = JsonSerializer.Deserialize<InstalledAddon>(File.ReadAllText(receipt)) ?? throw new JsonException(); }
        catch (JsonException exception) { throw (L("TheAddOnRecordIsCorrupt") + receipt).AsException(message => new IOException(message, exception)); }
        AddonNames.RequireSegment(addon.FolderName);
        if (string.IsNullOrWhiteSpace(addon.PackageId) || string.IsNullOrWhiteSpace(addon.Version)
            || !string.Equals(Path.GetFileName(directory), enabled ? addon.FolderName : AddonNames.Hash(addon.PackageId), StringComparison.OrdinalIgnoreCase))
            throw (L("TheAddOnRecordDoesNotMatchItsFolder") + directory).AsException(message => new IOException(message));

        return addon with
        {
            PackageId = AddonNames.CanonicalPackageId(addon.PackageId),
            StoredPackageId = addon.PackageId, Directory = directory, IsEnabled = enabled,
            SharedPayloadDirectory = addon.SharedPayload is { } reference ? ResolveSharedPayload(reference) : null,
            Dependencies = addon.Dependencies?.Select(AddonNames.CanonicalPackageId).ToList() ?? [],
            Conflicts = addon.Conflicts?.Select(AddonNames.CanonicalPackageId).ToList() ?? []
        };
    }

    public async Task<InstalledAddon> InstallAsync(GameProfile profile, IReadOnlyList<PackageInfo> catalog, string packageId, string engineVersion,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default, string? requestedVersion = null,
        bool sharedPayload = false, bool cachedOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var (package, version, platform) = ResolveSource(profile, catalog, packageId, engineVersion, requestedVersion);
        var installed = GetInstalled(profile);
        var existing = installed.FirstOrDefault(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && (requestedVersion is null || existing.Version == version.Version)) return existing;

        var previousIdentity = existing is null ? null : CollectionSourceIdentity.Capture(existing.Directory);
        var payload = await new AddonCacheService(http, dataDirectory).PrepareAsync(package, version, platform, progress, cancellationToken,
            cachedOnly: cachedOnly);
        var addon = Describe(profile, package, version, platform, catalog, payload.FolderName, existing?.Origin ?? "manual") with
        {
            ComponentFolders = payload.GetComponentFolders(), GitCommit = payload.GitCommit
        };
        if (sharedPayload) addon = ReferencePayload(addon, payload);
        return existing is null
            ? await PublishDisabledAsync(profile, payload, addon, package.Name, progress, cancellationToken)
            : await ReplaceInstalledAsync(profile, catalog, installed, existing, addon, payload, previousIdentity!,
                engineVersion, progress, cancellationToken);
    }

    public Task<GitRemoteBranches> GetGitBranchesAsync(string url, CancellationToken cancellationToken = default)
        => new GitAddonCache(http, dataDirectory).GetRemoteBranchesAsync(url, cancellationToken);

    public async Task<InstalledAddon> ImportFromGitAsync(GameProfile profile, string url, string? gitRef = null,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var cache = new GitAddonCache(http, dataDirectory);
        var (source, name) = await cache.ResolveLocalSourceAsync(url, gitRef, progress, cancellationToken);
        var platform = new PackagePlatform { GameId = profile.GameId, Sources = [source] };
        var payload = await cache.PrepareAsync(new PackageInfo { Id = name, Name = name }, platform,
            progress, cancellationToken, cachedOnly: false, refresh: false);
        var addon = new InstalledAddon
        {
            PackageId = "local." + AddonNames.Hash(payload.FolderName.ToUpperInvariant()),
            FolderName = payload.FolderName, Version = InstalledAddon.LocalOrigin, GameId = profile.GameId, Origin = InstalledAddon.LocalOrigin,
            GitCommit = payload.GitCommit, LocalGitSource = source, ComponentFolders = payload.GetComponentFolders()
        };
        RequireLocalFoldersAvailable(addon, GetInstalled(profile), Paths(profile).Active);
        return await PublishDisabledAsync(profile, payload, addon, addon.FolderName, progress, cancellationToken);
    }

    private async Task<InstalledAddon> PublishDisabledAsync(GameProfile profile, AddonPayload payload, InstalledAddon addon,
        string displayName, IProgress<LaunchProgress>? progress, CancellationToken cancellationToken)
    {
        var paths = Paths(profile);
        Directory.CreateDirectory(paths.Inactive);
        var destination = Path.Combine(paths.Inactive, AddonNames.Hash(addon.PackageId));
        files.RequireOwned(Path.Combine(destination, ".check"));
        if (Directory.Exists(destination) || File.Exists(destination)) throw L("AddOnInstallationFolderInUse").AsException(message => new IOException(message));
        var staging = destination + ".preparing";
        files.DeleteTree(staging);
        try
        {
            await StagePayloadAsync(addon, payload, staging, progress, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(staging, ReceiptName), JsonSerializer.Serialize(addon), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            progress?.Report(new(L("AddOnDownloadedAndInstalled") + displayName, 100));
            return addon with { Directory = destination };
        }
        catch (SharpCompressException exception)
        {
            throw L("CouldNotExtractThe7zArchive", LocalizedText.Describe(exception)).AsException(message => new IOException(message, exception));
        }
        finally { files.DeleteTree(staging); }
    }

    public async Task<bool> UpdateFromGitAsync(GameProfile profile, IReadOnlyList<PackageInfo> catalog, string packageId,
        string engineVersion, IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var installed = GetInstalled(profile);
        var existing = installed.FirstOrDefault(addon => addon.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
            ?? throw L("TheAddOnIsNotInstalledInThisProfile").AsException(message => new IOException(message));
        var (package, version, platform) = existing.ToLocalGitPackage() is { } local
            ? (local, local.Versions[0], local.Versions[0].Platforms[0])
            : ResolveSource(profile, catalog, packageId, engineVersion, existing.Version);
        if (!platform.Sources.Any(source => source.IsGit)) throw L("TheAddOnHasNoGitSource").AsException(message => new IOException(message));
        var previousIdentity = CollectionSourceIdentity.Capture(existing.Directory);
        var payload = await new AddonCacheService(http, dataDirectory).PrepareAsync(
            package, version, platform, progress, cancellationToken, refreshGit: true);
        if (existing.GitCommit == payload.GitCommit && existing.Version == version.Version) return false;

        var updated = Describe(profile, package, version, platform, catalog, payload.FolderName, existing.Origin) with
        {
            ComponentFolders = payload.GetComponentFolders(), GitCommit = payload.GitCommit, LocalGitSource = existing.LocalGitSource
        };
        if (existing.SharedPayload is not null) updated = ReferencePayload(updated, payload);
        await ReplaceInstalledAsync(profile, catalog, installed, existing, updated, payload, previousIdentity,
            engineVersion, progress, cancellationToken);
        return true;
    }

    private async Task<InstalledAddon> ReplaceInstalledAsync(GameProfile profile, IReadOnlyList<PackageInfo> catalog,
        IReadOnlyList<InstalledAddon> installed, InstalledAddon existing, InstalledAddon update, AddonPayload payload,
        string previousIdentity, string engineVersion, IProgress<LaunchProgress>? progress, CancellationToken cancellationToken)
    {
        var paths = Paths(profile);
        var updated = update with { IsEnabled = existing.IsEnabled, Directory = existing.Directory };
        if (existing.LocalGitSource is not null)
            RequireLocalFoldersAvailable(updated, installed.Where(addon => addon != existing), paths.Active, existing.Directory);
        if (existing.IsEnabled)
            Validate(updated, profile, engineVersion, installed.Where(addon => addon.IsEnabled).ToList(), paths.Active, catalog);

        var profileRoot = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var stageRelative = "collection-staging/" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(profileRoot, stageRelative);
        var transaction = new CollectionTransaction(dataDirectory, profileRoot);
        var destination = existing.IsEnabled ? Path.Combine(paths.Active, updated.FolderName)
            : Path.Combine(paths.Inactive, AddonNames.Hash(updated.PackageId));
        try
        {
            var ready = Path.Combine(stage, "updated");
            await StagePayloadAsync(updated, payload, ready, progress, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(ready, ReceiptName), JsonSerializer.Serialize(updated), cancellationToken);
            progress?.Report(new(L("ApplyingTheAddOnVersion")));
            transaction.Apply(stageRelative,
                [
                    new(Path.GetRelativePath(profileRoot, existing.Directory), stageRelative + "/previous", Identity: previousIdentity),
                    new(stageRelative + "/updated", Path.GetRelativePath(profileRoot, destination))
                ], progress: null, cancellationToken);
            return updated with { Directory = destination };
        }
        finally { if (!transaction.IsPending) files.DeleteTree(stage); }
    }

    private Task StagePayloadAsync(InstalledAddon addon, AddonPayload payload, string destination,
        IProgress<LaunchProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (addon.SharedPayload is not null)
        {
            files.RequireOwned(Path.Combine(destination, ".check"));
            Directory.CreateDirectory(destination);
            return Task.CompletedTask;
        }

        progress?.Report(new(L("PreparingProfileAddOn")));
        return files.CopyPreparedTreeAsync(payload.Directory, destination,
            progress is null ? null : percent => progress.Report(new(L("CopyingAddOnFiles", percent), percent)),
            cancellationToken);
    }

    private InstalledAddon ReferencePayload(InstalledAddon addon, AddonPayload payload)
    {
        var reference = Path.GetRelativePath(dataDirectory, payload.Directory).Replace('\\', '/');
        return addon with { SharedPayload = reference, SharedPayloadDirectory = ResolveSharedPayload(reference) };
    }

    private string ResolveSharedPayload(string reference)
    {
        var parts = reference.Split('/', '\\');
        foreach (var part in parts) AddonNames.RequireSegment(part);
        var valid = parts switch
        {
            ["addon-cache", var archive, "payload"] => IsHash(archive, 64),
            ["addon-git", "repositories", var repository, "snapshots", var revision, ..] =>
                IsHash(repository, 64) && IsRevision(revision),
            ["addon-git", var gitReference, var revision, ..] => IsHash(gitReference, 64) && IsRevision(revision),
            _ => false
        };
        if (!valid) throw L("InvalidAddOnCacheReference").AsException(message => new IOException(message));
        var directory = Path.GetFullPath(Path.Combine(dataDirectory, Path.Combine(parts)));
        files.RequireOwned(Path.Combine(directory, ".check"));
        return directory;

        static bool IsHash(string value, int length) => value.Length == length && value.All(Uri.IsHexDigit);
        static bool IsRevision(string value) => IsHash(value, 40) || IsHash(value, 64);
    }

    private static (PackageInfo Package, PackageVersion Version, PackagePlatform Platform) ResolveSource(
        GameProfile profile, IReadOnlyList<PackageInfo> catalog, string packageId, string engineVersion, string? requestedVersion = null)
    {
        var package = catalog.FirstOrDefault(p => p.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase))
            ?? throw L("TheAddOnIsMissingFromTheCatalog").AsException(message => new IOException(message));
        if (string.IsNullOrWhiteSpace(engineVersion)) throw L("SelectEngineBeforeInstallingAddOns").AsException(message => new IOException(message));
        if (!CatalogQuery.PackageSupportsGame(package, profile.GameId)) throw L("AddOnGameMismatch").AsException(message => new IOException(message));
        var version = CatalogQuery.CompatiblePackageVersions(package, profile.GameId, engineVersion)
            .FirstOrDefault(candidate => requestedVersion is null || candidate.Version == requestedVersion)
            ?? throw L("NoCompatibleAddOnVersion").AsException(message => new IOException(message));
        var platform = PackagePlatformResolver.ResolveForGame(package, version, profile.GameId)
            ?? throw L("NoAddOnSourceIsConfiguredForThisGame").AsException(message => new IOException(message));
        return (package, version, platform);
    }

    public static bool IsSupportedArchive(string path)
        => IsSevenZip(path) || Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsSevenZip(string path)
        => Path.GetExtension(path).Equals(".7z", StringComparison.OrdinalIgnoreCase);

    public Task<InstalledAddon> ImportAsync(GameProfile profile, string sourcePath,
        CancellationToken cancellationToken = default, IProgress<LaunchProgress>? progress = null)
        => ImportAsync(profile, sourcePath, cancellationToken, progress, expectedMultiplatformRoot: null);

    internal async Task<InstalledAddon> ImportAsync(GameProfile profile, string sourcePath, CancellationToken cancellationToken,
        IProgress<LaunchProgress>? progress, string? expectedMultiplatformRoot)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        var isFolder = Directory.Exists(source);
        if (!isFolder && !IsSupportedArchive(source))
            throw L("ChooseAddOnFolderOrArchive").AsException(message => new IOException(message));
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw L("ChooseAddOnSourceWithoutLink").AsException(message => new IOException(message));

        var fallbackName = isFolder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var (active, inactive) = Paths(profile);
        var staging = Path.Combine(inactive, Guid.NewGuid().ToString("N") + ".preparing");
        var raw = Path.Combine(staging, "payload");
        files.RequireOwned(raw);
        try
        {
            if (isFolder) await files.CopyTreeAsync(source, raw, cancellationToken);
            else
            {
                Directory.CreateDirectory(raw);
                if (IsSevenZip(source))
                    await AddonCacheService.ExtractSevenZipAsync(source, raw, fallbackName, progress, cancellationToken);
                else
                {
                    progress?.Report(new(L("ExtractingAddOnFormat", fallbackName)));
                    await AddonCacheService.ExtractZipAsync(source, raw, cancellationToken);
                }
            }

            progress?.Report(new(L("PreparingAddOnFormat", fallbackName)));
            var (directory, folderName) = AddonCacheService.DetectPayload(raw, new PackageInfo { Id = fallbackName, FolderName = fallbackName }, expectedMultiplatformRoot);
            if (directory != raw)
            {
                var name = Path.GetFileName(directory);
                if (!name.Equals("gamedata", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("ixr_addons", StringComparison.OrdinalIgnoreCase))
                    folderName = AddonNames.RequireSegment(name);
            }
            var payload = new AddonPayload(directory, folderName);
            var addon = new InstalledAddon
            {
                PackageId = "local." + AddonNames.Hash(folderName.ToUpperInvariant()),
                GameId = profile.GameId, FolderName = folderName, Version = InstalledAddon.LocalOrigin,
                Origin = InstalledAddon.LocalOrigin, ComponentFolders = payload.GetComponentFolders()
            };

            RequireLocalFoldersAvailable(addon, GetInstalled(profile), active);

            var destination = Path.Combine(inactive, AddonNames.Hash(addon.PackageId));
            files.RequireOwned(Path.Combine(destination, ".check"));
            if (Directory.Exists(destination) || File.Exists(destination))
                throw L("AddOnInstallationFolderInUse").AsException(message => new IOException(message));
            await File.WriteAllTextAsync(Path.Combine(directory, ReceiptName), JsonSerializer.Serialize(addon), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(directory, destination);
            return addon with { Directory = destination };
        }
        catch (SharpCompressException exception)
        {
            throw L("CouldNotExtractThe7zArchive", LocalizedText.Describe(exception)).AsException(message => new IOException(message, exception));
        }
        finally { files.DeleteTree(staging); }
    }

    private static void RequireLocalFoldersAvailable(InstalledAddon addon, IEnumerable<InstalledAddon> installed, string active,
        string? replacing = null)
    {
        var names = addon.ComponentFolders.Append(addon.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (installed.Any(item => item.ComponentFolders.Append(item.FolderName).Any(names.Contains))
            || (Directory.Exists(active) && Directory.EnumerateDirectories(active).Any(path =>
                !string.Equals(path, replacing, StringComparison.OrdinalIgnoreCase) && names.Contains(Path.GetFileName(path)))))
            throw L("AddOnFolderAlreadyInProfile").AsException(message => new IOException(message));
    }

    public void SetEnabled(GameProfile profile, IReadOnlyList<PackageInfo> catalog, string packageId, bool enabled, string engineVersion)
    {
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var all = GetInstalled(profile);
        var addon = all.FirstOrDefault(a => a.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
            ?? throw L("DownloadTheAddOnFirst").AsException(message => new IOException(message));
        if (addon.IsEnabled == enabled) return;
        var paths = Paths(profile);
        if (enabled)
        {
            Validate(addon, profile, engineVersion, all.Where(a => a.IsEnabled).ToList(), paths.Active, catalog);
            var definition = catalog.FirstOrDefault(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase));
            var aliases = (definition is null ? new[] { addon.FolderName, addon.PackageId } : AddonNames.Aliases(definition).Append(addon.FolderName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(paths.Active) && Directory.EnumerateDirectories(paths.Active).Any(dir => aliases.Contains(Path.GetFileName(dir))))
                throw L("AddOnAlreadyManuallyInstalled").AsException(message => new IOException(message));
            Directory.CreateDirectory(paths.Active);
        }
        else
        {
            var dependent = all.FirstOrDefault(a => a.IsEnabled && a.Dependencies.Contains(addon.PackageId, StringComparer.OrdinalIgnoreCase));
            if (dependent is not null) throw (L("DisableTheDependentAddOnFirst") + dependent.PackageId).AsException(message => new IOException(message));
            Directory.CreateDirectory(paths.Inactive);
        }
        // Moving the folder also moves its receipt, so use the ID written on disk.
        var destination = enabled ? Path.Combine(paths.Active, addon.FolderName)
            : Path.Combine(paths.Inactive, AddonNames.Hash(addon.StoredPackageId ?? addon.PackageId));
        files.RequireOwned(Path.Combine(destination, ".check"));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw (L("ManualAddOnFolderInUse") + destination).AsException(message => new IOException(message));
        Directory.Move(addon.Directory, destination);
    }

    public void Remove(GameProfile profile, string packageId)
    {
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var addon = GetInstalled(profile).FirstOrDefault(a => a.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
            ?? throw L("TheAddOnIsNotInstalledInThisProfile").AsException(message => new IOException(message));
        if (addon.IsEnabled) throw L("DisableTheAddOnBeforeDeletingIt").AsException(message => new IOException(message));
        var trash = Path.Combine(new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile), "removed-addons");
        files.RequireOwned(Path.Combine(trash, ".check"));
        Directory.CreateDirectory(trash);
        // The atomic rename commits removal. A locked file can delay garbage collection,
        // but cannot leave a partial installed addon or prevent reinstalling it.
        Directory.Move(addon.Directory, Path.Combine(trash, Guid.NewGuid().ToString("N")));
        foreach (var pending in Directory.EnumerateDirectories(trash))
        {
            if (!Guid.TryParseExact(Path.GetFileName(pending), "N", out _)) continue;
            try { files.DeleteTree(pending); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<InstalledAddon> ValidateForLaunch(GameProfile profile, string engineVersion, IReadOnlyList<PackageInfo>? catalog = null)
        => ValidateForLaunch(profile, engineVersion, catalog, GetInstalled(profile));

    internal IReadOnlyList<InstalledAddon> ValidateForLaunch(GameProfile profile, string engineVersion,
        IReadOnlyList<PackageInfo>? catalog, IReadOnlyList<InstalledAddon> installed)
    {
        var paths = Paths(profile);
        var active = installed.Where(addon => addon.IsEnabled).ToList();
        foreach (var addon in active) Validate(addon, profile, engineVersion, active, paths.Active, catalog ?? []);
        return active;
    }

    public static IReadOnlySet<string> GetDeclaredConflictIds(string packageId, IReadOnlyList<PackageInfo> catalog,
        IEnumerable<InstalledAddon> installed)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in catalog) AddConflicts(package.Id, package.Conflicts);
        foreach (var addon in installed) AddConflicts(addon.PackageId, addon.Conflicts);
        ids.Remove(packageId);
        return ids;

        void AddConflicts(string id, IReadOnlyList<string>? conflicts)
        {
            if (conflicts is null || conflicts.Count == 0) return;
            if (id.Equals(packageId, StringComparison.OrdinalIgnoreCase)) ids.UnionWith(conflicts);
            else if (conflicts.Contains(packageId, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
        }
    }

    internal static InstalledAddon Describe(GameProfile profile, PackageInfo package, PackageVersion version, PackagePlatform platform,
        IReadOnlyList<PackageInfo> catalog, string folderName, string origin = "manual") => new()
    {
        PackageId = package.Id, Version = version.Version, GameId = profile.GameId, FolderName = folderName, Origin = origin,
        EngineSupport = version.EngineSupport ?? package.EngineSupport,
        Dependencies = platform.Dependencies.ToList(), Conflicts = package.Conflicts?.ToList() ?? [],
        ConflictFolderNames = ConflictFolders(catalog, GetDeclaredConflictIds(package.Id, catalog, []))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
    };
    internal static void Validate(InstalledAddon addon, GameProfile profile, string engineVersion, IReadOnlyList<InstalledAddon> active,
        string activeRoot, IReadOnlyList<PackageInfo> catalog)
    {
        if (addon.SharedPayload is not null && !Directory.Exists(addon.ContentDirectory))
            throw (L("SharedAddOnFilesMissing") + addon.PackageId).AsException(message => new IOException(message));
        if (!addon.GameId.Equals(profile.GameId, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(engineVersion) || !EngineCompatibilityService.SupportsEngine(addon.EngineSupport, engineVersion))
            throw (L("AddOnGameOrEngineMismatch") + addon.PackageId).AsException(message => new IOException(message));
        var current = catalog.FirstOrDefault(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase));
        if (current is not null)
        {
            var version = current.Versions.FirstOrDefault(v => v.Version == addon.Version);
            if (!CatalogQuery.PackageSupportsGame(current, profile.GameId) || version is null
                || !PackagePlatformResolver.VersionSupportsGame(current, version, profile.GameId)
                || !EngineCompatibilityService.SupportsEngine(version.EngineSupport ?? current.EngineSupport, engineVersion))
                throw (L("InstalledAddOnVersionUnsupported") + addon.PackageId).AsException(message => new IOException(message));
        }
        foreach (var dependency in addon.Dependencies)
            if (!active.Any(a => a.PackageId.Equals(dependency, StringComparison.OrdinalIgnoreCase)))
                throw L("EnableAddOnDependenciesFirst", addon.PackageId, dependency).AsException(message => new IOException(message));
        var conflictIds = GetDeclaredConflictIds(addon.PackageId, catalog, active.Append(addon));
        var addonFolders = addon.ComponentFolders.Append(addon.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var other in active.Where(a => !a.PackageId.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)))
        {
            if (other.ComponentFolders.Append(other.FolderName).Any(addonFolders.Contains))
                throw L("PackagesUseTheSameAddOnFolderAnd", addon.PackageId, other.PackageId).AsException(message => new IOException(message));
            if (conflictIds.Contains(other.PackageId))
                throw L("AddOnConflictAnd", addon.PackageId, other.PackageId).AsException(message => new IOException(message));
        }
        if (!Directory.Exists(activeRoot)) return;
        var conflictingNames = addon.ConflictFolderNames.Concat(ConflictFolders(catalog, conflictIds))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(activeRoot))
        {
            foreach (var directory in Directory.EnumerateDirectories(activeRoot))
            {
                if (string.Equals(directory, addon.Directory, StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileName(directory);
                if (conflictingNames.Contains(name) || addon.ComponentFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw (L("ConflictWithTheAddOnInFolder") + directory).AsException(message => new IOException(message));
            }
        }
    }

    private static IEnumerable<string> ConflictFolders(IReadOnlyList<PackageInfo> catalog, IReadOnlySet<string> conflictIds)
        => catalog.Where(package => conflictIds.Contains(package.Id)).SelectMany(AddonNames.Aliases);
}
