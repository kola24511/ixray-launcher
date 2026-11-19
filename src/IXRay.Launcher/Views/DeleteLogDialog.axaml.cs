using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using IXRay.Launcher.ViewModels;

namespace IXRay.Launcher.Views;

public sealed record LogDeletionPrompt(IReadOnlyList<ProfileLogItem> Logs)
{
    public bool IsSingleLog => Logs.Count == 1;
    public string Heading => IsSingleLog ? "Удалить лог?" : "Удалить выбранные логи?";
    public string Summary => IsSingleLog ? Logs[0].Name : $"Выбрано файлов · {Logs.Count}";
    public string FilePath => IsSingleLog ? Logs[0].File.FullPath : "";
    public string Description => IsSingleLog ? "Файл будет удалён с диска." : "Выбранные файлы будут удалены с диска.";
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
