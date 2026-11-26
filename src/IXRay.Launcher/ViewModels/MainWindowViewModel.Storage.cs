using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed record StorageEntryRow(LocalizedText Name, string Path, LocalizedText Size);
public sealed record StorageAreaRow(LocalizedText Name, LocalizedText Size, double Share, IReadOnlyList<StorageEntryRow> Entries);
public sealed record StorageReportView(LocalizedText Total, IReadOnlyList<StorageAreaRow> Areas, bool IsPartial);

public partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StorageScanStatus), nameof(StorageHasResult))]
    private StorageReportView? storageReport;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StorageScanStatus))]
    private bool isStorageScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StorageScanStatus))]
    private LocalizedText storageScanError = "";

    public bool IsStorageSettings => SelectedSettingsSection == "storage";
    public bool StorageHasResult => StorageReport is not null;
    public LocalizedText StorageScanStatus => IsStorageScanning ? L("StorageScanning")
        : StorageScanError.HasText ? StorageScanError
        : StorageReport is { IsPartial: true } ? L("StoragePartial")
        : StorageReport is { Areas.Count: 0 } ? L("StorageEmpty")
        : "";

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshStorageAsync(CancellationToken cancellationToken)
    {
        if (!IsSettingsOpen || !IsStorageSettings) return;
        IsStorageScanning = true;
        StorageScanError = "";
        try
        {
            var report = await Task.Run(() => new StorageUsageService(DataDirectory).Measure(cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var total = report.TotalBytes;
            var areas = report.Entries.GroupBy(entry => entry.Area)
                .Select(group => (Area: group.Key, Bytes: group.Sum(entry => entry.Bytes), Entries: group))
                .OrderByDescending(group => group.Bytes).ThenBy(group => group.Area)
                .Select(group => new StorageAreaRow(L("StorageArea" + group.Area), FormatStorageSize(group.Bytes),
                    100d * group.Bytes / total, group.Entries.OrderByDescending(entry => entry.Bytes)
                        .Select(entry => new StorageEntryRow(StorageEntryName(entry), entry.RelativePath, FormatStorageSize(entry.Bytes)))
                        .ToArray()))
                .ToArray();
            StorageReport = new(FormatStorageSize(total), areas, report.IsPartial);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!cancellationToken.IsCancellationRequested)
                StorageScanError = L("StorageScanFailed", Describe(exception));
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) IsStorageScanning = false;
        }
    }

    private void CancelStorageScan()
    {
        RefreshStorageCommand.Cancel();
        IsStorageScanning = false;
    }

    private LocalizedText StorageEntryName(StorageUsageEntry entry)
    {
        var parts = entry.RelativePath.Split(Path.DirectorySeparatorChar);
        if (parts is ["downloads"]) return L("StorageEngineArchives");
        if (parts is ["addon-downloads"]) return L("StorageAddonArchives");
        if (parts is ["engines", var release])
        {
            var separator = release.LastIndexOf('-');
            if (separator > 0)
                return Compose($"{release[..separator]} · {UiLanguage.GameName(release[(separator + 1)..])}");
        }
        if (parts is ["local-builds", var buildId] && Builds.FirstOrDefault(build => build.Id == buildId) is { } local)
            return local.DisplayName;
        if (parts is ["profiles", var profileId, ..] && Profiles.FirstOrDefault(profile => profile.Id == profileId) is { } profile)
        {
            var name = entry.Name ?? string.Join(Path.DirectorySeparatorChar, parts.Skip(2));
            return Compose($"{UiLanguage.ProfileName(profile)} · {name}");
        }
        return entry.Name ?? entry.RelativePath;
    }

    private static LocalizedText FormatStorageSize(long bytes)
        => bytes >= 1L << 40 ? L("StorageTerabytes", bytes / (double)(1L << 40))
            : bytes >= 1L << 30 ? L("StorageGigabytes", bytes / (double)(1L << 30))
            : ProfileLogItem.FormatSize(bytes);
}
