using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private static readonly HttpClient DefaultLaunchHttp = new() { Timeout = TimeSpan.FromMinutes(15) };
    private readonly HttpClient launchHttp;
    private readonly EnginePackageService enginePackages;
    private bool downloadingEngine;
    private GameSession? runningGame;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyPropertyChangedFor(nameof(LaunchButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    private bool isPreparingGame;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyPropertyChangedFor(nameof(LaunchButtonText))]
    private bool isGameRunning;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    private bool isClearingShaderCache;
    [ObservableProperty] private LocalizedText launchMessage = "";
    [ObservableProperty] private double launchPercent;
    [ObservableProperty] private bool isLaunchIndeterminate = true;

    public LocalizedText LaunchButtonText
    {
        get
        {
            if (IsPreparingGame) return downloadingEngine ? L("Downloading") : L("Preparing");
            if (IsGameRunning) return L("GameRunning");
            if (SelectedProfile is not { } profile || !ProfileEnvironmentService.SupportsGame(profile.GameId))
                return L("PlayButton");
            if (ResolveProfileRelease(profile) is { } release && !enginePackages.IsPrepared(release))
                return L("DownloadUppercase");
            if (NeedsEngineRegistration(profile)) return L("AddEngineUppercase");
            if (FindLocalEngineWithMissingBinaries(profile) is not null) return L("ConfigureEngineUppercase");
            if (!HasSelectedEngine(profile) || !Directory.Exists(profile.GamePath)) return L("ConfigureProfileUppercase");
            return L("PlayButton");
        }
    }

    private bool CanRunPrimaryProfileAction() => SelectedProfile is { } profile && ProfileEnvironmentService.SupportsGame(profile.GameId)
        && !IsPreparingGame && !IsGameRunning && !IsAddonBusy && !IsClearingShaderCache
        && (!IsCatalogLoading || profile.ActionsEngine is not null || FindLocalEngine(profile) is not null
            || ResolveProfileRelease(profile) is { } release && enginePackages.IsPrepared(release));

    private bool HasSelectedEngine(GameProfile profile)
        => profile.ActionsEngine is not null || FindLocalEngine(profile) is not null || ResolveProfileRelease(profile) is not null;

    private LocalEngineBuild? FindLocalEngineWithMissingBinaries(GameProfile profile)
        => profile.ActionsEngine is null && FindLocalEngine(profile) is { } build
            && (string.IsNullOrWhiteSpace(build.BinariesPath)
                || LocalBuildImportService.FindBinaries(build.BinariesPath, profile.GameId) is null) ? build : null;

    private bool NeedsEngineRegistration(GameProfile profile)
        => !HasSelectedEngine(profile) && !Builds.Any(build => build.GetGameFiles(profile.GameId) is not null);

    private bool CanLaunchProfile(ProfileSaveFile? save) => CanRunPrimaryProfileAction()
        && SelectedProfile is { } profile && HasSelectedEngine(profile)
        && (save is null || ProfileSaveFiles.Contains(save));

    [RelayCommand(CanExecute = nameof(CanRunPrimaryProfileAction))]
    private async Task RunPrimaryProfileActionAsync()
    {
        if (!CanRunPrimaryProfileAction() || SelectedProfile is not { } profile) return;
        if (NeedsEngineRegistration(profile))
        {
            OpenSettings();
            if (DeveloperMode) SelectSettingsSection("engines");
            Status = DeveloperMode ? L("AddALocalBuildInTheEnginesSection")
                : L("EnableDeveloperModeToAddAnEngine");
            return;
        }
        if (!HasSelectedEngine(profile))
        {
            OpenProfileSettings();
            Status = L("ConfigureGameFolderAndEngine");
            return;
        }

        await LaunchProfileCommand.ExecuteAsync(null);
    }

    partial void OnIsCatalogLoadingChanged(bool value)
    {
        LaunchProfileCommand.NotifyCanExecuteChanged();
        RunPrimaryProfileActionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(QuickEngineVersionsEmptyText));
        RebuildCatalog();
    }
    partial void OnIsPreparingGameChanged(bool value)
    {
        if (!value) NotifyProfileFolderAvailability();
        RebuildCatalog();
    }
    partial void OnIsGameRunningChanged(bool value) => RebuildCatalog();

    [RelayCommand(CanExecute = nameof(CanLaunchProfile), IncludeCancelCommand = true)]
    private async Task LaunchProfileAsync(ProfileSaveFile? save, CancellationToken cancellationToken)
    {
        if (SelectedProfile is not { } profile || !CanLaunchProfile(save)) return;
        if (FindLocalEngineWithMissingBinaries(profile) is { } incompleteBuild)
        {
            if (DeveloperMode) EditBuild(incompleteBuild);
            else OpenSettings();
            var location = string.IsNullOrWhiteSpace(incompleteBuild.BinariesPath) ? "" : $" · {incompleteBuild.BinariesPath}";
            var message = DeveloperMode ? L("BuildMissingEngineExecutable")
                : L("EnableDeveloperModeToEditTheBuild");
            Status = Compose($"{incompleteBuild.DisplayName} · {message}{location}");
            return;
        }
        var local = FindLocalEngine(profile);
        var release = ResolveProfileRelease(profile);
        var download = save is null && release is not null && !enginePackages.IsPrepared(release) ? release : null;
        if (download is null && (string.IsNullOrWhiteSpace(profile.GamePath) || !Directory.Exists(profile.GamePath)))
        {
            Status = L("SaveProfileWithGameFolder");
            OpenProfileSettings();
            return;
        }
        downloadingEngine = download is not null;
        LaunchMessage = download is null ? L("PreparingTheGameEnvironment") : L("DownloadingEngineFormat", download.Tag);
        LaunchPercent = 0;
        IsLaunchIndeterminate = true;
        IsPreparingGame = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsPreparingGame || cancellationToken.IsCancellationRequested) return;
            LaunchMessage = update.Text;
            Status = update.Text;
            IsLaunchIndeterminate = !update.Percent.HasValue;
            LaunchPercent = update.Percent ?? 0;
        });
        try
        {
            if (download is not null)
            {
                await Task.Run(() => enginePackages.PrepareAsync(download, progress, cancellationToken), cancellationToken);
                Status = L("EngineIsReadyToLaunch", download.Tag);
                return;
            }
            var packages = repository?.Packages;
            var session = await Task.Run(() => new GameLaunchService(launchHttp, store.DirectoryPath)
                .StartAsync(profile, release, local, progress, cancellationToken, packages?.Official, save,
                    packages?.CompatibilityPatches), cancellationToken);
            runningGame = session;
            IsGameRunning = true;
            Status = save is null
                ? L("ProfileLaunchedPid", UiLanguage.ProfileName(profile), session.Process.Id)
                : L("ProfileLaunchedSave", UiLanguage.ProfileName(profile), save.Name);
            _ = WatchGameAsync(session, profile);
        }
        catch (OperationCanceledException)
        {
            Status = download is null ? L("GamePreparationCanceled") : L("EngineDownloadCanceled");
        }
        catch (Exception exception)
        {
            if (exception is FileNotFoundException && save is not null) RefreshSaves();
            var message = save is not null ? L("CouldNotLoadTheSave")
                : download is null ? L("CouldNotLaunchTheGame") : L("CouldNotPrepareTheEngine");
            Status = Compose($"{message} — {Describe(exception)}");
        }
        finally
        {
            downloadingEngine = false;
            IsPreparingGame = false;
        }
    }

    private async Task WatchGameAsync(GameSession session, GameProfile profile)
    {
        try
        {
            await session.Process.WaitForExitAsync();
            var code = session.Process.ExitCode;
            var earlyExit = DateTime.UtcNow - session.StartedAtUtc < TimeSpan.FromSeconds(5);
            Status = earlyExit
                ? L("EngineExitedImmediately", code, session.LogDirectory)
                : L("ProfileExitedCode", UiLanguage.ProfileName(profile), code);
            var log = Path.Combine(Directory.GetParent(session.RuntimeDirectory)!.FullName, "launch.log");
            await File.AppendAllTextAsync(log, $"{DateTimeOffset.Now:O} Process exited with code {code}{Environment.NewLine}");
        }
        catch (Exception exception) { Status = L("CouldNotMonitorTheGame", Describe(exception)); }
        finally
        {
            try { session.Dispose(); }
            catch (Exception exception) { Status = L("ProfileReleaseFailedAfterGameExit", Describe(exception)); }
            runningGame = null;
            IsGameRunning = false;
            if (SelectedProfile?.Id == profile.Id)
            {
                RefreshLogs();
                RefreshSaves();
            }
        }
    }

    internal Task<LaunchDiagnostics> CheckProfileLaunchAsync(GameProfile profile)
    {
        var release = ResolveProfileRelease(profile);
        var local = FindLocalEngine(profile);
        return Task.Run(() => new GameLaunchService(launchHttp, store.DirectoryPath).Check(profile, release, local));
    }

    private bool CanClearShaderCache()
        => SelectedProfile is not null && !IsPreparingGame && !IsGameRunning && !IsAddonBusy && !IsClearingShaderCache;

    [RelayCommand(CanExecute = nameof(CanClearShaderCache))]
    private async Task ClearShaderCacheAsync()
    {
        if (!CanClearShaderCache() || SelectedProfile is not { } profile) return;
        IsClearingShaderCache = true;
        Status = L("ClearingShaderCache", UiLanguage.ProfileName(profile));
        try
        {
            var cleared = await Task.Run(() => new ProfileEnvironmentService(store.DirectoryPath).ClearShaderCache(profile));
            Status = cleared ? L("ShaderCacheCleared", UiLanguage.ProfileName(profile)) : L("NoShaderCache", UiLanguage.ProfileName(profile));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = L("CouldNotClearTheShaderCache") + Describe(exception);
        }
        finally { IsClearingShaderCache = false; }
    }

    private void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) { Status = L("FolderNotFound"); return; }
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception exception) { Status = L("CouldNotOpenFolder") + Describe(exception); }
    }
}
