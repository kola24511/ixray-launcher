using System;
using System.Collections.Generic;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private LocalizedText? savesError;

    public IReadOnlyList<ProfileSaveFile> ProfileSaveFiles { get; private set; } = [];
    public LocalizedText SavesTabLabel => L("SavesTabCount", ProfileSaveFiles.Count);
    public bool HasProfileSaves => ProfileSaveFiles.Count > 0;
    public bool HasLegacySaves { get; private set; }
    public bool HasSavesEngine { get; private set; }
    public LocalizedText SavesEmptyText => SelectedProfile switch
    {
        null => L("SelectAProfileToViewSaves"),
        { } profile when !ProfileEnvironmentService.SupportsGame(profile.GameId) => L("SavesUnavailableForGame"),
        _ => savesError ?? (HasSavesEngine ? L("NoSavesForSelectedEngine") : L("SelectEngineToViewSaves"))
    };

    internal ProfileSaves? GetSavesForEngine(GameProfile profile)
        => ProfileSaveScope.ForEngine(profile, ResolveProfileRelease(profile), FindLocalEngine(profile)) is { } scope
            ? new ProfileSaves(store.DirectoryPath, scope) : null;

    [RelayCommand]
    private void OpenEngineSavesFolder()
    {
        if (SelectedProfile is not { } profile || GetSavesForEngine(profile) is not { } saves) return;
        try { OpenDirectory(saves.EnsureDirectory(profile)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = L("CouldNotOpenFolder") + Describe(exception);
        }
    }

    [RelayCommand]
    private void OpenLegacySavesFolder()
    {
        if (SelectedProfile is { } profile && HasLegacySaves)
            OpenDirectory(new ProfileSaves(store.DirectoryPath).GetDirectory(profile));
    }

    [RelayCommand]
    private void RefreshSaves()
    {
        savesError = null;
        ProfileSaveFiles = [];
        HasLegacySaves = HasSavesEngine = false;
        if (SelectedProfile is { } profile)
        {
            try
            {
                var saves = GetSavesForEngine(profile);
                HasSavesEngine = saves is not null;
                ProfileSaveFiles = saves?.List(profile) ?? [];
                HasLegacySaves = new ProfileSaves(store.DirectoryPath).List(profile).Count > 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                savesError = L("CouldNotReadTheSaveList") + Describe(exception);
            }
        }

        OnPropertyChanged(nameof(ProfileSaveFiles));
        OnPropertyChanged(nameof(SavesTabLabel));
        OnPropertyChanged(nameof(HasProfileSaves));
        OnPropertyChanged(nameof(HasLegacySaves));
        OnPropertyChanged(nameof(HasSavesEngine));
        OnPropertyChanged(nameof(SavesEmptyText));
        LaunchProfileCommand.NotifyCanExecuteChanged();
    }
}
