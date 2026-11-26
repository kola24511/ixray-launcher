using System.Text.Json;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public enum SaveAddonChangeKind { Missing, Disabled, Changed, Extra }

public sealed record SaveAddonState(string PackageId, string Name, string Version, string? GitCommit);
public sealed record SaveAddonChange(SaveAddonChangeKind Kind, SaveAddonState? Expected, SaveAddonState? Current);
public sealed record SaveAddonMismatch(string SaveName, IReadOnlyList<SaveAddonChange> Changes);

public sealed partial class ProfileSaves
{
    private const string AddonHistoryFile = ".save-addons.json";
    private static readonly JsonSerializerOptions AddonHistoryJson = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record SaveStamp(long Size, long ModifiedUtcTicks, long CreatedUtcTicks)
    {
        public static SaveStamp Read(FileInfo file) => new(file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks);
    }

    private sealed record SavedAddonRecord(SaveStamp Stamp, IReadOnlyList<SaveAddonState> Addons);

    internal Action CaptureAddonHistory(GameProfile profile, IReadOnlyList<InstalledAddon> activeAddons, IReadOnlyList<PackageInfo>? catalog)
    {
        var directory = GetDirectory(profile);
        var path = Path.Combine(directory, AddonHistoryFile);
        files.RequireOwned(path);
        var before = ReadSaveStamps(directory);
        var addons = activeAddons.Select(addon => DescribeAddon(addon, catalog)).ToArray();

        return () =>
        {
            files.RequireOwned(path);
            var after = ReadSaveStamps(directory);
            var history = ReadAddonHistory(path);
            var changed = false;
            foreach (var name in history.Keys.Where(name => !after.ContainsKey(name)).ToArray())
                changed |= history.Remove(name);

            foreach (var (name, stamp) in after)
            {
                if (before.TryGetValue(name, out var original) && original == stamp) continue;
                history[name] = new(stamp, addons);
                changed = true;
            }

            if (changed) SaveAddonHistory(path, history);
        };
    }

    internal SaveAddonMismatch? CompareAddons(GameProfile profile, ProfileSaveFile save,
        IReadOnlyList<InstalledAddon> installedAddons, IReadOnlyList<PackageInfo>? catalog)
    {
        var file = GetProfileSaveFile(profile, save);
        var history = ReadAddonHistory(Path.Combine(file.DirectoryName!, AddonHistoryFile));
        if (!history.TryGetValue(file.Name, out var recorded) || recorded.Stamp != SaveStamp.Read(file)) return null;

        var installed = installedAddons.ToDictionary(addon => addon.PackageId, StringComparer.OrdinalIgnoreCase);
        var expectedIds = recorded.Addons.Select(addon => addon.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = new List<SaveAddonChange>();
        foreach (var expected in recorded.Addons)
        {
            if (!installed.TryGetValue(expected.PackageId, out var addon))
            {
                changes.Add(new(SaveAddonChangeKind.Missing, expected, null));
                continue;
            }

            var current = DescribeAddon(addon, catalog);
            if (!addon.IsEnabled)
                changes.Add(new(SaveAddonChangeKind.Disabled, expected, current));
            else if (expected.Version != current.Version || !string.Equals(expected.GitCommit, current.GitCommit, StringComparison.OrdinalIgnoreCase))
                changes.Add(new(SaveAddonChangeKind.Changed, expected, current));
        }

        foreach (var addon in installedAddons.Where(addon => addon.IsEnabled && !expectedIds.Contains(addon.PackageId)))
            changes.Add(new(SaveAddonChangeKind.Extra, null, DescribeAddon(addon, catalog)));

        return changes.Count == 0 ? null : new(save.Name, changes);
    }

    private static SaveAddonState DescribeAddon(InstalledAddon addon, IReadOnlyList<PackageInfo>? catalog)
    {
        var package = catalog?.FirstOrDefault(item => item.Id.Equals(addon.PackageId, StringComparison.OrdinalIgnoreCase));
        return new(addon.PackageId, package is { Name.Length: > 0 } ? package.Name : addon.FolderName, addon.Version, addon.GitCommit);
    }

    private static Dictionary<string, SaveStamp> ReadSaveStamps(string directory)
    {
        var stamps = new Dictionary<string, SaveStamp>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
                if (IsSaveFile(file)) stamps[file.Name] = SaveStamp.Read(file);
        }
        catch (DirectoryNotFoundException) { }
        return stamps;
    }

    private static Dictionary<string, SavedAddonRecord> ReadAddonHistory(string path)
    {
        var history = new Dictionary<string, SavedAddonRecord>(StringComparer.OrdinalIgnoreCase);
        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return history;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var saved = JsonSerializer.Deserialize<Dictionary<string, SavedAddonRecord>>(stream, AddonHistoryJson);
            if (saved is null) return history;
            foreach (var (name, record) in saved)
                if (record is not null && record.Addons.All(addon => addon is not null && !string.IsNullOrWhiteSpace(addon.PackageId)))
                    history[name] = record;
        }
        catch (JsonException) { }
        catch (FileNotFoundException) { }
        return history;
    }

    private void SaveAddonHistory(string path, Dictionary<string, SavedAddonRecord> history)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw L("SaveAddonHistoryIsLink").AsException(message => new IOException(message));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        files.RequireOwned(temporary);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, history, AddonHistoryJson);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
