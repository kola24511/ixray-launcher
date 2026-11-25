using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using IXRay.Launcher.ViewModels;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Views;

public sealed record LogDeletionPrompt(IReadOnlyList<ProfileLogItem> Logs)
{
    public bool IsSingleLog => Logs.Count == 1;
    public LocalizedText Heading => IsSingleLog ? L("DeleteLog") : L("DeleteSelectedLogsLabel");
    public LocalizedText Summary => IsSingleLog ? Logs[0].Name : L("FilesSelected", Logs.Count);
    public string FilePath => IsSingleLog ? Logs[0].File.FullPath : "";
    public LocalizedText Description => IsSingleLog ? L("TheFileWillBeDeletedFromDisk") : L("DeleteLogFilesWarning");
}

public partial class DeleteLogDialog : Window
{
    public DeleteLogDialog()
    {
        InitializeComponent();
        Opened += (_, _) => CancelButton.Focus();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnDelete(object? sender, RoutedEventArgs e) => Close(true);
}
