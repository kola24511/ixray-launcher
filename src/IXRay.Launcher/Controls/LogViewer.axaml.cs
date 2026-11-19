using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.ViewModels;

namespace IXRay.Launcher.Controls;

public partial class LogViewer : UserControl
{
    private static readonly IBrush InfoBrush = Brush.Parse("#939BA3");
    private static readonly IBrush WarningBrush = Brush.Parse("#E4A247");
    private static readonly IBrush ErrorBrush = Brush.Parse("#E78378");

    public static FuncValueConverter<LogSeverity, string> SeverityText { get; } = new(level => level switch
    {
        LogSeverity.Error => "ERROR",
        LogSeverity.Warning => "WARN",
        _ => "INFO"
    });

    public static FuncValueConverter<LogSeverity, IBrush> SeverityColor { get; } = new(level => level switch
    {
        LogSeverity.Error => ErrorBrush,
        LogSeverity.Warning => WarningBrush,
        _ => InfoBrush
    });

    private LogViewerViewModel? viewModel;

    public LogViewer()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as LogViewerViewModel);
        AttachedToVisualTree += (_, _) => Bind(DataContext as LogViewerViewModel);
        DetachedFromVisualTree += (_, _) => Bind(null);
    }

    private void Bind(LogViewerViewModel? next)
    {
        if (viewModel == next) return;
        if (viewModel is not null) viewModel.ScrollToEndRequested -= ScrollToEnd;
        viewModel = next;
        if (viewModel is not null)
        {
            viewModel.ScrollToEndRequested += ScrollToEnd;
            ScrollToEnd();
        }
    }

    private void ScrollToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel is { AutoScroll: true, VisibleLines.Count: > 0 } current)
                LogLines.ScrollIntoView(current.VisibleLines[^1]);
        }, DispatcherPriority.Background);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (viewModel is { } current && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(current.CopyVisibleText());
    }
}
