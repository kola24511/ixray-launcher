using System.Text.Json;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Launching;

public enum StorageArea { Engines, Addons, GitCache, Archives, Runtime, Shaders, Saves, Logs, Other }

public sealed record StorageUsageEntry(StorageArea Area, string RelativePath, long Bytes, string? Name);
public sealed record StorageUsageReport(IReadOnlyList<StorageUsageEntry> Entries, bool IsPartial)
{
    public long TotalBytes => Entries.Sum(entry => entry.Bytes);
}

public sealed class StorageUsageService(string dataDirectory)
{
    public StorageUsageReport Measure(CancellationToken cancellationToken = default)
        => new Scan(Path.GetFullPath(dataDirectory), cancellationToken).Read();

    private sealed class Scan(string root, CancellationToken token)
    {
        private static readonly EnumerationOptions Options = new()
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };

        private readonly List<StorageUsageEntry> entries = [];
        private bool isPartial;

        public StorageUsageReport Read()
        {
            Visit(new DirectoryInfo(root), ReadRootEntry, isRoot: true);
            return new(entries.ToArray(), isPartial);
        }

        private void ReadRootEntry(FileSystemInfo entry)
        {
            if (entry is not DirectoryInfo directory)
            {
                Add(StorageArea.Other, entry);
                return;
            }

            switch (directory.Name.ToLowerInvariant())
            {
                case "engines":
                case "actions-engines":
                case "local-builds":
                    Visit(directory, item => Add(StorageArea.Engines, item));
                    break;
                case "addon-cache":
                    Visit(directory, item => Add(StorageArea.Addons, item, ReadAddonName(item, isCache: true)));
                    break;
                case "addon-git":
                    Add(StorageArea.GitCache, directory);
                    break;
                case "addon-downloads":
                case "downloads":
                    Add(StorageArea.Archives, directory);
                    break;
                case "profiles":
                    Visit(directory, item =>
                    {
                        if (item is DirectoryInfo profile) Visit(profile, ReadProfileEntry);
                        else Add(StorageArea.Other, item);
                    });
                    break;
                default:
                    Add(StorageArea.Other, directory);
                    break;
            }
        }

        private void ReadProfileEntry(FileSystemInfo entry)
        {
            if (entry is DirectoryInfo directory)
            {
                switch (directory.Name.ToLowerInvariant())
                {
                    case "game":
                    case "game.preparing":
                        Add(StorageArea.Runtime, directory);
                        return;
                    case "addons":
                    case "inactive-addons":
                    case "removed-addons":
                        Visit(directory, item => Add(StorageArea.Addons, item, ReadAddonName(item, isCache: false)));
                        return;
                    case "shader-caches":
                        Visit(directory, item => Add(StorageArea.Shaders, item));
                        return;
                    case "userdata":
                        Visit(directory, ReadUserdataEntry);
                        return;
                }
            }

            Add(entry.Name.Equals("launch.log", StringComparison.OrdinalIgnoreCase) ? StorageArea.Logs : StorageArea.Other, entry);
        }

        private void ReadUserdataEntry(FileSystemInfo entry)
        {
            var area = entry is DirectoryInfo
                ? entry.Name.ToLowerInvariant() switch
                {
                    "savedgames" => StorageArea.Saves,
                    "logs" => StorageArea.Logs,
                    "shaders_cache" => StorageArea.Shaders,
                    _ => StorageArea.Other
                }
                : ProfileLogs.IsTextLog(entry.Name) || Path.GetExtension(entry.Name).ToLowerInvariant() is ".dmp" or ".mdmp"
                    ? StorageArea.Logs : StorageArea.Other;
            Add(area, entry);
        }

        private void Add(StorageArea area, FileSystemInfo entry, string? name = null)
        {
            long bytes = 0;
            var pending = new Stack<DirectoryInfo>();
            MeasureEntry(entry);
            while (pending.TryPop(out var directory)) Visit(directory, MeasureEntry);

            if (bytes > 0) entries.Add(new(area, Path.GetRelativePath(root, entry.FullName), bytes, name));

            void MeasureEntry(FileSystemInfo item)
            {
                if (item is DirectoryInfo child) pending.Push(child);
                else if (item is FileInfo file)
                {
                    try { bytes += file.Length; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { isPartial = true; }
                }
            }
        }

        private void Visit(DirectoryInfo directory, Action<FileSystemInfo> visitEntry, bool isRoot = false)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (File.GetAttributes(directory.FullName).HasFlag(FileAttributes.ReparsePoint))
                {
                    if (isRoot) isPartial = true;
                    return;
                }

                foreach (var entry in directory.EnumerateFileSystemInfos("*", Options))
                {
                    token.ThrowIfCancellationRequested();
                    visitEntry(entry);
                }
            }
            catch (Exception error) when (isRoot && error is DirectoryNotFoundException or FileNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { isPartial = true; }
        }

        private static string? ReadAddonName(FileSystemInfo entry, bool isCache)
        {
            if (entry is not DirectoryInfo directory) return null;
            var receipt = new FileInfo(Path.Combine(directory.FullName, isCache ? "receipt.json" : AddonService.ReceiptName));
            try
            {
                // Small JSON receipts provide names for the hashed storage directories.
                if (!receipt.Exists || receipt.Attributes.HasFlag(FileAttributes.ReparsePoint) || receipt.Length > 128 * 1024)
                    return null;
                var json = File.ReadAllText(receipt.FullName);
                if (isCache) return JsonSerializer.Deserialize<string>(json);
                return JsonSerializer.Deserialize<InstalledAddon>(json)?.FolderName;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }
}
