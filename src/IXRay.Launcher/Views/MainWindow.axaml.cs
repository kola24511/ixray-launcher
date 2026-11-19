using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IXRay.Launcher.ViewModels;

namespace IXRay.Launcher.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnSelectProfileRelease(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineChoice choice }
            || DataContext is not MainWindowViewModel { CanChangeProfileEngine: true } viewModel) return;

        viewModel.SelectProfileReleaseCommand.Execute(choice.Id);
        EngineVersionsButton.Flyout?.Hide();
    }

    private void OnTitlebarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
            ToggleMaximize();
        else
            BeginMoveDrag(e);
    }

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanResize || WindowState != WindowState.Normal || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (sender is Border { Tag: string edgeName } && Enum.TryParse<WindowEdge>(edgeName, out var edge))
        {
            e.Handled = true;
            BeginResizeDrag(edge, e);
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is not MainWindowViewModel viewModel) return;
        try
        {
            await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        }
        catch (OperationCanceledException)
        {
            // Closing the window cancels pending network requests.
        }
        catch (Exception exception)
        {
            viewModel.CatalogStatus = $"Ошибка загрузки каталога — {exception.Message}";
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.RefreshCatalogCommand.Cancel();
            viewModel.LaunchProfileCommand.Cancel();
            viewModel.ManageAddonCommand.Cancel();
            viewModel.InstallCollectionCommand.Cancel();
        }
        base.OnClosed(e);
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel viewModel || sender is not Button { Tag: string field }) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = field switch
                {
                    "GamePath" => "Папка установленной игры",
                    "GamedataPath" => "Папка геймдаты",
                    "BinariesPath" => "Папка бинарников движка",
                    "FsConfigPath" => "Папка LTX",
                    _ => "Выберите папку"
                },
                AllowMultiple = false
            });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
            switch (field)
            {
                case "GamePath": viewModel.GamePath = path; break;
                case "GamedataPath": viewModel.GamedataPath = path; break;
                case "BinariesPath": viewModel.BinariesPath = path; break;
                case "FsConfigPath": viewModel.FsConfigPath = path; break;
            }
        }
        catch (Exception exception)
        {
            viewModel.Status = $"Не удалось выбрать папку — {exception.Message}";
        }
    }
}
