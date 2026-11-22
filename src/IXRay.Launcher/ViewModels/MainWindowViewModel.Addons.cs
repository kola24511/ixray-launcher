using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private static readonly HttpClient DefaultAddonHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly HttpClient addonHttp;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    private bool isAddonBusy;
    [ObservableProperty] private string addonMessage = "";
    [ObservableProperty] private double addonPercent;
    [ObservableProperty] private bool isAddonIndeterminate = true;

    partial void OnIsAddonBusyChanged(bool value)
    {
        if (!value) NotifyProfileFolderAvailability();
        RebuildCatalog();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private Task ManageAddonAsync(CatalogEntryViewModel row, CancellationToken cancellationToken)
        => RunAddonOperationAsync(row, false, cancellationToken);

    [RelayCommand]
    private Task RemoveAddonAsync(CatalogEntryViewModel row)
        => RunAddonOperationAsync(row, true, CancellationToken.None);

    [RelayCommand]
    private void OpenAddonFolder()
    {
        if (SelectedCatalogEntry is not { IsPackage: true, IsAddonInstalled: true } row
            || SelectedProfile is not { } profile || row.ProfileId != profile.Id) return;

        try
        {
            var addon = new AddonService(addonHttp, store.DirectoryPath).GetInstalled(profile)
                .FirstOrDefault(item => item.PackageId.Equals(row.PackageId, StringComparison.OrdinalIgnoreCase));
            if (addon is null || !Directory.Exists(addon.Directory))
            {
                Status = "Папка аддона не найдена";
                return;
            }
            OpenDirectory(addon.Directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = "Не удалось открыть папку аддона — " + exception.Message;
        }
    }

    [RelayCommand]
    private async Task ImportAddonAsync(string path, CancellationToken cancellationToken)
    {
        if (!CanImportAddon || SelectedProfile is not { } profile) return;
        IsAddonBusy = true;
        AddonMessage = $"{profile.Name} · Импорт аддона · {Path.GetFileName(path)}";
        AddonPercent = 0;
        IsAddonIndeterminate = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (cancellationToken.IsCancellationRequested) return;
            ReportAddonProgress(profile.Name, update);
        });
        try
        {
            var service = new AddonService(addonHttp, store.DirectoryPath);
            var addon = await Task.Run(() => service.ImportAsync(profile, path, cancellationToken, progress), cancellationToken);
            Status = $"{profile.Name} · {addon.FolderName} · Аддон импортирован · выключен";
        }
        catch (OperationCanceledException) { Status = $"{profile.Name} · Импорт отменён"; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = $"{profile.Name} · Не удалось импортировать аддон · {exception.Message}";
        }
        finally { IsAddonBusy = false; }
    }

    private void ReportAddonProgress(string profileName, LaunchProgress update)
    {
        if (!IsAddonBusy) return;
        AddonMessage = $"{profileName} · {update.Message}";
        Status = AddonMessage;
        AddonPercent = update.Percent ?? 0;
        IsAddonIndeterminate = !update.Percent.HasValue;
    }

    private async Task RunAddonOperationAsync(CatalogEntryViewModel row, bool remove, CancellationToken cancellationToken)
    {
        var profile = SelectedProfile;
        if (profile is null || !row.IsPackage || row.ProfileId != profile.Id)
        {
            Status = "Выберите профиль этой игры";
            return;
        }
        if (IsAddonBusy || IsPreparingGame || IsGameRunning || IsCatalogLoading) return;
        var catalog = repository?.Packages.Official.ToArray() ?? [];
        var engine = GetEngineVersion(profile);
        IsAddonBusy = true;
        AddonMessage = $"{profile.Name} · {row.Name}";
        IsAddonIndeterminate = true;
        var progress = new Progress<LaunchProgress>(update => ReportAddonProgress(profile.Name, update));
        try
        {
            var outcome = await Task.Run(async () =>
            {
                var service = new AddonService(addonHttp, store.DirectoryPath);
                var installed = service.GetInstalled(profile).FirstOrDefault(a => a.PackageId == row.PackageId);
                if (remove)
                {
                    service.Remove(profile, row.PackageId);
                    return "Аддон удалён из профиля";
                }
                if (installed is null)
                {
                    await service.InstallAsync(profile, catalog, row.PackageId, engine, progress, cancellationToken);
                    return "Аддон скачан. Включите переключатель, чтобы подключить его к игре";
                }
                cancellationToken.ThrowIfCancellationRequested();
                service.SetEnabled(profile, catalog, row.PackageId, !installed.IsEnabled, engine);
                return installed.IsEnabled ? "Аддон выключен" : "Аддон включён";
            }, cancellationToken);
            Status = $"{profile.Name} · {row.Name} · {outcome}";
        }
        catch (OperationCanceledException) { Status = $"{profile.Name} · Операция с аддоном отменена"; }
        catch (Exception exception) { Status = $"{profile.Name} · {row.Name} · {exception.Message}"; }
        finally { IsAddonBusy = false; }
    }
}
