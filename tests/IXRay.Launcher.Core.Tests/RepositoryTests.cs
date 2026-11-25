using System.Net;
using System.Text;
using System.Text.Json;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Repository;
using Xunit;

namespace IXRay.Launcher.Core.Tests;

public sealed class RepositoryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ixray-catalog-tests", Guid.NewGuid().ToString("N"));
    private const string Platforms = """{"platforms":[{"id":"cop","name":"Зов Припяти"},{"id":"cs","name":"Чистое Небо","status":"soon","gamedata":"gamedata_cs"}]}""";
    private const string Packages = """
        {"official":[{"id":"community.weather","name":"Weather","supportedGameIds":["cop, cs"],"conflicts":["community.sky"],
        "versions":[{"version":"2.3","platforms":[{"gameId":"cop","dependencies":["community.base"],
        "sources":[{"url":"https://example.test/weather.zip","sha256":"hash","mirrors":[{"url":"https://example.test/mirror.zip"}]}]}]}]}],"community":[]}
        """;
    private const string Builds = """{"builds":[{"id":"official","name":"Official","supportedGameIds":["cop"],"versions":[{"version":"1.0","packages":[{"id":"community.weather","version":"2.3"}]}]}]}""";

    private HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
        => new(new Handler(respond ?? (request => new(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "platforms.json" => Platforms,
                "packages.json" => Packages,
                "builds.json" => Builds,
                _ => throw new InvalidOperationException("Unexpected URL")
            }, Encoding.UTF8, "application/json")
        })));

    [Fact]
    public async Task LoadsExistingSchemaAndPreservesSourcesAndPinnedPackages()
    {
        using var client = CreateClient();
        var result = await new RepositoryService(client, directory).LoadAsync();
        Assert.NotNull(result.Snapshot);
        Assert.False(result.FromCache);
        var snapshot = result.Snapshot;
        Assert.Equal("soon", snapshot.Platforms.Platforms[1].Status);
        Assert.Equal("gamedata_cs", snapshot.Platforms.Platforms[1].Gamedata);
        var package = Assert.Single(snapshot.Packages.Official);
        var version = CatalogQuery.LatestPackageVersion(package, "cs", "d1.4");
        Assert.NotNull(version);
        var platform = PackagePlatformResolver.ResolveForGame(package, version, "cs")!;
        Assert.Equal("community.base", Assert.Single(platform.Dependencies));
        Assert.Equal("hash", Assert.Single(platform.Sources).Sha256);
        Assert.Equal("https://example.test/mirror.zip", Assert.Single(platform.Sources[0].Mirrors).Url);
        Assert.Equal("2.3", snapshot.Builds.Builds[0].Versions[0].Packages[0].Version);
    }

    [Theory]
    [InlineData("refs/tags/v2.3", "2.3")]
    [InlineData("refs/tags/r2.3", "2.3")]
    [InlineData("refs/heads/develop", "develop")]
    public async Task CompactGitSourceCreatesACompatibleVersionAndSurvivesOffline(string gitRef, string label)
    {
        var packages = """
            {"official":[{"id":"community.weather","supportedGameIds":["cop","cs"],"engineSupport":{"min":"r1.3"},
             "source":{"type":"git","url":"https://github.com/team/weather.git","ref":"REF"}}]}
            """.Replace("REF", gitRef);
        using var online = CreateClient(request => new(HttpStatusCode.OK)
        {
            Content = new StringContent(Path.GetFileName(request.RequestUri!.AbsolutePath) switch
            {
                "platforms.json" => Platforms, "packages.json" => packages, _ => Builds
            })
        });
        var loaded = await new RepositoryService(online, directory).LoadAsync();
        using var offline = CreateClient(_ => throw new HttpRequestException("offline"));
        var cached = await new RepositoryService(offline, directory).LoadAsync();
        Assert.True(cached.FromCache);
        foreach (var result in new[] { loaded, cached })
        {
            var package = Assert.Single(result.Snapshot!.Packages.Official);
            var version = CatalogQuery.LatestPackageVersion(package, "cs", "r1.3.6");
            Assert.NotNull(version);
            Assert.Equal(label, version.Version);
            var source = Assert.Single(PackagePlatformResolver.ResolveForGame(package, version, "cs")!.Sources);
            Assert.True(source.IsGit);
            Assert.Equal(gitRef, source.Ref);
            Assert.Null(CatalogQuery.LatestPackageVersion(package, "cs", "r1.2"));
        }
    }

    [Fact]
    public async Task OlderCatalogMapsStcopAndCollectionReferencesToTheSameId()
    {
        using var client = CreateClient(request => new(HttpStatusCode.OK)
        {
            Content = new StringContent(Path.GetFileName(request.RequestUri!.AbsolutePath) switch
            {
                "platforms.json" => Platforms,
                "packages.json" => Packages.Replace("community.weather", "community.st-cop-3.7"),
                _ => Builds.Replace("community.weather", "community.st-cop-3.7")
            })
        });
        var result = await new RepositoryService(client, directory).LoadAsync();

        Assert.NotNull(result.Snapshot);
        var package = Assert.Single(result.Snapshot.Packages.Official);
        var reference = Assert.Single(result.Snapshot.Builds.Builds[0].Versions[0].Packages);
        Assert.Equal("community.st-cop-wp", package.Id);
        Assert.Equal(package.Id, reference.Id);
        Assert.Equal("2.3", reference.Version);
    }

    [Fact]
    public async Task ForceRefreshUsesGitHubContentsApi()
    {
        var requests = new List<string>();
        using var client = CreateClient(request =>
        {
            requests.Add(request.RequestUri!.Host);
            var json = request.RequestUri.AbsolutePath.Split('/').Last() switch
            {
                "platforms.json" => Platforms, "packages.json" => Packages, _ => Builds
            };
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) }))
            };
        });
        var result = await new RepositoryService(client, directory).LoadAsync(true);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(3, requests.Count);
        Assert.All(requests, host => Assert.Equal("api.github.com", host));
    }

    [Fact]
    public async Task OfflineLoadRestoresCompleteCache()
    {
        using var online = CreateClient();
        var first = await new RepositoryService(online, directory).LoadAsync();
        using var offline = CreateClient(_ => throw new HttpRequestException("offline"));
        var result = await new RepositoryService(offline, directory).LoadAsync();
        Assert.True(result.FromCache);
        Assert.Equal(first.Snapshot!.FetchedAt, result.Snapshot!.FetchedAt);
        Assert.Single(result.Snapshot.Packages.Official);
        Assert.Single(result.Snapshot.Builds.Builds);
    }

    [Fact]
    public async Task PartialOrMalformedRefreshDoesNotOverwriteWorkingCache()
    {
        using var online = CreateClient();
        await new RepositoryService(online, directory).LoadAsync();
        var path = Path.Combine(directory, "repository", "catalog.json");
        var original = File.ReadAllText(path);
        using var broken = CreateClient(request => new(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("platforms.json")
                ? Platforms : "{\"official\":[null]}")
        });
        var result = await new RepositoryService(broken, directory).LoadAsync();
        Assert.True(result.FromCache);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task InvalidCacheAndOfflineReturnUnavailable()
    {
        Directory.CreateDirectory(Path.Combine(directory, "repository"));
        File.WriteAllText(Path.Combine(directory, "repository", "catalog.json"), "{}");
        using var client = CreateClient(_ => throw new HttpRequestException("offline"));
        var result = await new RepositoryService(client, directory).LoadAsync();
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var client = CreateClient();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RepositoryService(client, directory)
            .LoadAsync(cancellationToken: new CancellationToken(true)));
    }

    [Fact]
    public void SharedPlatformRequiresDeclaredGameAndExactPlatformWins()
    {
        var cop = new PackagePlatform { GameId = "cop" };
        var cs = new PackagePlatform { GameId = "cs" };
        var version = new PackageVersion { Version = "1.0", Platforms = [cop] };
        var package = new PackageInfo { SupportedGameIds = ["cop, cs"], Versions = [version] };
        Assert.Same(cop, PackagePlatformResolver.ResolveForGame(package, version, "cs"));
        Assert.Null(PackagePlatformResolver.ResolveForGame(package, version, "soc"));
        version.Platforms.Add(cs);
        Assert.Same(cs, PackagePlatformResolver.ResolveForGame(package, version, "cs"));
    }

    [Fact]
    public void NumericVersionsAndDeveloperEngineCompatibilityAreRespected()
    {
        var platform = new PackagePlatform { GameId = "cs" };
        var package = new PackageInfo
        {
            SupportedGameIds = ["cs"],
            Versions = [
                new() { Version = "2.9", Platforms = [platform] },
                new() { Version = "2.10", Platforms = [platform], EngineSupport = new() { Min = "1.4" } },
                new() { Version = "3.0", Platforms = [platform], EngineSupport = new() { Min = "1.5" } }
            ]
        };
        Assert.Equal("2.10", CatalogQuery.LatestPackageVersion(package, "cs", "d1.4")!.Version);
        Assert.Equal("2.9", CatalogQuery.LatestPackageVersion(package, "cs", "r1.3.5")!.Version);
    }

    public void Dispose()
    {
        // The path is generated under the test-only temp directory and never contains game files.
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
