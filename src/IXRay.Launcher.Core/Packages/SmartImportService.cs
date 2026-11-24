using System.IO.Compression;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Archives.SevenZip;

namespace IXRay.Launcher.Core.Packages;

public sealed record SmartImportAddon(string RelativeDirectory, string Name, bool CoversAllAddons = false);
public sealed record SmartImportPreview(string? EngineDirectory, IReadOnlyList<SmartImportAddon> Addons);
public sealed record SmartAddonImportResult(int Imported, IReadOnlyList<string> Errors);

public sealed class SmartImportService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public static SmartImportPreview Inspect(string source, CancellationToken cancellationToken = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var files = ReadPaths(source, cancellationToken);
        var configs = files.Where(path => IsEngineConfig(Path.GetFileName(path)))
            .Select(Parent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var engines = files.Where(path => Path.GetFileName(path).Equals(LocalBuildImportService.UniversalExecutable, StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                var folder = Parent(path);
                return Path.GetFileName(folder).ToLowerInvariant() is "bin" or "bins" ? Parent(folder) : folder;
            })
            .Where(configs.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (engines.Length > 1) throw new InvalidDataException("В архиве найдено несколько движков");

        var roots = files.Where(path => Path.GetFileName(path).Equals("addon.init", StringComparison.OrdinalIgnoreCase))
            .Select(Parent).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var multiplatform = AddonPayload.GetMultiplatformRoots(roots);
        var importRoots = roots.Where(root => !multiplatform.Any(group => AddonPayload.IsInside(root, group)))
            .Concat(multiplatform.Where(group => !multiplatform.Any(parent => parent != group && AddonPayload.IsInside(group, parent))))
            .Order(StringComparer.OrdinalIgnoreCase);
        var rootName = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        var addons = importRoots.Select(root => new SmartImportAddon(root, root.Length == 0 ? rootName : Path.GetFileName(root),
            multiplatform.Contains(root, StringComparer.OrdinalIgnoreCase) && roots.All(marker => AddonPayload.IsInside(marker, root)))).ToArray();
        return new(engines.SingleOrDefault(), addons);
    }

    public async Task<SmartAddonImportResult> ImportAddonsAsync(AddonService service, GameProfile profile,
        string source, IReadOnlyList<SmartImportAddon> selected, IProgress<LaunchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var selectedRoots = selected.Select(addon => addon.RelativeDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selectedRoots.Count == 0) return new(0, []);
        var isFolder = Directory.Exists(source);
        if (!isFolder && selected.Count == 1 && selected[0].CoversAllAddons)
        {
            await service.ImportAsync(profile, source, cancellationToken, progress, selected[0].RelativeDirectory);
            return new(1, []);
        }

        var scratch = Path.Combine(dataDirectory, "import-staging", Guid.NewGuid().ToString("N"));
        var root = isFolder ? source : Path.Combine(scratch, AddonNames.RequireSegment(Path.GetFileNameWithoutExtension(source)));
        try
        {
            if (!isFolder)
            {
                if (!AddonService.IsSupportedArchive(source)) throw new InvalidDataException("Выберите папку аддона или архив ZIP / 7z");
                files.RequireOwned(root);
                Directory.CreateDirectory(root);
                if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                    await AddonCacheService.ExtractSevenZipAsync(source, root, Path.GetFileName(source), progress, cancellationToken);
                else
                {
                    progress?.Report(new($"Распаковка аддона · {Path.GetFileName(source)}"));
                    await AddonCacheService.ExtractZipAsync(source, root, cancellationToken);
                }
            }

            var current = Inspect(root, cancellationToken);
            var found = current.Addons.Where(addon => selectedRoots.Contains(addon.RelativeDirectory)).ToArray();
            if (found.Length != selectedRoots.Count)
                throw new InvalidDataException("Содержимое изменилось. Откройте импорт заново.");
            var errors = new List<string>();
            var imported = 0;
            foreach (var addon in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.Combine(root, addon.RelativeDirectory);
                if (current.Addons.Any(other => other != addon
                    && ManagedFiles.IsWithin(Path.Combine(root, other.RelativeDirectory), directory)))
                {
                    errors.Add($"{addon.Name} · В папке аддона найден другой компонент");
                    continue;
                }
                try
                {
                    await service.ImportAsync(profile, directory, cancellationToken, progress);
                    imported++;
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    errors.Add($"{addon.Name} · {exception.Message}");
                }
            }
            return new(imported, errors);
        }
        finally
        {
            if (!isFolder) files.DeleteTree(scratch);
        }
    }

    private static List<string> ReadPaths(string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Выберите исходную папку или архив аддона без ссылки");

        var files = new List<string>();
        if (Directory.Exists(source))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var path in Directory.EnumerateFiles(source, "*", options))
            {
                token.ThrowIfCancellationRequested();
                files.Add(Path.GetRelativePath(source, path).Replace('\\', '/'));
            }
        }
        else if (source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(source);
            foreach (var entry in archive.Entries)
                AddArchivePath(entry.FullName, entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'));
        }
        else if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = SevenZipArchive.OpenArchive(source);
            foreach (var entry in archive.Entries) AddArchivePath(entry.Key, entry.IsDirectory);
        }
        else throw new InvalidDataException("Выберите ZIP, 7z или папку сборки");
        return files;

        void AddArchivePath(string? name, bool isDirectory)
        {
            token.ThrowIfCancellationRequested();
            AddonNames.SevenZipEntryPath(Path.GetDirectoryName(source)!, name, isDirectory);
            if (!isDirectory) files.Add(name!.Replace('\\', '/'));
        }
    }

    private static string Parent(string path) => Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";

    private static bool IsEngineConfig(string fileName)
        => fileName.Equals("fsgame.ltx", StringComparison.OrdinalIgnoreCase)
           || LocalEngineBuild.SupportedGameIds.Any(game => fileName.Equals($"fsgame_{game}.ltx", StringComparison.OrdinalIgnoreCase));
}
