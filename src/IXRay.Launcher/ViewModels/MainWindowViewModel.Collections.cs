using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task InstallCollectionAsync(CatalogEntryViewModel row, CancellationToken cancellationToken)
    {
        var profile = SelectedProfile;
        if (profile is null || repository is null || !row.IsCollection || row.ProfileId != profile.Id)
        { Status = L("SelectAProfileForThisGame"); return; }
        if (IsAddonBusy || IsPreparingGame || IsGameRunning || IsCatalogLoading) return;
        var build = repository.Builds.Builds.FirstOrDefault(b => b.Id == row.BuildId);
        if (build is null) { Status = L("CollectionRemovedFromCatalog"); return; }
        var packages = repository.Packages.Official.ToArray();
        var engine = GetEngineVersion(profile);
        var version = row.Version;
        AddonMessage = L("PreparingCollection", UiLanguage.ProfileName(profile), build.Name);
        AddonPercent = 0;
        IsAddonIndeterminate = true;
        IsAddonBusy = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsAddonBusy) return;
            AddonMessage = Compose($"{UiLanguage.ProfileName(profile)} · {build.Name} · {update.Text}");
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
                Status = L("CollectionDownloaded", UiLanguage.ProfileName(profile), build.Name, version);
                return;
            }
            var receipt = await Task.Run(() => service.InstallAsync(profile, build, version, packages, engine,
                progress, cancellationToken, cachedOnly: true), cancellationToken);
            Status = L("CollectionInstalledStatus", UiLanguage.ProfileName(profile), build.Name, receipt.Version);
        }
        catch (OperationCanceledException) { Status = Compose($"{UiLanguage.ProfileName(profile)} · {(row.RequiresDownload ? L("CollectionDownloadCanceled") : L("CollectionInstallationCanceled"))}"); }
        catch (Exception exception) { Status = Compose($"{UiLanguage.ProfileName(profile)} · {build.Name} · {Describe(exception)}"); }
        finally { IsAddonBusy = false; }
    }

    [RelayCommand]
    private void CancelPackageOperation()
    {
        ManageAddonCommand.Cancel();
        UpdateGitAddonCommand.Cancel();
        ApplyAddonVersionCommand.Cancel();
        ImportAddonCommand.Cancel();
        ImportGitAddonCommand.Cancel();
        ImportDetectedAddonsCommand.Cancel();
        InstallCollectionCommand.Cancel();
    }
}
