using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

internal sealed class ManagedFiles
{
    private readonly string root;
    public ManagedFiles(string directory) => root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    public void RequireOwned(string path)
    {
        var full = Path.GetFullPath(path);
        if (!IsWithin(full, root) || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            throw L("PathOutsideLauncherData").AsException(message => new IOException(message));
        for (var parent = Directory.GetParent(full); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw L("TheWorkingPathPassesThroughALink", parent.FullName).AsException(message => new IOException(message));
            if (string.Equals(parent.FullName, root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }

    public void DeleteTree(string path)
    {
        RequireOwned(path);
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Delete(path);
            return;
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory)) DeleteTree(entry);
            else
            {
                if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);
                File.Delete(entry);
            }
        }
        Directory.Delete(path);
    }

    public async Task CopyTreeAsync(string source, string destination, CancellationToken cancellationToken)
    {
        foreach (var copy in EnumerateCopyFiles(source, destination, cancellationToken))
            await CopyFileAsync(copy.Source, copy.Target, cancellationToken);
    }

    public async Task CopyPreparedTreeAsync(string source, string destination, Action<int>? reportProgress,
        CancellationToken cancellationToken)
    {
        RequireOwned(Path.Combine(source, ".check"));
        var copies = EnumerateCopyFiles(source, destination, cancellationToken)
            .Select(copy => (copy.Source, copy.Target, Length: new FileInfo(copy.Source).Length)).ToArray();
        var totalBytes = copies.Sum(copy => copy.Length);
        var progressLock = new object();
        long copiedBytes = 0;
        var lastPercent = 0;
        reportProgress?.Invoke(0);

        await Parallel.ForEachAsync(copies, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4)
        }, async (copy, token) =>
        {
            RequireOwned(copy.Source);
            if (File.GetAttributes(copy.Source).HasFlag(FileAttributes.ReparsePoint))
                throw L("SourceFolderContainsLink", copy.Source).AsException(message => new IOException(message));
            await CopyFileAsync(copy.Source, copy.Target, token, preparedPayload: true);
            if (reportProgress is null || totalBytes == 0) return;

            lock (progressLock)
            {
                copiedBytes += copy.Length;
                var percent = Math.Min(99, (int)(100d * copiedBytes / totalBytes));
                if (percent > lastPercent)
                {
                    lastPercent = percent;
                    reportProgress(percent);
                }
            }
        });

        cancellationToken.ThrowIfCancellationRequested();
        reportProgress?.Invoke(100);
    }

    private IEnumerable<(string Source, string Target)> EnumerateCopyFiles(string source, string destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireOwned(destination);
        if (IsWithin(destination, source)) throw L("SourceContainsDestination").AsException(message => new IOException(message));
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw L("SourceFolderContainsLink", entry).AsException(message => new IOException(message));
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                foreach (var file in EnumerateCopyFiles(entry, target, cancellationToken))
                    yield return file;
            }
            else yield return (entry, target);
        }
    }

    public Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
        => CopyFileAsync(source, destination, cancellationToken, preparedPayload: false);

    private async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken, bool preparedPayload)
    {
        RequireOwned(destination);
        var streamBufferSize = preparedPayload ? 1 : 81920;
        var inputOptions = preparedPayload ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.Asynchronous;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, streamBufferSize, inputOptions);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, streamBufferSize, FileOptions.Asynchronous);
        if (preparedPayload) await input.CopyToAsync(output, 512 * 1024, cancellationToken);
        else await input.CopyToAsync(output, cancellationToken);
    }

    public void PublishDirectory(string staging, string destination)
    {
        RequireOwned(staging);
        RequireOwned(destination);
        var previous = destination + ".previous";
        if (Directory.Exists(previous) && !Directory.Exists(destination)) Directory.Move(previous, destination);
        DeleteTree(previous);
        if (Directory.Exists(destination)) Directory.Move(destination, previous);
        try { Directory.Move(staging, destination); }
        catch
        {
            if (Directory.Exists(previous) && !Directory.Exists(destination)) Directory.Move(previous, destination);
            throw;
        }
        // A cleanup failure keeps the valid newly prepared directory and its previous copy.
        try { DeleteTree(previous); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static bool IsWithin(string path, string parent)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return string.Equals(full, boundary, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
