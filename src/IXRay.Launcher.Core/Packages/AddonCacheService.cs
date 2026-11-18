using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core.Packages;

public sealed class AddonCacheService(HttpClient http, string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);
    private static readonly string[] ResourceFolders = ["configs", "textures", "scripts", "sounds", "meshes", "anims", "shaders"];

    public async Task<AddonPayload> PrepareAsync(PackageInfo package, PackageVersion version, PackagePlatform platform,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (platform.Sources.Count == 0) throw new IOException("В манифесте нет ссылки на архив аддона");
        var identity = JsonSerializer.Serialize(new { package.Id, version.Version, package.FolderName, platform.Sources });
        var cache = Path.Combine(dataDirectory, "addon-cache", AddonNames.Hash(identity));
        files.RequireOwned(Path.Combine(cache, ".check"));
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await using var cacheLock = await AcquireLockAsync(cache + ".lock", cancellationToken);
        var receipt = Path.Combine(cache, "receipt.json");
        if (File.Exists(receipt))
        {
            var name = AddonNames.RequireSegment(JsonSerializer.Deserialize<string>(await File.ReadAllTextAsync(receipt, cancellationToken)) ?? "");
            var ready = Path.Combine(cache, "payload");
            files.RequireOwned(Path.Combine(ready, ".check"));
            if (Directory.Exists(ready)) return new(ready, name);
        }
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
                var candidates = new[] { (source.Url, source.Sha256) }.Concat(source.Mirrors.Select(m => (m.Url, string.IsNullOrWhiteSpace(m.Sha256) ? source.Sha256 : m.Sha256))).ToList();
                Exception? failure = null;
                var extracted = Path.Combine(staging, "source");
                foreach (var (url, checksum) in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var archive = Path.Combine(dataDirectory, "addon-downloads", AddonNames.Hash(url + "|" + checksum) + ".zip");
                    files.RequireOwned(archive);
                    Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                    files.DeleteTree(extracted);
                    Directory.CreateDirectory(extracted);
                    try
                    {
                        await DownloadAsync(url, checksum, archive, progress, cancellationToken);
                        progress?.Report(new("Распаковка аддона · " + package.Name));
                        await ExtractAsync(archive, extracted, cancellationToken);
                        DetectPayload(extracted, package);
                        failure = null;
                        break;
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException)
                    {
                        failure = exception;
                        if (File.Exists(archive)) File.Delete(archive);
                    }

                }
                if (failure is not null) throw new IOException("Не удалось получить ZIP аддона. " + failure.Message, failure);
                await MergeAsync(extracted, raw, cancellationToken);
                files.DeleteTree(extracted);
            }
            var (sourceRoot, folderName) = DetectPayload(raw, package);
            if (File.Exists(Path.Combine(sourceRoot, AddonService.ReceiptName)))
                throw new IOException("Архив содержит зарезервированную запись лаунчера");
            var payload = Path.Combine(staging, "payload");
            await files.CopyTreeAsync(sourceRoot, payload, cancellationToken);
            files.DeleteTree(raw);
            await File.WriteAllTextAsync(Path.Combine(staging, "receipt.json"), JsonSerializer.Serialize(folderName), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, cache);
            return new(Path.Combine(cache, "payload"), folderName);
        }
        finally { files.DeleteTree(staging); }
    }

    private async Task DownloadAsync(string url, string checksum, string destination, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw new IOException("Источник аддона должен использовать HTTPS");
        if (checksum.Length > 0 && (checksum.Length != 64 || !checksum.All(Uri.IsHexDigit)))
            throw new IOException("Некорректная контрольная сумма SHA256 в манифесте");
        if (File.Exists(destination))
        {
            if (await CheckHashAsync(destination, checksum, token)) return;
            File.Delete(destination);
        }
        var temporary = destination + ".download-" + Guid.NewGuid().ToString("N");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0, reported = -1048576;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;
                    if (received - reported >= 1048576)
                    {
                        progress?.Report(new($"Скачивание аддона · {received / 1048576d:F1} МБ", total > 0 ? received * 100d / total.Value : null));
                        reported = received;
                    }
                }
                if (total.HasValue && total.Value != received) throw new IOException("Архив аддона скачан не полностью");
            }
            if (!await CheckHashAsync(temporary, checksum, token)) throw new IOException("Контрольная сумма SHA256 аддона не совпала");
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

    private static async Task ExtractAsync(string archivePath, string destination, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new IOException("Недопустимый путь в архиве аддона");
            foreach (var part in name.TrimEnd('/').Split('/')) AddonNames.RequireSegment(part);
            var target = Path.GetFullPath(Path.Combine(destination, name));
            if (!ManagedFiles.IsWithin(target, destination)) throw new IOException("Файл архива выходит за каталог распаковки");
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output, token);
        }
    }

    private async Task MergeAsync(string source, string destination, CancellationToken token)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry)) { Directory.CreateDirectory(target); await MergeAsync(entry, target, token); }
            else
            {
                if (File.Exists(target)) throw new IOException("Архивы пакета содержат одинаковые файлы: " + Path.GetFileName(entry));
                await files.CopyFileAsync(entry, target, token);
            }
        }
    }

    private static (string Directory, string Name) DetectPayload(string raw, PackageInfo package)
    {
        var addonContainers = Directory.EnumerateDirectories(raw, "ixr_addons", SearchOption.AllDirectories).ToList();
        string payload;
        var natural = AddonNames.Natural(package);
        if (addonContainers.Count > 0)
        {
            if (addonContainers.Count != 1) throw new IOException("Архив содержит несколько каталогов ixr_addons");
            var children = Directory.GetDirectories(addonContainers[0]);
            if (children.Length != 1) throw new IOException("Установка пакета с несколькими аддонами пока не поддерживается");
            payload = children[0];
            natural = Path.GetFileName(payload);
        }
        else
        {
            var init = Directory.EnumerateFiles(raw, "addon.init", SearchOption.AllDirectories).ToList();
            if (init.Count > 1) throw new IOException("В архиве найдено несколько аддонов");
            if (init.Count == 1) payload = Path.GetDirectoryName(init[0])!;
            else
            {
                var candidates = new[] { raw }.Concat(Directory.EnumerateDirectories(raw, "*", SearchOption.AllDirectories))
                    .Where(dir => ResourceFolders.Any(name => Directory.Exists(Path.Combine(dir, name)))).ToList();
                var roots = candidates.Where(dir => !candidates.Any(parent => parent != dir && ManagedFiles.IsWithin(dir, parent))).ToList();
                if (roots.Count != 1) throw new IOException(roots.Count == 0 ? "В архиве не найдены файлы аддона" : "В архиве найдено несколько аддонов");
                payload = roots[0];
            }
            var name = Path.GetFileName(payload);
            if (payload != raw && Path.GetDirectoryName(payload) != raw && name != "gamedata") natural = name;
        }
        if (!string.IsNullOrWhiteSpace(package.FolderName)) natural = package.FolderName.Trim();
        return (payload, AddonNames.RequireSegment(natural));
    }

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33) { await Task.Delay(100, token); }
        }
    }
}
