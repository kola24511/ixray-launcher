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
        if (viewModel is not null) viewModel.ScrollRequested -= ScrollToResult;
        viewModel = next;
        if (viewModel is not null)
        {
            viewModel.ScrollRequested += ScrollToResult;
            if (viewModel.AutoScroll) ScrollToResult(toEnd: true);
        }
    }

    private void ScrollToResult(bool toEnd)
    {
        var current = viewModel;
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel == current && current is { VisibleLines.Count: > 0 } && (!toEnd || current.AutoScroll))
                LogLines.ScrollIntoView(toEnd ? current.VisibleLines[^1] : current.VisibleLines[0]);
        }, DispatcherPriority.Background);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (viewModel is { } current && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(current.CopyVisibleText());
    }
}
