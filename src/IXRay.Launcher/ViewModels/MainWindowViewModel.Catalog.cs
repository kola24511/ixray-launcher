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
    [ObservableProperty] private string catalogStatus = "Каталог ещё не загружен";
    [ObservableProperty] private string catalogSearch = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleCatalog), nameof(HasVisibleCatalog), nameof(ShowEmptyContent), nameof(EmptyTitle))]
    private CatalogPackageFilter selectedPackageFilter;

    public IReadOnlyList<PackageFilterOption> PackageFilters { get; } =
    [
        new(CatalogPackageFilter.All, "Все"),
        new(CatalogPackageFilter.Enabled, "Включённые"),
        new(CatalogPackageFilter.Downloaded, "Загруженные"),
        new(CatalogPackageFilter.Updates, "Доступны обновления"),
        new(CatalogPackageFilter.Unsupported, "Не поддерживается"),
        new(CatalogPackageFilter.NotDownloaded, "Не загруженные")
    ];

    public IEnumerable<CatalogEntryViewModel> VisibleCatalog
        => IsPackagesTab ? CatalogPackages.Where(row => MatchesPackageSearch(row) && MatchesPackageFilter(row)) : CatalogBuilds;

    private bool MatchesPackageSearch(CatalogEntryViewModel row) => MatchesSearch(row.Name, row.Subtitle, row.Category);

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
    public string PackagesTabLabel => $"АДДОНЫ {CatalogPackages.Count(MatchesPackageSearch)}";
    public bool HasVisibleCatalog => IsCatalogTab && VisibleCatalog.Any();
    public bool ShowEmptyContent => IsCatalogTab && !HasVisibleCatalog;
    public string EmptyTitle => IsCatalogLoading ? "Загрузка каталога…"
        : SelectedProfile is null ? "Выберите профиль для просмотра каталога"
        : repository is null ? "Каталог недоступен. Нажмите «Обновить»."
        : IsPackagesTab && SelectedPackageFilter != CatalogPackageFilter.All ? "По этому фильтру ничего не найдено"
        : "Ничего не найдено";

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

            CatalogStatus = result.Message;
            if (result.Snapshot is { } snapshot)
            {
                repository = snapshot;
                var profileGame = GameId;
                var buildGame = BuildGameId;
                Games.Clear();
                foreach (var platform in snapshot.Platforms.Platforms) Games.Add(platform);
                AddStoredGames();
                GameId = profileGame;
                BuildGameId = buildGame;
                SynchronizeManifestProfiles(snapshot);
                OnPropertyChanged(nameof(ActiveProfileDescription));
                RebuildCatalog();
            }
            var engines = await engineTask;
            engineReleases = engines.Releases;
            EngineStatus = engines.Message;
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
                Status = $"Профили загружены из каталога · {missing.Count}";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Status = $"Не удалось сохранить профили каталога — {exception.Message}";
                return;
            }
        }
        if (SelectedProfile is null && !IsSettingsOpen)
            SelectedProfile = Profiles.FirstOrDefault();
    }

    private void AddStoredGames()
    {
        foreach (var gameId in Profiles.Select(profile => profile.GameId).Concat(Builds.Select(build => build.GameId)).Distinct())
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
                Status = "Не удалось прочитать аддоны профиля — " + exception.Message;
            }
            try { installedCollections = new CollectionService(addonHttp, store.DirectoryPath).GetInstalled(profile); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                collectionReadFailed = true;
                Status = "Не удалось прочитать сборки профиля — " + exception.Message;
            }
            var catalog = repository?.Packages.Official ?? [];
            var definitions = catalog.Concat(installedAddons
                .Where(addon => !catalog.Any(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)))
                .Select(addon => new PackageInfo
                {
                    Id = addon.PackageId,
                    Name = addon.Origin == InstalledAddon.LocalOrigin ? addon.FolderName : addon.PackageId,
                    Author = "Установлено в профиле",
                    Category = addon.Origin == InstalledAddon.LocalOrigin ? "Локальный" : ""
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
                CatalogPackages.Add(new(package.Name, version?.Version ?? installed?.Version ?? "—", package.Author, package.Category,
                    isLocal ? (engine.Length == 0 ? "Движок не выбран" : "Локальный аддон") : CompatibilityText(version is not null, engine),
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
                        null => "Не установлен",
                        { IsEnabled: true } => "Включён · " + installed.Version,
                        { Origin: InstalledAddon.LocalOrigin } => "Выключен · " + installed.Version,
                        _ => "Установлен · " + installed.Version
                    },
                    ActionText = installed is null ? "Скачать" : installed.IsEnabled ? "Выключить"
                        : activationBlocked ? "Конфликт" : "Включить",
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
                var details = string.Join("\n", contents.Select(package => $"{package.Id} · {package.Version}"));
                var idle = profileIdle && !addonReadFailed && !collectionReadFailed;
                var prepared = false;
                var downloadState = "Не скачана";
                string? preparationError = null;
                if (idle && !current && version is not null && engine.Length > 0)
                {
                    try
                    {
                        var plan = CollectionPlanner.Create(profile, build, version.Version, repository?.Packages.Official ?? [], engine, installedAddons);
                        var pending = new CollectionService(addonHttp, store.DirectoryPath).GetUndownloadedPackages(plan);
                        prepared = pending.Count == 0;
                        if (!prepared)
                        {
                            downloadState = $"Готово {plan.Packages.Count - pending.Count}/{plan.Packages.Count}";
                            details = "Осталось скачать: " + string.Join(", ", pending.Select(item => item.Package.Name)) + "\n\n" + details;
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        preparationError = exception.Message;
                        details = preparationError + "\n\n" + details;
                    }
                }
                CatalogBuilds.Add(new(build.Name, version?.Version ?? receipt?.Version ?? "—",
                    $"{contents.Count} аддонов", build.Category, CompatibilityText(version is not null, engine), details)
                {
                    IsCollection = true, BuildId = build.Id, ProfileId = profile.Id,
                    RequiresDownload = !prepared && preparationError is null,
                    InstalledState = receipt is null ? (prepared ? "Скачана" : downloadState)
                        : complete ? "Установлена · " + receipt.Version : "Требуется восстановление · " + receipt.Version,
                    ActionText = current ? "Установлена" : preparationError is not null ? "Недоступна" : !prepared ? "Скачать" : receipt is null ? "Установить"
                        : receipt.Version == version?.Version ? "Восстановить" : "Обновить",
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

    private static string DescribePackageLinks(IReadOnlyList<string>? ids)
        => ids is null ? "—" : ids.Count == 0 ? "Нет" : string.Join(", ", ids);

    private bool MatchesSearch(params string[] values)
        => values.Any(value => value?.Contains(CatalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    private static string CompatibilityText(bool hasVersion, string engine)
        => !hasVersion ? "Нет совместимой версии" : engine.Length == 0 ? "Движок не выбран" : "Совместим";
}

public enum CatalogPackageFilter { All, Enabled, Downloaded, Updates, Unsupported, NotDownloaded }

public sealed record PackageFilterOption(CatalogPackageFilter Value, string Label);
