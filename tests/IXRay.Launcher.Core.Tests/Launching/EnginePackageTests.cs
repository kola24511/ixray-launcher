using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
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

    [Theory]
    [InlineData(HttpStatusCode.PartialContent)]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.RequestedRangeNotSatisfiable)]
    public async Task InterruptedEngineDownloadResumesOrRestartsSafely(HttpStatusCode rangeResult)
    {
        var bytes = Archive(("bin/xrEngine.exe", "engine"), ("fsgame.ltx", "fs"), ("gamedata/test.ltx", "data"));
        var replacement = Archive(("bin/xrEngine.exe", "replacement"), ("fsgame.ltx", "fs"), ("gamedata/test.ltx", "data"));
        var offset = bytes.Length / 2;
        var etag = new EntityTagHeaderValue("\"engine-archive\"");
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        using var client = new HttpClient(new RequestHandler(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Null(request.Headers.Range);
                var body = new StreamContent(new CancelAfterChunkStream(bytes, offset, cancellation));
                body.Headers.ContentLength = bytes.Length;
                return new(HttpStatusCode.OK) { Content = body, Headers = { ETag = etag } };
            }

            if (calls == 2)
            {
                Assert.Equal(offset, Assert.Single(request.Headers.Range!.Ranges).From);
                Assert.Equal(etag, request.Headers.IfRange?.EntityTag);
                if (rangeResult == HttpStatusCode.PartialContent)
                {
                    var body = new ByteArrayContent(bytes[offset..]);
                    body.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
                    return new(HttpStatusCode.PartialContent) { Content = body, Headers = { ETag = etag } };
                }
                if (rangeResult == HttpStatusCode.RequestedRangeNotSatisfiable)
                    return new(HttpStatusCode.RequestedRangeNotSatisfiable);
            }
            else
            {
                Assert.Equal(3, calls);
                Assert.Null(request.Headers.Range);
            }

            return new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(replacement), Headers = { ETag = new EntityTagHeaderValue("\"new-archive\"") }
            };
        }));

        var service = new EnginePackageService(client, root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync(Release, cancellationToken: cancellation.Token));
        Assert.False(service.IsPrepared(Release));
        var partial = Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "downloads"), "*.download"));
        Assert.Equal(offset, new FileInfo(partial).Length);
        var progress = new List<LaunchProgress>();
        var result = await service.PrepareAsync(Release, new InlineProgress(progress));
        Assert.Equal(rangeResult == HttpStatusCode.PartialContent ? "engine" : "replacement",
            File.ReadAllText(Path.Combine(result, "bin", "xrEngine.exe")));
        Assert.Equal(rangeResult == HttpStatusCode.RequestedRangeNotSatisfiable ? 3 : 2, calls);
        Assert.Equal(100, progress.Last(update => update.Message.StartsWith("Скачивание движка")).Percent);
        Assert.False(File.Exists(partial));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private sealed class InlineProgress(List<LaunchProgress> updates) : IProgress<LaunchProgress>
    {
        public void Report(LaunchProgress value) => updates.Add(value);
    }

    private sealed class RequestHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(send(request));
    }

    private sealed class CancelAfterChunkStream(byte[] bytes, int offset, CancellationTokenSource cancellation) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == offset) cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(base.Read(buffer.Span[..Math.Min(buffer.Length, offset - (int)Position)]));
        }
    }
    private sealed class Handler(Func<byte[]> contents) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(contents()) });
    }
}
