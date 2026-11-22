using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Common;

namespace IXRay.Launcher.ViewModels;

public sealed record EngineImportRequest(string Path, string? EngineDirectory = null);

public partial class MainWindowViewModel
{
    private LocalBuildDraft? localBuildDraft;
    private int buildImportRevision;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuildListVisible))]
    private bool isLocalBuildImportOpen;
    [ObservableProperty] private bool isLocalBuildImportBusy;
    [ObservableProperty] private string localBuildImportMessage = "";
    [ObservableProperty] private double localBuildImportPercent;
    [ObservableProperty] private bool isLocalBuildImportIndeterminate = true;
    [ObservableProperty] private string importBuildName = "";
    [ObservableProperty] private string importBuildVersion = "";
    [ObservableProperty] private string importBuildBinariesPath = "";
    public IReadOnlyList<LocalBuildGameEditor> ImportBuildGames { get; } = LocalBuildGameEditor.CreateAll();
    public bool HasLocalBuildDraft => localBuildDraft is not null;

    [RelayCommand]
    private void OpenLocalBuildImport()
    {
        if (!IsBuildSettings || !IsSettingsOpen) return;
        CloseBuildEditor();
        IsLocalBuildImportOpen = true;
    }

    [RelayCommand]
    private void CloseLocalBuildImport()
    {
        if (!IsLocalBuildImportOpen) return;
        buildImportRevision++;
        ImportLocalBuildCommand.Cancel();
        IsLocalBuildImportOpen = false;
        LocalBuildImportMessage = "";
        DiscardLocalBuildDraft();
    }

    private void DiscardLocalBuildDraft()
    {
        if (localBuildDraft is not { } draft) return;
        localBuildDraft = null;
        OnPropertyChanged(nameof(HasLocalBuildDraft));
        _ = Task.Run(() => new LocalBuildImportService(DataDirectory).Discard(draft));
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ImportLocalBuildAsync(EngineImportRequest request, CancellationToken cancellationToken)
    {
        var source = request.Path;
        if (!IsLocalBuildImportOpen || IsLocalBuildImportBusy || string.IsNullOrWhiteSpace(source)) return;
        DiscardLocalBuildDraft();
        IsLocalBuildImportBusy = true;
        LocalBuildImportPercent = 0;
        IsLocalBuildImportIndeterminate = true;
        LocalBuildImportMessage = "Подготовка сборки…";
        var revision = buildImportRevision;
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
            var draft = await Task.Run(() => importer.ImportAsync(source, progress, cancellationToken, request.EngineDirectory), cancellationToken);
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
            LoadBuildGameFiles(ImportBuildGames, draft.Build);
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
        if (!IsBuildSettings || !IsLocalBuildImportOpen || IsLocalBuildImportBusy || localBuildDraft is not { } draft) return;
        if (buildsLoadFailed) { LocalBuildImportMessage = "Сначала устраните ошибку чтения сборок"; return; }
        var name = ImportBuildName.Trim();
        var version = ImportBuildVersion.Trim();
        var binaries = ImportBuildBinariesPath.Trim();
        if (name.Length == 0 || version.Length == 0)
        {
            LocalBuildImportMessage = "Укажите название и версию сборки";
            return;
        }
        if (ValidateBuildPaths(binaries, ImportBuildGames) is { } error)
        {
            LocalBuildImportMessage = error;
            return;
        }

        try
        {
            var build = new LocalEngineBuild
            {
                Id = draft.Build.Id, Name = name, Version = version,
                BinariesPath = Path.GetFullPath(binaries), GameFiles = CollectBuildGameFiles(ImportBuildGames)
            };
            PersistBuild(build);
            localBuildDraft = null;
            OnPropertyChanged(nameof(HasLocalBuildDraft));
            CloseLocalBuildImport();
            Status = "Сборка сохранена";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            LocalBuildImportMessage = $"Не удалось сохранить сборку — {exception.Message}";
        }
    }
}
