using System.Net;
using System.Text;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Models;
using Xunit;

namespace IXRay.Launcher.Core.Tests;

public sealed class EngineReleaseTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ixray-engine-tests", Guid.NewGuid().ToString("N"));
    private static string Release(string tag, string game = "cop", bool prerelease = false, bool draft = false)
        => $$"""{"tag_name":"{{tag}}","draft":{{draft.ToString().ToLowerInvariant()}},"prerelease":{{prerelease.ToString().ToLowerInvariant()}},"assets":[{"name":"ixray-1.6-{{tag}}-engine-x64-game-{{game}}.zip","browser_download_url":"https://github.com/o/r/releases/download/{{tag}}/engine.zip"}]}""";

    [Fact]
    public void ParserFiltersDraftsPrereleasesAndDeveloperTagsAndSortsNumerically()
    {
        var json = "[" + string.Join(',', Release("r1.3.9"), Release("r1.3.10"), Release("r1.4", prerelease: true),
            Release("r1.5", draft: true), Release("d1.6"), Release("r1.2")) + "]";
        var releases = EngineReleaseService.Parse(json);
        Assert.Equal(["r1.3.10", "r1.3.9"], releases.Select(release => release.Tag));
    }

    [Fact]
    public void AutoSelectsOnlyMatchingGameAndSupportedEngine()
    {
        var releases = EngineReleaseService.Parse("[" + string.Join(',', Release("r1.3.6"), Release("r1.4", "cs")) + "]");
        Assert.Equal("r1.3.6", EngineReleaseService.Resolve(releases, "auto", "cop", null)!.Tag);
        Assert.Equal("r1.4", EngineReleaseService.Resolve(releases, "auto", "cs", new EngineSupport { Min = "1.4" })!.Tag);
        Assert.Null(EngineReleaseService.Resolve(releases, "auto", "soc", null));
        Assert.Null(EngineReleaseService.Resolve(releases, "r1.3.6", "cs", null));
    }

    [Fact]
    public void BareGameArchiveBelongsToCopAndDuplicateVariantsAreCollapsed()
    {
        var json = "[" + Release("r1.3.6") + "," + Release("r1.3.6").Replace("-game-cop.zip", "-game.zip") + "]";
        var release = Assert.Single(EngineReleaseService.Parse(json));
        Assert.Equal("cop", release.GameId);
        Assert.EndsWith("-game.zip", release.AssetName);
    }

    [Fact]
    public async Task ApiRateLimitFallsBackToOfficialWebsiteAndCachesResult()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com") return new(HttpStatusCode.Forbidden);
            var path = request.RequestUri.AbsolutePath;
            var text = path.EndsWith("releases.atom")
                ? """<feed xmlns="http://www.w3.org/2005/Atom"><entry><link href="https://github.com/ixray-team/ixray-1.6-stcop/releases/tag/r1.3.6"/></entry></feed>"""
                : path.Contains("expanded_assets")
                    ? """<a href="/ixray-team/ixray-1.6-stcop/releases/download/r1.3.6/ixray-1.6-r1.3.6-engine-x64-game-cop.zip">zip</a>"""
                    : "<span>Latest</span>";
            return new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8) };
        }));
        var result = await new EngineReleaseService(client, directory).LoadAsync();
        Assert.Equal("r1.3.6", Assert.Single(result.Releases).Tag);
        Assert.True(File.Exists(Path.Combine(directory, "repository", "engine-releases.json")));
        using var offline = new HttpClient(new Handler(_ => throw new HttpRequestException("offline")));
        var cached = await new EngineReleaseService(offline, directory).LoadAsync();
        Assert.Single(cached.Releases);
        Assert.Contains("кэша", cached.Message);
    }

    [Fact]
    public async Task WebsiteFallbackExcludesPrereleases()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com") return new(HttpStatusCode.Forbidden);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri.AbsolutePath.EndsWith(".atom")
                    ? """<feed xmlns="http://www.w3.org/2005/Atom"><entry><link href="https://github.com/ixray-team/ixray-1.6-stcop/releases/tag/r1.4"/></entry></feed>"""
                    : "<span class=\"Label\">Pre-release</span>")
            };
        }));
        Assert.Empty((await new EngineReleaseService(client, directory).LoadAsync()).Releases);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EngineReleaseService(client, directory)
            .LoadAsync(new CancellationToken(true)));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
