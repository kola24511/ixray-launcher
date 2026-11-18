using System.Diagnostics;
using IXRay.Launcher.Core.Engine;

namespace IXRay.Launcher.Core.Launching;

public sealed class GameLaunchService(HttpClient http, string dataDirectory)
{
    public async Task<GameSession> StartAsync(GameProfile profile, EngineRelease? release, LocalEngineBuild? localBuild,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (profile.GameId != "cop") throw new InvalidDataException("Пока реализован запуск только Зова Припяти");
        var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        var profileDirectory = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var log = Path.Combine(profileDirectory, "launch.log");
        void Log(string message) => File.AppendAllText(log, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        try
        {
            Log($"Preparing profile {profile.Id}; original game {profile.GamePath}");
            string engineRoot;
            if (localBuild is not null)
            {
                if (localBuild.GameId != profile.GameId) throw new InvalidDataException("Локальная сборка предназначена для другой игры");
                engineRoot = localBuild.BinariesPath;
                Log($"Local engine {localBuild.Name} {localBuild.Version}");
            }
            else
            {
                if (release is null || release.GameId != profile.GameId) throw new InvalidDataException("Не найден подходящий релиз движка для ЗП");
                Log($"Release {release.Tag}; {release.DownloadUrl}");
                engineRoot = await new EnginePackageService(http, dataDirectory).PrepareAsync(release, progress, cancellationToken);
            }
            var runtime = await new ProfileEnvironmentService(dataDirectory).PrepareAsync(profile, engineRoot,
                localBuild is not null, localBuild?.FsConfigPath, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var executable = Path.Combine(runtime, "bin", "xrEngine.exe");
            Log($"Starting {executable}; working directory {runtime}");
            progress?.Report(new("Запуск игры", 100));
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = runtime,
                UseShellExecute = true
            }) ?? throw new IOException("Windows не вернула процесс запущенной игры");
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
