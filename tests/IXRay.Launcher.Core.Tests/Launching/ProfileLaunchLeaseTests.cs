using System.Diagnostics;
using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileLaunchLeaseTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-lease-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = new() { Id = "cop", GameId = "cop" };

    [Fact]
    public void BlocksSecondPreparationOfSameProfile()
    {
        using var first = ProfileLaunchLease.Acquire(root, profile);
        Assert.Throws<IOException>(() => ProfileLaunchLease.Acquire(root, profile));
    }

    [Fact]
    public void RunningMarkerProtectsGameAfterLauncherReleasesItsHandle()
    {
        using var current = Process.GetCurrentProcess();
        using (var first = ProfileLaunchLease.Acquire(root, profile)) first.MarkStarted(current);
        Assert.Throws<IOException>(() => ProfileLaunchLease.Acquire(root, profile));
    }

    [Fact]
    public void CanReacquireLeaseWhenNoGameWasStarted()
    {
        using (var first = ProfileLaunchLease.Acquire(root, profile)) { }
        using var second = ProfileLaunchLease.Acquire(root, profile);
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
