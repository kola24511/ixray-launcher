using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Common;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private LocalBuildDraft? localBuildDraft;
    private int buildImportRevision;
    [ObservableProperty] private bool isLocalBuildImportOpen;
    [ObservableProperty] private bool isLocalBuildImportBusy;
    [ObservableProperty] private string localBuildImportMessage = "";
    [ObservableProperty] private double localBuildImportPercent;
    [ObservableProperty] private bool isLocalBuildImportIndeterminate = true;
    [ObservableProperty] private LocalEngineBuild? localBuildToUse;
    [ObservableProperty] private string importBuildName = "";
    [ObservableProperty] private string importBuildVersion = "";
    [ObservableProperty] private string importBuildBinariesPath = "";
    [ObservableProperty] private string importBuildGamedataPath = "";
    [ObservableProperty] private string importBuildFsConfigPath = "";
    public bool HasLocalBuildDraft => localBuildDraft is not null;
    public IReadOnlyList<LocalEngineBuild> AvailableLocalBuilds => Builds.Where(build => build.GameId == GameId).ToArray();
    public bool HasAvailableLocalBuilds => AvailableLocalBuilds.Count > 0;

    [RelayCommand]
    private void OpenLocalBuildImport()
    {
        if (!IsProfileEditorOpen || IsEditingActionsProfile) return;
        NotifyAvailableLocalBuildsChanged();
        IsLocalBuildImportOpen = true;
    }

    [RelayCommand]
    private void CloseLocalBuildImport()
    {
        if (!IsLocalBuildImportOpen) return;
        buildImportRevision++;
        ImportLocalBuildCommand.Cancel();
        IsLocalBuildImportOpen = false;
        LocalBuildToUse = null;
        LocalBuildImportMessage = "";
        DiscardLocalBuildDraft();
    }

    [RelayCommand]
    private void UseLocalBuild()
    {
        if (LocalBuildToUse is { } build) SelectLocalBuild(build);
    }

    private void SelectLocalBuild(LocalEngineBuild build)
    {
        if (!IsProfileEditorOpen || !IsLocalBuildImportOpen || IsLocalBuildImportBusy
            || build.GameId != GameId || !Builds.Contains(build)) return;
        SelectedEngineChoice = "local:" + build.Id;
        RebuildEngineChoices();
        CloseLocalBuildImport();
    }

    private void NotifyAvailableLocalBuildsChanged()
    {
        OnPropertyChanged(nameof(AvailableLocalBuilds));
        OnPropertyChanged(nameof(HasAvailableLocalBuilds));
    }

    private void DiscardLocalBuildDraft()
    {
        if (localBuildDraft is not { } draft) return;
        localBuildDraft = null;
        OnPropertyChanged(nameof(HasLocalBuildDraft));
        _ = Task.Run(() => new LocalBuildImportService(DataDirectory).Discard(draft));
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ImportLocalBuildAsync(string source, CancellationToken cancellationToken)
    {
        if (!IsLocalBuildImportOpen || IsLocalBuildImportBusy || string.IsNullOrWhiteSpace(source)) return;
        if (string.IsNullOrEmpty(GameId))
        {
            LocalBuildImportMessage = "Сначала выберите игру в профиле";
            return;
        }

        DiscardLocalBuildDraft();
        IsLocalBuildImportBusy = true;
        LocalBuildImportPercent = 0;
        IsLocalBuildImportIndeterminate = true;
        LocalBuildImportMessage = "Подготовка сборки…";
        var revision = buildImportRevision;
        var game = GameId;
        var importer = new LocalBuildImportService(DataDirectory);
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsLocalBuildImportBusy || cancellationToken.IsCancellationRequested || revision != buildImportRevision) return;
            LocalBuildImportMessage = "Распаковка сборки…";
            IsLocalBuildImportIndeterminate = !update.Percent.HasValue;
            LocalBuildImportPercent = update.Percent ?? 0;
        });
        try
        {
            var draft = await Task.Run(() => importer.ImportAsync(source, game, progress, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested || revision != buildImportRevision)
            {
                await Task.Run(() => importer.Discard(draft));
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            localBuildDraft = draft;
            ImportBuildName = draft.Build.Name;
            ImportBuildVersion = draft.Build.Version;
            ImportBuildBinariesPath = draft.Build.BinariesPath;
            ImportBuildGamedataPath = draft.Build.GamedataPath;
            ImportBuildFsConfigPath = draft.Build.FsConfigPath;
            LocalBuildImportMessage = "";
            OnPropertyChanged(nameof(HasLocalBuildDraft));
        }
        catch (OperationCanceledException)
        {
            if (revision == buildImportRevision) LocalBuildImportMessage = "Импорт отменён";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException or SharpCompressException)
        {
            if (revision == buildImportRevision)
                LocalBuildImportMessage = $"Не удалось импортировать сборку — {exception.Message}";
        }
        finally
        {
            IsLocalBuildImportBusy = false;
        }
    }

    [RelayCommand]
    private void SaveImportedBuild()
    {
        if (!IsProfileEditorOpen || !IsLocalBuildImportOpen || IsLocalBuildImportBusy || localBuildDraft is not { } draft) return;
        if (buildsLoadFailed) { LocalBuildImportMessage = "Сначала устраните ошибку чтения сборок"; return; }
        var name = ImportBuildName.Trim();
        var version = ImportBuildVersion.Trim();
        var binaries = ImportBuildBinariesPath.Trim();
        var gamedata = ImportBuildGamedataPath.Trim();
        var config = ImportBuildFsConfigPath.Trim();
        if (name.Length == 0 || version.Length == 0)
        {
            LocalBuildImportMessage = "Укажите название и версию сборки";
            return;
        }
        var executable = LocalBuildImportService.ExecutableName(GameId);
        if (binaries.Length == 0 || !File.Exists(Path.Combine(binaries, executable)))
        {
            LocalBuildImportMessage = $"Укажите папку, где находится {executable}";
            return;
        }
        if (gamedata.Length > 0 && !Directory.Exists(gamedata))
        {
            LocalBuildImportMessage = "Указанная папка геймдаты не найдена";
            return;
        }
        if (!File.Exists(config) || !config.EndsWith(".ltx", StringComparison.OrdinalIgnoreCase))
        {
            LocalBuildImportMessage = "Укажите файл fsgame.ltx или fs.ltx для этой сборки";
            return;
        }

        try
        {
            var build = new LocalEngineBuild
            {
                Id = draft.Build.Id, GameId = GameId, Name = name, Version = version,
                BinariesPath = Path.GetFullPath(binaries),
                GamedataPath = gamedata.Length == 0 ? "" : Path.GetFullPath(gamedata),
                FsConfigPath = Path.GetFullPath(config)
            };
            PersistBuild(build);
            localBuildDraft = null;
            OnPropertyChanged(nameof(HasLocalBuildDraft));
            SelectLocalBuild(build);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            LocalBuildImportMessage = $"Не удалось сохранить сборку — {exception.Message}";
        }
    }
}
