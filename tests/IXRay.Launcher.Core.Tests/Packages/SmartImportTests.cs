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
    public void RecommendsMatchingComponentsAndResolvesDependenciesByDeclaredName()
    {
        var source = Write("atmosfear.zip", AddonCacheTests.Zip(
            ("af3/af3-common/addon.init", "name: af3-common\nplatform: [soc, cs, cop]\n"),
            ("af3/af3-cs/addon.init", "name: AtmosFear 3 CS\nplatform: cs\ndepends: af3-common\n"),
            ("af3/af3-cop/addon.init", "name: AtmosFear 3 COP\nplatform: cop\ndepends: af3-common\n"),
            ("af3/af3-soc/addon.init", "name: AtmosFear 3 SOC\nplatform: soc\ndepends: af3-common\n"),
            ("af3/legacy-based/addon.init", "name: legacy.base\n")));
        var preview = SmartImportService.Inspect(source);
        Assert.Equal(new[] { "af3-common", "af3-cs", "legacy-based" },
            preview.RecommendedFor("cs").Select(addon => addon.Name));
        var clearSky = Assert.Single(preview.Addons, addon => addon.Name == "af3-cs");
        Assert.Equal(new[] { "af3-common", "af3-cs" },
            preview.WithDependencies([clearSky]).Select(addon => addon.Name));
    }

    [Fact]
    public async Task MultiplatformZipInstallsAsOneAddonWithItsOriginalLayout()
    {
        using var http = AddonCacheTests.Client(_ => throw new InvalidOperationException());
        var source = Write("download.zip", AddonCacheTests.Zip(
            ("weapon-pack/base/addon.init", "name: base"),
            ("weapon-pack/cop/weapons-cop/addon.init", "platform: cop"),
            ("weapon-pack/cs/weapons-cs/addon.init", "platform: cs"),
            ("weapon-pack/soc/weapons-soc/addon.init", "platform: soc"),
            ("weapon-pack/shared/assets/addon.init", "platform: [cop, cs]")));
        var preview = SmartImportService.Inspect(source);
        var entry = Assert.Single(preview.Addons);
        Assert.Equal("weapon-pack", entry.Name);

        var profile = new GameProfile { GameId = "cs" };
        var service = new AddonService(http, root);
        var result = await new SmartImportService(root).ImportAddonsAsync(service, profile, source, [entry]);
        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Errors);
        var addon = Assert.Single(service.GetInstalled(profile));
        Assert.False(addon.IsEnabled);
        Assert.Equal("weapon-pack", addon.FolderName);
        Assert.Equal(5, addon.ComponentFolders.Count);
        service.SetEnabled(profile, [], addon.PackageId, true, "r1.4");
        var enabled = Assert.Single(service.GetInstalled(profile));
        Assert.True(enabled.IsEnabled);
        var paths = Directory.EnumerateFiles(enabled.Directory, "addon.init", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(enabled.Directory, path).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(new[] { "base/addon.init", "cop/weapons-cop/addon.init", "cs/weapons-cs/addon.init",
            "shared/assets/addon.init", "soc/weapons-soc/addon.init" }, paths);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    [InlineData("folder")]
    public async Task BaseAndGameVariantImportAsOneAddon(string format)
    {
        using var http = AddonCacheTests.Client(_ => throw new InvalidOperationException());
        (string Name, string Content)[] entries =
        [
            ("variant-kit/base/addon.init", "name: base"),
            ("variant-kit/cop/addon.init", "name: variant\nplatform: cop\ndepends: base")
        ];
        var source = format switch
        {
            "zip" => Write("download.zip", AddonCacheTests.Zip(entries)),
            "7z" => Write("download.7z", Convert.FromBase64String(
                "N3q8ryccAASfd7pywQAAAAAAAAAiAAAAAAAAAKA78tHgADIALl0ANxhJ/fr7Vo910Tc+EaJLSOjM3LzqYinMXgAsC7ufFtONPouCzOLJ+rghq7ygAAAAAIEzB64P0VujJKCQoHdexUAYjf1257rg0+iqU/38tHODn/rmE1pn6M9Jbb+McLbJQZ8SB1yR5qgddk+exVOSFQAylUkNMbY91fzasRbdMSGzYg7GQO5cZplBsj5FUje+7nGJH9W+1bz6OCDSthHlf1JBv1VzirdP08JlPafVhWE3V8r6U3MhoAAAFwY2AQmAiwAHCwEAASMDAQEFXQAQAAAMgSoKAbSDUo8AAA==")),
            _ => Path.Combine(root, "variant-kit")
        };
        if (format == "folder")
            foreach (var (name, content) in entries)
                Write(name, System.Text.Encoding.UTF8.GetBytes(content));

        var preview = SmartImportService.Inspect(source);
        var choice = Assert.Single(preview.Addons);
        Assert.Equal("variant-kit", choice.Name);
        Assert.True(choice.CoversAllAddons);

        var profile = new GameProfile { GameId = "cop" };
        var service = new AddonService(http, root);
        var result = await new SmartImportService(root).ImportAddonsAsync(service, profile, source, [choice]);
        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Errors);
        var addon = Assert.Single(service.GetInstalled(profile));
        Assert.Equal("variant-kit", addon.FolderName);
        Assert.Equal(["base", "cop"], addon.ComponentFolders.Order());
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
