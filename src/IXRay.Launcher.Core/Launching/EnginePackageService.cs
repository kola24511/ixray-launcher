using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed class EnginePackageService(HttpClient http, string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public bool IsPrepared(EngineRelease release)
    {
        try
        {
            return MatchesInstalledPackage(GetPackageDirectory(release), JsonSerializer.Serialize(release));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    public IReadOnlyList<EngineRelease> GetPreparedReleases(CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(dataDirectory, "engines");
        var releases = new List<EngineRelease>();
        try
        {
            files.RequireOwned(Path.Combine(root, ".check"));
            if (!Directory.Exists(root)) return releases;
            foreach (var package in Directory.EnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var receipt = Path.Combine(package, ".source.json");
                    files.RequireOwned(receipt);
                    if (!File.Exists(receipt) || File.GetAttributes(receipt).HasFlag(FileAttributes.ReparsePoint)) continue;
                    var release = JsonSerializer.Deserialize<EngineRelease>(File.ReadAllText(receipt));
                    if (release is not null && Version.TryParse(release.Version, out _)
                        && !string.IsNullOrEmpty(release.Tag) && !string.IsNullOrEmpty(release.GameId)
                        && string.Equals(package, GetPackageDirectory(release), StringComparison.OrdinalIgnoreCase)
                        && IsPrepared(release))
                        releases.Add(release);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    // Ignore incomplete packages and receipts that cannot be read.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The release catalog can still be used if the engine directory is unavailable.
        }
        return releases;
    }

    public async Task<string> PrepareAsync(EngineRelease release, IProgress<LaunchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var package = GetPackageDirectory(release);
        var key = Path.GetFileName(package);
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        var lockPath = package + ".lock";
        files.RequireOwned(lockPath);
        await using var packageLock = await AcquireLockAsync(lockPath, cancellationToken);
        var source = JsonSerializer.Serialize(release);
        if (MatchesInstalledPackage(package, source)) return package;

        var sourceIdentity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        var download = Path.Combine(dataDirectory, "downloads", key + "-" + sourceIdentity + ".zip");
        files.RequireOwned(download);
        Directory.CreateDirectory(Path.GetDirectoryName(download)!);
        if (!File.Exists(download)) await DownloadAsync(release.DownloadUrl, download, progress, cancellationToken);
        var staging = package + ".preparing";
        files.DeleteTree(staging);
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new(L("Extracting") + release.Tag));
            await ExtractAsync(download, staging, cancellationToken);
            if (!HasEngineFiles(staging))
                throw L("InvalidEngineArchiveContents").AsException(message => new InvalidDataException(message));
            await File.WriteAllTextAsync(Path.Combine(staging, ".source.json"), source, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, package);
            return package;
        }
        catch (InvalidDataException)
        {
            File.Delete(download);
            throw;
        }
        finally { files.DeleteTree(staging); }
    }

    internal string GetPackageDirectory(EngineRelease release)
    {
        if (!Regex.IsMatch(release.Tag, @"^r\d+\.\d+(?:\.\d+)?$") || !Regex.IsMatch(release.GameId, @"^[a-z0-9_-]+$"))
            throw L("InvalidReleaseId").AsException(message => new InvalidDataException(message));
        var package = Path.Combine(dataDirectory, "engines", release.Tag + "-" + release.GameId);
        files.RequireOwned(package);
        return package;
    }

    private bool MatchesInstalledPackage(string package, string source)
    {
        var receipt = Path.Combine(package, ".source.json");
        files.RequireOwned(receipt);
        return HasEngineFiles(package) && File.Exists(receipt) && File.ReadAllText(receipt) == source;
    }

    private static bool HasEngineFiles(string directory)
        => File.Exists(Path.Combine(directory, "bin", "xrEngine.exe"))
            && File.Exists(Path.Combine(directory, "fsgame.ltx"))
            && Directory.Exists(Path.Combine(directory, "gamedata"));

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    private async Task DownloadAsync(string url, string destination, IProgress<LaunchProgress>? progress, CancellationToken cancellationToken)
    {
        var partial = destination + ".download";
        var etagPath = partial + ".etag";
        if (new FileInfo(partial).LinkTarget is not null || new FileInfo(etagPath).LinkTarget is not null)
            throw L("EnginePartialDownloadIsLink").AsException(message => new IOException(message));

        var validator = File.Exists(partial) && File.Exists(etagPath)
            && EntityTagHeaderValue.TryParse(File.ReadAllText(etagPath), out var previous) && !previous.IsWeak && previous.Tag != "*"
            ? previous : null;
        var offset = validator is null ? 0 : new FileInfo(partial).Length;
        var response = await OpenDownloadAsync(url, offset, validator, cancellationToken);
        try
        {
            if (offset > 0 && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
                || response.StatusCode == HttpStatusCode.PartialContent && !MatchesRange(response, offset, validator!)))
            {
                response.Dispose();
                response = await OpenDownloadAsync(url, 0, null, cancellationToken);
                offset = 0;
            }

            response.EnsureSuccessStatusCode();
            var resumed = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed && response.StatusCode != HttpStatusCode.OK)
                throw L("UnexpectedEngineDownloadResponse").AsException(message => new IOException(message));

            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create,
                FileAccess.Write, FileShare.None, 81920, true))
            {
                if (!resumed)
                {
                    File.Delete(etagPath);
                    if (response.Headers.ETag is { IsWeak: false, Tag: not "*" } tag)
                        await File.WriteAllTextAsync(etagPath, tag.ToString(), cancellationToken);
                }

                var total = resumed ? response.Content.Headers.ContentRange!.Length : response.Content.Headers.ContentLength;
                await CopyDownloadAsync(input, output, resumed ? offset : 0, total, progress, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, destination, true);
        }
        finally
        {
            response.Dispose();
            if (!File.Exists(partial)) File.Delete(etagPath);
            else if (!File.Exists(etagPath)) File.Delete(partial);
        }
    }

    private async Task<HttpResponseMessage> OpenDownloadAsync(string url, long offset, EntityTagHeaderValue? validator,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            request.Headers.IfRange = new RangeConditionHeaderValue(validator!);
        }
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static bool MatchesRange(HttpResponseMessage response, long offset, EntityTagHeaderValue expected)
    {
        var headers = response.Content.Headers;
        return headers.ContentRange is { Unit: "bytes", From: long start, To: long end, Length: long total }
            && start == offset && end == total - 1 && start <= end
            && (headers.ContentLength is null || headers.ContentLength == total - offset)
            && (response.Headers.ETag is null || response.Headers.ETag.Equals(expected));
    }

    private static async Task CopyDownloadAsync(Stream input, Stream output, long received, long? total,
        IProgress<LaunchProgress>? progress, CancellationToken cancellationToken)
    {
        const double bytesPerMiB = 1024 * 1024;
        var clock = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        var lastReceived = received;
        var buffer = new byte[81920];
        double? speed = null;
        Report();
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            var elapsed = clock.Elapsed;
            if (elapsed - lastReport < TimeSpan.FromMilliseconds(500)) continue;

            speed = (received - lastReceived) / bytesPerMiB / (elapsed - lastReport).TotalSeconds;
            Report();
            lastReport = elapsed;
            lastReceived = received;
        }

        if (total.HasValue && received != total.Value) throw L("TheArchiveDownloadWasIncomplete").AsException(message => new IOException(message));
        total ??= received;
        Report();

        void Report()
        {
            var volume = total is > 0 ? L("MegabytesTransferredOfTotal", received / bytesPerMiB, total.Value / bytesPerMiB)
                : L("Megabytes", received / bytesPerMiB);
            var rate = speed.HasValue ? $" · {speed.Value:F2} MiB/s" : "";
            progress?.Report(new(L("DownloadingEngine", volume, rate), total is > 0 ? received * 100d / total.Value : null));
        }
    }

    private static async Task ExtractAsync(string archivePath, string destination, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || name.Contains(':') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw L("InvalidPathInTheEngineArchive").AsException(message => new InvalidDataException(message));
            var target = Path.GetFullPath(Path.Combine(destination, name));
            if (!ManagedFiles.IsWithin(target, destination)) throw L("ArchiveEntryOutsideDestination").AsException(message => new InvalidDataException(message));
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output, cancellationToken);
        }
    }
}
