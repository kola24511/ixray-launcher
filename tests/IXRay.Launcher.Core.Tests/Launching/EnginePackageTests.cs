using System.IO.Compression;
using System.Net;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class EnginePackageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-launch-tests", Guid.NewGuid().ToString("N"));
    private static readonly EngineRelease Release = new("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");

    internal static byte[] Archive(params (string Path, string Contents)[] files)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(file.Path).Open());
                writer.Write(file.Contents);
            }
        return data.ToArray();
    }

    [Fact]
    public async Task DownloadsExtractsAndReusesCompletedPackage()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(() =>
        {
            calls++;
            return Archive(("bin/xrEngine.exe", "engine"), ("fsgame.ltx", "fs"), ("gamedata/configs/test.ltx", "data"));
        }));
        var service = new EnginePackageService(http, root);
        Assert.False(service.IsPrepared(Release));
        var first = await service.PrepareAsync(Release);
        Assert.True(service.IsPrepared(Release));
        var second = await service.PrepareAsync(Release);
        Assert.Equal(first, second);
        Assert.Equal(1, calls);
        Assert.Equal("engine", File.ReadAllText(Path.Combine(first, "bin", "xrEngine.exe")));
        File.Delete(Path.Combine(first, "fsgame.ltx"));
        Assert.False(service.IsPrepared(Release));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/escape.txt")]
    [InlineData("bin/../../escape.txt")]
    public async Task RejectsZipPathsOutsidePackage(string entry)
    {
        using var http = new HttpClient(new Handler(() => Archive((entry, "bad"))));
        await Assert.ThrowsAsync<InvalidDataException>(() => new EnginePackageService(http, root).PrepareAsync(Release));
        Assert.False(File.Exists(Path.Combine(root, "escape.txt")));
    }

    [Fact]
    public async Task ChangedReleaseSourceDownloadsNewPayloadForSameTag()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(() =>
            Archive(("bin/xrEngine.exe", "engine-" + ++calls), ("fsgame.ltx", "fs"), ("gamedata/test.ltx", "data"))));
        var service = new EnginePackageService(http, root);
        await service.PrepareAsync(Release);
        var replacement = Release with { DownloadUrl = "https://example.test/replacement.zip" };
        Assert.False(service.IsPrepared(replacement));
        var result = await service.PrepareAsync(replacement);
        Assert.True(service.IsPrepared(replacement));
        Assert.Equal(2, calls);
        Assert.Equal("engine-2", File.ReadAllText(Path.Combine(result, "bin", "xrEngine.exe")));
    }

    [Fact]
    public async Task BrokenArchiveIsNotPublishedAndNextAttemptCanRetry()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(() => ++calls == 1 ? [1, 2, 3] :
            Archive(("bin/xrEngine.exe", "engine"), ("fsgame.ltx", "fs"), ("gamedata/test.ltx", "data"))));
        var service = new EnginePackageService(http, root);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareAsync(Release));
        var result = await service.PrepareAsync(Release);
        Assert.True(File.Exists(Path.Combine(result, "bin", "xrEngine.exe")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellationDoesNotPublishAnIncompletePackage()
    {
        using var http = new HttpClient(new Handler(() => throw new Exception("must not download")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EnginePackageService(http, root)
            .PrepareAsync(Release, cancellationToken: new CancellationToken(true)));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private sealed class Handler(Func<byte[]> contents) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(contents()) });
    }
}
