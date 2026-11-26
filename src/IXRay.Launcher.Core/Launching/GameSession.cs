using System.Diagnostics;

namespace IXRay.Launcher.Core.Launching;

public sealed class GameSession : IDisposable
{
    private readonly ProfileLaunchLease lease;
    private readonly Action? recordSaveAddons;
    public Process Process { get; }
    public string RuntimeDirectory { get; }
    public string LogDirectory { get; }
    public DateTime StartedAtUtc { get; } = DateTime.UtcNow;

    internal GameSession(Process process, string runtime, string logDirectory, ProfileLaunchLease launchLease, Action? recordSaveAddons)
    {
        Process = process;
        RuntimeDirectory = runtime;
        LogDirectory = logDirectory;
        lease = launchLease;
        this.recordSaveAddons = recordSaveAddons;
    }

    public void Dispose()
    {
        try
        {
            if (Process.HasExited)
            {
                try { recordSaveAddons?.Invoke(); }
                finally { lease.ClearRunningMarker(); }
            }
        }
        finally { Process.Dispose(); lease.Dispose(); }
    }
}
