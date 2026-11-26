using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Tests.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileEnvironmentTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-environment-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(root, "launcher");
    private string Game => Path.Combine(root, "steam");
    private string Engine => Path.Combine(root, "engine");
    private GameProfile Profile => new() { Id = "cop", Name = "CoP", GameId = "cop", GamePath = Game, GamedataPath = "gamedata" };
    internal const string FsConfig = "$app_data_root$ = true|false|_appdata_ixray_\\\n$game_data$ = false|true|$fs_root$|gamedata\\\n$arch_dir_addons$ = true|true|$fs_root$|ixr_addons\\\n$logs$ = true|false|$app_data_root$|logs\\\n";

    [Fact]
    public async Task LaunchCheckUsesTheSamePerGamePathsAsPreparation()
    {
        Populate();
        using var http = new HttpClient();
        var profile = Profile;
        profile.GameId = "cs";
        var gameData = Path.Combine(Engine, "gamedata_cs");
        var config = Path.Combine(Engine, "fsgame_cs.ltx");
        Write(Path.Combine(gameData, "test.ltx"), "clear sky");
        Write(config, FsConfig);
        var build = new LocalEngineBuild
        {
            BinariesPath = Engine,
            GameFiles = new() { ["cs"] = new(gameData, Engine) }
        };

        var check = new GameLaunchService(http, Data).Check(profile, null, build);

        Assert.Empty(check.Issues);
        Assert.Equal(Path.Combine(Engine, "bin"), check.BinariesPath);
        Assert.Equal(Path.Combine(Engine, "bin", "xrEngine.exe"), check.ExecutablePath);
        Assert.Equal(gameData, check.GamedataPath);
        Assert.Equal(config, check.FsConfigPath);
        Assert.False(Directory.Exists(Data));

        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine, localBuild: true,
            fsConfigPath: Engine, buildGamedataPath: gameData);
        Assert.Equal("clear sky", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
    }

    [Fact]
    public void LaunchCheckReportsMissingFilesTogether()
    {
        using var http = new HttpClient();
        Directory.CreateDirectory(Game);
        var config = Path.Combine(Engine, "fsgame.ltx");
        Write(config, "$game_data$ = missing");
        var build = new LocalEngineBuild
        {
            BinariesPath = Engine,
            FsConfigPath = config,
            GamedataPath = Path.Combine(Engine, "gamedata")
        };

        var check = new GameLaunchService(http, Data).Check(Profile, null, build);

        Assert.Null(check.ExecutablePath);
        Assert.Equal(config, check.FsConfigPath);
        Assert.Equal(Path.Combine(Engine, "gamedata"), check.GamedataPath);
        Assert.Equal(4, check.Issues.Count);
        Assert.Contains(check.Issues, issue => issue.English.Contains("xrEngine.exe"));
        Assert.Contains(check.Issues, issue => issue.English.Contains("required game data or user data paths"));
        Assert.Contains(check.Issues, issue => issue.English.Contains("archives", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void LaunchCheckDistinguishesAnUndownloadedReleaseFromMissingGameFiles()
    {
        using var http = new HttpClient();
        Directory.CreateDirectory(Path.Combine(Game, "resources"));
        var release = new IXRay.Launcher.Core.Engine.EngineRelease("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");

        var check = new GameLaunchService(http, Data).Check(Profile, release, null);

        Assert.Equal(Path.Combine(Data, "engines", "r1.3.6-cop"), check.EnginePath);
        Assert.Null(check.BinariesPath);
        Assert.Contains("download", Assert.Single(check.Issues).English, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Data));
    }

    [Theory]
    [InlineData("cop", true)]
    [InlineData("cs", true)]
    [InlineData("soc", true)]
    [InlineData("cop", false)]
    public async Task LocalLaunchRequiresConfiguredGamedataAndLtx(string gameId, bool missingGamedata)
    {
        Populate();
        using var http = new HttpClient();
        var profile = Profile;
        profile.GameId = gameId;
        profile.GamedataPath = Path.Combine(Game, "gamedata");
        var build = new LocalEngineBuild
        {
            BinariesPath = Engine,
            GameFiles = new()
            {
                [gameId] = new(missingGamedata ? "" : Path.Combine(Engine, "gamedata"),
                    missingGamedata ? Path.Combine(Engine, "fsgame.ltx") : "")
            }
        };
        var launch = new GameLaunchService(http, Data);

        var check = launch.Check(profile, null, build);

        Assert.Null(missingGamedata ? check.GamedataPath : check.FsConfigPath);
        var issue = Assert.Single(check.Issues);
        Assert.Contains(missingGamedata ? "game data" : "LTX", issue.English, StringComparison.OrdinalIgnoreCase);
        var failure = await Record.ExceptionAsync(() => launch.StartAsync(profile, null, build));
        Assert.NotNull(failure);
        Assert.Equal(issue, IXRay.Launcher.Core.Localization.LocalizedText.Describe(failure));
        Assert.False(Directory.Exists(Path.Combine(Data, "profiles", profile.Id, "game")));
    }

    [Fact]
    public async Task EngineScopedSavesUseTheSameDirectoryInLauncherAndEngine()
    {
        Populate();
        var profile = Profile;
        var release = new IXRay.Launcher.Core.Engine.EngineRelease("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");
        var build = new LocalEngineBuild { Id = "default-build", Version = "d1.4" };
        var releaseScope = ProfileEngineScope.ForEngine(profile, release, null)!;
        var localScope = ProfileEngineScope.ForEngine(profile, null, build)!;
        var releaseSaves = new ProfileSaves(Data, releaseScope);
        var localSaves = new ProfileSaves(Data, localScope);
        var legacySaves = new ProfileSaves(Data);
        Write(Path.Combine(releaseSaves.GetDirectory(profile), "same-name.scop"), "release");
        Write(Path.Combine(localSaves.GetDirectory(profile), "same-name.scop"), "local");
        Write(Path.Combine(legacySaves.GetDirectory(profile), "legacy.scop"), "legacy");

        var releaseSave = Assert.Single(releaseSaves.List(profile));
        var localSave = Assert.Single(localSaves.List(profile));
        Assert.NotEqual(releaseSave.FullPath, localSave.FullPath);
        Assert.Equal("legacy", Assert.Single(legacySaves.List(profile)).Name);
        Assert.Throws<IOException>(() => localSaves.GetStartArgument(profile, releaseSave));
        Assert.Throws<IOException>(() => releaseSaves.GetStartArgument(profile, localSave));
        Assert.Equal("server(same-name/single/alife/load)", localSaves.GetStartArgument(profile, localSave));

        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine, [],
            engineScope: localScope);
        var config = File.ReadAllText(Path.Combine(runtime, "fsgame.ltx"));
        Assert.Contains("$game_saves$ = true|false|$app_data_root$|savedgames\\" + localScope.DirectoryName + "\\", config);
        Assert.Equal("local", File.ReadAllText(Path.Combine(runtime, "_appdata_ixray_", "savedgames", localScope.DirectoryName, "same-name.scop")));
        Assert.Equal("release", File.ReadAllText(releaseSave.FullPath));
        build.Version = "d1.5";
        Assert.NotEqual(localScope, ProfileEngineScope.ForEngine(profile, null, build));
    }

    [Fact]
    public async Task SwitchingEnginesIsolatesShaderCachesAndLabelsTheCombinedLogList()
    {
        if (!OperatingSystem.IsWindows()) return;
        Populate();
        var profile = Profile;
        var environment = new ProfileEnvironmentService(Data);
        var logs = new ProfileLogs(Data);
        var release = new IXRay.Launcher.Core.Engine.EngineRelease("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");
        var build = new LocalEngineBuild { Id = "local", Name = "Default", Version = "d1.4" };
        var releaseScope = ProfileEngineScope.ForEngine(profile, release, null)!;
        var localScope = ProfileEngineScope.ForEngine(profile, null, build)!;
        var root = environment.GetProfileDirectory(profile);
        Write(Path.Combine(root, "userdata", "shaders_cache", "old.bin"), "old");
        Write(Path.Combine(root, "userdata", "logs", "legacy.log"), "legacy");

        var runtime = await environment.PrepareAsync(profile, Engine, [], engineScope: releaseScope);
        var cache = Path.Combine(runtime, "_appdata_ixray_", "shaders_cache");
        File.WriteAllText(Path.Combine(cache, "common.bin"), "release");
        var releaseLogs = logs.GetEngineDirectory(profile, releaseScope);
        Write(Path.Combine(releaseLogs, "same.log"), "release");
        Assert.Contains(@"$logs$ = true|false|$app_data_root$|logs\" + releaseScope.DirectoryName + "\\",
            File.ReadAllText(Path.Combine(runtime, "fsgame.ltx")));

        await environment.PrepareAsync(profile, Engine, [], engineScope: localScope);
        Assert.False(File.Exists(Path.Combine(cache, "common.bin")));
        File.WriteAllText(Path.Combine(cache, "common.bin"), "local");
        Write(Path.Combine(logs.GetEngineDirectory(profile, localScope), "same.log"), "local");

        var entries = logs.List(profile);
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, entry => entry.Engine?.Id == releaseScope.DirectoryName && entry.Engine.Label.English.Contains("r1.3.6"));
        Assert.Contains(entries, entry => entry.Engine?.Id == localScope.DirectoryName && entry.Engine.Label.English.Contains("d1.4"));
        Assert.Null(Assert.Single(entries, entry => entry.Name == "legacy.log").Engine);
        logs.Delete(profile, Assert.Single(entries, entry => entry.Engine?.Id == localScope.DirectoryName));
        Assert.True(File.Exists(Path.Combine(releaseLogs, "same.log")));

        Assert.True(environment.ClearShaderCache(profile, localScope));
        Assert.False(File.Exists(Path.Combine(cache, "common.bin")));
        await environment.PrepareAsync(profile, Engine, [], engineScope: releaseScope);
        Assert.Equal("release", File.ReadAllText(Path.Combine(cache, "common.bin")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "shader-caches", "legacy", "old.bin")));
    }

    private void Populate()
    {
        Write(Path.Combine(Game, "bin", "xrEngine.exe"), "steam-engine");
        Write(Path.Combine(Game, "resources", "base.db0"), "steam-data");
        Write(Path.Combine(Game, "fsgame.ltx"), "steam-fs");
        Write(Path.Combine(Game, "gamedata", "test.ltx"), "steam-gamedata");
        Write(Path.Combine(Engine, "bin", "xrEngine.exe"), "ixray-engine");
        Write(Path.Combine(Engine, "fsgame.ltx"), FsConfig);
        Write(Path.Combine(Engine, "gamedata", "test.ltx"), "ixray-gamedata");
    }

    [Fact]
    public void ClearsOnlyTheSelectedProfilesShaderCache()
    {
        var service = new ProfileEnvironmentService(Data);
        var profile = Profile;
        var other = new GameProfile { Id = "other", GamePath = Game };
        var userdata = Path.Combine(service.GetProfileDirectory(profile), "userdata");
        var cache = Path.Combine(userdata, "shaders_cache");
        var otherCache = Path.Combine(service.GetProfileDirectory(other), "userdata", "shaders_cache", "other");
        var steamCache = Path.Combine(Game, "_appdata_ixray_", "shaders_cache", "original");
        var save = Path.Combine(userdata, "savedgames", "game.sav");
        Write(Path.Combine(cache, "r1.3.6", "d3d11", "shader"), "compiled shader");
        Write(otherCache, "other profile");
        Write(steamCache, "original game");
        Write(save, "save");

        Assert.True(service.ClearShaderCache(profile));

        Assert.False(Directory.Exists(cache));
        Assert.False(service.ClearShaderCache(profile));
        Assert.Equal("other profile", File.ReadAllText(otherCache));
        Assert.Equal("original game", File.ReadAllText(steamCache));
        Assert.Equal("save", File.ReadAllText(save));
    }

    [Fact]
    public void ShaderCacheCannotBeClearedWhileTheProfileIsInUse()
    {
        var service = new ProfileEnvironmentService(Data);
        var profile = Profile;
        var shader = Path.Combine(service.GetProfileDirectory(profile), "userdata", "shaders_cache", "shader");
        Write(shader, "compiled shader");

        using var lease = ProfileLaunchLease.Acquire(Data, profile);
        Assert.Throws<IOException>(() => service.ClearShaderCache(profile));
        Assert.Equal("compiled shader", File.ReadAllText(shader));
    }

    [Fact]
    public async Task PreparesRuntimeWithOriginalResourcesLinkedAndSteamFilesUnchanged()
    {
        Populate();
        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(Profile, Engine);
        Assert.Equal("ixray-engine", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
        Assert.Equal("ixray-gamedata", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
        Assert.NotNull(new DirectoryInfo(Path.Combine(runtime, "resources")).LinkTarget);
        Assert.Equal("steam-data", File.ReadAllText(Path.Combine(runtime, "resources", "base.db0")));
        Assert.Equal("steam-engine", File.ReadAllText(Path.Combine(Game, "bin", "xrEngine.exe")));
        Assert.Equal("steam-fs", File.ReadAllText(Path.Combine(Game, "fsgame.ltx")));
        Assert.Equal("steam-gamedata", File.ReadAllText(Path.Combine(Game, "gamedata", "test.ltx")));
    }

    [Fact]
    public async Task RebuildPreservesSavesAndProfileAddonsAndDoesNotFollowResourceLinksDuringCleanup()
    {
        Populate();
        var service = new ProfileEnvironmentService(Data);
        var runtime = await service.PrepareAsync(Profile, Engine);
        Write(Path.Combine(runtime, "_appdata_ixray_", "savedgames", "test.sav"), "save");
        Write(Path.Combine(runtime, "ixr_addons", "weather", "addon.init"), "addon");
        Write(Path.Combine(Engine, "bin", "xrEngine.exe"), "new-engine");
        await service.PrepareAsync(Profile, Engine);
        Assert.Equal("save", File.ReadAllText(Path.Combine(runtime, "_appdata_ixray_", "savedgames", "test.sav")));
        Assert.Equal("addon", File.ReadAllText(Path.Combine(runtime, "ixr_addons", "weather", "addon.init")));
        Assert.Equal("steam-data", File.ReadAllText(Path.Combine(Game, "resources", "base.db0")));
        Assert.Equal("new-engine", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
    }

    [Fact]
    public async Task SharedAddonIsMountedFromTheCacheWithItsCompatibilityOverride()
    {
        if (!OperatingSystem.IsWindows()) return;
        Populate();
        var profile = Profile;
        var package = AddonCacheTests.Package();
        using var http = AddonCacheTests.Client(_ => AddonCacheTests.Zip(
            ("addon.init", "addon"), ("scripts/base.script", "original"), ("textures/item.dds", "texture")));
        var addons = new AddonService(http, Data);
        await addons.InstallAsync(profile, [package], package.Id, "r1.4", sharedPayload: true);
        addons.SetEnabled(profile, [package], package.Id, true, "r1.4");
        var active = Assert.Single(addons.ValidateForLaunch(profile, "r1.4", [package]));
        var original = Path.Combine(active.ContentDirectory, "scripts", "base.script");
        var patch = Path.Combine(Data, "patch.script");
        Write(patch, "patched");

        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine,
            [new PreparedAddonPatch("test", new Dictionary<string, string> { [original] = patch })],
            activeAddons: [active]);
        try
        {
            var mounted = Path.Combine(runtime, "ixr_addons", active.FolderName);
            Assert.Equal("patched", File.ReadAllText(Path.Combine(mounted, "scripts", "base.script")));
            Assert.Equal("original", File.ReadAllText(original));
            Assert.Equal("texture", File.ReadAllText(Path.Combine(mounted, "textures", "item.dds")));
            Assert.False(File.Exists(Path.Combine(active.Directory, "addon.init")));
        }
        finally { new ManagedFiles(Data).DeleteTree(runtime); }
    }

    [Fact]
    public async Task SharedAddonMountUsesCacheWhenLauncherPathHasForwardSlashes()
    {
        if (!OperatingSystem.IsWindows()) return;
        Populate();
        var dataWithSlashes = Data.Replace('\\', '/');
        var profile = Profile;
        var package = AddonCacheTests.Package();
        using var http = AddonCacheTests.Client(_ => AddonCacheTests.Zip(("addon.init", "name: cached-addon")));
        var addons = new AddonService(http, dataWithSlashes);
        await addons.InstallAsync(profile, [package], package.Id, "r1.4", sharedPayload: true);
        addons.SetEnabled(profile, [package], package.Id, true, "r1.4");
        var installed = Assert.Single(addons.ValidateForLaunch(profile, "r1.4", [package]));

        var runtime = await new ProfileEnvironmentService(dataWithSlashes).PrepareAsync(profile, Engine, [], activeAddons: [installed]);

        try
        {
            var mounted = new DirectoryInfo(Path.Combine(runtime, "ixr_addons", installed.FolderName));
            Assert.Equal(installed.ContentDirectory, mounted.ResolveLinkTarget(false)?.FullName);
            Assert.True(File.Exists(Path.Combine(mounted.FullName, "addon.init")));
            var report = new GameLaunchService(http, dataWithSlashes).Check(profile, null, null, [package]);
            var diagnostic = Assert.Single(report.Addons);
            Assert.Equal(installed.ContentDirectory, diagnostic.SourcePath);
            Assert.Equal(mounted.FullName, diagnostic.RuntimePath);
            Assert.False(diagnostic.HasIssue);
        }
        finally { new ManagedFiles(Data).DeleteTree(runtime); }
    }


    [Fact]
    public void LaunchCheckReportsNestedMarkersForTheSelectedGameAndMissingMarkers()
    {
        using var http = new HttpClient();
        var profile = Profile;
        profile.GameId = "cs";
        var active = Path.Combine(new ProfileEnvironmentService(Data).GetProfileDirectory(profile), "addons");
        Write(Path.Combine(active, "bundle", "cs", "weapon", "addon.init"), "platform: cs");
        Write(Path.Combine(active, "bundle", "cop", "weapon", "addon.init"), "platform: cop");
        Write(Path.Combine(active, "bundle", "shared", "base", "addon.init"), "platform: [cs, cop]");
        Write(Path.Combine(active, "foreign", "addon.init"), "platform: soc");
        Directory.CreateDirectory(Path.Combine(active, "empty"));
        Write(Path.Combine(active, "invalid-record", AddonService.ReceiptName), "{broken");

        var report = new GameLaunchService(http, Data).Check(profile, null, null);

        var bundle = Assert.Single(report.Addons, addon => addon.Name == "bundle");
        Assert.False(bundle.HasIssue);
        Assert.Equal(Path.Combine(active, "bundle"), bundle.SourcePath);
        Assert.EndsWith(Path.Combine("ixr_addons", "bundle"), bundle.RuntimePath);
        Assert.Contains("3, for this game · 2", bundle.Status.English);
        Assert.Contains("all for other games", Assert.Single(report.Addons, addon => addon.Name == "foreign" && addon.HasIssue).Status.English);
        Assert.Contains("addon.init not found", Assert.Single(report.Addons, addon => addon.Name == "empty" && addon.HasIssue).Status.English);
        Assert.True(Assert.Single(report.Addons, addon => addon.Name == "invalid-record").HasIssue);
        Assert.False(Directory.Exists(Path.Combine(Data, "profiles", profile.Id, "game")));
    }

    [Fact]
    public async Task CompatibilityPatchReplacesOnlyRuntimeFilesWhenBothAddonsAreEnabled()
    {
        if (!OperatingSystem.IsWindows()) return;
        Populate();
        var profile = Profile;
        var environment = new ProfileEnvironmentService(Data);
        var active = Path.Combine(environment.GetProfileDirectory(profile), "addons");
        var archive = AddonCacheTests.Zip(("patch/addon.init", ""), ("patch/scripts/xr_conditions.script", "patched"));
        var downloads = 0;
        using var http = AddonCacheTests.Client(_ => { downloads++; return archive; });
        var service = new AddonCompatibilityService(http, Data);
        var rule = new AddonCompatibilityPatch
        {
            Id = "stcop-af3", Name = "STCoP + AtmosFear", GameId = "cop",
            Requires = [new() { PackageId = "community.st-cop-wp", Version = "1.0" }, new() { PackageId = "atmosfear", Version = "1.0" }],
            Source = new()
            {
                Type = "archive", Url = "https://example.test/patch.zip",
                Sha256 = Convert.ToHexString(SHA256.HashData(archive))
            }
        };

        Write(Path.Combine(active, "stcop", AddonService.ReceiptName),
            JsonSerializer.Serialize(new InstalledAddon { PackageId = "community.st-cop-3.7", FolderName = "stcop", Version = "1.0", GameId = "cop" }));
        Write(Path.Combine(active, "stcop", "weapons-cop", "addon.init"), "");
        Write(Path.Combine(active, "stcop", "weapons-cop", "scripts", "xr_conditions.script"), "original");
        Assert.Empty(await service.PrepareAsync(profile, [rule]));
        Assert.Equal(0, downloads);

        Write(Path.Combine(active, "af3", AddonService.ReceiptName),
            JsonSerializer.Serialize(new InstalledAddon { PackageId = "atmosfear", FolderName = "af3", Version = "1.0", GameId = "cop" }));
        Write(Path.Combine(active, "af3", "addon.init"), "name: AtmosFear");
        Write(Path.Combine(active, "af3", "scripts", "xr_conditions.script"), "original weather script");
        var patches = await service.PrepareAsync(profile, [rule]);
        Assert.Single(patches);
        var runtime = await environment.PrepareAsync(profile, Engine, patches);
        var runtimeStcop = Path.Combine(runtime, "ixr_addons", "stcop", "weapons-cop", "scripts", "xr_conditions.script");
        var runtimeAf3 = Path.Combine(runtime, "ixr_addons", "af3", "scripts", "xr_conditions.script");
        Assert.Equal("patched", File.ReadAllText(runtimeStcop));
        Assert.Equal("patched", File.ReadAllText(runtimeAf3));
        Assert.Equal("original weather script", File.ReadAllText(Path.Combine(active, "af3", "scripts", "xr_conditions.script")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(active, "stcop", "weapons-cop", "scripts", "xr_conditions.script")));
        Assert.Equal(2, new AddonService(http, Data).GetInstalled(profile).Count);
        Assert.Single(await service.PrepareAsync(profile, [rule]));
        Assert.Equal(1, downloads);

        new AddonService(http, Data).SetEnabled(profile, [], "atmosfear", false, "r1.4");
        Assert.Empty(await service.PrepareAsync(profile, [rule]));
        await environment.PrepareAsync(profile, Engine);
        Assert.False(File.Exists(runtimeAf3));
        Assert.Equal("original", File.ReadAllText(runtimeStcop));
    }

    [Fact]
    public async Task ExternalGamedataIsCopiedIntoProfileAndWritesDoNotAffectSource()
    {
        Populate();
        var source = Path.Combine(root, "external-data");
        Write(Path.Combine(source, "test.ltx"), "external");
        var profile = Profile;
        profile.GamedataPath = source;
        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine);
        Write(Path.Combine(runtime, "gamedata", "test.ltx"), "runtime-change");
        Assert.Equal("external", File.ReadAllText(Path.Combine(source, "test.ltx")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalPackageUsesBundledGamedataWithoutSteamGamedata(bool selectBin)
    {
        Populate();
        Directory.Delete(Path.Combine(Game, "gamedata"), true);
        var enginePath = selectBin ? Path.Combine(Engine, "bin") : Engine;
        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(Profile, enginePath, true, Engine,
            buildGamedataPath: Path.Combine(Engine, "gamedata"));
        Assert.Equal("ixray-gamedata", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
    }

    [Fact]
    public async Task SupportsFlatLocalBinariesAndSeparateLtxDirectory()
    {
        Populate();
        var binaries = Path.Combine(root, "local-bin");
        Write(Path.Combine(binaries, "xrEngine.exe"), "local");
        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(Profile, binaries, true, Engine,
            buildGamedataPath: Path.Combine(Engine, "gamedata"));
        Assert.Equal("local", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
        Assert.Equal("ixray-gamedata", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("zip")]
    [InlineData("7z")]
    public async Task ImportsBetaWithSeparateBinariesAndLtxAndUsesCopGamedata(string format)
    {
        Populate();
        var folder = Path.Combine(root, "ixray-beta-1.4");
        var extractedSource = Path.Combine(folder, "wrapped");
        Write(Path.Combine(extractedSource, "bins", "xrEngine.exe"), "beta");
        Write(Path.Combine(extractedSource, "gamedata_cop", "test.ltx"), "cop-beta");
        Write(Path.Combine(extractedSource, "gamedata_cs", "test.ltx"), "cs-beta");
        Write(Path.Combine(extractedSource, "fs.ltx"), FsConfig + "$beta$ = true|false|$fs_root$");
        var input = format == "folder" ? folder : folder + "." + format;
        if (format == "zip") ZipFile.CreateFromDirectory(folder, input);
        if (format == "7z")
        {
            // Archive made by 7-Zip with the same layout as the folder and ZIP fixtures.
            File.WriteAllBytes(input, Convert.FromBase64String(
                "N3q8ryccAAQy+N9MPAEAAAAAAAAiAAAAAAAAAPmEXCngAI4AXl0AMRlK7pTYZ0pkZPMtMde3qjztSFRYRsTDqG3EblfQtOmacS2w7C7gxZaRB6UAahfEKJVePwrxXw1A8FM16ysaeKFnHKIi/EBzhlzxCod9NzBQLLDWIyTWKfIRvKyuAAAAAIEzB64P091PfUDAkNL/fWlNjxbqxWN56Hg9evhkcJgd/z3U6E8iZ8XB6qC+ug2mLYj11HwkrqiYcyqOOjPQ/9+DuPOr9cJt5+q7VlOkyE/2NHRsBcHVMkNO9GtROLmH3JEQLgZax3SzHqPt0AOWKuIMLQ5pyYSv+/wkxyuAB021oqrRO3fEeQfhAX2uR3PAY1iiTAJHIIBbwqTH17uC4uYNKbH/cgGSM9E9nO1BdlvifUFGjyNnyMC4HH3pBRZJOaI8GRoF37O/WfQmzIFImFA4i6PgFwZmAQmA1gAHCwEAASMDAQEFXQAQAAAMgl4KAXGOC2QAAA=="));
        }

        var importer = new LocalBuildImportService(Data);
        var draft = await importer.ImportAsync(input);
        var build = draft.Build;
        Assert.Equal("d1.4", build.Version);
        Assert.Equal("bins", Path.GetFileName(build.BinariesPath));
        var copFiles = Assert.IsType<LocalEngineGameFiles>(build.GetGameFiles("cop"));
        var csFiles = Assert.IsType<LocalEngineGameFiles>(build.GetGameFiles("cs"));
        Assert.Equal("gamedata_cop", Path.GetFileName(copFiles.GamedataPath));
        Assert.Equal("gamedata_cs", Path.GetFileName(csFiles.GamedataPath));
        Assert.NotNull(build.GetGameFiles("soc"));
        Assert.Equal("fs.ltx", Path.GetFileName(copFiles.FsConfigPath));
        var originalConfig = File.ReadAllText(copFiles.FsConfigPath);

        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(Profile, build.BinariesPath,
            localBuild: true, fsConfigPath: copFiles.FsConfigPath, buildGamedataPath: copFiles.GamedataPath);

        Assert.Equal("beta", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
        Assert.Equal("cop-beta", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
        Assert.Contains("$beta$", File.ReadAllText(Path.Combine(runtime, "fsgame.ltx")));
        Assert.Equal("steam-engine", File.ReadAllText(Path.Combine(Game, "bin", "xrEngine.exe")));
        Assert.Equal("steam-fs", File.ReadAllText(Path.Combine(Game, "fsgame.ltx")));
        Assert.Equal(originalConfig, File.ReadAllText(copFiles.FsConfigPath));

        importer.Discard(draft);
        Assert.True(Directory.Exists(extractedSource));
        Assert.Equal(format == "folder", Directory.Exists(build.BinariesPath));
    }

    [Fact]
    public async Task PreparesClearSkyUsingItsBuildGamedataAndGameConfig()
    {
        Populate();
        var profile = new GameProfile { Id = "cs", GameId = "cs", GamePath = Game, GamedataPath = "gamedata_cs" };
        var variant = Path.Combine(Engine, "gamedata_cs");
        Write(Path.Combine(variant, "test.ltx"), "cs-beta");
        var sdkConfig = Path.Combine(Engine, "fs.ltx");
        Write(sdkConfig, FsConfig + "$sdk_root$ = false|false|$fs_root$");
        var gameConfig = Path.Combine(Engine, "fsgame.ltx");
        File.AppendAllText(gameConfig, "$arch_dir_resources$ = false|false|$fs_root$|resources");

        var environment = new ProfileEnvironmentService(Data);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => environment.PrepareAsync(profile, Engine, true, sdkConfig,
            buildGamedataPath: variant));
        Assert.Contains("SDK", failure.Message);
        var runtime = await environment.PrepareAsync(profile, Engine, true, gameConfig, buildGamedataPath: variant);

        Assert.Equal("cs-beta", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
        Assert.Contains("$arch_dir_resources$", File.ReadAllText(Path.Combine(runtime, "fsgame.ltx")));
        AssertProfileSavesAndLogs(profile, runtime);
        Assert.Equal("steam-data", File.ReadAllText(Path.Combine(runtime, "resources", "base.db0")));
        Assert.Equal("steam-fs", File.ReadAllText(Path.Combine(Game, "fsgame.ltx")));
    }

    [Fact]
    public async Task SharedEnginePreparesShadowOfChernobylWithLooseArchives()
    {
        Write(Path.Combine(Game, "gamedata.db0"), "soc-archive");
        Write(Path.Combine(Engine, "bin", "xrEngine.exe"), "universal-engine");
        Write(Path.Combine(Engine, "gamedata_soc", "test.ltx"), "soc-data");
        Write(Path.Combine(Engine, "fsgame_soc.ltx"), FsConfig + "$soc$ = false|false|$fs_root$");
        var profile = new GameProfile { Id = "soc", GameId = "soc", GamePath = Game, GamedataPath = "old-path" };

        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine, localBuild: true,
            fsConfigPath: Engine, buildGamedataPath: Path.Combine(Engine, "gamedata_soc"));

        Assert.Equal("universal-engine", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
        Assert.Equal("soc-data", File.ReadAllText(Path.Combine(runtime, "gamedata", "test.ltx")));
        Assert.Equal("soc-archive", File.ReadAllText(Path.Combine(runtime, "gamedata.db0")));
        Assert.Contains("$soc$", File.ReadAllText(Path.Combine(runtime, "fsgame.ltx")));
        AssertProfileSavesAndLogs(profile, runtime);
    }

    private void AssertProfileSavesAndLogs(GameProfile profile, string runtime)
    {
        var config = File.ReadAllText(Path.Combine(runtime, "fsgame.ltx"));
        Assert.Contains(@"$game_saves$ = true|false|$app_data_root$|savedgames\", config);
        Assert.Contains(@"$logs$ = true|false|$app_data_root$|logs\", config);

        var userdata = Path.Combine(runtime, "_appdata_ixray_");
        Write(Path.Combine(userdata, "savedgames", "camp.scop"), "save");
        Write(Path.Combine(userdata, "logs", "engine.log"), "! launch error");

        var saves = new ProfileSaves(Data);
        var save = Assert.Single(saves.List(profile));
        Assert.Equal("server(camp/single/alife/load)", saves.GetStartArgument(profile, save));

        var log = Assert.Single(new ProfileLogs(Data).List(profile));
        var line = Assert.Single(ProfileLogs.Read(log.FullPath).Lines);
        Assert.Equal(LogSeverity.Error, line.Severity);
        Assert.Equal("! launch error", line.Text);
    }

    [Fact]
    public async Task FailedPreparationKeepsPreviousRuntime()
    {
        Populate();
        var service = new ProfileEnvironmentService(Data);
        var runtime = await service.PrepareAsync(Profile, Engine);
        File.Delete(Path.Combine(Engine, "fsgame.ltx"));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareAsync(Profile, Engine));
        Assert.Equal("ixray-engine", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
    }

    [Fact]
    public async Task CancelledRebuildKeepsPreviousRuntimeAndCleansStaging()
    {
        Populate();
        var service = new ProfileEnvironmentService(Data);
        var runtime = await service.PrepareAsync(Profile, Engine);
        Write(Path.Combine(Engine, "bin", "xrEngine.exe"), "new-engine");
        using var cancellation = new CancellationTokenSource();
        var progress = new CancelAtGamedata(cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync(Profile, Engine,
            progress: progress, cancellationToken: cancellation.Token));
        Assert.Equal("ixray-engine", File.ReadAllText(Path.Combine(runtime, "bin", "xrEngine.exe")));
        Assert.Equal("steam-data", File.ReadAllText(Path.Combine(Game, "resources", "base.db0")));
        Assert.False(Directory.Exists(runtime + ".preparing"));
    }

    private sealed class CancelAtGamedata(CancellationTokenSource cancellation) : IProgress<LaunchProgress>
    {
        public void Report(LaunchProgress progress)
        {
            if (progress.Message == "Подготовка геймдаты профиля") cancellation.Cancel();
        }
    }

    [Fact]
    public async Task RedirectsWritableAliasesToProfileEvenWhenInputConfigHasExternalPaths()
    {
        Populate();
        File.WriteAllText(Path.Combine(Engine, "fsgame.ltx"), FsConfig.Replace("_appdata_ixray_", "D:\\Steam\\shared")
            + "$game_saves$ = true|false|D:\\Steam\\saves\\\n");
        var runtime = await new ProfileEnvironmentService(Data).PrepareAsync(Profile, Engine);
        Assert.DoesNotContain("D:\\Steam", File.ReadAllText(Path.Combine(runtime, "fsgame.ltx")));
        Assert.NotNull(new DirectoryInfo(Path.Combine(runtime, "_appdata_ixray_")).LinkTarget);
    }

    [Theory]
    [InlineData("../steam")]
    [InlineData("..")]
    public async Task RejectsProfileIdsThatEscapeManagedDirectory(string id)
    {
        Populate();
        var profile = Profile;
        profile.Id = id;
        await Assert.ThrowsAsync<InvalidDataException>(() => new ProfileEnvironmentService(Data).PrepareAsync(profile, Engine));
    }

    private static void Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    public void Dispose()
    {
        // Remove owned directory junctions themselves before recursive deletion of the test fixture.
        var profiles = Path.Combine(Data, "profiles");
        if (Directory.Exists(profiles))
            foreach (var entry in Directory.EnumerateDirectories(profiles, "game*", SearchOption.AllDirectories).ToArray())
                foreach (var link in new[] { "resources", "patches", "localization", "levels", "mp", "_appdata_ixray_", "ixr_addons" })
                {
                    var path = Path.Combine(entry, link);
                    if (Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(path);
                }
        if (Directory.Exists(profiles))
        {
            foreach (var profile in Directory.EnumerateDirectories(profiles))
            {
                var cache = new DirectoryInfo(Path.Combine(profile, "userdata", "shaders_cache"));
                if (cache.LinkTarget is not null) cache.Delete();
            }
        }
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
