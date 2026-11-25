using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

public sealed class AddonCacheService(HttpClient http, string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);
    private static readonly string[] ResourceFolders = ["configs", "textures", "scripts", "sounds", "meshes", "anims", "shaders"];

    public async Task<AddonPayload> PrepareAsync(PackageInfo package, PackageVersion version, PackagePlatform platform,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default, bool cachedOnly = false,
        bool refreshGit = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (platform.Sources.Count == 0) throw L("NoAddOnArchiveSource").AsException(message => new IOException(message));
        if (platform.Sources.Any(source => source.IsGit))
            return await new GitAddonCache(http, dataDirectory).PrepareAsync(package, platform, progress, cancellationToken, cachedOnly, refreshGit);
        if (platform.Sources.Any(source => !string.IsNullOrEmpty(source.Type)
            && !string.Equals(source.Type, "archive", StringComparison.OrdinalIgnoreCase)))
            throw L("UnknownAddOnSourceType").AsException(message => new InvalidDataException(message));

        var cache = CachePath(package, version, platform);

        files.RequireOwned(Path.Combine(cache, ".check"));
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await using var cacheLock = await AcquireLockAsync(cache + ".lock", cancellationToken);
        if (ReadCached(cache) is { } cached) return cached;
        var staging = cache + ".preparing";
        files.DeleteTree(staging);
        Directory.CreateDirectory(staging);
        try
        {
            var raw = Path.Combine(staging, "raw");
            Directory.CreateDirectory(raw);
            for (var index = 0; index < platform.Sources.Count; index++)
            {
                var source = platform.Sources[index];
                var candidates = Candidates(source)
                    .Where(candidate => !cachedOnly || File.Exists(ArchivePath(candidate.Url, candidate.Checksum)))
                    .OrderByDescending(candidate => File.Exists(ArchivePath(candidate.Url, candidate.Checksum))).ToList();
                if (candidates.Count == 0)
                    throw (L("AddOnArchiveNotCached") + package.Name).AsException(message => new IOException(message));
                Exception? failure = null;
                var extracted = Path.Combine(staging, "source");
                foreach (var (url, checksum) in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var archive = ArchivePath(url, checksum);
                    files.RequireOwned(archive);
                    Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                    files.DeleteTree(extracted);
                    Directory.CreateDirectory(extracted);
                    var sevenZip = Uri.TryCreate(url, UriKind.Absolute, out var sourceUri)
                        && sourceUri.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
                    try
                    {
                        await DownloadAsync(package.Name, url, checksum, archive, progress, cancellationToken, cachedOnly);
                        progress?.Report(new(L("ExtractingAddOn") + package.Name));
                        if (sevenZip)
                            await ExtractSevenZipAsync(archive, extracted, package.Name, progress, cancellationToken);
                        else
                            await ExtractZipAsync(archive, extracted, cancellationToken);
                        DetectPayload(extracted, package);
                        failure = null;
                        break;
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException)
                    {
                        if (sevenZip && File.Exists(archive))
                        {
                            failure = (Describe(exception) + L("DownloadedArchiveKept")).AsException(message => new IOException(message, exception));
                            break;
                        }
                        failure = exception;
                        if (File.Exists(archive)) File.Delete(archive);
                    }

                }
                if (failure is not null) throw L("CouldNotPrepareAddOn", package.Name, Describe(failure)).AsException(message => new IOException(message, failure));
                Merge(extracted, raw, cancellationToken);
                files.DeleteTree(extracted);
            }
            var (sourceRoot, folderName) = DetectPayload(raw, package);
            if (File.Exists(Path.Combine(sourceRoot, AddonService.ReceiptName)))
                throw L("ArchiveHasReservedLauncherEntry").AsException(message => new IOException(message));
            var payload = Path.Combine(staging, "payload");
            progress?.Report(new(L("CachingAddOn") + package.Name));
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(sourceRoot, payload);
            files.DeleteTree(raw);
            await File.WriteAllTextAsync(Path.Combine(staging, "receipt.json"), JsonSerializer.Serialize(folderName), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, cache);
            return new(Path.Combine(cache, "payload"), folderName);
        }
        finally { files.DeleteTree(staging); }
    }

    public Task<GitUpdateCheckResult> CheckGitUpdatesAsync(IEnumerable<PackageInfo> packages,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
        => new GitAddonCache(http, dataDirectory).CheckUpdatesAsync(packages, progress, cancellationToken);

    public string? GetKnownGitCommit(PackagePlatform platform)
    {
        if (!platform.Sources.Any(source => source.IsGit)) return null;
        try { return new GitAddonCache(http, dataDirectory).GetKnownCommit(platform); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    public bool IsDownloaded(PackageInfo package, PackageVersion version, PackagePlatform platform)
        => IsPrepared(package, version, platform) || (platform.Sources.Count > 0 && platform.Sources.All(source => !source.IsGit &&
            Candidates(source).Any(candidate => File.Exists(ArchivePath(candidate.Url, candidate.Checksum)))));

    public async Task DownloadArchivesAsync(PackageInfo package, PackageVersion version, PackagePlatform platform,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        if (IsPrepared(package, version, platform)) return;
        if (platform.Sources.Any(source => source.IsGit))
        {
            await PrepareAsync(package, version, platform, progress, token);
            return;
        }
        if (platform.Sources.Count == 0) throw (L("NoAddOnArchiveSourcePrefix") + package.Name).AsException(message => new IOException(message));
        var cache = CachePath(package, version, platform);
        files.RequireOwned(cache + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await using var cacheLock = await AcquireLockAsync(cache + ".lock", token);
        if (IsPrepared(package, version, platform)) return;
        foreach (var source in platform.Sources)
        {
            Exception? failure = null;
            foreach (var (url, checksum) in Candidates(source).OrderByDescending(c => File.Exists(ArchivePath(c.Url, c.Checksum))))
            {
                var archive = ArchivePath(url, checksum);
                files.RequireOwned(archive);
                Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                try
                {
                    await DownloadAsync(package.Name, url, checksum, archive, progress, token);
                    failure = null;
                    break;
                }
                catch (Exception exception) when (exception is IOException or HttpRequestException)
                { failure = exception; }
            }
            if (failure is not null) throw L("CouldNotDownload", package.Name, Describe(failure)).AsException(message => new IOException(message, failure));
        }
    }

    private static IEnumerable<(string Url, string Checksum)> Candidates(PackageSource source)
        => new[] { (source.Url, source.Sha256) }.Concat(source.Mirrors.Select(m =>
            (m.Url, string.IsNullOrWhiteSpace(m.Sha256) ? source.Sha256 : m.Sha256)));

    public bool IsPrepared(PackageInfo package, PackageVersion version, PackagePlatform platform)
        => platform.Sources.Any(source => source.IsGit)
            ? new GitAddonCache(http, dataDirectory).IsPrepared(platform)
            : ReadCached(CachePath(package, version, platform)) is not null;

    internal string ArchivePath(string url, string checksum)
        => Path.Combine(dataDirectory, "addon-downloads", AddonNames.Hash(url + "|" + checksum) + ".zip");

    private string CachePath(PackageInfo package, PackageVersion version, PackagePlatform platform)
    {
        var identity = JsonSerializer.Serialize(new { package.Id, version.Version, package.FolderName, platform.Sources });
        return Path.Combine(dataDirectory, "addon-cache", AddonNames.Hash(identity));
    }

    private AddonPayload? ReadCached(string cache)
    {
        var ready = Path.Combine(cache, "payload");
        files.RequireOwned(Path.Combine(ready, ".check"));
        var receipt = Path.Combine(cache, "receipt.json");
        if (!Directory.Exists(ready) || !File.Exists(receipt)) return null;
        if (File.GetAttributes(receipt).HasFlag(FileAttributes.ReparsePoint))
            throw L("TheCacheEntryMustBeARegularFile").AsException(message => new IOException(message));
        try
        {
            var name = AddonNames.RequireSegment(JsonSerializer.Deserialize<string>(File.ReadAllText(receipt)) ?? "");
            return new(ready, name);
        }
        catch (JsonException exception) { throw L("TheAddOnCacheEntryIsCorrupt").AsException(message => new IOException(message, exception)); }
    }

    internal static Task ExtractSevenZipAsync(string archivePath, string destination, string packageName,
        IProgress<LaunchProgress>? progress, CancellationToken token)
        => Task.Run(() =>
        {
            if (!NativeSevenZip.TryExtract(archivePath, destination, packageName, progress, token))
                ExtractSevenZip(archivePath, destination, packageName, progress, token);
        }, token);

    private static void ExtractSevenZip(string archivePath, string destination, string packageName,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        // A solid 7z is decoded sequentially. Synchronous reads avoid the slower async LZMA path.
        using var archive = SevenZipArchive.OpenArchive(archivePath);
        var totalBytes = progress is null ? 0 : archive.Entries.Where(entry => !entry.IsDirectory).Sum(entry => (double)entry.Size);
        var extractedBytes = 0L;
        var buffer = new byte[128 * 1024];
        var reportInterval = Stopwatch.StartNew();
        void ReportExtraction(double? percent)
            => progress?.Report(new(L("ExtractingAddOnMib", packageName, extractedBytes / 1048576d), percent));
        ReportExtraction(totalBytes > 0 ? 0 : null);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            token.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (!string.IsNullOrEmpty(entry.LinkTarget))
                throw L("InvalidLinkInTheAddOnArchive").AsException(message => new IOException(message));
            var target = AddonNames.SevenZipEntryPath(destination, entry.Key, entry.IsDirectory);
            if (entry.IsDirectory) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = reader.OpenEntryStream();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = input.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                output.Write(buffer, 0, count);
                extractedBytes += count;
                if (progress is not null && reportInterval.ElapsedMilliseconds >= 250)
                {
                    ReportExtraction(totalBytes > 0 ? Math.Min(100, extractedBytes * 100 / totalBytes) : null);
                    reportInterval.Restart();
                }
            }
        }
        ReportExtraction(100);
    }

    internal async Task<bool> DownloadInitialGitZipAsync(PackageSource source, string githubUrl, string commit,
        string packageName, string destination, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        if (source.ZipMirror is { Sha256.Length: 64 } mirror && mirror.Sha256.All(Uri.IsHexDigit)
            && string.Equals(mirror.Commit, commit, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DownloadAsync(packageName, mirror.Url, mirror.Sha256, destination, progress, token,
                    inactivityTimeout: TimeSpan.FromSeconds(15));
                return true;
            }
            catch (Exception exception) when (!token.IsCancellationRequested
                && exception is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                // The same commit is still available from GitHub.
            }
        }

        token.ThrowIfCancellationRequested();
        await DownloadAsync(packageName, githubUrl, "", destination, progress, token);
        return false;
    }

    internal async Task DownloadAsync(string packageName, string url, string checksum, string destination,
        IProgress<LaunchProgress>? progress, CancellationToken token, bool cachedOnly = false, TimeSpan? inactivityTimeout = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw L("TheAddOnSourceMustUseHttps").AsException(message => new IOException(message));
        if (checksum.Length > 0 && (checksum.Length != 64 || !checksum.All(Uri.IsHexDigit)))
            throw L("InvalidSha256ChecksumInTheManifest").AsException(message => new IOException(message));
        if (File.Exists(destination))
        {
            if (await CheckHashAsync(destination, checksum, token)) return;
            File.Delete(destination);
        }
        if (cachedOnly) throw L("CachedArchiveMissingOrInvalid").AsException(message => new IOException(message));
        var temporary = destination + ".download-" + Guid.NewGuid().ToString("N");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
            using var idleDeadline = inactivityTimeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            var networkToken = idleDeadline?.Token ?? token;
            var timeout = inactivityTimeout.GetValueOrDefault();
            idleDeadline?.CancelAfter(timeout);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, networkToken);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(networkToken))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                var clock = Stopwatch.StartNew();
                long received = 0, reported = 0;
                var lastReport = TimeSpan.Zero;
                while (true)
                {
                    idleDeadline?.CancelAfter(timeout);
                    var read = await input.ReadAsync(buffer, networkToken);
                    idleDeadline?.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0) break;

                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;
                    var now = clock.Elapsed;
                    var seconds = (now - lastReport).TotalSeconds;
                    if (reported == 0 || received - reported >= 1048576 || seconds >= 1)
                    {
                        var speed = now.TotalSeconds >= 0.25 ? $" · {received / 1048576d / now.TotalSeconds:F2} MiB/s" : "";
                        progress?.Report(new(L("DownloadingMb", packageName, received / 1048576d, speed),
                            total > 0 ? received * 100d / total.Value : null));
                        reported = received;
                        lastReport = now;
                    }
                }
                if (total.HasValue && total.Value != received) throw L("IncompleteAddOnDownload").AsException(message => new IOException(message));
            }
            if (!await CheckHashAsync(temporary, checksum, token)) throw L("TheAddOnSSha256ChecksumDidNotMatch").AsException(message => new IOException(message));
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static async Task<bool> CheckHashAsync(string path, string expected, CancellationToken token)
    {
        if (expected.Length == 0) return true;
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task ExtractZipAsync(string archivePath, string destination, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw L("InvalidPathInTheAddOnArchive").AsException(message => new IOException(message));
            foreach (var part in name.TrimEnd('/').Split('/')) AddonNames.RequireSegment(part);
            var target = Path.GetFullPath(Path.Combine(destination, name));
            if (!ManagedFiles.IsWithin(target, destination)) throw L("ArchiveEntryOutsideDestination").AsException(message => new IOException(message));
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output, token);
        }
    }

    private static void Merge(string source, string destination, CancellationToken token)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                if (Directory.Exists(target)) Merge(entry, target, token);
                else Directory.Move(entry, target);
            }
            else
            {
                if (File.Exists(target)) throw (L("PackageArchivesContainDuplicateFiles") + Path.GetFileName(entry)).AsException(message => new IOException(message));
                File.Move(entry, target);
            }
        }
    }

    internal static (string Directory, string Name) DetectPayload(string raw, PackageInfo package,
        string? expectedMultiplatformRoot = null)
    {
        var addonContainers = Directory.EnumerateDirectories(raw, "ixr_addons", SearchOption.AllDirectories).ToList();
        string payload;
        var natural = AddonNames.Natural(package);
        var markers = AddonPayload.GetMarkerRoots(raw);
        var multiplatform = AddonPayload.GetMultiplatformRoots(markers, ReadMetadata)
            .FirstOrDefault(root => markers.All(marker => AddonPayload.IsInside(marker, root)));
        if (expectedMultiplatformRoot is not null && !expectedMultiplatformRoot.Equals(multiplatform, StringComparison.OrdinalIgnoreCase))
            throw L("TheContentsChangedReopenTheImport").AsException(message => new InvalidDataException(message));
        if (multiplatform is not null)
        {
            // Keep the platform folders together so IX-Ray can resolve platforms and dependencies.
            payload = Path.Combine(raw, multiplatform);
            if (multiplatform.Length > 0 && !Path.GetFileName(payload).Equals("ixr_addons", StringComparison.OrdinalIgnoreCase))
                natural = Path.GetFileName(payload);
        }
        else if (addonContainers.Count > 0)
        {
            if (addonContainers.Count != 1) throw L("MultipleAddOnDirectoriesInArchive").AsException(message => new IOException(message));
            var children = Directory.GetDirectories(addonContainers[0]);
            if (children.Length == 0) throw L("TheIxrAddonsDirectoryIsEmpty").AsException(message => new IOException(message));
            if (children.Length == 1)
            {
                payload = children[0];
                natural = Path.GetFileName(payload);
            }
            else
            {
                if (Directory.EnumerateFiles(addonContainers[0]).Any()
                    || children.Any(child => !File.Exists(Path.Combine(child, "addon.init"))))
                    throw L("UnsupportedAddOnLayout").AsException(message => new IOException(message));
                // The engine recursively scans ixr_addons; keep each component intact.
                payload = addonContainers[0];
            }
        }
        else
        {
            if (markers.Length > 1) throw L("TheArchiveContainsMultipleAddOns").AsException(message => new IOException(message));
            if (markers.Length == 1) payload = Path.Combine(raw, markers[0]);
            else
            {
                var candidates = new[] { raw }.Concat(Directory.EnumerateDirectories(raw, "*", SearchOption.AllDirectories))
                    .Where(dir => ResourceFolders.Any(name => Directory.Exists(Path.Combine(dir, name)))).ToList();
                var roots = candidates.Where(dir => !candidates.Any(parent => parent != dir && ManagedFiles.IsWithin(dir, parent))).ToList();
                if (roots.Count != 1) throw (roots.Count == 0 ? L("NoAddOnFilesFoundInTheArchive") : L("TheArchiveContainsMultipleAddOns")).AsException(message => new IOException(message));
                payload = roots[0];
            }
            var name = Path.GetFileName(payload);
            if (payload != raw && Path.GetDirectoryName(payload) != raw && name != "gamedata") natural = name;
        }
        if (!string.IsNullOrWhiteSpace(package.FolderName)) natural = package.FolderName.Trim();
        return (payload, AddonNames.RequireSegment(natural));

        AddonImportMetadata ReadMetadata(string marker)
        {
            using var reader = File.OpenText(Path.Combine(raw, marker, "addon.init"));
            return AddonImportMetadata.Read(reader);
        }
    }

    internal static async Task<FileStream> AcquireLockAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33) { await Task.Delay(100, token); }
        }
    }
}
