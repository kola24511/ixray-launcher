using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed record GitAddonImportRequest(string Url, string? Ref);

public partial class MainWindowViewModel
{
    private static readonly HttpClient DefaultAddonHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly HttpClient addonHttp;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand), nameof(CheckUpdatesCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyPropertyChangedFor(nameof(ShowAddonProgress), nameof(HasOperationProgress))]
    [NotifyPropertyChangedFor(nameof(CanManageCatalog), nameof(CanApplyAddonVersion))]
    private bool isAddonBusy;
    private bool isTogglingInstalledAddon;
    public bool ShowAddonProgress => IsAddonBusy && !isTogglingInstalledAddon;
    public bool HasOperationProgress => ShowAddonProgress || IsPreparingGame;
    [ObservableProperty] private LocalizedText addonMessage = "";
    [ObservableProperty] private double addonPercent;
    [ObservableProperty] private bool isAddonIndeterminate = true;

    partial void OnIsAddonBusyChanged(bool value)
    {
        if (value) return;
        if (!isTogglingInstalledAddon) NotifyProfileFolderAvailability();
        RebuildCatalog();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private Task ManageAddonAsync(CatalogEntryViewModel row, CancellationToken cancellationToken)
        => RunAddonOperationAsync(row, false, cancellationToken);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ToggleInstalledAddonAsync(CatalogEntryViewModel row)
        => row.IsAddonInstalled ? RunAddonOperationAsync(row, false, CancellationToken.None) : Task.CompletedTask;

    [RelayCommand(IncludeCancelCommand = true)]
    private Task UpdateGitAddonAsync(CatalogEntryViewModel row, CancellationToken cancellationToken)
        => RunAddonOperationAsync(row, false, cancellationToken, updateFromGit: true);

    [RelayCommand]
    private Task ApplyAddonVersionAsync(CancellationToken cancellationToken)
        => CanApplyAddonVersion && SelectedCatalogEntry is { } row && SelectedAddonVersion is { } version
            ? RunAddonOperationAsync(row, false, cancellationToken, version: version)
            : Task.CompletedTask;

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
            if (addon is null || !Directory.Exists(addon.ContentDirectory))
            {
                Status = L("AddOnFolderNotFound");
                return;
            }
            OpenDirectory(addon.ContentDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = L("CouldNotOpenTheAddOnFolder") + Describe(exception);
        }
    }

    [RelayCommand]
    private Task ImportAddonAsync(string path, CancellationToken cancellationToken)
        => RunImportAddonAsync(Path.GetFileName(path),
            (service, profile, progress) => service.ImportAsync(profile, path, cancellationToken, progress), cancellationToken);

    internal Task<GitRemoteBranches> GetGitBranchesAsync(string url, CancellationToken cancellationToken)
        => Task.Run(() => new AddonService(addonHttp, store.DirectoryPath).GetGitBranchesAsync(url, cancellationToken), cancellationToken);

    [RelayCommand]
    private Task ImportGitAddonAsync(GitAddonImportRequest request, CancellationToken cancellationToken)
        => RunImportAddonAsync(request.Url,
            (service, profile, progress) => service.ImportFromGitAsync(profile, request.Url, request.Ref, progress, cancellationToken),
            cancellationToken);

    private async Task RunImportAddonAsync(string source,
        Func<AddonService, GameProfile, IProgress<LaunchProgress>, Task<InstalledAddon>> import, CancellationToken cancellationToken)
    {
        if (!CanImportAddon || SelectedProfile is not { } profile) return;
        AddonMessage = L("ImportingAddOn", UiLanguage.ProfileName(profile), source);
        AddonPercent = 0;
        IsAddonIndeterminate = true;
        IsAddonBusy = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (cancellationToken.IsCancellationRequested) return;
            ReportAddonProgress(UiLanguage.ProfileName(profile), update);
        });
        try
        {
            var service = new AddonService(addonHttp, store.DirectoryPath);
            var addon = await Task.Run(() => import(service, profile, progress), cancellationToken);
            Status = L("ProfileAddonImportedDisabled", UiLanguage.ProfileName(profile), addon.FolderName);
        }
        catch (OperationCanceledException) { Status = L("ImportCanceled", UiLanguage.ProfileName(profile)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
        {
            Status = L("ProfileAddonImportFailed", UiLanguage.ProfileName(profile), Describe(exception));
        }
        finally { IsAddonBusy = false; }
    }

    private void ReportAddonProgress(LocalizedText profileName, LaunchProgress update)
    {
        if (!IsAddonBusy) return;
        AddonMessage = Compose($"{profileName} · {update.Text}");
        Status = AddonMessage;
        AddonPercent = update.Percent ?? 0;
        IsAddonIndeterminate = !update.Percent.HasValue;
    }

    private async Task RunAddonOperationAsync(CatalogEntryViewModel row, bool remove, CancellationToken cancellationToken,
        bool updateFromGit = false, AddonVersionChoice? version = null)
    {
        var profile = SelectedProfile;
        if (profile is null || !row.IsPackage || row.ProfileId != profile.Id)
        {
            Status = L("SelectAProfileForThisGame");
            return;
        }
        if (IsAddonBusy || IsPreparingGame || IsGameRunning || IsCatalogLoading) return;
        var catalog = repository?.Packages.Official.ToArray() ?? [];
        var engine = GetEngineVersion(profile);
        var toggle = row.IsAddonInstalled && !remove && !updateFromGit && version is null;
        isTogglingInstalledAddon = toggle;
        var profileName = UiLanguage.ProfileName(profile);
        if (!toggle)
        {
            AddonMessage = version is null ? Compose($"{profileName} · {row.Name}")
                : Compose($"{profileName} · {row.Name} · {version.Label}");
            AddonPercent = 0;
            IsAddonIndeterminate = true;
        }
        IsAddonBusy = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!cancellationToken.IsCancellationRequested) ReportAddonProgress(profileName, update);
        });
        try
        {
            var outcome = await Task.Run(async () =>
            {
                var service = new AddonService(addonHttp, store.DirectoryPath);
                var installed = service.GetInstalled(profile).FirstOrDefault(a => a.PackageId == row.PackageId);
                if (remove)
                {
                    service.Remove(profile, row.PackageId);
                    return L("AddOnRemovedFromTheProfile");
                }
                if (updateFromGit)
                {
                    var updated = await service.UpdateFromGitAsync(profile, catalog, row.PackageId, engine, progress, cancellationToken);
                    return updated ? L("AddOnUpdatedFromGit") : L("AddOnIsUpToDate");
                }
                if (toggle)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var enable = !(installed?.IsEnabled ?? row.IsAddonEnabled);
                    service.SetEnabled(profile, catalog, row.PackageId, enable, engine);
                    return enable ? L("AddOnEnabled") : L("AddOnDisabled");
                }
                if (installed is null || version is not null)
                {
                    var enableFromCache = installed is null && (version?.IsDownloaded ?? row.IsAddonCached);
                    await service.InstallAsync(profile, catalog, row.PackageId, engine, progress, cancellationToken,
                        version?.Version ?? (enableFromCache ? row.PreferredAddonVersion : null),
                        sharedPayload: true, cachedOnly: enableFromCache);
                    if (enableFromCache)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        service.SetEnabled(profile, catalog, row.PackageId, true, engine);
                        return L("AddOnEnabled");
                    }
                    return installed is null ? L("AddOnDownloadedEnableHint")
                        : L("AddOnVersionChanged") + version!.Label;
                }
                cancellationToken.ThrowIfCancellationRequested();
                service.SetEnabled(profile, catalog, row.PackageId, !installed.IsEnabled, engine);
                return installed.IsEnabled ? L("AddOnDisabled") : L("AddOnEnabled");
            }, cancellationToken);
            Status = Compose($"{UiLanguage.ProfileName(profile)} · {row.Name} · {outcome}");
        }
        catch (OperationCanceledException) { Status = L("AddOnOperationCanceled", UiLanguage.ProfileName(profile)); }
        catch (Exception exception) { Status = Compose($"{UiLanguage.ProfileName(profile)} · {row.Name} · {Describe(exception)}"); }
        finally
        {
            IsAddonBusy = false;
            isTogglingInstalledAddon = false;
        }
    }
}
