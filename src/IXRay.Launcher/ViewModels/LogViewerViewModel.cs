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
    [ObservableProperty] private bool isReading;
    [ObservableProperty] private LocalizedText error = "";
    [ObservableProperty] private LogSeverity? severity;
    [ObservableProperty] private IReadOnlyList<ProfileLogLine> visibleLines = [];

    public ProfileLogItem Log { get; } = log;
    public LocalizedText AllLabel => L("All", document?.Lines.Count ?? 0);
    public LocalizedText ErrorLabel => L("Errors", Count(LogSeverity.Error));
    public LocalizedText WarningLabel => L("Warnings", Count(LogSeverity.Warning));
    public LocalizedText InfoLabel => L("Info", Count(LogSeverity.Info));
    public bool IsAllSelected => Severity is null;
    public bool IsErrorSelected => Severity == LogSeverity.Error;
    public bool IsWarningSelected => Severity == LogSeverity.Warning;
    public bool IsInfoSelected => Severity == LogSeverity.Info;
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

    public event Action? ScrollToEndRequested;

    [RelayCommand]
    private void FilterLog(LogSeverity? level) => Severity = level;

    [RelayCommand]
    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        IsReading = true;
        Error = "";
        try
        {
            document = await Task.Run(() => ProfileLogs.Read(Log.File.FullPath, cancellationToken: cancellationToken), cancellationToken);
            OnPropertyChanged(nameof(AllLabel));
            OnPropertyChanged(nameof(ErrorLabel));
            OnPropertyChanged(nameof(WarningLabel));
            OnPropertyChanged(nameof(InfoLabel));
            ApplyFilter();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L("CouldNotReadTheLog") + Describe(exception);
        }
        finally { IsReading = false; }
    }

    partial void OnSeverityChanged(LogSeverity? value)
    {
        OnPropertyChanged(nameof(IsAllSelected));
        OnPropertyChanged(nameof(IsErrorSelected));
        OnPropertyChanged(nameof(IsWarningSelected));
        OnPropertyChanged(nameof(IsInfoSelected));
        ApplyFilter();
    }

    partial void OnAutoScrollChanged(bool value)
    {
        if (value) ScrollToEndRequested?.Invoke();
    }

    public string CopyVisibleText() => string.Join(Environment.NewLine, VisibleLines.Select(line => line.Text));

    private int Count(LogSeverity level) => document?.Lines.Count(line => line.Severity == level) ?? 0;

    private void ApplyFilter()
    {
        var lines = document?.Lines ?? [];
        VisibleLines = Severity is { } level ? lines.Where(line => line.Severity == level).ToArray() : lines;
        OnPropertyChanged(nameof(ViewerStatus));
        if (AutoScroll) ScrollToEndRequested?.Invoke();
    }
}
