using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed partial class ProfileLogItem(ProfileLogFile file) : ObservableObject
{
    [ObservableProperty] private bool isSelected;

    public ProfileLogFile File { get; } = file;
    public string Name => File.Name;
    public LocalizedText Size => FormatSize(File.SizeBytes);
    public LocalizedText Description => Compose($"{L("Modified", File.ModifiedLocal)} · {File.Engine?.Label ?? L("LogEngineUnknown")}");

    internal static LocalizedText FormatSize(long bytes)
    {
        if (bytes < 1024) return L("Bytes", bytes);
        return bytes < 1024L * 1024
            ? L("LogKilobytes", bytes / 1024d)
            : L("LogMegabytes", bytes / (1024d * 1024));
    }
}

public sealed partial class LogViewerViewModel(ProfileLogItem log) : ObservableObject
{
    private ProfileLogDocument? document;

    [ObservableProperty] private bool autoScroll = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatches), nameof(CanCopy))]
    private bool isReading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatches), nameof(CanCopy))]
    private LocalizedText error = "";

    [ObservableProperty] private LogSeverity? severity;
    [ObservableProperty] private string? searchText;
    [ObservableProperty] private bool addonLoadingOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatches), nameof(CanCopy))]
    private IReadOnlyList<ProfileLogLine> visibleLines = [];

    public ProfileLogItem Log { get; } = log;
    public LocalizedText AllLabel => L("All", document?.MatchingCount ?? 0);
    public LocalizedText ErrorLabel => L("Errors", document?.ErrorCount ?? 0);
    public LocalizedText WarningLabel => L("Warnings", document?.WarningCount ?? 0);
    public LocalizedText InfoLabel => L("Info", document?.InfoCount ?? 0);
    public bool IsAllSelected => Severity is null;
    public bool IsErrorSelected => Severity == LogSeverity.Error;
    public bool IsWarningSelected => Severity == LogSeverity.Warning;
    public bool IsInfoSelected => Severity == LogSeverity.Info;
    public bool ShowNoMatches => document is not null && !IsReading && !Error.HasText && VisibleLines.Count == 0;
    public bool CanCopy => !IsReading && !Error.HasText && VisibleLines.Count != 0;
    public LocalizedText ViewerStatus
    {
        get
        {
            if (document is null) return "";
            var size = ProfileLogItem.FormatSize(document.SizeBytes);
            return VisibleLines.Count == document.TotalLines
                ? L("TotalLogLineCount", document.TotalLines, size)
                : L("FilteredLogLineCount", VisibleLines.Count, document.TotalLines, size);
        }
    }

    public event Action<bool>? ScrollRequested;

    [RelayCommand]
    private void FilterLog(LogSeverity? level) => Severity = level;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        IsReading = true;
        Error = "";
        try
        {
            var filter = new ProfileLogFilter(SearchText, AddonLoadingOnly, Severity);
            var result = await Task.Run(() => ProfileLogs.Read(Log.File.FullPath,
                cancellationToken: cancellationToken, filter: filter), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            document = result;
            VisibleLines = result.Lines;
            OnPropertyChanged(nameof(ViewerStatus));
            OnPropertyChanged(nameof(AllLabel));
            OnPropertyChanged(nameof(ErrorLabel));
            OnPropertyChanged(nameof(WarningLabel));
            OnPropertyChanged(nameof(InfoLabel));

            if (filter.AddonLoadingOnly || !string.IsNullOrWhiteSpace(filter.Query))
                ScrollRequested?.Invoke(false);
            else if (AutoScroll)
                ScrollRequested?.Invoke(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!cancellationToken.IsCancellationRequested)
                Error = L("CouldNotReadTheLog") + Describe(exception);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) IsReading = false;
        }
    }

    partial void OnSeverityChanged(LogSeverity? value)
    {
        OnPropertyChanged(nameof(IsAllSelected));
        OnPropertyChanged(nameof(IsErrorSelected));
        OnPropertyChanged(nameof(IsWarningSelected));
        OnPropertyChanged(nameof(IsInfoSelected));
        _ = ReloadCommand.ExecuteAsync(null);
    }

    partial void OnSearchTextChanged(string? value) => _ = ReloadCommand.ExecuteAsync(null);

    partial void OnAddonLoadingOnlyChanged(bool value) => _ = ReloadCommand.ExecuteAsync(null);

    partial void OnAutoScrollChanged(bool value)
    {
        if (value) ScrollRequested?.Invoke(true);
    }

    public string CopyVisibleText() => string.Join(Environment.NewLine, VisibleLines.Select(line => line.Text));
}
