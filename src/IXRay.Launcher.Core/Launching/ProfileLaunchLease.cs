using System.Diagnostics;
using System.Text.Json;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed class ProfileLaunchLease : IDisposable
{
    private readonly FileStream lease;
    private readonly string markerPath;
    private ProfileLaunchLease(FileStream stream, string marker) { lease = stream; markerPath = marker; }

    public static ProfileLaunchLease Acquire(string dataDirectory, GameProfile profile)
    {
        var profileDirectory = new ProfileEnvironmentService(dataDirectory).GetProfileDirectory(profile);
        var files = new ManagedFiles(dataDirectory);
        files.RequireOwned(Path.Combine(profileDirectory, "launch.lock"));
        Directory.CreateDirectory(profileDirectory);
        FileStream stream;
        try { stream = new FileStream(Path.Combine(profileDirectory, "launch.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
        catch (IOException exception) { throw L("ProfileInUseByAnotherLauncher").AsException(message => new IOException(message, exception)); }
        var marker = Path.Combine(profileDirectory, "running.json");
        try
        {
            if (File.Exists(marker))
            {
                var running = JsonSerializer.Deserialize<RunningGame>(File.ReadAllText(marker))
                    ?? throw L("EmptyRunningGameRecord").AsException(message => new InvalidDataException(message));
                try
                {
                    using var process = Process.GetProcessById(running.ProcessId);
                    if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == running.StartTimeUtcTicks)
                        throw L("ProfileGameAlreadyRunning").AsException(message => new IOException(message));
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                File.Delete(marker);
            }
            new CollectionTransaction(dataDirectory, profileDirectory).Recover();
            return new(stream, marker);
        }
        catch { stream.Dispose(); throw; }
    }

    public void MarkStarted(Process process)
    {
        var temporary = markerPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new RunningGame(process.Id, process.StartTime.ToUniversalTime().Ticks)));
        File.Move(temporary, markerPath, true);
    }

    public void ClearRunningMarker()
    {
        if (File.Exists(markerPath)) File.Delete(markerPath);
    }

    public void Dispose() => lease.Dispose();
    private sealed record RunningGame(int ProcessId, long StartTimeUtcTicks);
}
