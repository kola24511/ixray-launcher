using System;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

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
    [ObservableProperty] private LocalizedText profileEditorError = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    private bool isDeletePending;

    public bool HasEditingProfile => EditingProfile is not null;
    public bool HasEditedProfileFolder => GetEditedProfileFolder() is not null;
    public bool HasEditedProfileLogsFolder => HasLogsFolder(EditingProfile);
    public bool IsProfileDeleteVisible => EditingProfile is { } profile && !ManifestProfiles.IsProvided(profile);
    public bool RequiresLocalProfileBuild => IsProfileEditorOpen && EditingProfile is null;
    public LocalizedText ProfileEditorTitle => HasEditingProfile ? L("ProfileSettings") : L("NewProfile");
    public bool IsEditingActionsProfile => EditingProfile?.ActionsEngine is not null;
    public LocalizedText EditedActionsEngineLabel => EditingProfile?.ActionsEngine?.DisplayName ?? "";

    [RelayCommand]
    private void OpenProfileSettings()
    {
        if (SelectedProfile is { } profile)
            OpenProfileEditor(profile);
        else
        {
            CloseProfileEditor();
            SelectedSettingsSection = "profiles";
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
        IsProfileEditorOpen = false;
        SelectedSettingsSection = "profiles";
        EditingProfile = profile;
        ProfileName = profile?.Name ?? "";
        GameId = profile?.GameId ?? Games.FirstOrDefault()?.Id ?? "";
        GamePath = profile?.GamePath ?? "";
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
            Status = L("ProfileDeleted", UiLanguage.ProfileName(target));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProfileEditorError = L("CouldNotDeleteTheProfile", Describe(exception));
        }
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (!IsProfileEditorOpen) return;
        ProfileEditorError = "";
        var existing = EditingProfile;
        if (loadFailed) { ProfileEditorError = L("ResolveTheProfileLoadingErrorFirst"); return; }
        if (string.IsNullOrWhiteSpace(ProfileName)) { ProfileEditorError = L("EnterAProfileName"); return; }
        if (!Games.Any(game => game.Id == GameId)) { ProfileEditorError = L("ChooseAGame"); return; }
        if (existing?.ActionsEngine is not null && GameId != existing.GameId)
        {
            ProfileEditorError = L("TheGameIsTiedToTheSavedBuild");
            return;
        }
        if (RequiresLocalProfileBuild && string.IsNullOrEmpty(ProfileBuildId))
        {
            ProfileEditorError = L("SelectRegisteredLocalBuild");
            return;
        }
        if (!string.IsNullOrEmpty(ProfileBuildId) && !Builds.Any(build => build.Id == ProfileBuildId && build.GetGameFiles(GameId) is not null))
        {
            ProfileEditorError = L("SelectABuildForThisGameOrClearTheSelection");
            return;
        }

        var enginePreference = string.IsNullOrWhiteSpace(SelectedEngineChoice) || SelectedEngineChoice.StartsWith("local:", StringComparison.Ordinal)
            ? "auto" : SelectedEngineChoice;
        var profile = new GameProfile
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            CreatedFromManifest = existing is not null && ManifestProfiles.IsProvided(existing),
            Name = ProfileName.Trim(), GameId = GameId, GamePath = GamePath.Trim(),
            WorkflowRunUrl = existing?.WorkflowRunUrl ?? "", GamedataPath = existing?.GamedataPath ?? "",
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
            Status = L("ProfileSaved");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ProfileEditorError = L("CouldNotSaveProfile", Describe(exception));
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
