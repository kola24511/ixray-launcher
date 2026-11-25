using System.Text.Json;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Collections;

public sealed class CollectionService(HttpClient http, string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);
    private string ProfileRoot(GameProfile profile) => new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
    private string ReceiptPath(GameProfile profile, string id)
    {
        var path = Path.Combine(ProfileRoot(profile), "collections", AddonNames.Hash(id) + ".json");
        files.RequireOwned(path);
        return path;
    }

    public IReadOnlyList<InstalledCollection> GetInstalled(GameProfile profile)
    {
        // Reading addon state also recovers an interrupted transaction under the lease.
        _ = new AddonService(http, dataDirectory).GetInstalled(profile);
        var directory = Path.Combine(ProfileRoot(profile), "collections");
        files.RequireOwned(Path.Combine(directory, ".check"));
        if (!Directory.Exists(directory)) return [];
        var result = new List<InstalledCollection>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw L("ACollectionRecordMustBeARegularFile").AsException(message => new IOException(message));
            InstalledCollection receipt;
            try { receipt = JsonSerializer.Deserialize<InstalledCollection>(File.ReadAllText(path)) ?? throw new JsonException(); }
            catch (JsonException exception) { throw (L("CorruptCollectionReceipt") + path).AsException(message => new IOException(message, exception)); }
            if (string.IsNullOrWhiteSpace(receipt.BuildId) || string.IsNullOrWhiteSpace(receipt.Version) || receipt.Packages is null
                || receipt.Packages.Count == 0 || receipt.Packages.Any(reference => reference is null)
                || Path.GetFileName(path) != AddonNames.Hash(receipt.BuildId) + ".json")
                throw (L("InvalidInstalledCollectionRecord") + path).AsException(message => new IOException(message));
            foreach (var reference in receipt.Packages)
                reference.Id = AddonNames.CanonicalPackageId(reference.Id);
            result.Add(receipt);
        }
        return result;
    }

    public IReadOnlyList<CollectionPackage> GetUndownloadedPackages(CollectionPlan plan)
    {
        var cache = new AddonCacheService(http, dataDirectory);
        return plan.Packages.Where(item => item.NeedsPayload && !cache.IsDownloaded(item.Package, item.Version, item.Platform)).ToList();
    }

    public async Task DownloadAsync(GameProfile profile, BuildInfo build, string version, IReadOnlyList<PackageInfo> catalog,
        string engineVersion, IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var installed = new AddonService(http, dataDirectory).GetInstalled(profile);
        var plan = CollectionPlanner.Create(profile, build, version, catalog, engineVersion, installed);
        var activeRoot = Path.Combine(ProfileRoot(profile), "addons");
        files.RequireOwned(Path.Combine(activeRoot, ".check"));
        ValidatePlan(profile, plan, DescribePlan(profile, plan, catalog), installed, catalog, engineVersion, activeRoot);
        var cache = new AddonCacheService(http, dataDirectory);
        foreach (var item in GetUndownloadedPackages(plan))
        {
            progress?.Report(new(L("DownloadingPackage") + item.Package.Name));
            await cache.DownloadArchivesAsync(item.Package, item.Version, item.Platform, progress, cancellationToken);
        }
    }

    public async Task<InstalledCollection> InstallAsync(GameProfile profile, BuildInfo build, string version, IReadOnlyList<PackageInfo> catalog,
        string engineVersion, IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default, bool cachedOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var addons = new AddonService(http, dataDirectory);
        var installed = addons.GetInstalled(profile);
        var originalSources = installed.ToDictionary(a => a.PackageId, CollectionSourceSnapshot.Capture, StringComparer.OrdinalIgnoreCase);
        var plan = CollectionPlanner.Create(profile, build, version, catalog, engineVersion, installed);
        var root = ProfileRoot(profile);
        var activeRoot = Path.Combine(root, "addons");
        files.RequireOwned(Path.Combine(activeRoot, ".check"));
        var descriptions = DescribePlan(profile, plan, catalog);
        ValidatePlan(profile, plan, descriptions, installed, catalog, engineVersion, activeRoot);
        void VerifySources()
        {
            var current = addons.GetInstalled(profile);
            if (current.Count != installed.Count || current.Any(addon => !originalSources.TryGetValue(addon.PackageId, out var expected)
                || CollectionSourceSnapshot.Capture(addon) != expected))
                throw L("ProfileChangedDuringCollectionPreparation").AsException(message => new IOException(message));
        }
        var stageRelative = "collection-staging/" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(root, stageRelative);
        files.RequireOwned(Path.Combine(stage, ".check"));
        Directory.CreateDirectory(stage);
        var transaction = new CollectionTransaction(dataDirectory, root);
        try
        {
            var moves = new List<CollectionMove>();
            for (var index = 0; index < plan.Packages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = plan.Packages[index];
                var description = descriptions[item.Package.Id];
                string source;
                if (!item.NeedsPayload && item.Existing is not null)
                {
                    if (item.Existing.IsEnabled) continue;
                    source = item.Existing.Directory;
                }
                else
                {
                    progress?.Report(new(L("PreparingAddOn", index + 1, plan.Packages.Count, item.Package.Name)));
                    var payload = await new AddonCacheService(http, dataDirectory).PrepareAsync(item.Package, item.Version, item.Platform, progress, cancellationToken, cachedOnly);
                    source = Path.Combine(stage, AddonNames.Hash(item.Package.Id));
                    await files.CopyTreeAsync(payload.Directory, source, cancellationToken);
                    description = description with
                    {
                        FolderName = payload.FolderName, ComponentFolders = payload.GetComponentFolders(), GitCommit = payload.GitCommit
                    };
                    descriptions[item.Package.Id] = description;
                    await File.WriteAllTextAsync(Path.Combine(source, AddonService.ReceiptName), JsonSerializer.Serialize(description), cancellationToken);
                }
                if (item.NeedsPayload && item.Existing is not null)
                    moves.Add(new(Relative(root, item.Existing.Directory), stageRelative + "/previous-" + AddonNames.Hash(item.Package.Id), Identity: originalSources[item.Package.Id].Identity));
                var destination = Path.Combine(activeRoot, description.FolderName);
                moves.Add(new(Relative(root, source), Relative(root, destination), Identity: item.Existing is not null && !item.NeedsPayload ? originalSources[item.Package.Id].Identity : null));
            }
            // Payloads can declare a native name that differs from the manifest/repository name.
            VerifySources();
            ValidatePlan(profile, plan, descriptions, installed, catalog, engineVersion, activeRoot);
            var receipt = new InstalledCollection
            {
                BuildId = build.Id, Name = build.Name, Version = plan.Version, GameId = profile.GameId, AppliedAt = DateTimeOffset.UtcNow,
                Packages = plan.Packages.Select(p => new BuildPackageReference { Id = p.Package.Id, Version = p.Version.Version }).ToList()
            };
            var stagedReceipt = Path.Combine(stage, "collection.json");
            await File.WriteAllTextAsync(stagedReceipt, JsonSerializer.Serialize(receipt), cancellationToken);
            var destinationReceipt = ReceiptPath(profile, build.Id);
            if (File.Exists(destinationReceipt)) moves.Add(new(Relative(root, destinationReceipt), stageRelative + "/previous-collection.json", true));
            moves.Add(new(Relative(root, stagedReceipt), Relative(root, destinationReceipt), true));
            progress?.Report(new(L("ApplyingCollection")));
            cancellationToken.ThrowIfCancellationRequested();
            VerifySources();
            transaction.Apply(stageRelative, moves, progress, cancellationToken);
            progress?.Report(new(L("CollectionInstalled") + build.Name, 100));
            return receipt;
        }
        finally
        {
            // A failed rollback retains its journal and staging data for the next recovery attempt.
            if (!transaction.IsPending) files.DeleteTree(stage);
        }
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static Dictionary<string, InstalledAddon> DescribePlan(GameProfile profile, CollectionPlan plan, IReadOnlyList<PackageInfo> catalog)
        => plan.Packages.ToDictionary(p => p.Package.Id,
            p => !p.NeedsPayload ? p.Existing! : AddonService.Describe(profile, p.Package, p.Version, p.Platform, catalog, AddonNames.Natural(p.Package), "collection:" + plan.BuildId),
            StringComparer.OrdinalIgnoreCase);

    private static void ValidatePlan(GameProfile profile, CollectionPlan plan, IReadOnlyDictionary<string, InstalledAddon> descriptions,
        IReadOnlyList<InstalledAddon> installed, IReadOnlyList<PackageInfo> catalog, string engineVersion, string activeRoot)
    {
        var ids = descriptions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var desired = installed.Where(a => a.IsEnabled && !ids.Contains(a.PackageId)).Concat(descriptions.Values)
            .Select(a => a with { IsEnabled = true, Directory = Path.Combine(activeRoot, a.FolderName) }).ToList();
        if (desired.GroupBy(a => a.FolderName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw L("CollectionAddOnFolderCollision").AsException(message => new IOException(message));
        foreach (var addon in desired) AddonService.Validate(addon, profile, engineVersion, desired, activeRoot, catalog);
        if (!Directory.Exists(activeRoot)) return;
        var managed = installed.Where(a => a.IsEnabled).Select(a => a.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var manual = Directory.EnumerateFileSystemEntries(activeRoot).Where(path => !managed.Contains(path)).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Packages)
        {
            var description = descriptions[item.Package.Id];
            if (AddonNames.Aliases(item.Package).Append(description.FolderName).Concat(description.ComponentFolders).Any(manual.Contains))
                throw (L("CollectionManualAddOnNameCollision") + item.Package.Name + L("ItsFilesWereKept")).AsException(message => new IOException(message));
        }
    }
}
