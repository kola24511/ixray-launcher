using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Localization;
using IXRay.Launcher.ViewModels;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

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

    private bool checkingProfileLaunch;

    private async void OnCheckProfileLaunch(object? sender, RoutedEventArgs e)
    {
        if (checkingProfileLaunch || DataContext is not MainWindowViewModel { SelectedProfile: { } profile } viewModel) return;

        checkingProfileLaunch = true;
        try
        {
            var result = await viewModel.CheckProfileLaunchAsync(profile);
            if (!IsVisible || !ReferenceEquals(viewModel.SelectedProfile, profile)) return;

            var dialog = new LaunchDiagnosticsDialog
            {
                DataContext = new LaunchDiagnosticsReport(UiLanguage.ProfileName(profile), result)
            };
            await dialog.ShowDialog(this);
        }
        finally { checkingProfileLaunch = false; }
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
        viewModel.ConfirmSaveAddons = ConfirmSaveAddonsAsync;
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
            viewModel.CatalogStatus = L("CouldNotLoadTheCatalog", Describe(exception));
        }
    }

    private Task<bool> ConfirmSaveAddonsAsync(SaveAddonMismatch mismatch, CancellationToken cancellationToken)
        => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (cancellationToken.IsCancellationRequested || !IsVisible) return false;
            var dialog = new SaveAddonMismatchDialog { DataContext = new SaveAddonMismatchPrompt(mismatch) };
            using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close(SaveAddonDecision.Cancel);
            }));
            var decision = await dialog.ShowDialog<SaveAddonDecision>(this);
            if (decision == SaveAddonDecision.OpenAddons && DataContext is MainWindowViewModel viewModel)
                viewModel.SelectTabCommand.Execute("addons");
            return decision == SaveAddonDecision.Continue;
        });

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.RefreshCatalogCommand.Cancel();
            viewModel.CheckUpdatesCommand.Cancel();
            viewModel.LaunchProfileCommand.Cancel();
            viewModel.ManageAddonCommand.Cancel();
            viewModel.UpdateGitAddonCommand.Cancel();
            viewModel.ImportGitAddonCommand.Cancel();
            viewModel.ImportDetectedAddonsCommand.Cancel();
            viewModel.InstallCollectionCommand.Cancel();
            viewModel.ConfirmSaveAddons = null;
            viewModel.CloseSettingsCommand.Execute(null);
        }
        base.OnClosed(e);
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel viewModel || sender is not Button { Tag: string field } button) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiLanguage.Current.Render(field switch
                {
                    "GamePath" => L("GameInstallationFolder"),
                    "GameFilesGamedata" => L("GameDataFolder"),
                    "BinariesPath" or "ImportBuildBinariesPath" => L("EngineBinariesFolder"),
                    "ImportBuildSource" => L("LocalBuildFolder"),
                    "GameFilesLtx" => L("LtxFolder"),
                    _ => L("ChooseAFolder")
                }),
                AllowMultiple = false
            });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
            switch (field)
            {
                case "GamePath": viewModel.GamePath = path; break;
                case "BinariesPath": viewModel.BinariesPath = path; break;
                case "GameFilesLtx" when button.DataContext is LocalBuildGameEditor game: game.FsConfigPath = path; break;
                case "GameFilesGamedata" when button.DataContext is LocalBuildGameEditor gameData: gameData.GamedataPath = path; break;
                case "ImportBuildBinariesPath": viewModel.ImportBuildBinariesPath = path; break;
                case "ImportBuildSource": await viewModel.ImportLocalBuildCommand.ExecuteAsync(new EngineImportRequest(path)); break;
            }
        }
        catch (Exception exception)
        {
            var message = L("CouldNotSelectAFolder", Describe(exception));
            if (viewModel.IsLocalBuildImportOpen) viewModel.LocalBuildImportMessage = message;
            else viewModel.Status = message;
        }
    }

    private async void PickBuildFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel viewModel || sender is not Button { Tag: string field } button) return;
        var archive = field == "Archive";
        try
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiLanguage.Current.Render(archive ? L("LocalBuildArchive") : L("BuildLtxFile")),
                AllowMultiple = false,
                FileTypeFilter = archive
                    ? [new(UiLanguage.Current.Render(L("ZipAnd7zArchives"))) { Patterns = ["*.zip", "*.7z"] }]
                    : [new(UiLanguage.Current.Render(L("LtxFiles"))) { Patterns = ["*.ltx"] }]
            });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;

            if (archive) await viewModel.ImportLocalBuildCommand.ExecuteAsync(new EngineImportRequest(path));
            else if (button.DataContext is LocalBuildGameEditor game) game.FsConfigPath = path;
        }
        catch (Exception exception)
        {
            var message = L("CouldNotSelectAFile", Describe(exception));
            if (viewModel.IsLocalBuildImportOpen) viewModel.LocalBuildImportMessage = message;
            else viewModel.Status = message;
        }
    }
}
