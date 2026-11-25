using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed class LocalBuildImportService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public async Task<LocalBuildDraft> ImportAsync(string source,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default, string? engineDirectory = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var id = Guid.NewGuid();
        var isFolder = Directory.Exists(source);
        var root = source;
        var name = isFolder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (!isFolder)
        {
            if (Path.GetExtension(source).ToLowerInvariant() is not (".zip" or ".7z"))
                throw L("ChooseAZipOr7zArchiveOrABuildFolder").AsException(message => new InvalidDataException(message));

            root = GetImportDirectory(id);
            files.RequireOwned(root);
            Directory.CreateDirectory(root);
        }

        try
        {
            if (!isFolder)
            {
                progress?.Report(new(L("ExtractingBuild", name)));
                if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                    await AddonCacheService.ExtractSevenZipAsync(source, root, name, progress, cancellationToken);
                else
                    await AddonCacheService.ExtractZipAsync(source, root, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            root = engineDirectory switch
            {
                null => FindBuildRoot(root),
                "" => root,
                _ => AddonNames.SevenZipEntryPath(root, engineDirectory, isDirectory: true)
            };
            if (engineDirectory is not null && (FindUniversalBinaries(root) is null
                || !LocalEngineBuild.SupportedGameIds.Any(game => FindConfig(root, game) is { } config
                    && Path.GetFileName(config).StartsWith("fsgame", StringComparison.OrdinalIgnoreCase))))
                throw L("TheContentsChangedReopenTheImport").AsException(message => new InvalidDataException(message));
            var version = Regex.Match(name, @"\d+\.\d+(?:\.\d+){0,2}").Value;
            var build = new LocalEngineBuild
            {
                Id = id.ToString("N"),
                Name = name,
                Version = version.Length == 0 ? "" : "d" + version,
                BinariesPath = FindUniversalBinaries(root) ?? "",
                GameFiles = LocalEngineBuild.SupportedGameIds.ToDictionary(game => game, game => new LocalEngineGameFiles(
                    ExistingDirectory(root, "gamedata_" + game) ?? (game == "cop" ? ExistingDirectory(root, "gamedata") : null) ?? "",
                    FindConfig(root, game) ?? ""))
            };
            return new(build, isFolder ? null : id);
        }
        catch
        {
            if (!isFolder) DeleteImport(id);
            throw;
        }
    }

    public void Discard(LocalBuildDraft draft)
    {
        if (draft.ArchiveId is { } id) DeleteImport(id);
    }

    public const string UniversalExecutable = "xrEngine.exe";

    public static string? FindUniversalBinaries(string root) => FindBinaries(root, "cop");

    internal static string ExecutableName(string directory, string gameId)
        => gameId == "soc" && !File.Exists(Path.Combine(directory, UniversalExecutable)) ? "XR_3DA.exe" : UniversalExecutable;

    public static string? FindBinaries(string root, string gameId)
    {
        return new[] { Path.Combine(root, "bin"), Path.Combine(root, "bins"), root }
            .FirstOrDefault(path => File.Exists(Path.Combine(path, ExecutableName(path, gameId))));
    }

    internal static string? FindConfig(string root, string? gameId = null)
    {
        var gameConfig = gameId is null ? null : Path.Combine(root, $"fsgame_{gameId}.ltx");
        return File.Exists(gameConfig) ? gameConfig
            : new[] { "fsgame.ltx", "fs.ltx" }.Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);
    }

    private static string FindBuildRoot(string root)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        while (FindBinaries(root, "cop") is null && FindConfig(root) is null
               && !LocalEngineBuild.SupportedGameIds.Any(game => ExistingDirectory(root, "gamedata_" + game, "gamedata") is not null))
        {
            var children = Directory.EnumerateDirectories(root, "*", options).Take(2).ToArray();
            if (children.Length != 1) break;
            root = children[0];
        }
        return root;
    }

    private static string? ExistingDirectory(string root, params string[] names)
        => names.Select(name => Path.Combine(root, name)).FirstOrDefault(Directory.Exists);

    private string GetImportDirectory(Guid id) => Path.Combine(dataDirectory, "local-builds", id.ToString("N"));

    private void DeleteImport(Guid id)
    {
        try { files.DeleteTree(GetImportDirectory(id)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(L("CouldNotDeleteTemporaryFilesForBuild", id, Describe(exception)).ToString());
        }
    }
}

public sealed class LocalBuildDraft
{
    internal LocalBuildDraft(LocalEngineBuild build, Guid? archiveId)
    {
        Build = build;
        ArchiveId = archiveId;
    }

    public LocalEngineBuild Build { get; }
    internal Guid? ArchiveId { get; }
}
