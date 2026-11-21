using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private bool buildsLoadFailed;
    public ObservableCollection<LocalEngineBuild> Builds { get; } = [];
    public bool HasNoBuilds => Builds.Count == 0;
    public bool CanDeleteBuild => SelectedEngineBuild is not null;
    [ObservableProperty] private LocalEngineBuild? selectedEngineBuild;
    [ObservableProperty] private string buildName = "";
    [ObservableProperty] private string buildVersion = "";
    [ObservableProperty] private string buildGameId = "cop";
    [ObservableProperty] private string binariesPath = "";
    [ObservableProperty] private string fsConfigPath = "";
    [ObservableProperty] private string buildGamedataPath = "";
    [ObservableProperty] private string gamedataPath = "";
    [ObservableProperty] private string profileBuildId = "";
    [ObservableProperty] private bool isBuildDeletePending;
    public bool IsBuildSettings => DeveloperMode && SelectedSettingsSection == "Движки";

    private void LoadBuilds()
    {
        try
        {
            foreach (var build in store.LoadBuilds()) Builds.Add(build);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            buildsLoadFailed = true;
            Status = $"Ошибка чтения сборок — {exception.Message}";
        }
    }

    partial void OnSelectedEngineBuildChanged(LocalEngineBuild? value)
    {
        BuildName = value?.Name ?? "";
        BuildVersion = value?.Version ?? "";
        BuildGameId = value?.GameId ?? "cop";
        BinariesPath = value?.BinariesPath ?? "";
        FsConfigPath = value?.FsConfigPath ?? "";
        BuildGamedataPath = value?.GamedataPath ?? "";
        IsBuildDeletePending = false;
        OnPropertyChanged(nameof(CanDeleteBuild));
    }

    [RelayCommand]
    private void NewBuild()
    {
        SelectedEngineBuild = null;
        BuildName = "";
        BuildVersion = "";
        BuildGameId = Games.FirstOrDefault()?.Id ?? "";
        BinariesPath = "";
        FsConfigPath = "";
        BuildGamedataPath = "";
        IsBuildDeletePending = false;
        SelectedSettingsSection = "Движки";
        IsSettingsOpen = true;
        Status = "Новая локальная сборка";
    }

    [RelayCommand]
    private void EditBuild(LocalEngineBuild build)
    {
        SelectedEngineBuild = build;
        SelectedSettingsSection = "Движки";
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void ClearProfileBuild() => SelectedEngineChoice = "auto";

    [RelayCommand]
    private void SaveBuild()
    {
        if (buildsLoadFailed) { Status = "Сначала устраните ошибку чтения сборок"; return; }
        if (string.IsNullOrWhiteSpace(BuildName) || string.IsNullOrWhiteSpace(BuildVersion))
        {
            Status = "Укажите название и версию сборки";
            return;
        }
        if (!Games.Any(game => game.Id == BuildGameId)) { Status = "Выберите игру"; return; }
        var binaries = BinariesPath.Trim();
        var fsConfig = FsConfigPath.Trim();
        if (!Directory.Exists(binaries)) { Status = "Папка бинарников не найдена"; return; }
        if (fsConfig.Length > 0 && !Directory.Exists(fsConfig) && !File.Exists(fsConfig))
        {
            Status = "Файл или папка LTX не найдены";
            return;
        }
        var gamedata = BuildGamedataPath.Trim();
        if (gamedata.Length > 0 && !Directory.Exists(gamedata))
        {
            Status = "Папка геймдаты не найдена";
            return;
        }
        if (SelectedEngineBuild is { } existing && existing.GameId != BuildGameId
            && Profiles.Any(profile => profile.BuildId == existing.Id && profile.GameId != BuildGameId))
        {
            Status = "Сборка используется профилем другой игры. Создайте отдельную сборку.";
            return;
        }
        var build = new LocalEngineBuild
        {
            Id = SelectedEngineBuild?.Id ?? Guid.NewGuid().ToString("N"),
            Name = BuildName.Trim(), Version = BuildVersion.Trim(), GameId = BuildGameId,
            BinariesPath = Path.GetFullPath(binaries),
            GamedataPath = gamedata.Length == 0 ? "" : Path.GetFullPath(gamedata),
            FsConfigPath = fsConfig.Length == 0 ? "" : Path.GetFullPath(fsConfig)
        };
        try
        {
            PersistBuild(build);
            SelectedEngineBuild = build;
            Status = "Сборка сохранена";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось сохранить сборку — {exception.Message}";
        }
    }

    [RelayCommand]
    private void RequestDeleteBuild() => IsBuildDeletePending = SelectedEngineBuild is not null;

    [RelayCommand]
    private void CancelDeleteBuild() => IsBuildDeletePending = false;

    [RelayCommand]
    private void DeleteBuild()
    {
        if (SelectedEngineBuild is null || !IsBuildDeletePending || buildsLoadFailed) return;
        var target = SelectedEngineBuild;
        if (Profiles.Any(profile => profile.BuildId == target.Id) || ProfileBuildId == target.Id)
        {
            Status = "Сначала отвяжите сборку от профилей";
            return;
        }
        try
        {
            store.SaveBuilds(Builds.Where(build => build.Id != target.Id));
            Builds.Remove(target);
            SelectedEngineBuild = Builds.FirstOrDefault();
            IsBuildDeletePending = false;
            NotifyBuildsChanged();
            Status = "Запись сборки удалена. Исходные файлы сохранены.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось удалить сборку — {exception.Message}";
        }
    }

    private void PersistBuild(LocalEngineBuild build)
    {
        var existing = Builds.FirstOrDefault(item => item.Id == build.Id);
        var updated = existing is null ? Builds.Append(build) : Builds.Select(item => item == existing ? build : item);
        store.SaveBuilds(updated);
        if (existing is null) Builds.Add(build);
        else Builds[Builds.IndexOf(existing)] = build;
        NotifyBuildsChanged();
    }

    private void NotifyBuildsChanged()
    {
        OnPropertyChanged(nameof(HasNoBuilds));
        NotifyAvailableLocalBuildsChanged();
        RebuildEngineChoices();
        RebuildCatalog();
    }
}
