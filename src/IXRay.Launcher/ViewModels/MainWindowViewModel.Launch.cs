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
    private bool isPreparingGame;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeProfileEngine))]
    [NotifyPropertyChangedFor(nameof(LaunchButtonText))]
    private bool isGameRunning;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand), nameof(RunPrimaryProfileActionCommand), nameof(ClearShaderCacheCommand))]
    private bool isClearingShaderCache;
    [ObservableProperty] private string launchMessage = "";
    [ObservableProperty] private double launchPercent;
    [ObservableProperty] private bool isLaunchIndeterminate = true;

    public string LaunchButtonText
    {
        get
        {
            if (IsPreparingGame) return downloadingEngine ? "СКАЧИВАНИЕ…" : "ПОДГОТОВКА…";
            if (IsGameRunning) return "ИГРА ЗАПУЩЕНА";
            if (SelectedProfile is not { } profile || !ProfileEnvironmentService.SupportsGame(profile.GameId))
                return "▶  ЗАПУСТИТЬ";
            if (ResolveProfileRelease(profile) is { } release && !enginePackages.IsPrepared(release))
                return "СКАЧАТЬ";
            if (NeedsEngineRegistration(profile)) return "ДОБАВИТЬ ДВИЖОК";
            if (FindLocalEngineWithMissingBinaries(profile) is not null) return "НАСТРОИТЬ ДВИЖОК";
            if (!HasSelectedEngine(profile) || !Directory.Exists(profile.GamePath)) return "НАСТРОИТЬ ПРОФИЛЬ";
            return "▶  ЗАПУСТИТЬ";
        }
    }

    private bool CanRunPrimaryProfileAction() => SelectedProfile is { } profile && ProfileEnvironmentService.SupportsGame(profile.GameId)
        && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading && !IsAddonBusy && !IsClearingShaderCache;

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
            if (DeveloperMode) SelectSettingsSection("Движки");
            Status = DeveloperMode ? "Добавьте локальную сборку в разделе «Движки»"
                : "Включите режим разработчика, чтобы добавить движок";
            return;
        }
        if (!HasSelectedEngine(profile))
        {
            OpenProfileSettings();
            Status = "Укажите папку игры и выберите сборку движка";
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
            var message = DeveloperMode ? "В выбранной сборке отсутствует xrEngine.exe"
                : "Включите режим разработчика, чтобы отредактировать сборку";
            Status = $"{incompleteBuild.DisplayName} · {message}{location}";
            return;
        }
        var local = FindLocalEngine(profile);
        var release = ResolveProfileRelease(profile);
        var download = save is null && release is not null && !enginePackages.IsPrepared(release) ? release : null;
        if (download is null && (string.IsNullOrWhiteSpace(profile.GamePath) || !Directory.Exists(profile.GamePath)))
        {
            Status = "Укажите существующую папку установленной игры и сохраните профиль";
            OpenProfileSettings();
            return;
        }
        downloadingEngine = download is not null;
        LaunchMessage = download is null ? "Подготовка окружения игры" : $"Скачивание движка {download.Tag}";
        LaunchPercent = 0;
        IsLaunchIndeterminate = true;
        IsPreparingGame = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsPreparingGame || cancellationToken.IsCancellationRequested) return;
            LaunchMessage = update.Message;
            Status = update.Message;
            IsLaunchIndeterminate = !update.Percent.HasValue;
            LaunchPercent = update.Percent ?? 0;
        });
        try
        {
            if (download is not null)
            {
                await Task.Run(() => enginePackages.PrepareAsync(download, progress, cancellationToken), cancellationToken);
                Status = $"Движок {download.Tag} готов к запуску";
                return;
            }
            var session = await Task.Run(() => new GameLaunchService(launchHttp, store.DirectoryPath)
                .StartAsync(profile, release, local, progress, cancellationToken, repository?.Packages.Official, save), cancellationToken);
            runningGame = session;
            IsGameRunning = true;
            Status = save is null
                ? $"Запущен профиль «{profile.Name}» · PID {session.Process.Id}"
                : $"Запущен профиль «{profile.Name}» · Сохранение «{save.Name}»";
            _ = WatchGameAsync(session, profile);
        }
        catch (OperationCanceledException)
        {
            Status = download is null ? "Подготовка игры отменена" : "Скачивание движка отменено";
        }
        catch (Exception exception)
        {
            if (exception is FileNotFoundException && save is not null) RefreshSaves();
            var message = save is not null ? "Не удалось загрузить сохранение"
                : download is null ? "Не удалось запустить игру" : "Не удалось подготовить движок";
            Status = $"{message} — {exception.Message}";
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
                ? $"Движок закрылся сразу (код {code}). Лог игры: {session.LogDirectory}"
                : $"Профиль «{profile.Name}» завершён · код {code}";
            var log = Path.Combine(Directory.GetParent(session.RuntimeDirectory)!.FullName, "launch.log");
            await File.AppendAllTextAsync(log, $"{DateTimeOffset.Now:O} Process exited with code {code}{Environment.NewLine}");
        }
        catch (Exception exception) { Status = $"Ошибка отслеживания игры — {exception.Message}"; }
        finally
        {
            try { session.Dispose(); }
            catch (Exception exception) { Status = $"Игра завершена. Ошибка освобождения профиля — {exception.Message}"; }
            runningGame = null;
            IsGameRunning = false;
            if (SelectedProfile?.Id == profile.Id)
            {
                RefreshLogs();
                RefreshSaves();
            }
        }
    }

    private bool CanClearShaderCache()
        => SelectedProfile is not null && !IsPreparingGame && !IsGameRunning && !IsAddonBusy && !IsClearingShaderCache;

    [RelayCommand(CanExecute = nameof(CanClearShaderCache))]
    private async Task ClearShaderCacheAsync()
    {
        if (!CanClearShaderCache() || SelectedProfile is not { } profile) return;
        IsClearingShaderCache = true;
        Status = $"Очистка кэша шейдеров · {profile.Name}";
        try
        {
            var cleared = await Task.Run(() => new ProfileEnvironmentService(store.DirectoryPath).ClearShaderCache(profile));
            Status = cleared ? $"Кэш шейдеров очищен · {profile.Name}" : $"Кэш шейдеров отсутствует · {profile.Name}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = "Не удалось очистить кэш шейдеров — " + exception.Message;
        }
        finally { IsClearingShaderCache = false; }
    }

    private void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) { Status = "Папка не найдена"; return; }
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception exception) { Status = "Не удалось открыть папку — " + exception.Message; }
    }
}
