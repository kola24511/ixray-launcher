using System;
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
    [ObservableProperty] private bool isCatalogLoading;
    [ObservableProperty] private string catalogStatus = "Каталог ещё не загружен";
    [ObservableProperty] private string catalogSearch = "";
    [ObservableProperty] private string catalogGameId = "";
    public ObservableCollection<CatalogEntryViewModel> VisibleCatalog => IsPackagesTab ? CatalogPackages : CatalogBuilds;
    public string PackagesTabLabel => $"ПАКЕТЫ {CatalogPackages.Count}";
    public string BuildsTabLabel => $"СБОРКИ {CatalogBuilds.Count}";
    public bool HasVisibleCatalog => !IsLogsTab && VisibleCatalog.Count > 0;
    public bool ShowEmptyContent => IsLogsTab || (IsPackagesTab ? CatalogPackages.Count == 0 : CatalogBuilds.Count == 0);
    public string EmptyTitle => IsCatalogLoading && !IsLogsTab ? "Загрузка каталога…"
        : IsLogsTab ? (SelectedProfile is null ? "Выберите профиль для просмотра логов" : "Логи пока отсутствуют")
        : repository is null ? "Каталог недоступен. Нажмите «Обновить»."
        : "По выбранной игре и поиску ничего не найдено";

    [RelayCommand]
    private async Task RefreshCatalogAsync(CancellationToken cancellationToken)
    {
        IsCatalogLoading = true;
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
                var browseGame = CatalogGameId;
                Games.Clear();
                foreach (var platform in snapshot.Platforms.Platforms) Games.Add(platform);
                AddStoredGames();
                GameId = profileGame;
                BuildGameId = buildGame;
                SynchronizeManifestProfiles(snapshot);
                CatalogGameId = Games.Any(game => game.Id == browseGame)
                    ? browseGame
                    : SelectedProfile?.GameId ?? snapshot.Platforms.Platforms[0].Id;
                OnPropertyChanged(nameof(ActiveProfileDescription));
                RebuildCatalog();
            }
            var engines = await engineTask;
            engineReleases = engines.Releases;
            EngineStatus = engines.Message;
            RebuildEngineChoices();
            RebuildCatalog();
        }
        finally
        {
            IsCatalogLoading = false;
            OnPropertyChanged(nameof(EmptyTitle));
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

    partial void OnCatalogSearchChanged(string value) => RebuildCatalog();
    partial void OnCatalogGameIdChanged(string value) => RebuildCatalog();

    private void RebuildCatalog()
    {
        CatalogPackages.Clear();
        CatalogBuilds.Clear();
        var gameId = CatalogGameId;
        System.Collections.Generic.IReadOnlyList<InstalledAddon> installedAddons = [];
        var addonReadFailed = false;
        var collectionReadFailed = false;
        System.Collections.Generic.IReadOnlyList<InstalledCollection> installedCollections = [];
        if (SelectedProfile is { } selected)
        {
            try { installedAddons = new AddonService(addonHttp, store.DirectoryPath).GetInstalled(selected); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                addonReadFailed = true;
                Status = "Не удалось прочитать аддоны профиля — " + exception.Message;
            }
        }
        if (SelectedProfile is { } collectionProfile)
        {
            try { installedCollections = new CollectionService(addonHttp, store.DirectoryPath).GetInstalled(collectionProfile); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                collectionReadFailed = true;
                Status = "Не удалось прочитать сборки профиля — " + exception.Message;
            }
        }
        if (!string.IsNullOrEmpty(gameId))
        {
            var engine = SelectedProfile is { } profile && profile.GameId == gameId
                ? GetEngineVersion(profile)
                : "";
            var definitions = (repository?.Packages.Official ?? []).Concat(installedAddons
                .Where(addon => SelectedProfile?.GameId == gameId && repository?.Packages.Official.Any(p => p.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase)) != true)
                .Select(addon => new PackageInfo { Id = addon.PackageId, Name = addon.PackageId, Author = "Установлено в профиле" }));
            foreach (var package in definitions
                         .Where(package => CatalogQuery.PackageSupportsGame(package, gameId)
                             || (SelectedProfile?.GameId == gameId && installedAddons.Any(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase))))
                         .Where(package => MatchesSearch(package.Name, package.Author, package.Category)))
            {
                var version = CatalogQuery.LatestPackageVersion(package, gameId, engine);
                var platform = version is null ? null : PackagePlatformResolver.ResolveForGame(package, version, gameId);
                var details = platform is null ? "Для этой игры и движка нет подходящей версии"
                    : $"Зависимости: {string.Join(", ", platform.Dependencies)}\nИсточники: {string.Join("\n", platform.Sources.Select(source => source.Url))}";
                var installed = installedAddons.FirstOrDefault(a => a.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
                var profileMatches = SelectedProfile?.GameId == gameId;
                var idle = !IsAddonBusy && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading && !addonReadFailed;
                CatalogPackages.Add(new(package.Name, version?.Version ?? "—", package.Author, package.Category,
                    CompatibilityText(version is not null, engine), details)
                {
                    IsPackage = true, PackageId = package.Id, ProfileId = SelectedProfile?.Id ?? "",
                    InstalledState = !profileMatches ? "Выберите профиль этой игры"
                        : installed is null ? "Не установлен"
                        : (installed.IsEnabled ? "Включён · " : "Установлен · ") + installed.Version,
                    ActionText = installed is null ? "Скачать" : installed.IsEnabled ? "Выключить" : "Включить",
                    CanManage = profileMatches && idle && (installed?.IsEnabled == true || (version is not null && engine.Length > 0)),
                    ShowRemove = profileMatches && installed is { IsEnabled: false },
                    CanRemove = profileMatches && idle && installed is { IsEnabled: false },
                    ActionCommand = ManageAddonCommand, RemoveCommand = RemoveAddonCommand
                });
            }
            var buildDefinitions = (repository?.Builds.Builds ?? []).Concat(installedCollections
                .Where(receipt => SelectedProfile?.GameId == gameId && repository?.Builds.Builds.Any(b => b.Id.Equals(receipt.BuildId, StringComparison.OrdinalIgnoreCase)) != true)
                .Select(receipt => new BuildInfo { Id = receipt.BuildId, Name = receipt.Name, SupportedGameIds = [receipt.GameId] }));
            foreach (var build in buildDefinitions
                         .Where(build => CatalogQuery.SupportsGame(build.SupportedGameIds, gameId)
                             || (SelectedProfile?.GameId == gameId && installedCollections.Any(r => r.BuildId.Equals(build.Id, StringComparison.OrdinalIgnoreCase))))
                         .Where(build => MatchesSearch(build.Name, build.Author, build.Category)))
            {
                var version = CatalogQuery.LatestBuildVersion(build, engine);
                var receipt = installedCollections.FirstOrDefault(r => r.BuildId.Equals(build.Id, StringComparison.OrdinalIgnoreCase));
                var complete = receipt?.IsComplete(installedAddons) == true;
                var current = complete && (version is null || receipt!.Version == version.Version);
                var contents = version?.Packages ?? receipt?.Packages ?? [];
                var details = string.Join("\n", contents.Select(package => $"{package.Id} · {package.Version}"));
                var profileMatches = SelectedProfile?.GameId == gameId;
                var idle = !IsAddonBusy && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading && !addonReadFailed && !collectionReadFailed;
                var prepared = false;
                var downloadState = "Не скачана";
                string? preparationError = null;
                if (profileMatches && idle && !current && version is not null && engine.Length > 0 && SelectedProfile is { } target)
                {
                    try
                    {
                        var plan = CollectionPlanner.Create(target, build, version.Version, repository?.Packages.Official ?? [], engine, installedAddons);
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
                    IsCollection = true, BuildId = build.Id, ProfileId = SelectedProfile?.Id ?? "",
                    RequiresDownload = !prepared && preparationError is null,
                    InstalledState = !profileMatches ? "Выберите профиль этой игры" : receipt is null ? (prepared ? "Скачана" : downloadState)
                        : complete ? "Установлена · " + receipt.Version : "Требуется восстановление · " + receipt.Version,
                    ActionText = current ? "Установлена" : preparationError is not null ? "Недоступна" : !prepared ? "Скачать" : receipt is null ? "Установить"
                        : receipt.Version == version?.Version ? "Восстановить" : "Обновить",
                    CanManage = profileMatches && idle && !current && version is not null && engine.Length > 0 && preparationError is null,
                    ActionCommand = InstallCollectionCommand
                });
            }
        }
        OnPropertyChanged(nameof(PackagesTabLabel));
        OnPropertyChanged(nameof(BuildsTabLabel));
        OnPropertyChanged(nameof(HasVisibleCatalog));
        OnPropertyChanged(nameof(ShowEmptyContent));
        OnPropertyChanged(nameof(EmptyTitle));
    }

    private bool MatchesSearch(params string[] values)
        => values.Any(value => value?.Contains(CatalogSearch.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    private static string CompatibilityText(bool hasVersion, string engine)
        => !hasVersion ? "Нет совместимой версии" : engine.Length == 0 ? "Движок не выбран" : "Совместим";
}
