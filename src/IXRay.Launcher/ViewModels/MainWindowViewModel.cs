using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using IXRay.Launcher.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly ProfileStore store;
    private bool loadFailed;
    [ObservableProperty] private bool isSettingsOpen;
    [ObservableProperty] private string selectedTab = "addons";
    public string ActiveProfileName => UiLanguage.ProfileName(SelectedProfile).For(IsEnglish);
    public LocalizedText ActiveProfileDescription => SelectedProfile is null
        ? L("CreateAProfileInSettings")
        : Compose($"{UiLanguage.GameName(SelectedProfile.GameId, Games.FirstOrDefault(game => game.Id == SelectedProfile.GameId)?.Name)} · {SelectedProfile.GamePath}");

    public bool IsPackagesTab => SelectedTab == "addons";
    public bool IsBuildsTab => SelectedTab == "builds";
    public bool IsCatalogTab => IsPackagesTab || IsBuildsTab;
    public bool IsSavesTab => SelectedTab == "saves";
    public bool IsLogsTab => SelectedTab == "logs";
    public bool HasNoProfiles => Profiles.Count == 0;
    public string DataDirectory => store.DirectoryPath;
    [ObservableProperty] private string selectedSettingsSection = "general";
    public bool IsGeneralSettings => SelectedSettingsSection == "general";
    public bool IsProfileSettings => SelectedSettingsSection == "profiles";
    public bool IsActionsProfile => SelectedProfile?.ActionsEngine is not null;

    partial void OnSelectedSettingsSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsGeneralSettings));
        OnPropertyChanged(nameof(IsProfileSettings));
        OnPropertyChanged(nameof(IsBuildSettings));
        OnPropertyChanged(nameof(IsStorageSettings));
        CloseBuildEditor();
        CloseLocalBuildImport();
        CloseProfileEditor();
        if (IsStorageSettings && IsSettingsOpen) _ = RefreshStorageCommand.ExecuteAsync(null);
        else CancelStorageScan();
    }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        if (!value) CancelStorageScan();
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
        RefreshVisibleCatalog();
    }

    [RelayCommand]
    private void SelectSettingsSection(string section)
    {
        if (section is "general" or "profiles" or "storage" || (section == "engines" && DeveloperMode))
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
        SelectedSettingsSection = "general";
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
    [NotifyPropertyChangedFor(nameof(CanManageCatalog), nameof(CanApplyAddonVersion))]
    private GameProfile? selectedProfile;
    [ObservableProperty] private LocalizedText status = L("LoadingCatalogProfiles");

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
            Status = L("CouldNotReadProfiles", Describe(exception));
        }
    }

    partial void OnSelectedProfileChanged(GameProfile? value)
    {
        CloseCatalogDetails();
        CloseLogViewer();
        RefreshLogs();
        OnPropertyChanged(nameof(IsActionsProfile));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(ActiveProfileDescription));
        RebuildEngineChoices();
        OnPropertyChanged(nameof(ActiveEngineLabel));
        RebuildCatalog();
    }

}
