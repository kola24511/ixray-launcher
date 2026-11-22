using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Common;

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
        SelectSettingsSection("Движки");
        OpenLocalBuildImport();
        await ImportLocalBuildCommand.ExecuteAsync(request);
    }

    [RelayCommand]
    private async Task ImportDetectedAddonsAsync(AddonImportSelection selection, CancellationToken cancellationToken)
    {
        if (!CanImportAddon || SelectedProfile is not { } profile || profile.Id != selection.ProfileId) return;
        AddonMessage = "Импорт аддонов…";
        AddonPercent = 0;
        IsAddonIndeterminate = true;
        IsAddonBusy = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!cancellationToken.IsCancellationRequested) ReportAddonProgress(profile.Name, update);
        });
        try
        {
            var service = new AddonService(addonHttp, DataDirectory);
            var result = await Task.Run(() => new SmartImportService(DataDirectory).ImportAddonsAsync(service, profile,
                selection.Source, selection.Addons, progress, cancellationToken), cancellationToken);
            Status = $"Импортировано аддонов · {result.Imported} · выключены";
            if (result.Errors.Count > 0) Status += " · " + string.Join(" · ", result.Errors);
        }
        catch (OperationCanceledException) { Status = "Импорт отменён"; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException or SharpCompressException)
        {
            Status = $"Не удалось импортировать аддон — {exception.Message}";
        }
        finally { IsAddonBusy = false; }
    }
}
