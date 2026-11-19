using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private IReadOnlyList<ProfileLogItem> profileLogs = [];
    private string? logsError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleLogs), nameof(HasVisibleLogs), nameof(LogsEmptyText))]
    private string logSearch = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenLog))]
    private LogViewerViewModel? logViewer;

    public bool HasOpenLog => LogViewer is not null;
    public string LogsTabLabel => $"ЛОГИ {profileLogs.Count}";
    public IEnumerable<ProfileLogItem> VisibleLogs
        => profileLogs.Where(log => log.File.Name.Contains(LogSearch.Trim(), StringComparison.OrdinalIgnoreCase));
    public bool HasVisibleLogs => VisibleLogs.Any();
    public string LogsEmptyText => SelectedProfile is null ? "Выберите профиль для просмотра логов"
        : logsError ?? (profileLogs.Count == 0 ? "Логи игры пока отсутствуют" : "По этому запросу логи не найдены");

    [RelayCommand]
    private void RefreshLogs()
    {
        logsError = null;
        profileLogs = [];
        if (SelectedProfile is { } profile)
        {
            try
            {
                profileLogs = new ProfileLogs(store.DirectoryPath).List(profile)
                    .Select(file => new ProfileLogItem(file)).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                logsError = "Не удалось прочитать список логов — " + exception.Message;
            }
        }

        OnPropertyChanged(nameof(LogsTabLabel));
        OnPropertyChanged(nameof(VisibleLogs));
        OnPropertyChanged(nameof(HasVisibleLogs));
        OnPropertyChanged(nameof(LogsEmptyText));
    }

    [RelayCommand]
    private void OpenLogFile(ProfileLogItem log)
    {
        if (!profileLogs.Contains(log)) return;
        if (!log.File.IsText)
        {
            OpenLogExternally(log);
            return;
        }

        CloseLogViewer();
        var viewer = new LogViewerViewModel(log);
        LogViewer = viewer;
        _ = viewer.ReloadCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void CloseLogViewer()
    {
        LogViewer?.ReloadCommand.Cancel();
        LogViewer = null;
    }

    [RelayCommand]
    private void OpenProfileLogs()
    {
        if (SelectedProfile is not { } profile)
        {
            Status = "Выберите профиль";
            return;
        }

        try
        {
            var folder = new ProfileLogs(store.DirectoryPath).GetLogsFolder(profile);
            if (folder is null) Status = "Папка логов появится после запуска игры";
            else OpenDirectory(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Status = "Не удалось найти папку логов — " + exception.Message;
        }
    }

    [RelayCommand]
    private void OpenLogFileFolder(ProfileLogItem log)
    {
        if (profileLogs.Contains(log) && Path.GetDirectoryName(log.File.FullPath) is { } folder)
            OpenDirectory(folder);
    }
    [RelayCommand]
    private void OpenLogExternally(ProfileLogItem log)
    {
        if (!profileLogs.Contains(log) && LogViewer?.Log != log) return;
        try
        {
            if (!File.Exists(log.File.FullPath))
            {
                Status = "Файл лога не найден · " + log.File.Name;
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = log.File.FullPath, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = "Не удалось открыть лог внешним приложением — " + exception.Message;
        }
    }
}
