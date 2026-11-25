using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class CollectionCatalogTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-collection-ui-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = new() { Id = "cop", Name = "CoP", GameId = "cop" };
    private readonly List<PackageInfo> packages = [Package("community.a", "1.0", "2.0"), Package("community.extra", "1.0")];
    private readonly List<BuildInfo> builds = [new() { Id = "build.test", Name = "Test build", SupportedGameIds = ["cop"], Versions = [new() { Version = "1.0", Packages = [new() { Id = "community.a", Version = "1.0" }] }] }];
    private readonly HttpClient http;
    private TaskCompletionSource? downloadStarted;
    private TaskCompletionSource? releaseDownload;
    private int downloads;
    public CollectionCatalogTests() => http = new(new Handler(this));
    private AddonService Addons => new(http, root);
    private CollectionService Collections => new(http, root);
    private static PackageInfo Package(string id, params string[] versions) => new()
    {
        Id = id, Name = id, FolderName = id.Split('.').Last(), SupportedGameIds = ["cop"],
        Versions = versions.Select(version => new PackageVersion { Version = version, Platforms = [new() { GameId = "cop", Sources = [new() { Url = "https://example.test/" + id + "-" + version + ".zip" }] }] }).ToList()
    };
    private async Task<MainWindowViewModel> ViewModel(params GameProfile[] profiles)
    {
        var store = new ProfileStore(root); store.Save(profiles.Length == 0 ? [profile] : profiles);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null); return vm;
    }

    [Fact]
    public async Task CatalogInstallsPinnedCollectionAndRestoresItWithoutRemovingManualExtras()
    {
        await Addons.InstallAsync(profile, packages, "community.extra", "r1.3.6"); Addons.SetEnabled(profile, packages, "community.extra", true, "r1.3.6");
        var manual = Path.Combine(root, "profiles", "cop", "addons", "custom"); Directory.CreateDirectory(manual); File.WriteAllText(Path.Combine(manual, "addon.init"), "manual");
        var vm = await ViewModel(); var row = Assert.Single(vm.CatalogBuilds);
        Assert.True(row.CanManage);
        Assert.Equal("Скачать", row.ActionText.Russian);
        await vm.InstallCollectionCommand.ExecuteAsync(row);
        Assert.Empty(Collections.GetInstalled(profile));
        var ready = Assert.Single(vm.CatalogBuilds);
        Assert.Equal("Установить", ready.ActionText.Russian);
        Assert.Equal("Скачана", ready.InstalledState.Russian);
        var requestsBeforeInstall = downloads;
        await vm.InstallCollectionCommand.ExecuteAsync(ready);
        Assert.Equal(requestsBeforeInstall, downloads);
        var installed = Addons.GetInstalled(profile); Assert.Equal(2, installed.Count); Assert.All(installed, a => Assert.True(a.IsEnabled));
        Assert.Equal("1.0", installed.Single(a => a.PackageId == "community.a").Version);
        Assert.Equal("manual", installed.Single(a => a.PackageId == "community.extra").Origin);
        Assert.Equal("manual", File.ReadAllText(Path.Combine(manual, "addon.init")));
        Assert.Contains("Установлена", Assert.Single(vm.CatalogBuilds).InstalledState.Russian);
        Assert.False(Assert.Single(vm.CatalogBuilds).CanManage);
        await vm.ManageAddonCommand.ExecuteAsync(vm.CatalogPackages.Single(p => p.PackageId == "community.a"));
        var restore = Assert.Single(vm.CatalogBuilds); Assert.Equal("Восстановить", restore.ActionText.Russian); Assert.True(restore.CanManage);
        await vm.InstallCollectionCommand.ExecuteAsync(restore);
        Assert.True(Assert.Single(Collections.GetInstalled(profile)).IsComplete(Addons.GetInstalled(profile)));
        Assert.Equal(2, downloads);
    }

    [Fact]
    public async Task ConflictingManualAddonReportsErrorAndKeepsExistingState()
    {
        packages[0].Conflicts.Add("community.extra");
        await Addons.InstallAsync(profile, packages, "community.extra", "r1.3.6"); Addons.SetEnabled(profile, packages, "community.extra", true, "r1.3.6");
        var vm = await ViewModel(); await vm.InstallCollectionCommand.ExecuteAsync(Assert.Single(vm.CatalogBuilds));
        Assert.Contains("Конфликт", vm.Status.Russian); Assert.Single(Addons.GetInstalled(profile)); Assert.Empty(Collections.GetInstalled(profile));
        Assert.False(vm.IsAddonBusy); Assert.Equal(1, downloads);
    }

    [Fact]
    public async Task SwitchingProfileDuringCollectionDownloadKeepsOriginalTarget()
    {
        var second = new GameProfile { Id = "second", Name = "Second", GameId = "cop" };
        var vm = await ViewModel(profile, second);
        downloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously); releaseDownload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = vm.InstallCollectionCommand.ExecuteAsync(Assert.Single(vm.CatalogBuilds));
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == second.Id); releaseDownload.SetResult(); await operation;
        Assert.Empty(Collections.GetInstalled(profile)); Assert.Empty(Addons.GetInstalled(profile));
        Assert.Empty(Collections.GetInstalled(second)); Assert.Empty(Addons.GetInstalled(second));
        Assert.Equal("Установить", Assert.Single(vm.CatalogBuilds).ActionText.Russian);
        Assert.True(Assert.Single(vm.CatalogBuilds).CanManage);
    }

    [Fact]
    public async Task SharedCancelCommandCancelsCollectionWithoutApplyingPackages()
    {
        var vm = await ViewModel();
        downloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously); releaseDownload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = vm.InstallCollectionCommand.ExecuteAsync(Assert.Single(vm.CatalogBuilds));
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)); vm.CancelPackageOperationCommand.Execute(null); await operation;
        Assert.Contains("отмен", vm.Status.Russian); Assert.False(vm.IsAddonBusy);
        Assert.Empty(Addons.GetInstalled(profile)); Assert.Empty(Collections.GetInstalled(profile));
    }

    [Fact]
    public async Task InstalledCollectionRemainsVisibleWhenRemovedFromManifest()
    {
        var vm = await ViewModel(); await vm.InstallCollectionCommand.ExecuteAsync(Assert.Single(vm.CatalogBuilds));
        await vm.InstallCollectionCommand.ExecuteAsync(Assert.Single(vm.CatalogBuilds));
        builds.Clear(); await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.Contains("Установлена", Assert.Single(vm.CatalogBuilds).InstalledState.Russian);
    }

    private byte[] Archive(string contents)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
        { using var writer = new StreamWriter(archive.CreateEntry("addon.init").Open()); writer.Write(contents); }
        return data.ToArray();
    }
    private sealed class Handler(CollectionCatalogTests owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "example.test")
            {
                owner.downloads++; owner.downloadStarted?.TrySetResult();
                if (owner.releaseDownload is not null) await owner.releaseDownload.Task.WaitAsync(token);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(owner.Archive(request.RequestUri.AbsolutePath)) };
            }
            var file = request.RequestUri.AbsolutePath.Split('/').Last();
            var json = file switch
            {
                "platforms.json" => """{"platforms":[{"id":"cop","name":"CoP"}]}""",
                "packages.json" => JsonSerializer.Serialize(new PackagesRoot { Official = owner.packages }),
                "builds.json" => JsonSerializer.Serialize(new BuildsRoot { Builds = owner.builds }),
                _ => """[{"tag_name":"r1.3.6","draft":false,"prerelease":false,"assets":[{"name":"ixray-1.6-r1.3.6-engine-x64-game-cop.zip","browser_download_url":"https://example.test/engine.zip"}]}]"""
            };
            if (file.EndsWith(".json")) json = JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) });
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
    public void Dispose() { http.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
