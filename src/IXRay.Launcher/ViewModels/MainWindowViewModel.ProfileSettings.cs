using System;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RequiresLocalProfileBuild))]
    private bool isProfileEditorOpen;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileEditorTitle), nameof(IsEditingActionsProfile),
        nameof(EditedActionsEngineLabel), nameof(HasEditingProfile), nameof(RequiresLocalProfileBuild), nameof(IsProfileDeleteVisible),
        nameof(HasEditedProfileFolder), nameof(HasEditedProfileLogsFolder))]
    [NotifyCanExecuteChangedFor(nameof(RequestDeleteProfileCommand), nameof(DeleteProfileCommand))]
    private GameProfile? editingProfile;
    [ObservableProperty] private string profileName = "";
    [ObservableProperty] private string gameId = "cop";
    [ObservableProperty] private string gamePath = "";
    [ObservableProperty] private string profileEditorError = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    private bool isDeletePending;

    public bool HasEditingProfile => EditingProfile is not null;
    public bool HasEditedProfileFolder => GetEditedProfileFolder() is not null;
    public bool HasEditedProfileLogsFolder => HasLogsFolder(EditingProfile);
    public bool IsProfileDeleteVisible => EditingProfile is { } profile && !ManifestProfiles.IsProvided(profile);
    public bool RequiresLocalProfileBuild => IsProfileEditorOpen && EditingProfile is null;
    public string ProfileEditorTitle => HasEditingProfile ? "Настройки профиля" : "Новый профиль";
    public bool IsEditingActionsProfile => EditingProfile?.ActionsEngine is not null;
    public string EditedActionsEngineLabel => EditingProfile?.ActionsEngine?.DisplayName ?? "";

    [RelayCommand]
    private void OpenProfileSettings()
    {
        if (SelectedProfile is { } profile)
            OpenProfileEditor(profile);
        else
        {
            CloseProfileEditor();
            SelectedSettingsSection = "Профили";
            IsSettingsOpen = true;
        }
    }

    [RelayCommand]
    private void EditProfile(GameProfile? profile)
    {
        if (profile is not null && Profiles.Contains(profile))
            OpenProfileEditor(profile);
    }

    [RelayCommand]
    private void NewProfile() => OpenProfileEditor(null);

    private void OpenProfileEditor(GameProfile? profile)
    {
        CloseLocalBuildImport();
        IsProfileEditorOpen = false;
        SelectedSettingsSection = "Профили";
        EditingProfile = profile;
        ProfileName = profile?.Name ?? "";
        GameId = profile?.GameId ?? Games.FirstOrDefault()?.Id ?? "";
        GamePath = profile?.GamePath ?? "";
        GamedataPath = profile?.GamedataPath ?? "";
        ProfileBuildId = profile?.BuildId ?? "";
        SelectedEngineChoice = string.IsNullOrEmpty(ProfileBuildId)
            ? profile?.EngineVersionPreference ?? "" : "local:" + ProfileBuildId;
        IsDeletePending = false;
        ProfileEditorError = "";
        IsProfileEditorOpen = true;
        RebuildEngineChoices();
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseProfileEditor()
    {
        CloseLocalBuildImport();
        var wasOpen = IsProfileEditorOpen;
        IsProfileEditorOpen = false;
        EditingProfile = null;
        IsDeletePending = false;
        ProfileEditorError = "";
        SelectedEngineChoice = "auto";
        if (wasOpen) RebuildEngineChoices();
    }

    private bool CanRequestDeleteProfile()
        => !loadFailed && IsProfileDeleteVisible;

    private bool CanDeleteProfile() => IsDeletePending && CanRequestDeleteProfile();

    [RelayCommand(CanExecute = nameof(CanRequestDeleteProfile))]
    private void RequestDeleteProfile() => IsDeletePending = CanRequestDeleteProfile();

    [RelayCommand]
    private void CancelDeleteProfile() => IsDeletePending = false;

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void DeleteProfile()
    {
        if (!CanDeleteProfile() || EditingProfile is not { } target) return;
        try
        {
            store.Save(Profiles.Where(profile => profile.Id != target.Id));
            var wasActive = SelectedProfile?.Id == target.Id;
            Profiles.Remove(target);
            if (wasActive) SelectedProfile = Profiles.FirstOrDefault();
            OnPropertyChanged(nameof(HasNoProfiles));
            CloseProfileEditor();
            Status = $"Профиль «{target.Name}» удалён";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProfileEditorError = $"Не удалось удалить профиль — {exception.Message}";
        }
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (!IsProfileEditorOpen || IsLocalBuildImportOpen) return;
        ProfileEditorError = "";
        var existing = EditingProfile;
        if (loadFailed) { ProfileEditorError = "Сначала устраните ошибку чтения профилей"; return; }
        if (string.IsNullOrWhiteSpace(ProfileName)) { ProfileEditorError = "Укажите имя профиля"; return; }
        if (!Games.Any(game => game.Id == GameId)) { ProfileEditorError = "Выберите игру"; return; }
        if (existing?.ActionsEngine is not null && GameId != existing.GameId)
        {
            ProfileEditorError = "Игра закреплена за сохранённой сборкой";
            return;
        }
        if (RequiresLocalProfileBuild && string.IsNullOrEmpty(ProfileBuildId))
        {
            ProfileEditorError = "Выберите или импортируйте локальную сборку";
            return;
        }
        if (!string.IsNullOrEmpty(ProfileBuildId) && !Builds.Any(build => build.Id == ProfileBuildId && build.GameId == GameId))
        {
            ProfileEditorError = "Выберите сборку для этой игры или сбросьте выбор сборки";
            return;
        }

        var enginePreference = string.IsNullOrWhiteSpace(SelectedEngineChoice) || SelectedEngineChoice.StartsWith("local:", StringComparison.Ordinal)
            ? "auto" : SelectedEngineChoice;
        var profile = new GameProfile
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            CreatedFromManifest = existing is not null && ManifestProfiles.IsProvided(existing),
            Name = ProfileName.Trim(), GameId = GameId, GamePath = GamePath.Trim(),
            WorkflowRunUrl = existing?.WorkflowRunUrl ?? "", GamedataPath = GamedataPath.Trim(),
            BuildId = ProfileBuildId ?? "", EngineVersionPreference = enginePreference,
            ActionsEngine = existing?.ActionsEngine
        };
        var updated = Profiles.ToList();
        var index = updated.FindIndex(item => item.Id == profile.Id);
        if (index < 0) updated.Add(profile);
        else updated[index] = profile;
        try
        {
            store.Save(updated);
            var updateSelection = SelectedProfile is null || SelectedProfile.Id == profile.Id;
            if (index < 0) Profiles.Add(profile);
            else Profiles[index] = profile;
            if (updateSelection) SelectedProfile = profile;
            OnPropertyChanged(nameof(HasNoProfiles));
            CloseProfileEditor();
            Status = "Профиль сохранён";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProfileEditorError = $"Не удалось сохранить профиль — {exception.Message}";
        }
    }

    private string? GetEditedProfileFolder()
    {
        if (EditingProfile is not { } profile) return null;
        try
        {
            var folder = new ProfileEnvironmentService(store.DirectoryPath).GetProfileDirectory(profile);
            return Directory.Exists(folder) ? folder : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    [RelayCommand]
    private void OpenEditedProfileFolder()
    {
        if (GetEditedProfileFolder() is { } folder) OpenDirectory(folder);
        NotifyProfileFolderAvailability();
    }

    [RelayCommand]
    private void OpenEditedProfileLogs()
    {
        if (EditingProfile is { } profile)
            OpenLogsFolder(profile);
        NotifyProfileFolderAvailability();
    }
}
