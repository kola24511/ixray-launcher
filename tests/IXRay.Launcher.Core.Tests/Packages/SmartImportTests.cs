using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Packages;

public sealed class SmartImportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-smart-import", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ZipKitImportsOnlySelectedComponentsAndKeepsThemDisabled()
    {
        using var http = AddonCacheTests.Client(_ => throw new InvalidOperationException());
        var source = Write("kit.zip", AddonCacheTests.Zip(
            ("STCoP/first/addon.init", "first"), ("STCoP/second/addon.init", "second")));
        var importer = new SmartImportService(root);
        var preview = SmartImportService.Inspect(source);
        Assert.Null(preview.EngineDirectory);
        Assert.Equal(new[] { "first", "second" }, preview.Addons.Select(addon => addon.Name));
        var profile = new GameProfile();
        var service = new AddonService(http, root);
        Assert.Empty(service.GetInstalled(profile));

        var result = await importer.ImportAddonsAsync(service, profile, source, [preview.Addons[1]]);
        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Errors);
        var addon = Assert.Single(service.GetInstalled(profile));
        Assert.Equal("second", addon.FolderName);
        Assert.False(addon.IsEnabled);
    }

    [Fact]
    public async Task FolderCanContainAnEngineAndSeparateAddons()
    {
        Write("bundle/engine/bin/xrEngine.exe", []);
        var config = Write("bundle/engine/fsgame.ltx", []);
        var gameData = Path.GetDirectoryName(Write("bundle/engine/gamedata_cs/configs.ltx", []));
        Write("bundle/ixr_addons/weather/addon.init", []);
        var source = Path.Combine(root, "bundle");
        var preview = SmartImportService.Inspect(source);
        Assert.Equal("engine", preview.EngineDirectory);
        Assert.Equal("weather", Assert.Single(preview.Addons).Name);

        var draft = await new LocalBuildImportService(root).ImportAsync(source, engineDirectory: preview.EngineDirectory);
        Assert.Equal(Path.Combine(source, "engine", "bin"), draft.Build.BinariesPath);
        Assert.NotNull(draft.Build.GameFiles);
        var gameFiles = draft.Build.GameFiles["cs"];
        Assert.Equal(gameData, gameFiles.GamedataPath);
        Assert.Equal(config, gameFiles.FsConfigPath);
    }

    [Fact]
    public void SevenZipRecognizesAddonMarkerWithoutExtracting()
    {
        var source = Write("sample.7z", AddonCacheTests.SevenZipFixture());
        var preview = SmartImportService.Inspect(source);
        Assert.Null(preview.EngineDirectory);
        Assert.Single(preview.Addons);
        Assert.Single(Directory.EnumerateFileSystemEntries(root));
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.GetFullPath(Path.Combine(root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
