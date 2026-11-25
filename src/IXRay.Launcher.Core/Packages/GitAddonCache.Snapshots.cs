using System.IO.Compression;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal sealed partial class GitAddonCache
{
    private const string PendingSeedSuffix = ".seed-pending";
    private static readonly LocalizedText UnsupportedGitLfs = L("AddOnGitLfsUnsupported");
    private async Task PrepareSnapshotAsync(string git, string repository, string snapshot, string commit,
        PackageSource source, string packageName, bool firstInstall, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var staging = snapshot + ".preparing";
        var archive = staging + ".zip";
        files.RequireOwned(staging);
        files.DeleteTree(staging);
        try
        {
            string? zipRoot = null;
            var verifiedMirror = false;
            if (firstInstall)
            {
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var match = MatchRepository(source.Url);
                var archiveUrl = $"https://codeload.github.com/{match.Groups[1].Value}/{match.Groups[2].Value}/zip/";
                var structure = FetchAsync(git, repository, source, packageName, null, operation.Token, commit);
                var archiveCache = new AddonCacheService(http, dataDirectory);
                var oldUrl = archiveUrl + string.Join('/', source.Ref!.Split('/').Select(Uri.EscapeDataString));
                var cached = archiveCache.ArchivePath(oldUrl, "");
                var inputArchive = MatchesCachedZip(cached, commit) ? cached : archive;
                var download = inputArchive == cached ? Task.FromResult(false)
                    : archiveCache.DownloadInitialGitZipAsync(source, archiveUrl + commit, commit, packageName,
                        archive, progress, operation.Token);
                if (!(await Task.WhenAny((Task)structure, download)).IsCompletedSuccessfully)
                    await operation.CancelAsync();
                await Task.WhenAll(structure, download);
                if (await structure != commit) throw L("TheGitCommitDoesNotMatchTheZip").AsException(message => new IOException(message));
                verifiedMirror = await download;

                progress?.Report(new(L("ExtractingZipFromGithub") + packageName));
                using (var zip = ZipFile.OpenRead(inputArchive))
                {
                    if (!string.IsNullOrEmpty(zip.Comment) && zip.Comment != commit)
                        throw L("TheGitCommitDoesNotMatchTheZip").AsException(message => new IOException(message));
                }
                Directory.CreateDirectory(staging);
                await AddonCacheService.ExtractZipAsync(inputArchive, staging, token);
                File.Delete(archive);
            }

            var tree = ReadSnapshotTree(await RunGitAsync(git, repository, ["ls-tree", "-rz", "--full-tree", commit], token));
            if (firstInstall)
            {
                var extractedRoot = RequireArchiveRoot(staging);
                if (verifiedMirror && CanUseVerifiedZip(extractedRoot, tree))
                {
                    // The manifest pins a verified archive. Store its files now and seed Git when a new commit needs them.
                    await WriteRevisionAsync(Path.GetDirectoryName(snapshot)!, Path.GetFileName(snapshot) + PendingSeedSuffix,
                        commit, token);
                    token.ThrowIfCancellationRequested();
                    Directory.Move(extractedRoot, snapshot);
                    return;
                }

                progress?.Report(new(L("PreparingGitCacheFromZip") + packageName));
                zipRoot = await SeedFromZipAsync(git, repository, extractedRoot, tree, token);
            }
            await FetchMissingBlobsAsync(git, repository, source, packageName, commit, progress, token);
            var lfs = await RunGitAsync(git, repository,
                ["grep", "-l", "-E", @"filter[[:space:]]*=[[:space:]]*lfs", commit, "--", ".gitattributes", ":(glob)**/.gitattributes"],
                token, allowNoMatch: true);
            if (lfs.Length > 0) throw UnsupportedGitLfs.AsException(message => new IOException(message));

            if (zipRoot is null)
            {
                files.DeleteTree(staging);
                File.Delete(archive);
                progress?.Report(new(L("PreparingGitSnapshot") + packageName));
                await RunGitAsync(git, repository, ["archive", "--format=zip", "-0", "--output=" + archive, commit], token);
                progress?.Report(new(L("ExtractingTheGitSnapshot") + packageName));
                Directory.CreateDirectory(staging);
                await AddonCacheService.ExtractZipAsync(archive, staging, token);
                File.Delete(archive);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(zipRoot ?? staging, snapshot);
        }
        finally
        {
            files.DeleteTree(staging);
            File.Delete(archive);
        }
    }

    private bool MatchesCachedZip(string path, string commit)
    {
        files.RequireOwned(path);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Comment == commit;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string RequireArchiveRoot(string staging)
    {
        if (Directory.EnumerateFileSystemEntries(staging).Take(2).ToArray() is not [var root] || !Directory.Exists(root))
            throw L("InvalidGithubZipLayout").AsException(message => new IOException(message));
        return root;
    }

    internal static bool CanUseVerifiedZip(string root, IReadOnlyDictionary<string, string> tree)
    {
        var paths = SnapshotFiles(root);
        if (paths.Length != tree.Count || paths.Any(path => !tree.ContainsKey(SnapshotRelativePath(root, path))))
            return false;

        foreach (var path in paths.Where(path => Path.GetFileName(path) == ".gitattributes"))
            if (File.ReadLines(path).Any(line => Regex.IsMatch(line, @"filter[ \t]*=[ \t]*lfs")))
                throw UnsupportedGitLfs.AsException(message => new IOException(message));

        return true;
    }

    private static string[] SnapshotFiles(string root)
        => Directory.GetFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        });

    private static string SnapshotRelativePath(string root, string path)
        => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static async Task<string?> SeedFromZipAsync(string git, string repository, string root,
        IReadOnlyDictionary<string, string> tree, CancellationToken token)
    {
        var paths = SnapshotFiles(root);
        var hashes = await WriteSnapshotObjectsAsync(git, repository, paths, token);
        var relativePaths = paths.Select(path => SnapshotRelativePath(root, path)).ToArray();
        return MatchesSnapshotTree(tree, relativePaths, hashes.Split('\n', StringSplitOptions.TrimEntries)) ? root : null;
    }

    private async Task SeedPreviousZipAsync(string git, string repository, string snapshot, string commit,
        string packageName, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var pending = snapshot + PendingSeedSuffix;
        files.RequireOwned(pending);
        if (ReadRevision(pending) != commit) return;

        progress?.Report(new(L("PreparingGitCacheFromZip") + packageName));
        var paths = SnapshotFiles(snapshot);
        await WriteSnapshotObjectsAsync(git, repository, paths, token);
        token.ThrowIfCancellationRequested();
        File.Delete(pending);
    }

    private static Task<string> WriteSnapshotObjectsAsync(string git, string repository, string[] paths, CancellationToken token)
        => RunGitAsync(git, repository, ["hash-object", "-w", "--no-filters", "--stdin-paths"], token,
            input: string.Join('\n', paths.Select(path => path.Replace('\\', '/'))) + "\n");

    private static async Task FetchMissingBlobsAsync(string git, string repository, PackageSource source, string packageName,
        string commit, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var objects = await RunGitAsync(git, repository, ["rev-list", "--objects", "--no-object-names", "--missing=print", commit], token);
        var missing = objects.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith('?')).Select(line => line[1..]).ToArray();
        if (missing.Length == 0) return;
        if (missing.Any(id => !CommitHash.IsMatch(id))) throw L("GitReturnedAnInvalidObjectId").AsException(message => new IOException(message));

        progress?.Report(new(L("DownloadingMissingGitObjects") + packageName));
        await RunGitTransferAsync(git, repository, ["-c", "fetch.negotiationAlgorithm=noop", .. GitRemoteOptions(source),
            "fetch", "--progress", "--no-tags", "--no-recurse-submodules", "--no-auto-maintenance", "--no-write-fetch-head",
            "--filter=blob:none", "--stdin", "--", GitRemote], packageName, progress, token, string.Join('\n', missing) + "\n");
    }

    internal static IReadOnlyDictionary<string, string> ReadSnapshotTree(string output)
    {
        var tree = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('\t');
            if (separator < 0) throw L("InvalidGitTreeStructure").AsException(message => new IOException(message));
            var fields = entry[..separator].Split(' ');
            if (fields is ["160000", ..]) throw L("AddOnGitSubmodulesUnsupported").AsException(message => new IOException(message));
            if (fields is not ["100644" or "100755", "blob", var hash] || !CommitHash.IsMatch(hash))
                throw L("UnsupportedGitTreeEntry").AsException(message => new IOException(message));
            var path = entry[(separator + 1)..];
            foreach (var segment in path.Split('/')) AddonNames.RequireSegment(segment);
            if (!tree.TryAdd(path, hash)) throw L("InvalidGitTreeStructure").AsException(message => new IOException(message));
        }
        return tree;
    }

    internal static bool MatchesSnapshotTree(IReadOnlyDictionary<string, string> tree, IReadOnlyList<string> paths, IReadOnlyList<string> hashes)
    {
        if (tree.Count != paths.Count || paths.Count != hashes.Count) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < paths.Count; i++)
        {
            if (!seen.Add(paths[i]) || !tree.TryGetValue(paths[i], out var hash) || hash != hashes[i]) return false;
        }
        return true;
    }
}
