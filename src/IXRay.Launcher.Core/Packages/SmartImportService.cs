using System.IO.Compression;
using IXRay.Launcher.Core.Launching;
using SharpCompress.Archives.SevenZip;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

public sealed record SmartImportAddon(string RelativeDirectory, string Name, bool CoversAllAddons = false)
{
    internal string? DeclaredName { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    internal IReadOnlyList<string> Dependencies { get; init; } = [];

    public bool Supports(string? gameId)
        => gameId is null || Platforms.Count == 0 || Platforms.Contains(gameId, StringComparer.OrdinalIgnoreCase);
}

public sealed record SmartImportPreview(string? EngineDirectory, IReadOnlyList<SmartImportAddon> Addons)
{
    public IReadOnlyList<SmartImportAddon> RecommendedFor(string? gameId)
        => WithDependencies(Addons.Where(addon => addon.Supports(gameId)), gameId);

    public IReadOnlyList<SmartImportAddon> WithDependencies(IEnumerable<SmartImportAddon> selected, string? gameId = null)
    {
        var candidates = Addons.Where(addon => addon.Supports(gameId))
            .ToLookup(addon => addon.DeclaredName ?? addon.Name, StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<SmartImportAddon>(selected);
        var result = new HashSet<SmartImportAddon>();
        while (pending.TryDequeue(out var addon))
        {
            if (!result.Add(addon)) continue;
            foreach (var dependency in addon.Dependencies)
            {
                var matches = candidates[dependency].Take(2).ToArray();
                if (matches.Length == 1) pending.Enqueue(matches[0]);
            }
        }
        return Addons.Where(result.Contains).ToArray();
    }
}
public sealed record SmartAddonImportResult(int Imported, IReadOnlyList<LocalizedText> Errors);

public sealed class SmartImportService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public static SmartImportPreview Inspect(string source, CancellationToken cancellationToken = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var metadata = new Dictionary<string, AddonImportMetadata>(StringComparer.OrdinalIgnoreCase);
        var files = ReadPaths(source, metadata, cancellationToken);
        var configs = files.Where(path => IsEngineConfig(Path.GetFileName(path)))
            .Select(Parent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var engines = files.Where(path => Path.GetFileName(path).Equals(LocalBuildImportService.UniversalExecutable, StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                var folder = Parent(path);
                return Path.GetFileName(folder).ToLowerInvariant() is "bin" or "bins" ? Parent(folder) : folder;
            })
            .Where(configs.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (engines.Length > 1) throw L("MultipleEngineBuildsInArchive").AsException(message => new InvalidDataException(message));

        var roots = files.Where(path => Path.GetFileName(path).Equals("addon.init", StringComparison.OrdinalIgnoreCase))
            .Select(Parent).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var multiplatform = AddonPayload.GetMultiplatformRoots(roots, root => metadata.GetValueOrDefault(root));
        var importRoots = roots.Where(root => !multiplatform.Any(group => AddonPayload.IsInside(root, group)))
            .Concat(multiplatform.Where(group => !multiplatform.Any(parent => parent != group && AddonPayload.IsInside(group, parent))))
            .Order(StringComparer.OrdinalIgnoreCase);
        var rootName = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        var addons = importRoots.Select(root => new SmartImportAddon(root, root.Length == 0 ? rootName : Path.GetFileName(root),
            multiplatform.Contains(root, StringComparer.OrdinalIgnoreCase) && roots.All(marker => AddonPayload.IsInside(marker, root)))
        {
            DeclaredName = metadata.GetValueOrDefault(root)?.Name,
            Platforms = metadata.GetValueOrDefault(root)?.Platforms ?? [],
            Dependencies = metadata.GetValueOrDefault(root)?.Dependencies ?? []
        }).ToArray();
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
                if (!AddonService.IsSupportedArchive(source)) throw L("ChooseAddOnFolderOrArchive").AsException(message => new InvalidDataException(message));
                files.RequireOwned(root);
                Directory.CreateDirectory(root);
                if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                    await AddonCacheService.ExtractSevenZipAsync(source, root, Path.GetFileName(source), progress, cancellationToken);
                else
                {
                    progress?.Report(new(L("ExtractingAddOnFormat", Path.GetFileName(source))));
                    await AddonCacheService.ExtractZipAsync(source, root, cancellationToken);
                }
            }

            var current = Inspect(root, cancellationToken);
            var found = current.Addons.Where(addon => selectedRoots.Contains(addon.RelativeDirectory)).ToArray();
            if (found.Length != selectedRoots.Count)
                throw L("TheContentsChangedReopenTheImport").AsException(message => new InvalidDataException(message));
            var errors = new List<LocalizedText>();
            var imported = 0;
            foreach (var addon in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.Combine(root, addon.RelativeDirectory);
                if (current.Addons.Any(other => other != addon
                    && ManagedFiles.IsWithin(Path.Combine(root, other.RelativeDirectory), directory)))
                {
                    errors.Add(L("AddOnFolderContainsAnotherComponent", addon.Name));
                    continue;
                }
                try
                {
                    await service.ImportAsync(profile, directory, cancellationToken, progress);
                    imported++;
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    errors.Add(Compose($"{addon.Name} · {Describe(exception)}"));
                }
            }
            return new(imported, errors);
        }
        finally
        {
            if (!isFolder) files.DeleteTree(scratch);
        }
    }

    private static List<string> ReadPaths(string source, Dictionary<string, AddonImportMetadata> metadata, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw L("ChooseAddOnSourceWithoutLink").AsException(message => new IOException(message));

        var files = new List<string>();
        if (Directory.Exists(source))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var path in Directory.EnumerateFiles(source, "*", options))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, path).Replace('\\', '/');
                files.Add(relative);
                if (IsMarker(relative)) AddMetadata(relative, new FileInfo(path).Length, () => File.OpenRead(path));
            }
        }
        else if (source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(source);
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                AddArchivePath(name, name.EndsWith('/') || name.EndsWith('\\'));
                if (IsMarker(name)) AddMetadata(name, entry.Length, entry.Open);
            }
        }
        else if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = SevenZipArchive.OpenArchive(source);
            foreach (var entry in archive.Entries)
            {
                AddArchivePath(entry.Key, entry.IsDirectory);
                // A random read in a solid block could decompress most of the archive during preview.
                if (!archive.IsSolid && !entry.IsDirectory && entry.Key is { } name && IsMarker(name))
                    AddMetadata(name, entry.Size, entry.OpenEntryStream);
            }
        }
        else throw L("ChooseAZipOr7zArchiveOrABuildFolder").AsException(message => new InvalidDataException(message));
        return files;

        void AddMetadata(string name, long size, Func<Stream> open)
        {
            if (size <= 0 || size > 16 * 1024) return;
            using var stream = open();
            using var reader = new StreamReader(stream);
            metadata[Parent(name)] = AddonImportMetadata.Read(reader);
        }

        void AddArchivePath(string? name, bool isDirectory)
        {
            token.ThrowIfCancellationRequested();
            AddonNames.SevenZipEntryPath(Path.GetDirectoryName(source)!, name, isDirectory);
            if (!isDirectory) files.Add(name!.Replace('\\', '/'));
        }
    }

    private static bool IsMarker(string path)
        => Path.GetFileName(path).Equals("addon.init", StringComparison.OrdinalIgnoreCase);

    private static string Parent(string path) => Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";

    private static bool IsEngineConfig(string fileName)
        => fileName.Equals("fsgame.ltx", StringComparison.OrdinalIgnoreCase)
           || LocalEngineBuild.SupportedGameIds.Any(game => fileName.Equals($"fsgame_{game}.ltx", StringComparison.OrdinalIgnoreCase));
}
