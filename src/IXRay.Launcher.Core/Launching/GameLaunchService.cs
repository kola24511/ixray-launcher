using System.Diagnostics;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Launching;

public sealed class GameLaunchService(HttpClient http, string dataDirectory)
{
    public async Task<GameSession> StartAsync(GameProfile profile, EngineRelease? release, LocalEngineBuild? localBuild,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default,
        IReadOnlyList<PackageInfo>? packages = null, ProfileSaveFile? save = null)
    {
        if (!ProfileEnvironmentService.SupportsGame(profile.GameId)) throw new InvalidDataException("Лаунчер пока не поддерживает запуск этой игры");
        var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var profileDirectory = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var log = Path.Combine(profileDirectory, "launch.log");
        void Log(string message) => File.AppendAllText(log, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        try
        {
            Log($"Preparing profile {profile.Id}; original game {profile.GamePath}");
            if (profile.ActionsEngine is { } build)
            {
                localBuild = CachedActionsEngine.Resolve(build, dataDirectory);
                Log($"GitHub Actions #{build.RunNumber}; commit {build.Commit}");
            }
            new AddonService(http, dataDirectory).ValidateForLaunch(profile, localBuild?.Version ?? release?.Version ?? "", packages);
            string engineRoot;
            LocalEngineGameFiles? gameFiles = null;
            if (localBuild is not null)
            {
                gameFiles = localBuild.GetGameFiles(profile.GameId)
                    ?? throw new InvalidDataException("Локальная сборка предназначена для другой игры");
                engineRoot = localBuild.BinariesPath;
                Log($"Local engine {localBuild.Name} {localBuild.Version}; binaries {engineRoot}; gamedata {gameFiles.GamedataPath}; LTX {gameFiles.FsConfigPath}");
            }
            else
            {
                if (release is null || release.GameId != profile.GameId) throw new InvalidDataException("Не найден подходящий релиз движка для этой игры");
                Log($"Release {release.Tag}; {release.DownloadUrl}");
                engineRoot = await new EnginePackageService(http, dataDirectory).PrepareAsync(release, progress, cancellationToken);
            }
            var runtime = await new ProfileEnvironmentService(dataDirectory).PrepareAsync(profile, engineRoot,
                localBuild is not null, gameFiles?.FsConfigPath, progress, cancellationToken, gameFiles?.GamedataPath,
                preferBuildGamedata: localBuild?.GameFiles is not null);
            cancellationToken.ThrowIfCancellationRequested();
            var binaries = Path.Combine(runtime, "bin");
            var executable = Path.Combine(binaries, LocalBuildImportService.ExecutableName(binaries, profile.GameId));
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = runtime,
                UseShellExecute = true
            };
            if (save is not null)
            {
                var argument = new ProfileSaves(dataDirectory).GetStartArgument(profile, save);
                startInfo.ArgumentList.Add("-start");
                startInfo.ArgumentList.Add(argument);
                Log($"Loading save {save.Name}");
            }

            Log($"Starting {executable}; working directory {runtime}");
            progress?.Report(new("Запуск игры", 100));
            var process = Process.Start(startInfo) ?? throw new IOException("Windows не вернула процесс запущенной игры");
            try
            {
                lease.MarkStarted(process);
                Log($"Started process {process.Id}");
                return new GameSession(process, runtime, lease);
            }
            catch
            {
                // A game whose identity could not be recorded must not outlive an untracked launch.
                if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                process.Dispose();
                throw;
            }
        }
        catch (Exception exception)
        {
            try { Log(exception.ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            lease.Dispose();
            throw;
        }
    }
}
