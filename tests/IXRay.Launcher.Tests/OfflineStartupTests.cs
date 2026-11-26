using System.Net;
using System.Text;
using System.Text.Json;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Repository;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class OfflineStartupTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-offline-startup-tests", Guid.NewGuid().ToString("N"));
    private static readonly EngineRelease Downloaded = new("r1.3.5", "1.3.5", "cop", "ixray-1.6-r1.3.5-engine-x64-game.zip", "https://example.test/downloaded.zip");
    private static readonly EngineRelease Newer = new("r1.3.6", "1.3.6", "cop", "ixray-1.6-r1.3.6-engine-x64-game.zip", "https://example.test/newer.zip");

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task CachedProfileCanStartWhileCatalogRefreshIsPending(bool hasReleaseCache, bool networkRecovers)
    {
        if (!OperatingSystem.IsWindows()) return;
        var data = Path.Combine(root, "data");
        var profile = new GameProfile { Id = "cop", Name = "CoP", GameId = "cop", GamePath = Path.Combine(root, "game") };
        Directory.CreateDirectory(Path.Combine(profile.GamePath, "resources"));
        var store = new ProfileStore(data);
        store.Save([profile]);
        var repository = Path.Combine(data, "repository");
        Directory.CreateDirectory(repository);
        var snapshot = new RepositorySnapshot();
        snapshot.Platforms.Platforms.Add(new() { Id = "cop", Name = "Cached platform" });
        snapshot.Packages.Official.Add(new() { Id = "test.cached", Name = "Cached addon", SupportedGameIds = ["cop"],
            Versions = [new() { Version = "1.0", Platforms = [new() { GameId = "cop", Sources = [new() { Url = "https://example.test/addon.zip" }] }] }] });
        File.WriteAllText(Path.Combine(repository, "catalog.json"), JsonSerializer.Serialize(snapshot));
        if (hasReleaseCache)
            File.WriteAllText(Path.Combine(repository, "engine-releases.json"), JsonSerializer.Serialize(new[] { Downloaded, Newer }));

        var engine = Path.Combine(data, "engines", "r1.3.5-cop");
        Directory.CreateDirectory(Path.Combine(engine, "bin"));
        Directory.CreateDirectory(Path.Combine(engine, "gamedata"));
        File.WriteAllBytes(Path.Combine(engine, "bin", "xrEngine.exe"), File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "whoami.exe")));
        File.WriteAllText(Path.Combine(engine, "fsgame.ltx"), "$app_data_root$ = true|false|_appdata_ixray_\\\n$game_data$ = false|true|$fs_root$|gamedata\\\n");
        File.WriteAllText(Path.Combine(engine, ".source.json"), JsonSerializer.Serialize(Downloaded));

        using var catalogHandler = new CatalogHandler(networkRecovers);
        using var catalogHttp = new HttpClient(catalogHandler);
        using var launchHandler = new RejectDownloads();
        using var launchHttp = new HttpClient(launchHandler);
        var vm = new MainWindowViewModel(store, catalogHttp, launchClient: launchHttp);
        var refresh = vm.RefreshCatalogCommand.ExecuteAsync(null);
        try
        {
            await catalogHandler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(vm.IsCatalogLoading);
            Assert.Equal("Cached platform", Assert.Single(vm.Games).Name);
            Assert.Single(vm.CatalogPackages);
            Assert.Contains(Downloaded.Tag, vm.ActiveEngineLabel.English);
            Assert.True(vm.RunPrimaryProfileActionCommand.CanExecute(null));
            var gameExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(vm.IsGameRunning) && !vm.IsGameRunning)
                    gameExited.TrySetResult();
            };
            await vm.RunPrimaryProfileActionCommand.ExecuteAsync(null);
            var log = Path.Combine(data, "profiles", profile.Id, "launch.log");
            var logText = await File.ReadAllTextAsync(log);
            Assert.True(logText.Contains("Started process"), logText);
            await gameExited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, launchHandler.Requests);
        }
        finally
        {
            catalogHandler.AllowResponse.TrySetResult();
            await refresh.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.False(vm.IsCatalogLoading);
        Assert.Equal(networkRecovers ? "Updated platform" : "Cached platform", Assert.Single(vm.Games).Name);
        Assert.Contains(networkRecovers ? Newer.Tag : Downloaded.Tag, vm.ActiveEngineLabel.English);
    }

    public void Dispose()
    {
        var runtime = Path.Combine(root, "data", "profiles", "cop", "game");
        foreach (var name in new[] { "resources", "_appdata_ixray_", "ixr_addons" })
        {
            var path = Path.Combine(runtime, name);
            if (Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(path);
        }

        var cache = new DirectoryInfo(Path.Combine(root, "data", "profiles", "cop", "userdata", "shaders_cache"));
        if (cache.LinkTarget is not null) cache.Delete();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private sealed class CatalogHandler(bool networkRecovers) : HttpMessageHandler
    {
        public TaskCompletionSource RequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowResponse { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            await AllowResponse.Task.WaitAsync(cancellationToken);
            if (!networkRecovers) throw new HttpRequestException("Offline");
            var file = Path.GetFileName(request.RequestUri!.AbsolutePath);
            var body = file switch
            {
                "platforms.json" => """{"platforms":[{"id":"cop","name":"Updated platform"}]}""",
                "packages.json" => """{"official":[],"community":[]}""",
                "builds.json" => """{"builds":[]}""",
                "releases" => JsonSerializer.Serialize(new[] { new
                {
                    tag_name = Newer.Tag,
                    assets = new[] { new { name = Newer.AssetName, browser_download_url = Newer.DownloadUrl } }
                } }),
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
            };
            if (file.EndsWith(".json", StringComparison.Ordinal))
                body = JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(body)) });
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private sealed class RejectDownloads : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw new HttpRequestException("Game launch must use its installed engine");
        }
    }
}
