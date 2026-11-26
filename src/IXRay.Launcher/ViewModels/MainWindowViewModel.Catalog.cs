using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using IXRay.Launcher.Core;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Repository;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private static readonly HttpClient DefaultCatalogHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient catalogHttp;
    private RepositorySnapshot? repository;
    public ObservableCollection<PlatformInfo> Games { get; } = [];
    public ObservableCollection<CatalogEntryViewModel> CatalogPackages { get; } = [];
    public ObservableCollection<CatalogEntryViewModel> CatalogBuilds { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine), nameof(ProfileEngineEmptyText))]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    private bool isCatalogLoading;
    [ObservableProperty] private LocalizedText gitUpdateStatus = "";
    [ObservableProperty] private LocalizedText catalogStatus = L("CatalogNotLoaded");
    [ObservableProperty] private string catalogSearch = "";
    [ObservableProperty]
    private CatalogPackageFilter selectedPackageFilter;

    public IReadOnlyList<PackageFilterOption> PackageFilters { get; } =
    [
        new(CatalogPackageFilter.All, L("AllLabel")),
        new(CatalogPackageFilter.Enabled, L("Enabled")),
        new(CatalogPackageFilter.Downloaded, L("Downloaded")),
        new(CatalogPackageFilter.Updates, L("UpdatesAvailable")),
        new(CatalogPackageFilter.Unsupported, L("Unsupported")),
        new(CatalogPackageFilter.NotDownloaded, L("NotDownloaded"))
    ];

    public ObservableCollection<CatalogEntryViewModel> VisibleCatalog { get; } = [];

    private void RefreshVisibleCatalog()
    {
        var rows = IsPackagesTab ? CatalogPackages.Where(row => MatchesPackageSearch(row) && MatchesPackageFilter(row))
            : IsBuildsTab ? CatalogBuilds : Enumerable.Empty<CatalogEntryViewModel>();
        SyncCatalogRows(VisibleCatalog, rows.ToArray());
        OnPropertyChanged(nameof(HasVisibleCatalog));
        OnPropertyChanged(nameof(ShowEmptyContent));
        OnPropertyChanged(nameof(EmptyTitle));
    }

    private bool MatchesPackageSearch(CatalogEntryViewModel row)
        => MatchesSearch(row.Name, row.Subtitle.Russian, row.Subtitle.English, row.Category.Russian, row.Category.English);

    private bool MatchesPackageFilter(CatalogEntryViewModel row) => SelectedPackageFilter switch
    {
        CatalogPackageFilter.Enabled => row.IsAddonEnabled,
        CatalogPackageFilter.Downloaded => (row.IsAddonInstalled || row.IsAddonCached) && !row.IsAddonEnabled,
        CatalogPackageFilter.Updates => row.HasAddonUpdate,
        CatalogPackageFilter.Unsupported => row.IsAddonUnsupported,
        CatalogPackageFilter.NotDownloaded => !row.IsAddonInstalled && !row.IsAddonCached && !row.IsAddonUnsupported,
        _ => true
    };

    partial void OnSelectedPackageFilterChanged(CatalogPackageFilter value)
    {
        if (SelectedCatalogEntry is { IsPackage: true } row && !MatchesPackageFilter(row))
            CloseCatalogDetails();
        RefreshVisibleCatalog();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogDetails), nameof(ShowApplyAddonVersion), nameof(CanApplyAddonVersion))]
    private CatalogEntryViewModel? selectedCatalogEntry;
    public bool HasCatalogDetails => SelectedCatalogEntry is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowApplyAddonVersion), nameof(CanApplyAddonVersion), nameof(SelectedAddonDownloadActionText))]
    private AddonVersionChoice? selectedAddonVersion;
    public LocalizedText SelectedAddonDownloadActionText => SelectedAddonVersion?.IsDownloaded == true ? L("Enable") : L("Download");

    public bool ShowApplyAddonVersion => SelectedCatalogEntry is { ShowAddonVersionPicker: true } row
        && SelectedAddonVersion is { } choice && choice.Version != row.InstalledVersion;

    public bool CanApplyAddonVersion => ShowApplyAddonVersion
        && SelectedCatalogEntry is { CanSelectAddonVersion: true } row
        && SelectedAddonVersion is { IsCompatible: true } choice && row.AvailableVersions.Contains(choice);

    partial void OnSelectedCatalogEntryChanged(CatalogEntryViewModel? oldValue, CatalogEntryViewModel? newValue)
    {
        var sameAddon = oldValue is not null && newValue is not null
            && oldValue.PackageId == newValue.PackageId && oldValue.ProfileId == newValue.ProfileId
            && oldValue.InstalledVersion == newValue.InstalledVersion;
        var preferredVersion = (sameAddon ? SelectedAddonVersion?.Version : null)
            ?? newValue?.InstalledVersion ?? newValue?.PreferredAddonVersion;
        SelectedAddonVersion = newValue?.AvailableVersions.FirstOrDefault(choice => choice.Version == preferredVersion)
            ?? newValue?.AvailableVersions.FirstOrDefault(choice => choice.IsCompatible)
            ?? newValue?.AvailableVersions.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenCatalogDetails(CatalogEntryViewModel entry) => SelectedCatalogEntry = entry;

    [RelayCommand]
    private void OpenConflictingAddon(string packageId)
    {
        var entry = CatalogPackages.FirstOrDefault(row => row.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase));
        if (entry is not null) OpenCatalogDetails(entry);
    }

    [RelayCommand]
    private void CloseCatalogDetails() => SelectedCatalogEntry = null;

    public bool CanImportAddon => SelectedProfile is not null
        && !IsAddonBusy && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading;
    public LocalizedText PackagesTabLabel => L("AddonsTabCount", CatalogPackages.Count(MatchesPackageSearch));
    public bool HasVisibleCatalog => IsCatalogTab && VisibleCatalog.Any();
    public bool ShowEmptyContent => IsCatalogTab && !HasVisibleCatalog;
    public LocalizedText EmptyTitle => IsCatalogLoading && repository is null ? L("LoadingCatalog")
        : SelectedProfile is null ? L("SelectAProfileToViewTheCatalog")
        : repository is null ? L("CatalogUnavailableSelectRefresh")
        : IsPackagesTab && SelectedPackageFilter != CatalogPackageFilter.All ? L("NoResultsForThisFilter")
        : L("NoResults");

    private bool CanCheckUpdates() => !IsCatalogLoading && !ShowAddonProgress && !IsPreparingGame;

    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    private Task CheckUpdatesAsync(CancellationToken cancellationToken)
        => RefreshCatalogCoreAsync(checkGit: true, cancellationToken);

    [RelayCommand]
    private Task RefreshCatalogAsync(CancellationToken cancellationToken)
        => RefreshCatalogCoreAsync(checkGit: false, cancellationToken);

    private async Task RefreshCatalogCoreAsync(bool checkGit, CancellationToken cancellationToken)
    {
        if (IsCatalogLoading || checkGit && (IsAddonBusy || !CanCheckUpdates())) return;
        IsCatalogLoading = true;
        OnPropertyChanged(nameof(CanImportAddon));
        OnPropertyChanged(nameof(EmptyTitle));
        try
        {
            var catalogs = new RepositoryService(catalogHttp, store.DirectoryPath);
            var engines = new EngineReleaseService(catalogHttp, store.DirectoryPath);
            if (!checkGit)
            {
                var cachedCatalog = catalogs.LoadCachedAsync(cancellationToken);
                var cachedEngines = engines.LoadCachedAsync(cancellationToken);
                var installed = Task.Run(() => enginePackages.GetPreparedReleases(cancellationToken), cancellationToken);
                await Task.WhenAll(cachedCatalog, cachedEngines, installed);
                installedEngineReleases = await installed;
                if (await cachedCatalog is { } cached) ApplyCatalog(cached);
                ApplyEngineReleases(await cachedEngines
                    ?? new([], installedEngineReleases.Count > 0 ? L("InstalledEngineVersions") : EngineStatus) { IsOffline = true });
            }

            var manifestTask = catalogs.LoadAsync(true, cancellationToken);
            var releasesTask = engines.LoadAsync(cancellationToken);
            if (await Task.WhenAny(manifestTask, releasesTask) == manifestTask)
            {
                ApplyCatalog(await manifestTask);
                ApplyEngineReleases(await releasesTask);
            }
            else
            {
                ApplyEngineReleases(await releasesTask);
                ApplyCatalog(await manifestTask);
            }
            if (checkGit) await CheckGitUpdatesAsync(cancellationToken);
        }
        finally
        {
            IsCatalogLoading = false;
            RebuildCatalog();
        }
    }

    private void ApplyCatalog(RepositoryResult result)
    {
        CatalogStatus = result.Text;
        if (result.Snapshot is not { } snapshot) return;
        repository = snapshot;
        var profileGame = GameId;
        Games.Clear();
        foreach (var platform in snapshot.Platforms.Platforms) Games.Add(platform);
        AddStoredGames();
        GameId = profileGame;
        SynchronizeManifestProfiles(snapshot);
        OnPropertyChanged(nameof(ActiveProfileDescription));
        RebuildEngineChoices();
        RebuildCatalog();
    }

    private async Task CheckGitUpdatesAsync(CancellationToken cancellationToken)
    {
        var catalog = repository?.Packages.Official.ToArray();
        var profiles = Profiles.ToArray();
        Status = GitUpdateStatus = L("CheckingForAddOnUpdates");
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (IsCatalogLoading && !cancellationToken.IsCancellationRequested)
                Status = GitUpdateStatus = update.Text;
        });
        var result = await Task.Run(async () =>
        {
            var packages = catalog?.ToList() ?? [];
            var errors = new List<LocalizedText>();
            var service = new AddonService(addonHttp, store.DirectoryPath);
            foreach (var profile in profiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    packages.AddRange(service.GetInstalled(profile).Select(addon => addon.ToLocalGitPackage()).OfType<PackageInfo>());
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                { errors.Add(Compose($"{UiLanguage.ProfileName(profile)} · {Describe(exception)}")); }
            }

            if (catalog is null && packages.Count == 0) errors.Add(L("UpdateCheckCatalogUnavailable"));
            var check = await new AddonCacheService(addonHttp, store.DirectoryPath)
                .CheckGitUpdatesAsync(packages, progress, cancellationToken);
            return check with { Errors = errors.Concat(check.Errors).ToArray() };
        }, cancellationToken);
        var message = L("GitSourcesChecked", result.Checked);
        if (result.Errors.Count > 0)
            message += L("ErrorsFormat", result.Errors.Count, result.Errors[0]);
        Status = GitUpdateStatus = message;
    }

    private void SynchronizeManifestProfiles(RepositorySnapshot snapshot)
    {
        if (loadFailed) return;
        var missing = ManifestProfiles.GetMissing(Profiles, snapshot.Platforms.Platforms);
        if (missing.Count > 0)
        {
            try
            {
                store.Save(Profiles.Concat(missing));
                foreach (var profile in missing) Profiles.Add(profile);
                OnPropertyChanged(nameof(HasNoProfiles));
                Status = L("ProfilesLoadedFromTheCatalog", missing.Count);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Status = L("CouldNotSaveCatalogProfiles", Describe(exception));
                return;
            }
        }
        if (SelectedProfile is null && !IsSettingsOpen)
            SelectedProfile = Profiles.FirstOrDefault();
    }

    private void AddStoredGames()
    {
        foreach (var gameId in Profiles.Select(profile => profile.GameId).Concat(Builds.SelectMany(build => build.GameFiles?.Keys.AsEnumerable() ?? new[] { build.GameId })).Distinct())
        {
            if (!Games.Any(game => game.Id == gameId))
                Games.Add(new PlatformInfo { Id = gameId, Name = gameId, Status = "unlisted" });
        }
    }

    partial void OnCatalogSearchChanged(string value)
    {
        if (SelectedCatalogEntry is { IsPackage: true } row && !MatchesPackageSearch(row))
            CloseCatalogDetails();
        RebuildCatalog();
    }
    private void RebuildCatalog()
    {
        var packages = new List<CatalogEntryViewModel>();
        var builds = new List<CatalogEntryViewModel>();
        if (SelectedProfile is { } profile)
        {
            var gameId = profile.GameId;
            var engine = GetEngineVersion(profile);
            var profileIdle = !IsAddonBusy && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading;
            IReadOnlyList<InstalledAddon> installedAddons = [];
            IReadOnlyList<InstalledCollection> installedCollections = [];
            var addonReadFailed = false;
            var collectionReadFailed = false;
            try { installedAddons = new AddonService(addonHttp, store.DirectoryPath).GetInstalled(profile); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                addonReadFailed = true;
                Status = L("CouldNotReadProfileAddOns") + Describe(exception);
            }
            try { installedCollections = new CollectionService(addonHttp, store.DirectoryPath).GetInstalled(profile); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                collectionReadFailed = true;
                Status = L("CouldNotReadProfileCollections") + Describe(exception);
            }
            var catalog = repository?.Packages.Official ?? [];
            var addonCache = new AddonCacheService(addonHttp, store.DirectoryPath);
            var definitions = catalog.Concat(installedAddons
                .Where(addon => !catalog.Any(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)))
                .Select(addon => addon.ToLocalGitPackage() ?? new PackageInfo
                {
                    Id = addon.PackageId,
                    Name = addon.Origin == InstalledAddon.LocalOrigin ? addon.FolderName : addon.PackageId
                })
                .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(package => package.Id, StringComparer.OrdinalIgnoreCase)).ToArray();
            string PackageName(string id)
                => definitions.FirstOrDefault(package => package.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    is { Name.Length: > 0 } definition ? definition.Name : id;

            foreach (var package in definitions
                         .Where(package => CatalogQuery.PackageSupportsGame(package, gameId)
                             || installedAddons.Any(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase))))
            {
                var versions = CatalogQuery.PackageVersionsForGame(package, gameId)
                    .Select(version =>
                    {
                        var platform = PackagePlatformResolver.ResolveForGame(package, version, gameId)!;
                        var support = version.EngineSupport ?? package.EngineSupport;
                        var compatible = EngineCompatibilityService.SupportsEngine(support, engine);
                        var choice = new AddonVersionChoice(version.Version, version.DisplayVersion ?? version.Version,
                            DescribeSources(platform), compatible, DescribeVersionEngineRequirement(support))
                        {
                            IsDownloaded = compatible && IsPrepared(addonCache, package, version, platform)
                        };
                        return (Version: version, Platform: platform, Choice: choice);
                    }).ToArray();
                var latest = versions.FirstOrDefault(candidate => candidate.Choice.IsCompatible);
                var latestVersion = latest.Version;
                var cached = versions.FirstOrDefault(candidate => candidate.Choice.IsDownloaded);
                var preferred = cached.Version is not null ? cached : latest;
                var preferredVersion = preferred.Version;
                var installed = installedAddons.FirstOrDefault(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
                var installedPlatform = versions.FirstOrDefault(candidate =>
                    candidate.Choice.IsCompatible && candidate.Version.Version == installed?.Version).Platform;
                var platform = installedPlatform ?? preferred.Platform ?? versions.FirstOrDefault().Platform;
                var isLocal = installed?.Origin == InstalledAddon.LocalOrigin;
                var installedVersionLabel = package.Versions.FirstOrDefault(version => version.Version == installed?.Version)?.DisplayVersion
                    ?? installed?.Version;
                var idle = profileIdle && !addonReadFailed;
                var knownCommit = installedPlatform is null ? null : addonCache.GetKnownGitCommit(installedPlatform);
                LocalizedText? installedLabel = isLocal ? L("LocalVersion") : installedVersionLabel;
                var conflicts = AddonService.GetDeclaredConflictIds(package.Id, catalog, installedAddons);
                var activeConflicts = installedAddons.Where(addon => addon.IsEnabled && conflicts.Contains(addon.PackageId))
                    .Select(addon => new CatalogConflictLink(addon.PackageId, PackageName(addon.PackageId))).ToArray();
                var activationBlocked = activeConflicts.Length > 0
                    && (installed is { IsEnabled: false } || installed is null && cached.Version is not null);
                var supported = installed is null ? latestVersion is not null : installedPlatform is not null;
                packages.Add(new(package.Name, installedVersionLabel ?? preferredVersion?.DisplayVersion ?? preferredVersion?.Version ?? "—",
                    catalog.Contains(package) ? package.Author : L("InstalledInProfile"),
                    isLocal ? L("LocalCategory") : package.Category,
                    isLocal ? (engine.Length == 0 ? L("NoEngineSelected") : L("LocalAddOn")) : CompatibilityText(supported, engine),
                    DescribeSources(platform))
                {
                    IsPackage = true, PackageId = package.Id, ProfileId = profile.Id,
                    IsVerified = package.Status.Equals("verified", StringComparison.OrdinalIgnoreCase),
                    Dependencies = DescribePackageLinks(installed?.Dependencies ?? platform?.Dependencies),
                    Conflicts = DescribePackageLinks(conflicts.Select(PackageName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                    ActiveConflicts = activeConflicts,
                    IsAddonInstalled = installed is not null,
                    IsAddonCached = cached.Version is not null,
                    IsSharedAddon = installed?.SharedPayload is not null,
                    IsLocalAddon = isLocal,
                    PreferredAddonVersion = preferredVersion?.Version,
                    InstalledVersion = installed?.Version,
                    AvailableVersions = versions.Select(candidate => candidate.Choice).ToArray(),
                    CanSelectAddonVersion = idle && engine.Length > 0,
                    IsAddonEnabled = installed?.IsEnabled == true,
                    HasAddonUpdate = installed?.GitCommit is { Length: > 0 } installedCommit && knownCommit is not null
                        && !string.Equals(knownCommit, installedCommit, StringComparison.OrdinalIgnoreCase),
                    IsAddonUnsupported = !isLocal && !supported,
                    InstalledState = installed switch
                    {
                        null when cached.Version is not null => L("DownloadedVersionPrefix") + (cached.Version.DisplayVersion ?? cached.Version.Version),
                        null => L("NotInstalled"),
                        { IsEnabled: true } => L("EnabledVersionPrefix") + installedLabel,
                        { Origin: InstalledAddon.LocalOrigin } => L("DisabledVersionPrefix") + installedLabel,
                        _ => L("InstalledVersionPrefix") + installedLabel
                    },
                    ActionText = installed?.IsEnabled == true ? L("Disable") : activationBlocked ? L("Conflict")
                        : installed is not null || cached.Version is not null ? L("Enable") : L("Download"),
                    CanManage = idle && !activationBlocked
                        && (installed?.IsEnabled == true || ((isLocal || supported) && engine.Length > 0)),
                    ShowGitUpdate = installedPlatform?.Sources.Any(source => source.IsGit) == true,
                    CanUpdateFromGit = idle && (engine.Length > 0 || isLocal && installed?.IsEnabled == false),
                    ShowRemove = installed is { IsEnabled: false },
                    CanRemove = idle && installed is { IsEnabled: false },
                    ActionCommand = installed is null ? ManageAddonCommand : ToggleInstalledAddonCommand,
                    RemoveCommand = RemoveAddonCommand
                });
            }
            var buildDefinitions = (repository?.Builds.Builds ?? []).Concat(installedCollections
                .Where(receipt => repository?.Builds.Builds.Any(b => b.Id.Equals(receipt.BuildId, StringComparison.OrdinalIgnoreCase)) != true)
                .Select(receipt => new BuildInfo { Id = receipt.BuildId, Name = receipt.Name, SupportedGameIds = [receipt.GameId] }));
            foreach (var build in buildDefinitions
                         .Where(build => CatalogQuery.SupportsGame(build.SupportedGameIds, gameId)
                             || installedCollections.Any(r => r.BuildId.Equals(build.Id, StringComparison.OrdinalIgnoreCase)))
                         .Where(build => MatchesSearch(build.Name, build.Author, build.Category)))
            {
                var version = CatalogQuery.LatestBuildVersion(build, engine);
                var receipt = installedCollections.FirstOrDefault(r => r.BuildId.Equals(build.Id, StringComparison.OrdinalIgnoreCase));
                var complete = receipt?.IsComplete(installedAddons) == true;
                var current = complete && (version is null || receipt!.Version == version.Version);
                var contents = version?.Packages ?? receipt?.Packages ?? [];
                LocalizedText details = string.Join("\n", contents.Select(package => $"{package.Id} · {package.Version}"));
                var idle = profileIdle && !addonReadFailed && !collectionReadFailed;
                var prepared = false;
                var downloadState = L("NotDownloadedLabel");
                LocalizedText? preparationError = null;
                if (idle && !current && version is not null && engine.Length > 0)
                {
                    try
                    {
                        var plan = CollectionPlanner.Create(profile, build, version.Version, repository?.Packages.Official ?? [], engine, installedAddons);
                        var pending = new CollectionService(addonHttp, store.DirectoryPath).GetUndownloadedPackages(plan);
                        prepared = pending.Count == 0;
                        if (!prepared)
                        {
                            downloadState = L("Ready", plan.Packages.Count - pending.Count, plan.Packages.Count);
                            details = L("StillToDownload") + string.Join(", ", pending.Select(item => item.Package.Name)) + "\n\n" + details;
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        preparationError = Describe(exception);
                        details = preparationError + "\n\n" + details;
                    }
                }
                builds.Add(new(build.Name, version?.Version ?? receipt?.Version ?? "—",
                    L("AddOns", contents.Count), build.Category, CompatibilityText(version is not null, engine), details)
                {
                    IsCollection = true, BuildId = build.Id, ProfileId = profile.Id,
                    RequiresDownload = !prepared && preparationError is null,
                    InstalledState = receipt is null ? (prepared ? L("DownloadedLabel") : downloadState)
                        : complete ? L("Installed") + receipt.Version : L("RepairRequired") + receipt.Version,
                    ActionText = current ? L("InstalledLabel") : preparationError is not null ? L("Unavailable") : !prepared ? L("Download") : receipt is null ? L("Install")
                        : receipt.Version == version?.Version ? L("Repair") : L("Refresh"),
                    CanManage = idle && !current && version is not null && engine.Length > 0 && preparationError is null,
                    ActionCommand = InstallCollectionCommand
                });
            }
        }
        SyncCatalogRows(CatalogPackages, packages);
        SyncCatalogRows(CatalogBuilds, builds);
        RefreshVisibleCatalog();
        if (SelectedCatalogEntry is { } active)
        {
            // Rebind the details to the latest action and installation state for this row.
            SelectedCatalogEntry = active.IsPackage
                ? CatalogPackages.FirstOrDefault(row => row.PackageId == active.PackageId)
                : CatalogBuilds.FirstOrDefault(row => row.BuildId == active.BuildId);
        }

        OnPropertyChanged(nameof(PackagesTabLabel));
        OnPropertyChanged(nameof(CanImportAddon));
    }

    private static void SyncCatalogRows(ObservableCollection<CatalogEntryViewModel> current, IReadOnlyList<CatalogEntryViewModel> rows)
    {
        static bool SameRow(CatalogEntryViewModel left, CatalogEntryViewModel right)
            => left.ProfileId == right.ProfileId && left.IsPackage == right.IsPackage
                && (left.IsPackage ? left.PackageId == right.PackageId : left.BuildId == right.BuildId);

        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (!rows.Any(row => SameRow(current[i], row))) current.RemoveAt(i);
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var existing = i;
            while (existing < current.Count && !SameRow(current[existing], row)) existing++;
            if (existing == current.Count)
            {
                current.Insert(i, row);
                continue;
            }

            if (existing != i) current.Move(existing, i);
            var previous = current[i];
            if (ReferenceEquals(previous, row)) continue;
            if (previous != row with { ActiveConflicts = previous.ActiveConflicts, AvailableVersions = previous.AvailableVersions }
                || !previous.ActiveConflicts.SequenceEqual(row.ActiveConflicts)
                || !previous.AvailableVersions.SequenceEqual(row.AvailableVersions))
                current[i] = row;
        }
    }

    private static bool IsPrepared(AddonCacheService cache, PackageInfo package, PackageVersion version, PackagePlatform platform)
    {
        try { return cache.IsPrepared(package, version, platform); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static string DescribeVersionEngineRequirement(EngineSupport? support)
    {
        var min = support?.Min?.Trim() ?? "";
        var max = support?.Max?.Trim() ?? "";
        if (min.Length == 0 && max.Length == 0) return "";
        if (min.Length == 0) return $"IX-Ray ≤ {max}";
        return max.Length == 0 ? $"IX-Ray {min}+" : $"IX-Ray {min}–{max}";
    }

    private static string DescribeSources(PackagePlatform? platform)
        => platform is null ? "" : string.Join("\n", platform.Sources.Select(source =>
            source.IsGit ? source.Url + " · " + source.Ref : source.Url));

    private static LocalizedText DescribePackageLinks(IReadOnlyList<string>? ids)
        => ids is null ? "—" : ids.Count == 0 ? L("None") : string.Join(", ", ids);

    private bool MatchesSearch(params string[] values)
        => values.Any(value => value?.Contains(CatalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    private static LocalizedText CompatibilityText(bool hasVersion, string engine)
        => !hasVersion ? L("NoCompatibleVersion") : engine.Length == 0 ? L("NoEngineSelected") : L("Compatible");
}

public enum CatalogPackageFilter { All, Enabled, Downloaded, Updates, Unsupported, NotDownloaded }

public sealed record PackageFilterOption(CatalogPackageFilter Value, LocalizedText Label);
