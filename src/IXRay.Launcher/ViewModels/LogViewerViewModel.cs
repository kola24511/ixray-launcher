using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public sealed partial class ProfileLogItem(ProfileLogFile file) : ObservableObject
{
    [ObservableProperty] private bool isSelected;

    public ProfileLogFile File { get; } = file;
    public string Name => File.Name;
    public string Size => FormatSize(File.SizeBytes);
    public string Description => $"изменён {File.ModifiedLocal:yyyy-MM-dd HH:mm}";

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        return bytes < 1024L * 1024
            ? (bytes / 1024d).ToString("0.#", culture) + " КБ"
            : (bytes / (1024d * 1024)).ToString("0.#", culture) + " МБ";
    }
}

public sealed partial class LogViewerViewModel(ProfileLogItem log) : ObservableObject
{
    private ProfileLogDocument? document;

    [ObservableProperty] private bool autoScroll = true;
    [ObservableProperty] private bool isReading;
    [ObservableProperty] private string error = "";
    [ObservableProperty] private LogSeverity? severity;
    [ObservableProperty] private IReadOnlyList<ProfileLogLine> visibleLines = [];

    public ProfileLogItem Log { get; } = log;
    public string AllLabel => $"ВСЕ {document?.Lines.Count ?? 0}";
    public string ErrorLabel => $"ОШИБКИ {Count(LogSeverity.Error)}";
    public string WarningLabel => $"ПРЕДУПР. {Count(LogSeverity.Warning)}";
    public string InfoLabel => $"ИНФО {Count(LogSeverity.Info)}";
    public bool IsAllSelected => Severity is null;
    public bool IsErrorSelected => Severity == LogSeverity.Error;
    public bool IsWarningSelected => Severity == LogSeverity.Warning;
    public bool IsInfoSelected => Severity == LogSeverity.Info;
    public string ViewerStatus
    {
        get
        {
            if (document is null) return "";
            var size = ProfileLogItem.FormatSize(document.SizeBytes);
            return VisibleLines.Count == document.TotalLines
                ? $"{document.TotalLines} строк · {size}"
                : $"{VisibleLines.Count} из {document.TotalLines} строк · {size}";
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
            Error = "Не удалось прочитать лог — " + exception.Message;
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
