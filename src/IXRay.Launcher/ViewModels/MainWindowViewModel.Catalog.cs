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
    private bool isCatalogLoading;
    [ObservableProperty] private LocalizedText catalogStatus = L("CatalogNotLoaded");
    [ObservableProperty] private string catalogSearch = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleCatalog), nameof(HasVisibleCatalog), nameof(ShowEmptyContent), nameof(EmptyTitle))]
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

    public IEnumerable<CatalogEntryViewModel> VisibleCatalog
        => IsPackagesTab ? CatalogPackages.Where(row => MatchesPackageSearch(row) && MatchesPackageFilter(row)) : CatalogBuilds;

    private bool MatchesPackageSearch(CatalogEntryViewModel row)
        => MatchesSearch(row.Name, row.Subtitle.Russian, row.Subtitle.English, row.Category.Russian, row.Category.English);

    private bool MatchesPackageFilter(CatalogEntryViewModel row) => SelectedPackageFilter switch
    {
        CatalogPackageFilter.Enabled => row.IsAddonEnabled,
        CatalogPackageFilter.Downloaded => row.IsAddonInstalled && !row.IsAddonEnabled,
        CatalogPackageFilter.Updates => row.HasAddonUpdate,
        CatalogPackageFilter.Unsupported => row.IsAddonUnsupported,
        CatalogPackageFilter.NotDownloaded => !row.IsAddonInstalled && !row.IsAddonUnsupported,
        _ => true
    };

    partial void OnSelectedPackageFilterChanged(CatalogPackageFilter value)
    {
        if (SelectedCatalogEntry is { IsPackage: true } row && !MatchesPackageFilter(row))
            CloseCatalogDetails();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogDetails))]
    private CatalogEntryViewModel? selectedCatalogEntry;
    public bool HasCatalogDetails => SelectedCatalogEntry is not null;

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
    public LocalizedText EmptyTitle => IsCatalogLoading ? L("LoadingCatalog")
        : SelectedProfile is null ? L("SelectAProfileToViewTheCatalog")
        : repository is null ? L("CatalogUnavailableSelectRefresh")
        : IsPackagesTab && SelectedPackageFilter != CatalogPackageFilter.All ? L("NoResultsForThisFilter")
        : L("NoResults");

    [RelayCommand]
    private async Task RefreshCatalogAsync(CancellationToken cancellationToken)
    {
        IsCatalogLoading = true;
        OnPropertyChanged(nameof(CanImportAddon));
        OnPropertyChanged(nameof(EmptyTitle));
        try
        {
            var catalogTask = new RepositoryService(catalogHttp, store.DirectoryPath).LoadAsync(true, cancellationToken);
            var engineTask = new EngineReleaseService(catalogHttp, store.DirectoryPath).LoadAsync(cancellationToken);
            var result = await catalogTask;

            CatalogStatus = result.Text;
            if (result.Snapshot is { } snapshot)
            {
                repository = snapshot;
                var profileGame = GameId;
                Games.Clear();
                foreach (var platform in snapshot.Platforms.Platforms) Games.Add(platform);
                AddStoredGames();
                GameId = profileGame;
                SynchronizeManifestProfiles(snapshot);
                OnPropertyChanged(nameof(ActiveProfileDescription));
                RebuildCatalog();
            }
            var engines = await engineTask;
            engineReleases = engines.Releases;
            EngineStatus = engines.Text;
            RebuildEngineChoices();
        }
        finally
        {
            IsCatalogLoading = false;
            RebuildCatalog();
        }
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
        CatalogPackages.Clear();
        CatalogBuilds.Clear();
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
            var definitions = catalog.Concat(installedAddons
                .Where(addon => !catalog.Any(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)))
                .Select(addon => new PackageInfo
                {
                    Id = addon.PackageId,
                    Name = addon.Origin == InstalledAddon.LocalOrigin ? addon.FolderName : addon.PackageId
                })).ToArray();
            string PackageName(string id)
                => definitions.FirstOrDefault(package => package.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    is { Name.Length: > 0 } definition ? definition.Name : id;

            foreach (var package in definitions
                         .Where(package => CatalogQuery.PackageSupportsGame(package, gameId)
                             || installedAddons.Any(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase))))
            {
                var version = CatalogQuery.LatestPackageVersion(package, gameId, engine);
                var platform = version is null ? null : PackagePlatformResolver.ResolveForGame(package, version, gameId);
                var installed = installedAddons.FirstOrDefault(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
                var idle = profileIdle && !addonReadFailed;
                var isLocal = installed?.Origin == InstalledAddon.LocalOrigin;
                var conflicts = AddonService.GetDeclaredConflictIds(package.Id, catalog, installedAddons);
                var activeConflicts = installedAddons.Where(addon => addon.IsEnabled && conflicts.Contains(addon.PackageId))
                    .Select(addon => new CatalogConflictLink(addon.PackageId, PackageName(addon.PackageId))).ToArray();
                var activationBlocked = installed is { IsEnabled: false } && activeConflicts.Length > 0;
                CatalogPackages.Add(new(package.Name, version?.Version ?? installed?.Version ?? "—", catalog.Contains(package) ? package.Author : L("InstalledInProfile"),
                    isLocal ? L("LocalCategory") : package.Category,
                    isLocal ? (engine.Length == 0 ? L("NoEngineSelected") : L("LocalAddOn")) : CompatibilityText(version is not null, engine),
                    platform is null ? "" : string.Join("\n", platform.Sources.Select(source => source.Url)))
                {
                    IsPackage = true, PackageId = package.Id, ProfileId = profile.Id,
                    IsVerified = package.Status.Equals("verified", StringComparison.OrdinalIgnoreCase),
                    Dependencies = DescribePackageLinks(installed?.Dependencies ?? platform?.Dependencies),
                    Conflicts = DescribePackageLinks(conflicts.Select(PackageName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                    ActiveConflicts = activeConflicts,
                    IsAddonInstalled = installed is not null,
                    IsAddonEnabled = installed?.IsEnabled == true,
                    HasAddonUpdate = installed is not null && version is not null && CatalogQuery.IsNewerVersion(version.Version, installed.Version),
                    IsAddonUnsupported = !isLocal && version is null,
                    InstalledState = installed switch
                    {
                        null => L("NotInstalled"),
                        { IsEnabled: true } => L("EnabledVersionPrefix") + installed.Version,
                        { Origin: InstalledAddon.LocalOrigin } => L("DisabledVersionPrefix") + L("LocalVersion"),
                        _ => L("InstalledVersionPrefix") + installed.Version
                    },
                    ActionText = installed is null ? L("Download") : installed.IsEnabled ? L("Disable")
                        : activationBlocked ? L("Conflict") : L("Enable"),
                    CanManage = idle && !activationBlocked
                        && (installed?.IsEnabled == true || ((isLocal || version is not null) && engine.Length > 0)),
                    ShowRemove = installed is { IsEnabled: false },
                    CanRemove = idle && installed is { IsEnabled: false },
                    ActionCommand = ManageAddonCommand, RemoveCommand = RemoveAddonCommand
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
                CatalogBuilds.Add(new(build.Name, version?.Version ?? receipt?.Version ?? "—",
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
        if (SelectedCatalogEntry is { } active)
        {
            // Rebind the details to the latest action and installation state for this row.
            SelectedCatalogEntry = active.IsPackage
                ? CatalogPackages.FirstOrDefault(row => row.PackageId == active.PackageId)
                : CatalogBuilds.FirstOrDefault(row => row.BuildId == active.BuildId);
        }

        OnPropertyChanged(nameof(PackagesTabLabel));
        OnPropertyChanged(nameof(VisibleCatalog));
        OnPropertyChanged(nameof(HasVisibleCatalog));
        OnPropertyChanged(nameof(ShowEmptyContent));
        OnPropertyChanged(nameof(CanImportAddon));
        OnPropertyChanged(nameof(EmptyTitle));
    }

    private static LocalizedText DescribePackageLinks(IReadOnlyList<string>? ids)
        => ids is null ? "—" : ids.Count == 0 ? L("None") : string.Join(", ", ids);

    private bool MatchesSearch(params string[] values)
        => values.Any(value => value?.Contains(CatalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    private static LocalizedText CompatibilityText(bool hasVersion, string engine)
        => !hasVersion ? L("NoCompatibleVersion") : engine.Length == 0 ? L("NoEngineSelected") : L("Compatible");
}

public enum CatalogPackageFilter { All, Enabled, Downloaded, Updates, Unsupported, NotDownloaded }

public sealed record PackageFilterOption(CatalogPackageFilter Value, LocalizedText Label);
