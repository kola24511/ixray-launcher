namespace IXRay.Launcher.Core.Packages;

public sealed record AddonPayload(string Directory, string FolderName)
{
    internal List<string> GetComponentFolders()
    {
        if (File.Exists(Path.Combine(Directory, "addon.init"))) return [];
        return GetMarkerRoots(Directory)
            .Select(path => Path.GetFileName(path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static string[] GetMarkerRoots(string directory)
        => System.IO.Directory.EnumerateFiles(directory, "addon.init", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Select(path => Parent(Path.GetRelativePath(directory, path))).ToArray();

    internal static string[] GetMultiplatformRoots(IReadOnlyList<string> markerRoots)
    {
        var gameIds = LocalEngineBuild.SupportedGameIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return markerRoots.Select(Parent)
            .Where(path => gameIds.Contains(Path.GetFileName(path)))
            .GroupBy(Parent, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2
                && markerRoots.Any(root => Parent(root).Equals(group.Key, StringComparison.OrdinalIgnoreCase)
                    || IsInside(root, group.Key.Length == 0 ? "shared" : group.Key + "/shared")))
            .Select(group => group.Key).ToArray();
    }

    internal static bool IsInside(string path, string root)
        => root.Length == 0 || path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);

    internal static string Parent(string path) => Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
}
