using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private IReadOnlyList<ProfileLogItem> profileLogs = [];
    private string? logsProfileId;
    private LocalizedText? logsError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleLogs), nameof(HasVisibleLogs), nameof(LogsEmptyText))]
    private string logSearch = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenLog))]
    private LogViewerViewModel? logViewer;

    public bool HasOpenLog => LogViewer is not null;
    public bool HasProfileLogsFolder => HasLogsFolder(SelectedProfile);
    public LocalizedText LogsTabLabel => L("LogsTabCount", profileLogs.Count);
    public IEnumerable<ProfileLogItem> VisibleLogs
        => profileLogs.Where(log => log.File.Name.Contains(LogSearch.Trim(), StringComparison.OrdinalIgnoreCase));
    public bool HasVisibleLogs => VisibleLogs.Any();
    private int SelectedLogCount => VisibleLogs.Count(log => log.IsSelected);
    public bool HasSelectedLogs => SelectedLogCount > 0;
    public bool? AllVisibleLogsSelected
    {
        get
        {
            var count = SelectedLogCount;
            return count == 0 ? false : count == VisibleLogs.Count() ? true : null;
        }
    }
    public LocalizedText DeleteSelectedLogsLabel => L("DeleteFormat", SelectedLogCount);

    public IReadOnlyList<ProfileLogItem> GetSelectedLogs() => VisibleLogs.Where(log => log.IsSelected).ToArray();
    public LocalizedText LogsEmptyText => SelectedProfile is null ? L("SelectAProfileToViewLogs")
        : logsError ?? (profileLogs.Count == 0 ? L("NoGameLogsYet") : L("NoLogsMatchYourSearch"));

    partial void OnLogSearchChanged(string value)
    {
        var visible = VisibleLogs.ToHashSet();
        foreach (var log in profileLogs.Where(log => !visible.Contains(log)))
            log.IsSelected = false;
        NotifyLogSelectionChanged();
    }

    [RelayCommand]
    private void ToggleLogSelection(ProfileLogItem log)
    {
        if (!VisibleLogs.Contains(log)) return;
        log.IsSelected = !log.IsSelected;
        NotifyLogSelectionChanged();
    }

    [RelayCommand]
    private void ToggleAllVisibleLogs()
    {
        var selected = AllVisibleLogsSelected != true;
        foreach (var log in VisibleLogs)
            log.IsSelected = selected;
        NotifyLogSelectionChanged();
    }

    private void NotifyLogSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelectedLogs));
        OnPropertyChanged(nameof(AllVisibleLogsSelected));
        OnPropertyChanged(nameof(DeleteSelectedLogsLabel));
    }

    [RelayCommand]
    private void RefreshLogs()
    {
        var profile = SelectedProfile;
        HashSet<ProfileLogFile> selected = profile?.Id == logsProfileId
            ? GetSelectedLogs().Select(log => log.File).ToHashSet() : [];
        logsProfileId = profile?.Id;
        logsError = null;
        profileLogs = [];
        if (profile is not null)
        {
            try
            {
                profileLogs = new ProfileLogs(store.DirectoryPath).List(profile)
                    .Select(file => new ProfileLogItem(file) { IsSelected = selected.Contains(file) }).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                logsError = L("CouldNotReadTheLogList") + Describe(exception);
            }
        }

        NotifyProfileFolderAvailability();
        OnPropertyChanged(nameof(LogsTabLabel));
        OnPropertyChanged(nameof(VisibleLogs));
        OnPropertyChanged(nameof(HasVisibleLogs));
        OnPropertyChanged(nameof(LogsEmptyText));
        NotifyLogSelectionChanged();
    }

    [RelayCommand]
    private void OpenLogFile(ProfileLogItem log)
    {
        if (!log.File.IsText || !profileLogs.Contains(log)) return;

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
            Status = L("SelectAProfile");
            return;
        }

        OpenLogsFolder(profile);
        NotifyProfileFolderAvailability();
    }

    private bool HasLogsFolder(GameProfile? profile)
    {
        if (profile is null) return false;
        try { return new ProfileLogs(store.DirectoryPath).GetLogsFolder(profile) is not null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    private void NotifyProfileFolderAvailability()
    {
        OnPropertyChanged(nameof(HasProfileLogsFolder));
        OnPropertyChanged(nameof(HasEditedProfileFolder));
        OnPropertyChanged(nameof(HasEditedProfileLogsFolder));
    }

    private void OpenLogsFolder(GameProfile profile)
    {
        try
        {
            var folder = new ProfileLogs(store.DirectoryPath).GetLogsFolder(profile);
            if (folder is null) Status = L("LogsFolderNotFound");
            else OpenDirectory(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Status = L("CouldNotFindTheLogsFolder") + Describe(exception);
        }
    }

    [RelayCommand]
    private async Task DeleteLogFilesAsync(IReadOnlyList<ProfileLogItem> logs)
    {
        if (logs.Count == 0) return;
        var targets = logs.Distinct().ToArray();
        if (SelectedProfile is not { } profile || targets.Any(log => !profileLogs.Contains(log)))
        {
            Status = L("LogSelectionChanged");
            return;
        }

        var errors = await Task.Run(() =>
        {
            var service = new ProfileLogs(store.DirectoryPath);
            var failures = new List<LocalizedText>();
            foreach (var log in targets)
            {
                try { service.Delete(profile, log.File); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    failures.Add(Compose($"{log.Name} — {Describe(exception)}"));
                }
            }
            return failures;
        });

        RefreshLogs();
        if (errors.Count == 0)
            Status = targets.Length == 1 ? L("LogDeleted", targets[0].Name) : L("LogFilesDeleted", targets.Length);
        else
            Status = L("DeletedOfCouldNotDelete", targets.Length - errors.Count, targets.Length, Join(" · ", errors));
    }

    [RelayCommand]
    private void OpenLogFileFolder(ProfileLogItem log)
    {
        if (profileLogs.Contains(log) && Path.GetDirectoryName(log.File.FullPath) is { } folder)
            OpenDirectory(folder);
    }
}
