using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Common;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed record AddonImportSelection(string Source, string ProfileId, IReadOnlyList<SmartImportAddon> Addons);

public partial class MainWindowViewModel
{
    internal bool CanInspectDroppedImport => !IsAddonBusy && !IsPreparingGame && !IsGameRunning
        && !IsCatalogLoading && !IsLocalBuildImportOpen && !IsSettingsOpen;

    internal async Task ImportDetectedEngineAsync(EngineImportRequest request)
    {
        if (!CanInspectDroppedImport) return;
        DeveloperMode = true;
        if (!DeveloperMode) return;
        OpenSettings();
        SelectSettingsSection("engines");
        OpenLocalBuildImport();
        await ImportLocalBuildCommand.ExecuteAsync(request);
    }

    [RelayCommand]
    private async Task ImportDetectedAddonsAsync(AddonImportSelection selection, CancellationToken cancellationToken)
    {
        if (!CanImportAddon || SelectedProfile is not { } profile || profile.Id != selection.ProfileId) return;
        AddonMessage = L("ImportingAddOns");
        AddonPercent = 0;
        IsAddonIndeterminate = true;
        IsAddonBusy = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!cancellationToken.IsCancellationRequested) ReportAddonProgress(UiLanguage.ProfileName(profile), update);
        });
        try
        {
            var service = new AddonService(addonHttp, DataDirectory);
            var result = await Task.Run(() => new SmartImportService(DataDirectory).ImportAddonsAsync(service, profile,
                selection.Source, selection.Addons, progress, cancellationToken), cancellationToken);
            Status = L("AddOnsImportedDisabled", result.Imported);
            if (result.Errors.Count > 0) Status = Compose($"{Status} · {Join(" · ", result.Errors)}");
        }
        catch (OperationCanceledException) { Status = L("ImportCanceledLabel"); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException or SharpCompressException)
        {
            Status = L("CouldNotImportAddOn", Describe(exception));
        }
        finally { IsAddonBusy = false; }
    }
}
