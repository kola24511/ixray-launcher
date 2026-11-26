using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class CachedActionsEngineTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-cached-engine-tests", Guid.NewGuid().ToString("N"));
    private static readonly ActionsEngineBuild Build = new(new string('a', 64), 100, "abcdef1", "d1.4");

    [Fact]
    public void ResolvesAnAlreadyInstalledBuildFromTheExistingCache()
    {
        var path = Path.Combine(root, "actions-engines", Build.CacheKey);
        Directory.CreateDirectory(Path.Combine(path, "bin"));
        Directory.CreateDirectory(Path.Combine(path, "gamedata"));
        File.WriteAllText(Path.Combine(path, "bin", "xrEngine.exe"), "engine");
        File.WriteAllText(Path.Combine(path, "fsgame.ltx"), "config");

        var engine = CachedActionsEngine.Resolve(Build, root);

        Assert.Equal(path, engine.BinariesPath);
        Assert.Equal(Path.Combine(path, "gamedata"), engine.GamedataPath);
        Assert.Equal(Path.Combine(path, "fsgame.ltx"), engine.FsConfigPath);
        Assert.Equal("d1.4", engine.Version);
    }

    [Fact]
    public void ReportsAMissingCachedBuild()
        => Assert.Throws<InvalidDataException>(() => CachedActionsEngine.Resolve(Build, root));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
