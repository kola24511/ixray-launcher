namespace IXRay.Launcher.Core.Packages;

public sealed record AddonPayload(string Directory, string FolderName, string? GitCommit = null)
{
    internal List<string> GetComponentFolders()
    {
        if (File.Exists(Path.Combine(Directory, "addon.init"))) return [];
        return GetMarkerRoots(Directory)
            .Select(path => Path.GetFileName(path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static IEnumerable<(string Directory, AddonImportMetadata Metadata)> ReadComponents(string addonDirectory)
    {
        foreach (var root in GetMarkerRoots(addonDirectory))
        {
            var component = Path.Combine(addonDirectory, root);
            using var reader = File.OpenText(Path.Combine(component, "addon.init"));
            yield return (component, AddonImportMetadata.Read(reader));
        }
    }

    internal static string[] GetMarkerRoots(string directory)
        => System.IO.Directory.EnumerateFiles(directory, "addon.init", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Select(path => Parent(Path.GetRelativePath(directory, path))).ToArray();

    internal static string[] GetMultiplatformRoots(IReadOnlyList<string> markerRoots, Func<string, AddonImportMetadata?> readMetadata)
    {
        var gameIds = LocalEngineBuild.SupportedGameIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var layoutRoots = markerRoots.Select(Parent)
            .Where(path => gameIds.Contains(Path.GetFileName(path)))
            .GroupBy(Parent, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2
                && markerRoots.Any(root => Parent(root).Equals(group.Key, StringComparison.OrdinalIgnoreCase)
                    || IsInside(root, group.Key.Length == 0 ? "shared" : group.Key + "/shared")))
            .Select(group => group.Key);
        return layoutRoots.Concat(GetSiblingBundleRoots(markerRoots, readMetadata, gameIds))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> GetSiblingBundleRoots(IReadOnlyList<string> markerRoots,
        Func<string, AddonImportMetadata?> readMetadata, IReadOnlySet<string> gameIds)
    {
        foreach (var group in markerRoots.Where(root => root.Length > 0).GroupBy(Parent, StringComparer.OrdinalIgnoreCase))
        {
            var siblings = group.ToArray();
            if (siblings.Length < 2 || markerRoots.Count(root => IsInside(root, group.Key)) != siblings.Length)
                continue;

            if (HasPlatformFolderNames(siblings, gameIds) || HasSharedDependency(siblings, readMetadata, gameIds))
                yield return group.Key;
        }
    }

    private static bool HasPlatformFolderNames(IReadOnlyList<string> siblings, IReadOnlySet<string> gameIds)
    {
        // Named bundles can also be recognized in solid archives without opening their contents.
        var folders = siblings.Select(path =>
        {
            var name = Path.GetFileName(path).ToLowerInvariant();
            var separator = Math.Max(name.LastIndexOf('-'), name.LastIndexOf('_'));
            return (Prefix: name[..Math.Max(0, separator)], Role: name[(separator + 1)..]);
        }).ToArray();
        return folders.All(folder => folder.Prefix == folders[0].Prefix)
            && folders.Count(folder => folder.Role is "base" or "based" or "common" or "shared") == 1
            && folders.Count(folder => gameIds.Contains(folder.Role)) == folders.Length - 1
            && folders.Select(folder => folder.Role).Distinct().Count() == folders.Length;
    }

    private static bool HasSharedDependency(IReadOnlyList<string> siblings, Func<string, AddonImportMetadata?> readMetadata,
        IReadOnlySet<string> gameIds)
    {
        var components = new List<AddonImportMetadata>(siblings.Count);
        foreach (var sibling in siblings)
        {
            if (readMetadata(sibling) is not { } component || component.Platforms.Any(game => !gameIds.Contains(game)))
                return false;
            components.Add(component with { Name = component.Name ?? Path.GetFileName(sibling) });
        }
        if (components.Select(component => component.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != components.Count)
            return false;

        return components.Any(common => components.All(component => component == common
            || (component.Platforms.Count > 0 && component.Dependencies.Contains(common.Name!, StringComparer.OrdinalIgnoreCase)
                && (common.Platforms.Count == 0 || component.Platforms.All(game => common.Platforms.Contains(game, StringComparer.OrdinalIgnoreCase))))));
    }

    internal static bool IsInside(string path, string root)
        => root.Length == 0 || path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);

    internal static string Parent(string path) => Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
}
