using System;
using System.Collections.Generic;
using System.IO;
using CommunityToolkit.Mvvm.Input;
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
    public LocalizedText SavesEmptyText => SelectedProfile switch
    {
        null => L("SelectAProfileToViewSaves"),
        { } profile when !ProfileEnvironmentService.SupportsGame(profile.GameId) => L("SavesUnavailableForGame"),
        _ => savesError ?? L("NoSavesInThisProfileYet")
    };

    [RelayCommand]
    private void RefreshSaves()
    {
        savesError = null;
        ProfileSaveFiles = [];
        if (SelectedProfile is { } profile)
        {
            try { ProfileSaveFiles = new ProfileSaves(store.DirectoryPath).List(profile); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                savesError = L("CouldNotReadTheSaveList") + Describe(exception);
            }
        }

        OnPropertyChanged(nameof(ProfileSaveFiles));
        OnPropertyChanged(nameof(SavesTabLabel));
        OnPropertyChanged(nameof(HasProfileSaves));
        OnPropertyChanged(nameof(SavesEmptyText));
        LaunchProfileCommand.NotifyCanExecuteChanged();
    }
}
