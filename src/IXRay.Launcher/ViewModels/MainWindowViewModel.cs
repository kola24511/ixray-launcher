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
        CloseBuildEditor();
        CloseLocalBuildImport();
        CloseProfileEditor();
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
        {
            if (SelectedSettingsSection == section)
            {
                CloseProfileEditor();
                CloseBuildEditor();
                CloseLocalBuildImport();
            }
            SelectedSettingsSection = section;
        }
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
    private void CloseSettings()
    {
        CloseLocalBuildImport();
        CloseBuildEditor();
        CloseProfileEditor();
        IsSettingsOpen = false;
    }

    public ObservableCollection<GameProfile> Profiles { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyCanExecuteChangedFor(nameof(ClearShaderCacheCommand))]
    private GameProfile? selectedProfile;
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
        OnPropertyChanged(nameof(IsActionsProfile));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(ActiveProfileDescription));
        RebuildEngineChoices();
        OnPropertyChanged(nameof(ActiveEngineLabel));
        RebuildCatalog();
    }

}
