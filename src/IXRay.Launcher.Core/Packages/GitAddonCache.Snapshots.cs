using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal sealed partial class GitAddonCache
{
    private static readonly LocalizedText UnsupportedGitLfs = L("AddOnGitLfsUnsupported");
    private async Task PrepareSnapshotAsync(string git, string repository, string snapshot, string commit,
        PackageSource source, string packageName, IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var staging = snapshot + ".preparing";
        var archive = staging + ".zip";
        files.RequireOwned(staging);
        files.DeleteTree(staging);
        try
        {
            await FetchMissingBlobsAsync(git, repository, source, packageName, commit, progress, token);
            var lfs = await RunGitAsync(git, repository,
                ["grep", "-l", "-E", @"filter[[:space:]]*=[[:space:]]*lfs", commit, "--", ".gitattributes", ":(glob)**/.gitattributes"],
                token, allowNoMatch: true);
            if (lfs.Length > 0) throw UnsupportedGitLfs.AsException(message => new IOException(message));

            progress?.Report(new(L("PreparingGitSnapshot") + packageName));
            await RunGitAsync(git, repository, ["archive", "--format=zip", "-0", "--output=" + archive, commit], token);
            progress?.Report(new(L("ExtractingTheGitSnapshot") + packageName));
            Directory.CreateDirectory(staging);
            await AddonCacheService.ExtractZipAsync(archive, staging, token);
            File.Delete(archive);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, snapshot);
        }
        finally
        {
            files.DeleteTree(staging);
            File.Delete(archive);
        }
    }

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
