using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Launching;

public sealed class LocalBuildImportService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);

    public async Task<LocalBuildDraft> ImportAsync(string source, string gameId,
        IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default)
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
                throw new InvalidDataException("Выберите ZIP, 7z или папку сборки");

            root = GetImportDirectory(id);
            files.RequireOwned(root);
            Directory.CreateDirectory(root);
        }

        try
        {
            if (!isFolder)
            {
                progress?.Report(new($"Распаковка сборки · {name}"));
                if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                    await AddonCacheService.ExtractSevenZipAsync(source, root, name, progress, cancellationToken);
                else
                    await AddonCacheService.ExtractZipAsync(source, root, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            root = FindBuildRoot(root, gameId);
            var version = Regex.Match(name, @"\d+\.\d+(?:\.\d+){0,2}").Value;
            var build = new LocalEngineBuild
            {
                Id = id.ToString("N"),
                Name = name,
                Version = version.Length == 0 ? "" : "d" + version,
                GameId = gameId,
                BinariesPath = FindBinaries(root, gameId) ?? "",
                GamedataPath = ExistingDirectory(root, "gamedata_" + gameId, "gamedata") ?? "",
                FsConfigPath = FindConfig(root) ?? ""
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

    public static string ExecutableName(string gameId) => gameId == "soc" ? "XR_3DA.exe" : "xrEngine.exe";

    internal static string? FindBinaries(string root, string gameId)
    {
        var executable = ExecutableName(gameId);
        return new[] { Path.Combine(root, "bin"), Path.Combine(root, "bins"), root }
            .FirstOrDefault(path => File.Exists(Path.Combine(path, executable)));
    }

    internal static string? FindConfig(string root)
        => new[] { "fsgame.ltx", "fs.ltx" }.Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);

    private static string FindBuildRoot(string root, string gameId)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        while (FindBinaries(root, gameId) is null && FindConfig(root) is null
               && ExistingDirectory(root, "gamedata_" + gameId, "gamedata") is null)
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
            System.Diagnostics.Trace.TraceWarning($"Не удалось удалить временные файлы сборки {id}: {exception.Message}");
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
