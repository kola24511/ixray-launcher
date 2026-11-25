using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

public sealed record GitUpdateCheckResult(int Checked, IReadOnlyList<LocalizedText> Errors);
public sealed record GitRemoteBranches(string? DefaultBranch, IReadOnlyList<string> Branches);

internal sealed partial class GitAddonCache(HttpClient http, string dataDirectory)
{
    private const string HeadsPrefix = "refs/heads/";
    private const string GitRemote = "ixray";
    private const string MinGitVersion = "2.56.1";
    private const string MinGitSha256 = "4a92850b6e917da4fd010669b614b55dccf5b0ec333a534cc4be4700dfefdafd";
    private static readonly Regex RepositoryUrl = new(@"\Ahttps://github\.com/([A-Za-z0-9-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RefName = new(@"\Arefs/(?:heads|tags)/[^\x00-\x20\x7f~^:?*\[\\]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex CommitHash = new(@"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant);
    private readonly ManagedFiles files = new(dataDirectory);

    public bool IsPrepared(PackagePlatform platform)
    {
        var (reference, shared) = CacheDirectories(platform);
        return ReadCurrent(reference, shared) is not null;
    }

    public string? GetKnownCommit(PackagePlatform platform)
    {
        var (reference, shared) = CacheDirectories(platform);
        return ReadRevision(Path.Combine(reference, "observed")) ?? ReadCurrent(reference, shared);
    }

    public async Task<GitUpdateCheckResult> CheckUpdatesAsync(IEnumerable<PackageInfo> packages,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<LocalizedText>();
        var checkedCount = 0;
        foreach (var package in packages)
        foreach (var platform in package.Versions.SelectMany(version => version.Platforms)
                     .Where(platform => platform.Sources.Any(source => source.IsGit)))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var (reference, shared) = CacheDirectories(platform);
                if (!seen.Add(reference)) continue;
                progress?.Report(new(L("CheckingGitSource") + package.Name));
                await CheckSourceAsync(reference, shared, platform.Sources[0], package.Name, progress, token);
                checkedCount++;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
                || exception is OperationCanceledException && !token.IsCancellationRequested)
            {
                errors.Add(Compose($"{package.Name} · {Describe(exception)}"));
            }
        }
        return new(checkedCount, errors);
    }

    private async Task CheckSourceAsync(string reference, string shared, PackageSource source, string packageName,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(reference);
        await using var lease = await AddonCacheService.AcquireLockAsync(Path.Combine(reference, "fetch.lock"), token);
        if (ReadCurrent(reference, shared) is not null && !IsBranch(source)) return;

        var git = await PrepareMinGitAsync(progress, token);
        var repository = Path.Combine(shared, "repository.git");
        files.RequireOwned(Path.Combine(repository, ".check"));
        string commit;
        if (IsBranch(source) && File.Exists(Path.Combine(repository, "HEAD")))
        {
            await using var repositoryLease = await AddonCacheService.AcquireLockAsync(Path.Combine(shared, "fetch.lock"), token);
            commit = await FetchAsync(git, repository, source, packageName, progress, token);
        }
        else
            commit = await ReadRemoteCommitAsync(git, reference, source, token);
        await WriteRevisionAsync(reference, "observed", commit, token);
    }

    public async Task<(PackageSource Source, string Name)> ResolveLocalSourceAsync(string url, string? gitRef,
        IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var source = new PackageSource { Type = "git", Url = url.Trim().TrimEnd('/') };
        var repository = MatchRepository(source.Url);
        var name = AddonNames.RequireSegment(repository.Groups[2].Value);
        source.Url = CanonicalUrl(source);
        if (string.IsNullOrWhiteSpace(gitRef))
        {
            var git = await PrepareMinGitAsync(progress, token);
            progress?.Report(new(L("ResolvingTheDefaultGitBranch")));
            var output = await RunGitAsync(git, Path.GetDirectoryName(git)!,
                ["ls-remote", "--symref", "--exit-code", "--", source.Url, "HEAD"], token);
            source.Ref = ReadDefaultRef(output);
        }
        else
        {
            var reference = gitRef.Trim();
            source.Ref = reference.StartsWith("refs/", StringComparison.Ordinal) ? reference : "refs/heads/" + reference;
        }
        ValidateRef(source);
        return (source, name);
    }

    public async Task<GitRemoteBranches> GetRemoteBranchesAsync(string url, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = new PackageSource { Url = url.Trim().TrimEnd('/') };
        MatchRepository(source.Url);
        var git = await PrepareMinGitAsync(progress: null, token);
        var output = await RunGitAsync(git, Path.GetDirectoryName(git)!,
            ["ls-remote", "--symref", "--exit-code", "--", CanonicalUrl(source), "HEAD", HeadsPrefix + "*"], token);

        var defaultRef = ReadDefaultRef(output);
        var defaultBranch = defaultRef?[HeadsPrefix.Length..];
        var branches = output.Split('\n').Select(line => line.TrimEnd('\r').Split('\t', 2))
            .Where(fields => fields.Length == 2 && CommitHash.IsMatch(fields[0])
                && fields[1].StartsWith(HeadsPrefix, StringComparison.Ordinal) && IsSupportedRef(fields[1]))
            .Select(fields => fields[1][HeadsPrefix.Length..])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(branch => branch != defaultBranch).ThenBy(branch => branch, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(defaultBranch is not null && branches.Contains(defaultBranch, StringComparer.Ordinal) ? defaultBranch : null, branches);
    }

    private static string? ReadDefaultRef(string output)
        => output.Split('\n').Select(line => line.TrimEnd('\r'))
            .FirstOrDefault(line => line.StartsWith("ref: " + HeadsPrefix, StringComparison.Ordinal)
                && line.EndsWith("\tHEAD", StringComparison.Ordinal))?[5..^5];

    private static Match MatchRepository(string url)
    {
        var match = RepositoryUrl.Match(url);
        if (!match.Success || match.Groups[2].Value is "." or "..")
            throw L("GitSourceRequiresPublicGitHubUrl").AsException(message => new InvalidDataException(message));
        return match;
    }

    private static bool IsBranch(PackageSource source) => source.Ref!.StartsWith("refs/heads/", StringComparison.Ordinal);

    private static string CanonicalUrl(PackageSource source) => RepositoryUrl.Replace(source.Url, "https://github.com/$1/$2.git");

    private static string[] GitRemoteOptions(PackageSource source)
        => ["-c", $"remote.{GitRemote}.url={CanonicalUrl(source)}", "-c", $"remote.{GitRemote}.promisor=true"];

    private async Task<string> FetchAsync(string git, string repository, PackageSource source, string packageName,
        IProgress<LaunchProgress>? progress, CancellationToken token, string? revision = null)
    {
        token.ThrowIfCancellationRequested();
        RemoveStaleShallowLock(repository);
        var trackingRef = "refs/ixray/sources/" + AddonNames.Hash(source.Ref!);
        await RunGitTransferAsync(git, repository, [.. GitRemoteOptions(source), "fetch", "--progress", "--no-tags",
            "--no-recurse-submodules", "--no-auto-maintenance", "--filter=blob:none", "--depth=1", "--force",
            "--", GitRemote, (revision ?? source.Ref) + ":" + trackingRef], packageName, progress, token);
        var commit = await RunGitAsync(git, repository, ["rev-parse", "--verify", trackingRef + "^{commit}"], token);
        if (!CommitHash.IsMatch(commit)) throw L("InvalidGitCommit").AsException(message => new IOException(message));
        return commit;
    }

    private static Task<string> RunGitTransferAsync(string git, string repository, IReadOnlyList<string> arguments,
        string packageName, IProgress<LaunchProgress>? progress, CancellationToken token, string? input = null)
    {
        var transferProgress = new GitTransferProgress(packageName);
        return RunGitAsync(git, repository, arguments, token, input: input, handleProgress: line =>
        {
            if (transferProgress.Parse(line) is not { } update) return false;
            progress?.Report(update);
            return true;
        });
    }

    internal void RemoveStaleShallowLock(string repository)
    {
        // Both fetch callers hold the cache's fetch.lock. Exclusive access also protects a Git process left running after a launcher crash.
        var path = Path.Combine(repository, "shallow.lock");
        files.RequireOwned(path);
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw L("TheGitLockFileMustNotBeALink").AsException(message => new IOException(message));

            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose);
        }
        catch (FileNotFoundException) { }
        catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
        {
            throw L("AddOnGitRepositoryBusy").AsException(message => new IOException(message, exception));
        }
    }

    private static async Task<string> ReadRemoteCommitAsync(string git, string root, PackageSource source, CancellationToken token)
    {
        var gitRef = source.Ref!;
        var peeled = gitRef + "^{}";
        var output = await RunGitAsync(git, root, ["ls-remote", "--exit-code", "--", CanonicalUrl(source), gitRef, peeled], token);
        string? commit = null;
        foreach (var line in output.Split('\n'))
        {
            var fields = line.TrimEnd('\r').Split('\t', 2);
            if (fields.Length != 2 || !CommitHash.IsMatch(fields[0])) continue;
            if (fields[1] == peeled) return fields[0];
            if (fields[1] == gitRef) commit = fields[0];
        }
        return commit ?? throw L("InvalidGitCommit").AsException(message => new IOException(message));
    }

    public async Task<AddonPayload> PrepareAsync(PackageInfo package, PackagePlatform platform, IProgress<LaunchProgress>? progress,
        CancellationToken token, bool cachedOnly, bool refresh)
    {
        var (reference, shared) = CacheDirectories(platform);
        var source = platform.Sources[0];
        Directory.CreateDirectory(reference);
        await using var lease = await AddonCacheService.AcquireLockAsync(Path.Combine(reference, "fetch.lock"), token);
        var current = ReadCurrent(reference, shared);
        if (current is not null && (cachedOnly || !refresh || !IsBranch(source)))
            return ReadPayload(FindSnapshot(reference, shared, current)!, current, package);
        if (cachedOnly) throw L("GitAddOnNotCached").AsException(message => new IOException(message));

        var git = await PrepareMinGitAsync(progress, token);
        Directory.CreateDirectory(shared);
        await using var repositoryLease = await AddonCacheService.AcquireLockAsync(Path.Combine(shared, "fetch.lock"), token);
        var repository = Path.Combine(shared, "repository.git");
        files.RequireOwned(Path.Combine(repository, ".check"));
        var migratedRepository = false;
        if (!Directory.Exists(repository))
        {
            var legacy = Path.Combine(reference, "repository.git");
            files.RequireOwned(Path.Combine(legacy, ".check"));
            if (File.Exists(Path.Combine(legacy, "HEAD")))
            {
                RemoveStaleShallowLock(legacy);
                Directory.Move(legacy, repository);
                migratedRepository = true;
            }
        }
        var seedReceipt = Path.Combine(shared, "seeded");
        if (!File.Exists(Path.Combine(repository, "HEAD")))
        {
            File.Delete(seedReceipt);
            await RunGitAsync(git, shared, ["init", "--bare", "--template=", repository], token);
        }

        var seeded = ReadRevision(seedReceipt);
        var firstInstall = seeded is null && (current is null || !migratedRepository);
        progress?.Report(new((firstInstall ? L("CheckingGitSourceLabel") : L("FetchingGitUpdates")) + " · " + package.Name));
        var commit = firstInstall
            ? await ReadRemoteCommitAsync(git, reference, source, token)
            : await FetchAsync(git, repository, source, package.Name, progress, token);

        var snapshot = FindSnapshot(reference, shared, commit);
        if (snapshot is null)
        {
            snapshot = Path.Combine(shared, "snapshots", commit);
            files.RequireOwned(Path.Combine(snapshot, ".check"));
            Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
            if (!firstInstall && current is not null && FindSnapshot(reference, shared, current) is { } previous)
                await SeedPreviousZipAsync(git, repository, previous, current, package.Name, progress, token);
            await PrepareSnapshotAsync(git, repository, snapshot, commit, source, package.Name, firstInstall, progress, token);
            if (seeded is null) await WriteRevisionAsync(shared, "seeded", commit, token);
        }
        else if (migratedRepository && seeded is null)
            await WriteRevisionAsync(shared, "seeded", commit, token);

        await WriteRevisionAsync(reference, "observed", commit, token);
        var result = ReadPayload(snapshot, commit, package);
        await WriteRevisionAsync(reference, "current", commit, token);
        return result;
    }

    private async Task WriteRevisionAsync(string root, string name, string commit, CancellationToken token)
    {
        var receipt = Path.Combine(root, name);
        var temporaryReceipt = receipt + ".tmp";
        files.RequireOwned(temporaryReceipt);
        File.Delete(temporaryReceipt);
        try
        {
            await File.WriteAllTextAsync(temporaryReceipt, commit, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporaryReceipt, receipt, overwrite: true);
        }
        finally { File.Delete(temporaryReceipt); }
    }

    private (string Reference, string Shared) CacheDirectories(PackagePlatform platform)
    {
        if (platform.Sources is not [{ IsGit: true } source] || source.Mirrors.Count > 0 || !string.IsNullOrWhiteSpace(source.Sha256))
            throw L("GitSourceCannotUseArchiveOptions").AsException(message => new InvalidDataException(message));
        var match = MatchRepository(source.Url ?? "");
        ValidateRef(source);
        var identity = match.Groups[1].Value.ToLowerInvariant() + "/" + match.Groups[2].Value.ToLowerInvariant();
        var root = Path.Combine(dataDirectory, "addon-git");
        var reference = Path.Combine(root, AddonNames.Hash(identity + "|" + source.Ref));
        var shared = Path.Combine(root, "repositories", AddonNames.Hash(identity));
        files.RequireOwned(Path.Combine(reference, ".check"));
        files.RequireOwned(Path.Combine(shared, ".check"));
        return (reference, shared);
    }

    private static void ValidateRef(PackageSource source)
    {
        if (source.Ref is not { } gitRef || !IsSupportedRef(gitRef))
            throw L("GitSourceRequiresBranchOrTag").AsException(message => new InvalidDataException(message));
    }

    internal static bool IsSupportedRef(string gitRef)
        => RefName.IsMatch(gitRef) && !gitRef.Contains("..", StringComparison.Ordinal)
            && !gitRef.Contains("@{", StringComparison.Ordinal) && !gitRef.EndsWith('.')
            && !gitRef.Split('/').Any(part => part.Length == 0 || part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal));

    private string? ReadCurrent(string reference, string shared)
    {
        var current = ReadRevision(Path.Combine(reference, "current"));
        if (current is not null && FindSnapshot(reference, shared, current) is not null) return current;

        var observed = ReadRevision(Path.Combine(reference, "observed"));
        return observed is not null && FindSnapshot(reference, shared, observed) is not null ? observed : null;
    }

    private string? FindSnapshot(string reference, string shared, string revision)
    {
        var snapshot = Path.Combine(shared, "snapshots", revision);
        files.RequireOwned(Path.Combine(snapshot, ".check"));
        if (Directory.Exists(snapshot)) return snapshot;
        var legacy = Path.Combine(reference, revision);
        files.RequireOwned(Path.Combine(legacy, ".check"));
        return Directory.Exists(legacy) ? legacy : null;
    }

    private static string? ReadRevision(string path)
    {
        if (!File.Exists(path)) return null;
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw L("TheCacheEntryMustBeARegularFile").AsException(message => new IOException(message));
        var revision = File.ReadAllText(path);
        return CommitHash.IsMatch(revision) ? revision : null;
    }

    private static AddonPayload ReadPayload(string snapshot, string revision, PackageInfo package)
    {
        var (directory, name) = AddonCacheService.DetectPayload(snapshot, package);
        if (File.Exists(Path.Combine(directory, AddonService.ReceiptName)))
            throw L("GitTreeHasReservedLauncherEntry").AsException(message => new IOException(message));
        return new(directory, name, revision);
    }

    private async Task<string> PrepareMinGitAsync(IProgress<LaunchProgress>? progress, CancellationToken token)
    {
        var root = Path.Combine(dataDirectory, "tools", "mingit-" + MinGitVersion + "-win-x64");
        var executable = Path.Combine(root, "cmd", "git.exe");
        files.RequireOwned(executable);
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        await using var lease = await AddonCacheService.AcquireLockAsync(root + ".lock", token);
        if (File.Exists(executable) && !File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint)) return executable;

        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw L("GitSourcesAreSupportedOnWindowsX64").AsException(message => new IOException(message));
        var archive = root + ".zip";
        var staging = root + ".preparing";
        files.DeleteTree(staging);
        File.Delete(archive);
        try
        {
            progress?.Report(new(L("DownloadingMinGit")));
            var url = $"https://github.com/git-for-windows/git/releases/download/v{MinGitVersion}.windows.1/MinGit-{MinGitVersion}-64-bit.zip";
            await using (var download = await http.GetStreamAsync(url, token))
            await using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await download.CopyToAsync(output, token);
                output.Position = 0;
                var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(output, token));
                if (checksum != MinGitSha256) throw L("MinGitChecksumMismatch").AsException(message => new IOException(message));
            }
            Directory.CreateDirectory(staging);
            await AddonCacheService.ExtractZipAsync(archive, staging, token);
            if (!File.Exists(Path.Combine(staging, "cmd", "git.exe"))) throw L("MinGitMissingExecutable").AsException(message => new IOException(message));
            token.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, root);
            return executable;
        }
        finally
        {
            files.DeleteTree(staging);
            File.Delete(archive);
        }
    }

    private static async Task<string> RunGitAsync(string executable, string directory, IReadOnlyList<string> arguments,
        CancellationToken token, bool allowNoMatch = false, Func<string, bool>? handleProgress = null, string? input = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardInput = input is not null,
        };
        if (input is not null) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["LC_ALL"] = "C";
        if (handleProgress is not null) start.Environment["GIT_PROGRESS_DELAY"] = "0";
        foreach (var argument in new[] { "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "core.longpaths=true" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception exception) { throw L("CouldNotStartMinGit").AsException(message => new IOException(message, exception)); }
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = handleProgress is null ? process.StandardError.ReadToEndAsync()
            : ReadGitDiagnosticsAsync(process.StandardError, handleProgress);
        var writeInput = input is null ? Task.CompletedTask : WriteGitInputAsync(process.StandardInput, input, token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            try { await writeInput; } catch (IOException) { } catch (OperationCanceledException) { }
            throw;
        }

        try { await writeInput; } catch (IOException) when (process.ExitCode != 0) { }
        var result = (await output).Trim();
        var error = (await errors).Trim();
        if (process.ExitCode != 0 && !(allowNoMatch && process.ExitCode == 1))
            throw L("GitError", process.ExitCode, error).AsException(message => new IOException(message));
        return result;
    }

    private static async Task WriteGitInputAsync(StreamWriter stdin, string input, CancellationToken token)
    {
        using (stdin) await stdin.WriteAsync(input.AsMemory(), token);
    }

    private static async Task<string> ReadGitDiagnosticsAsync(StreamReader stderr, Func<string, bool> handleProgress)
    {
        var diagnostics = new StringBuilder();
        while (await stderr.ReadLineAsync() is { } line)
        {
            if (!handleProgress(line) && !string.IsNullOrWhiteSpace(line)) diagnostics.AppendLine(line);
        }
        return diagnostics.ToString();
    }
}
