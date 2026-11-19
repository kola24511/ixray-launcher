using System;
using System.Collections.Generic;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private string? savesError;

    public IReadOnlyList<ProfileSaveFile> ProfileSaveFiles { get; private set; } = [];
    public string SavesTabLabel => $"СОХРАНЕНИЯ {ProfileSaveFiles.Count}";
    public bool HasProfileSaves => ProfileSaveFiles.Count > 0;
    public string SavesEmptyText => SelectedProfile switch
    {
        null => "Выберите профиль для просмотра сохранений",
        { GameId: not "cop" } => "Загрузка сохранений пока доступна для «Зова Припяти»",
        _ => savesError ?? "В этом профиле пока нет сохранений"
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
                savesError = "Не удалось прочитать список сохранений — " + exception.Message;
            }
        }

        OnPropertyChanged(nameof(ProfileSaveFiles));
        OnPropertyChanged(nameof(SavesTabLabel));
        OnPropertyChanged(nameof(HasProfileSaves));
        OnPropertyChanged(nameof(SavesEmptyText));
        LaunchProfileCommand.NotifyCanExecuteChanged();
    }
}
