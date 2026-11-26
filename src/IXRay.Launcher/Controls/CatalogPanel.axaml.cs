using System;
using System.Collections.Generic;
using SharpCompress.Common;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Localization;
using IXRay.Launcher.ViewModels;
using IXRay.Launcher.Views;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Controls;

public partial class CatalogPanel : UserControl
{
    public static FuncMultiValueConverter<object?, bool> IsSelectedEntry { get; } =
        new(values => values.Count == 2 && values[0] is CatalogEntryViewModel entry && entry.Equals(values[1]));

    private bool inspectingImport;

    public CatalogPanel() => InitializeComponent();

    private async void OnSavePreviewOpening(object? sender, CancelRoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileSaveFile save } row
            && ToolTip.GetTip(row) is ToolTip { Content: SavePreviewTip tip }
            && DataContext is MainWindowViewModel { SelectedProfile: { } profile } viewModel
            && viewModel.ProfileSaveFiles.Contains(save)
            && viewModel.GetSavesForEngine(profile) is { } saves)
            await tip.LoadAsync(saves, profile, save);
    }

    private async void OnDeleteLogFileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: ProfileLogItem log })
            await ConfirmLogDeletionAsync([log]);
    }

    private async void OnDeleteSelectedLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            await ConfirmLogDeletionAsync(viewModel.GetSelectedLogs());
    }

    private async Task ConfirmLogDeletionAsync(IReadOnlyList<ProfileLogItem> logs)
    {
        if (logs.Count == 0 || TopLevel.GetTopLevel(this) is not Window owner
            || DataContext is not MainWindowViewModel viewModel
            || !viewModel.DeleteLogFilesCommand.CanExecute(logs)) return;

        var dialog = new DeleteLogDialog { DataContext = new LogDeletionPrompt(logs) };
        if (await dialog.ShowDialog<bool>(owner))
            await viewModel.DeleteLogFilesCommand.ExecuteAsync(logs);
    }

    private async void OnCopyLogFileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ProfileLogItem log }
            || TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } window
            || DataContext is not MainWindowViewModel viewModel) return;

        try
        {
            var file = await window.StorageProvider.TryGetFileFromPathAsync(log.File.FullPath);
            if (file is null)
            {
                viewModel.Status = L("LogFileNotFound", log.Name);
                return;
            }

            await clipboard.SetFilesAsync([file]);
            await clipboard.FlushAsync();
            viewModel.Status = L("FileCopiedPasteItWithCtrlV", log.Name);
        }
        catch (System.Exception exception) when (exception is IOException or System.UnauthorizedAccessException
            or System.Runtime.InteropServices.ExternalException)
        {
            viewModel.Status = L("CouldNotCopyTheLogFile") + Describe(exception);
        }
    }

    private async void OnAddRepository(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner
            || DataContext is not MainWindowViewModel { CanImportAddon: true, SelectedProfile: { } profile } viewModel) return;
        var dialog = new GitRepositoryDialog(viewModel.GetGitBranchesAsync);
        if (await dialog.ShowDialog<GitAddonImportRequest?>(owner) is { } request && viewModel.SelectedProfile?.Id == profile.Id)
            await viewModel.ImportGitAddonCommand.ExecuteAsync(request);
    }

    private async void OnChooseArchive(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage
            || DataContext is not MainWindowViewModel { CanImportAddon: true } viewModel) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiLanguage.Current.Render(L("ChooseAnAddOnArchive")),
            FileTypeFilter = [new(UiLanguage.Current.Render(L("ZipAnd7zArchives"))) { Patterns = ["*.zip", "*.7z"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await viewModel.ImportAddonCommand.ExecuteAsync(path);
    }

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage
            || DataContext is not MainWindowViewModel { CanImportAddon: true } viewModel) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = UiLanguage.Current.Render(L("ChooseAnAddOnFolder")) });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await viewModel.ImportAddonCommand.ExecuteAsync(path);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var acceptsDrop = !inspectingImport && DataContext is MainWindowViewModel { IsPackagesTab: true, CanInspectDroppedImport: true }
            && GetDroppedPath(e) is not null;
        AddonDropOverlay.IsVisible = acceptsDrop;
        e.DragEffects = acceptsDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
        => AddonDropOverlay.IsVisible = false;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        AddonDropOverlay.IsVisible = false;
        e.Handled = true;
        if (!inspectingImport && DataContext is MainWindowViewModel { IsPackagesTab: true, CanInspectDroppedImport: true } viewModel
            && GetDroppedPath(e) is { } path)
        {
            e.DragEffects = DragDropEffects.Copy;
            await InspectDroppedArchiveAsync(viewModel, path);
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private async Task InspectDroppedArchiveAsync(MainWindowViewModel viewModel, string path)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        inspectingImport = true;
        var selectedProfile = viewModel.SelectedProfile;
        var profileId = selectedProfile?.Id;
        try
        {
            var preview = await Task.Run(() => SmartImportService.Inspect(path));
            if (!viewModel.CanInspectDroppedImport || !viewModel.IsPackagesTab) return;
            if (preview.EngineDirectory is null && preview.Addons.Count == 0)
            {
                viewModel.Status = L("UnknownImportContent");
                return;
            }
            var profileName = selectedProfile is not null && profileId == viewModel.SelectedProfile?.Id ? UiLanguage.ProfileName(selectedProfile).For(viewModel.IsEnglish) : null;
            var dialog = new SmartImportDialog(path, preview, profileName, selectedProfile?.GameId, viewModel.DeveloperMode);
            var choice = await dialog.ShowDialog<SmartImportChoice?>(owner);
            if (choice is null || !viewModel.CanInspectDroppedImport) return;

            if (choice.ImportEngine && preview.EngineDirectory is { } engine)
                await viewModel.ImportDetectedEngineAsync(new EngineImportRequest(path, engine));
            else if (profileId is not null)
                await viewModel.ImportDetectedAddonsCommand.ExecuteAsync(new AddonImportSelection(path, profileId, choice.Addons));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                                          or ArgumentException or NotSupportedException or SharpCompressException)
        {
            viewModel.Status = L("CouldNotReadTheImportContents", Describe(exception));
        }
        finally { inspectingImport = false; }
    }

    private static string? GetDroppedPath(DragEventArgs e)
    {
        var items = e.DataTransfer.TryGetFiles();
        if (items is not { Length: 1 } || items[0].TryGetLocalPath() is not { } path) return null;
        return Directory.Exists(path) || AddonService.IsSupportedArchive(path)
            ? path : null;
    }
}
