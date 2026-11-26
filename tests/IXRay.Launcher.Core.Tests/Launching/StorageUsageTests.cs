using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class StorageUsageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-storage-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(root, "launcher");
    private readonly List<string> junctions = [];

    [Fact]
    public void CountsEachPhysicalFolderOnceAndCategorizesLauncherData()
    {
        Write("engines/r1.3.6-cop/bin/xrEngine.exe", 30);
        Write("local-builds/custom/bin/xrEngine.exe", 10);
        Write("addon-cache/one/payload/addon.init", 15);
        Write("addon-git/repositories/one/snapshots/revision/gamedata/example", 40);
        Write("addon-downloads/content.zip", 8);
        Write("downloads/engine.zip", 12);
        Write("profiles/cop/addons/local/addon.init", 5);
        Write("profiles/cop/game/gamedata/file", 10);
        Write("profiles/cop/shader-caches/release-r1.3.6/d3d11/cache", 19);
        Write("profiles/cs/userdata/shaders_cache/legacy-cache", 3);
        Write("profiles/cop/userdata/savedgames/release-r1.3.6/game.scop", 15);
        Write("profiles/cop/userdata/logs/release-r1.3.6/game.log", 9);
        Write("profiles/cop/userdata/old.log", 2);
        Write("profiles/cop/launch.log", 4);
        Write("profiles/cop/userdata/user.ltx", 3);
        Write("settings.json", 4);
        var external = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
        File.WriteAllBytes(Path.Combine(external, "gamedata.db"), new byte[500]);
        if (OperatingSystem.IsWindows())
        {
            Link("profiles/cop/game/steam-resources", external);
            Link("profiles/cop/game/_appdata_ixray_", Path.Combine(Data, "profiles", "cop", "userdata"));
            Link("profiles/cop/userdata/shaders_cache", Path.Combine(Data, "profiles", "cop", "shader-caches", "release-r1.3.6"));
            Link("profiles/cop/game/ixr_addons/shared", Path.Combine(Data, "addon-cache", "one", "payload"));
        }

        var report = new StorageUsageService(Data).Measure();
        long Bytes(StorageArea area) => report.Entries.Where(entry => entry.Area == area).Sum(entry => entry.Bytes);

        Assert.False(report.IsPartial);
        Assert.Equal(40, Bytes(StorageArea.Engines));
        Assert.Equal(20, Bytes(StorageArea.Addons));
        Assert.Equal(40, Bytes(StorageArea.GitCache));
        Assert.Equal(20, Bytes(StorageArea.Archives));
        Assert.Equal(10, Bytes(StorageArea.Runtime));
        Assert.Equal(22, Bytes(StorageArea.Shaders));
        Assert.Equal(15, Bytes(StorageArea.Saves));
        Assert.Equal(15, Bytes(StorageArea.Logs));
        Assert.Equal(7, Bytes(StorageArea.Other));
        Assert.Equal(189, report.TotalBytes);
        Assert.Contains(report.Entries, entry => entry.RelativePath == Path.Combine("engines", "r1.3.6-cop") && entry.Bytes == 30);
    }

    [Fact]
    public void MissingDataFolderIsEmptyAndCancellationStopsTheScan()
    {
        var service = new StorageUsageService(Data);
        Assert.Equal(0, service.Measure().TotalBytes);
        Assert.False(service.Measure().IsPartial);
        Assert.Throws<OperationCanceledException>(() => service.Measure(new CancellationToken(true)));
        Assert.False(Directory.Exists(Data));
    }

    private void Write(string relativePath, int bytes)
    {
        var file = Path.Combine(Data, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[bytes]);
    }

    private void Link(string relativePath, string target)
    {
        var link = Path.Combine(Data, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        DirectoryJunction.Create(link, target);
        junctions.Add(link);
    }

    public void Dispose()
    {
        foreach (var link in junctions) Directory.Delete(link);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
