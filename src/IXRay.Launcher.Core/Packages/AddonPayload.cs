namespace IXRay.Launcher.Core.Packages;

public sealed record AddonPayload(string Directory, string FolderName)
{
    internal List<string> GetComponentFolders()
    {
        if (File.Exists(Path.Combine(Directory, "addon.init"))) return [];
        return System.IO.Directory.EnumerateDirectories(Directory)
            .Where(path => File.Exists(Path.Combine(path, "addon.init")))
            .Select(path => Path.GetFileName(path)).ToList();
    }
}
