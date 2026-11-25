using System.IO.Compression;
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

    private string GetPackageDirectory(EngineRelease release)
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
        var temporaryPath = destination + ".download";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                long lastReport = 0;
                progress?.Report(new("Скачивание движка", 0));
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    if (received - lastReport >= 1024 * 1024)
                    {
                        progress?.Report(new($"Скачивание движка · {received / 1048576d:F1} МБ",
                            total > 0 ? received * 100d / total.Value : null));
                        lastReport = received;
                    }
                }
                if (total.HasValue && received != total.Value) throw new IOException("Архив скачан не полностью");
            }
            File.Move(temporaryPath, destination, true);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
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
