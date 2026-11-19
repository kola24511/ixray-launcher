using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly ProfileStore store;
    private bool loadFailed;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    private bool isDeletePending;

    private bool CanRequestDeleteProfile()
        => !loadFailed && SelectedProfile is { } profile && !ManifestProfiles.IsProvided(profile);

    private bool CanDeleteProfile() => IsDeletePending && CanRequestDeleteProfile();

    [RelayCommand(CanExecute = nameof(CanRequestDeleteProfile))]
    private void RequestDeleteProfile() => IsDeletePending = CanRequestDeleteProfile();

    [RelayCommand]
    private void CancelDeleteProfile() => IsDeletePending = false;

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void DeleteProfile()
    {
        if (!CanDeleteProfile() || SelectedProfile is not { } target) return;
        var remaining = Profiles.Where(profile => profile.Id != target.Id).ToList();
        try
        {
            store.Save(remaining);
            Profiles.Remove(target);
            OnPropertyChanged(nameof(HasNoProfiles));
            SelectedProfile = Profiles.FirstOrDefault();
            IsDeletePending = false;
            Status = $"Профиль «{target.Name}» удалён";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось удалить профиль — {exception.Message}";
        }
    }
    [ObservableProperty] private bool isSettingsOpen;
    [ObservableProperty] private string selectedTab = "Аддоны";
    public string ActiveProfileName => SelectedProfile?.Name ?? "Профиль не выбран";
    public string ActiveProfileDescription => SelectedProfile is null
        ? "Создайте профиль в настройках"
        : $"{Games.FirstOrDefault(game => game.Id == SelectedProfile.GameId)?.Name ?? SelectedProfile.GameId} · {SelectedProfile.GamePath}";

    public bool IsPackagesTab => SelectedTab == "Аддоны";
    public bool IsBuildsTab => SelectedTab == "Сборки";
    public bool IsCatalogTab => IsPackagesTab || IsBuildsTab;
    public bool IsSavesTab => SelectedTab == "Сохранения";
    public bool IsLogsTab => SelectedTab == "Логи";
    public bool HasNoProfiles => Profiles.Count == 0;
    public string DataDirectory => store.DirectoryPath;
    [ObservableProperty] private string selectedSettingsSection = "Главная";
    public bool IsGeneralSettings => SelectedSettingsSection == "Главная";
    public bool IsProfileSettings => SelectedSettingsSection == "Профили";
    public bool IsActionsProfile => SelectedProfile?.ActionsEngine is not null;

    partial void OnSelectedSettingsSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsGeneralSettings));
        OnPropertyChanged(nameof(IsProfileSettings));
        OnPropertyChanged(nameof(IsBuildSettings));
        IsBuildDeletePending = false;
        IsDeletePending = false;
    }

    partial void OnSelectedTabChanged(string value)
    {
        CloseCatalogDetails();
        if (IsLogsTab) RefreshLogs();
        else CloseLogViewer();
        if (IsSavesTab) RefreshSaves();
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(IsPackagesTab));
        OnPropertyChanged(nameof(IsBuildsTab));
        OnPropertyChanged(nameof(IsCatalogTab));
        OnPropertyChanged(nameof(IsSavesTab));
        OnPropertyChanged(nameof(IsLogsTab));
        OnPropertyChanged(nameof(VisibleCatalog));
        OnPropertyChanged(nameof(HasVisibleCatalog));
        OnPropertyChanged(nameof(ShowEmptyContent));
    }

    [RelayCommand]
    private void SelectSettingsSection(string section)
    {
        if (section is "Главная" or "Профили" || (section == "Движки" && DeveloperMode))
            SelectedSettingsSection = section;
    }

    [RelayCommand]
    private void OpenProfileSettings()
    {
        SelectedSettingsSection = "Профили";
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void SelectTab(string tab) => SelectedTab = tab;

    [RelayCommand]
    private void OpenSettings()
    {
        SelectedSettingsSection = "Главная";
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;
    public ObservableCollection<GameProfile> Profiles { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyCanExecuteChangedFor(nameof(RequestDeleteProfileCommand), nameof(DeleteProfileCommand), nameof(ClearShaderCacheCommand))]
    private GameProfile? selectedProfile;
    [ObservableProperty] private string profileName = "";
    [ObservableProperty] private string gameId = "cop";
    [ObservableProperty] private string gamePath = "";
    [ObservableProperty] private string status = "Загрузка профилей из каталога…";

    public MainWindowViewModel() : this(new ProfileStore())
    {
    }

    public MainWindowViewModel(ProfileStore profileStore, System.Net.Http.HttpClient? catalogClient = null,
        System.Net.Http.HttpClient? addonClient = null, System.Net.Http.HttpClient? launchClient = null)
    {
        store = profileStore;
        catalogHttp = catalogClient ?? DefaultCatalogHttp;
        addonHttp = addonClient ?? DefaultAddonHttp;
        launchHttp = launchClient ?? DefaultLaunchHttp;
        enginePackages = new EnginePackageService(launchHttp, store.DirectoryPath);
        LoadSettings();
        LoadBuilds();
        RebuildEngineChoices();
        try
        {
            foreach (var profile in store.Load()) Profiles.Add(profile);
            AddStoredGames();
            SelectedProfile = Profiles.FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            loadFailed = true;
            Status = $"Ошибка чтения профилей — {exception.Message}";
        }
    }

    partial void OnSelectedProfileChanged(GameProfile? value)
    {
        CloseCatalogDetails();
        CloseLogViewer();
        RefreshLogs();
        RefreshSaves();
        IsDeletePending = false;
        OnPropertyChanged(nameof(IsActionsProfile));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(ActiveProfileDescription));
        ProfileName = value?.Name ?? "";
        GameId = value?.GameId ?? "cop";
        GamePath = value?.GamePath ?? "";
        GamedataPath = value?.GamedataPath ?? "";
        ProfileBuildId = value?.BuildId ?? "";
        SelectedEngineChoice = !string.IsNullOrEmpty(value?.BuildId)
            ? "local:" + value.BuildId : value?.EngineVersionPreference ?? "auto";
        RebuildEngineChoices();
        OnPropertyChanged(nameof(ActiveEngineLabel));
        RebuildCatalog();
    }

    [RelayCommand]
    private void NewProfile()
    {
        IsDeletePending = false;
        IsSettingsOpen = true;
        SelectedSettingsSection = "Профили";
        SelectedProfile = null;
        ProfileName = "";
        GameId = Games.FirstOrDefault()?.Id ?? "";
        GamePath = "";
        GamedataPath = "";
        ProfileBuildId = "";
        SelectedEngineChoice = "auto";
        Status = "Новый профиль";
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (loadFailed) { Status = "Сначала устраните ошибку чтения профилей"; return; }
        if (string.IsNullOrWhiteSpace(ProfileName)) { Status = "Укажите имя профиля"; return; }
        if (!Games.Any(game => game.Id == GameId))
        {
            Status = "Выберите игру";
            return;
        }
        if (SelectedProfile?.ActionsEngine is not null && GameId != SelectedProfile.GameId)
        {
            Status = "Игра закреплена за сохранённой сборкой";
            return;
        }
        if (!string.IsNullOrEmpty(ProfileBuildId))
        {
            var selectedBuild = Builds.FirstOrDefault(build => build.Id == ProfileBuildId);
            if (selectedBuild is null || selectedBuild.GameId != GameId)
            {
                Status = "Выберите сборку для этой игры или сбросьте выбор сборки";
                return;
            }
        }
        var enginePreference = string.IsNullOrWhiteSpace(SelectedEngineChoice) || SelectedEngineChoice.StartsWith("local:", StringComparison.Ordinal)
            ? "auto" : SelectedEngineChoice;
        var profile = new GameProfile
        {
            Id = SelectedProfile?.Id ?? Guid.NewGuid().ToString("N"),
            CreatedFromManifest = SelectedProfile is { } existing && ManifestProfiles.IsProvided(existing),
            Name = ProfileName.Trim(), GameId = GameId,
            GamePath = GamePath.Trim(), WorkflowRunUrl = SelectedProfile?.WorkflowRunUrl ?? "",
            GamedataPath = GamedataPath.Trim(), BuildId = ProfileBuildId ?? "",
            EngineVersionPreference = enginePreference,
            ActionsEngine = SelectedProfile?.ActionsEngine
        };
        var updated = Profiles.Select(item => item.Id == profile.Id ? profile : item).ToList();
        if (!updated.Any(item => item.Id == profile.Id)) updated.Add(profile);
        try
        {
            store.Save(updated);
            Profiles.Clear();
            foreach (var item in updated) Profiles.Add(item);
            SelectedProfile = profile;
            OnPropertyChanged(nameof(HasNoProfiles));
            Status = "Профиль сохранён";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось сохранить профиль — {exception.Message}";
        }
    }
}
