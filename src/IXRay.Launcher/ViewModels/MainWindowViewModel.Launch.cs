using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using System.Linq;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private static readonly HttpClient LaunchHttp = new() { Timeout = TimeSpan.FromMinutes(15) };
    private GameSession? runningGame;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand))]
    [NotifyPropertyChangedFor(nameof(LaunchButtonText))]
    private bool isPreparingGame;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchProfileCommand))]
    [NotifyPropertyChangedFor(nameof(LaunchButtonText))]
    private bool isGameRunning;
    [ObservableProperty] private string launchMessage = "";
    [ObservableProperty] private double launchPercent;
    [ObservableProperty] private bool isLaunchIndeterminate = true;

    public string LaunchButtonText => IsPreparingGame ? "ПОДГОТОВКА…" : IsGameRunning ? "ИГРА ЗАПУЩЕНА" : "▶  ЗАПУСТИТЬ";
    private bool CanLaunchProfile() => SelectedProfile?.GameId == "cop" && !IsPreparingGame && !IsGameRunning && !IsCatalogLoading && !IsAddonBusy;
    partial void OnIsCatalogLoadingChanged(bool value)
    {
        LaunchProfileCommand.NotifyCanExecuteChanged();
        RebuildCatalog();
    }
    partial void OnIsPreparingGameChanged(bool value) => RebuildCatalog();
    partial void OnIsGameRunningChanged(bool value) => RebuildCatalog();

    [RelayCommand(CanExecute = nameof(CanLaunchProfile), IncludeCancelCommand = true)]
    private async Task LaunchProfileAsync(CancellationToken cancellationToken)
    {
        var profile = SelectedProfile;
        if (profile is null) return;
        if (string.IsNullOrWhiteSpace(profile.GamePath) || !Directory.Exists(profile.GamePath))
        {
            Status = "Укажите существующую папку установленной игры и сохраните профиль";
            OpenProfileSettings();
            return;
        }
        var local = Builds.FirstOrDefault(build => build.Id == profile.BuildId);
        var support = Games.FirstOrDefault(game => game.Id == profile.GameId)?.EngineSupport;
        var release = string.IsNullOrEmpty(profile.BuildId)
            ? EngineReleaseService.Resolve(engineReleases, profile.EngineVersionPreference, profile.GameId, support) : null;
        if (local is null && release is null)
        {
            Status = "Движок не найден. Обновите каталог или выберите доступную версию в профиле.";
            return;
        }
        IsPreparingGame = true;
        LaunchMessage = "Подготовка окружения ЗП";
        IsLaunchIndeterminate = true;
        var progress = new Progress<LaunchProgress>(update =>
        {
            if (!IsPreparingGame) return;
            LaunchMessage = update.Message;
            Status = update.Message;
            IsLaunchIndeterminate = !update.Percent.HasValue;
            LaunchPercent = update.Percent ?? 0;
        });
        try
        {
            var session = await Task.Run(() => new GameLaunchService(LaunchHttp, store.DirectoryPath)
                .StartAsync(profile, release, local, progress, cancellationToken, repository?.Packages.Official), cancellationToken);
            runningGame = session;
            IsGameRunning = true;
            Status = $"Запущен профиль «{profile.Name}» · PID {session.Process.Id}";
            _ = WatchGameAsync(session, profile);
        }
        catch (OperationCanceledException) { Status = "Подготовка игры отменена"; }
        catch (Exception exception)
        {
            Status = $"Не удалось запустить игру — {exception.Message}";
        }
        finally { IsPreparingGame = false; }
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
        }
    }

    [RelayCommand]
    private void OpenProfileFolder()
    {
        if (SelectedProfile is null) { Status = "Выберите профиль"; return; }
        OpenDirectory(new ProfileEnvironmentService(store.DirectoryPath).GetProfileDirectory(SelectedProfile));
    }

    [RelayCommand]
    private void OpenProfileLogs()
    {
        if (SelectedProfile is null) { Status = "Выберите профиль"; return; }
        var directory = new ProfileEnvironmentService(store.DirectoryPath).GetProfileDirectory(SelectedProfile);
        OpenDirectory(Path.Combine(directory, "userdata", "logs"));
    }

    private void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) { Status = "Папка появится после первой подготовки игры"; return; }
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception exception) { Status = "Не удалось открыть папку — " + exception.Message; }
    }
}
