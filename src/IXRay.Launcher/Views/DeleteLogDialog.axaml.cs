using Avalonia.Controls;
using Avalonia.Interactivity;

namespace IXRay.Launcher.Views;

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
