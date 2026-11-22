using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task InstallCollectionAsync(CatalogEntryViewModel row, CancellationToken cancellationToken)
    {
        var profile = SelectedProfile;
        if (profile is null || repository is null || !row.IsCollection || row.ProfileId != profile.Id)
        { Status = "Выберите профиль этой игры"; return; }
        if (IsAddonBusy || IsPreparingGame || IsGameRunning || IsCatalogLoading) return;
        var build = repository.Builds.Builds.FirstOrDefault(b => b.Id == row.BuildId);
        if (build is null) { Status = "Сборка больше не доступна в каталоге"; return; }
        var packages = repository.Packages.Official.ToArray();
        var engine = GetEngineVersion(profile);
        var version = row.Version;
        IsAddonBusy = true;
        AddonMessage = $"{profile.Name} · Подготовка сборки «{build.Name}»";
        IsAddonIndeterminate = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsAddonBusy) return;
            AddonMessage = $"{profile.Name} · {build.Name} · {update.Message}";
            Status = AddonMessage;
            AddonPercent = update.Percent ?? 0;
            IsAddonIndeterminate = !update.Percent.HasValue;
        });
        try
        {
            var service = new CollectionService(addonHttp, store.DirectoryPath);
            if (row.RequiresDownload)
            {
                await Task.Run(() => service.DownloadAsync(profile, build, version, packages, engine, progress, cancellationToken), cancellationToken);
                Status = $"{profile.Name} · {build.Name} {version} · Сборка скачана";
                return;
            }
            var receipt = await Task.Run(() => service.InstallAsync(profile, build, version, packages, engine,
                progress, cancellationToken, cachedOnly: true), cancellationToken);
            Status = $"{profile.Name} · {build.Name} {receipt.Version} · Сборка установлена. Ручные аддоны сохранены.";
        }
        catch (OperationCanceledException) { Status = $"{profile.Name} · {(row.RequiresDownload ? "Загрузка сборки отменена" : "Установка сборки отменена")}"; }
        catch (Exception exception) { Status = $"{profile.Name} · {build.Name} · {exception.Message}"; }
        finally { IsAddonBusy = false; }
    }

    [RelayCommand]
    private void CancelPackageOperation()
    {
        ManageAddonCommand.Cancel();
        ImportAddonCommand.Cancel();
        ImportDetectedAddonsCommand.Cancel();
        InstallCollectionCommand.Cancel();
    }
}
