using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed record ProfileSaveFile(string Name, string FullPath, DateTime ModifiedLocal);

public sealed partial class ProfileSaves(string dataDirectory, ProfileEngineScope? scope = null)
{
    private const string Extension = ".scop";
    private readonly ManagedFiles files = new(dataDirectory);
    private readonly ProfileEnvironmentService environments = new(dataDirectory);

    internal static string RelativeDirectory(ProfileEngineScope? scope)
        => scope is null ? "savedgames" : Path.Combine("savedgames", scope.DirectoryName);

    public string GetDirectory(GameProfile profile)
        => Path.Combine(environments.GetProfileDirectory(profile), "userdata", RelativeDirectory(scope));

    public string EnsureDirectory(GameProfile profile)
    {
        var directory = GetDirectory(profile);
        files.RequireOwned(Path.Combine(directory, ".check"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public IReadOnlyList<ProfileSaveFile> List(GameProfile profile)
    {
        if (!ProfileEnvironmentService.SupportsGame(profile.GameId)) return [];

        var directory = GetDirectory(profile);
        files.RequireOwned(Path.Combine(directory, ".check"));
        try
        {
            return new DirectoryInfo(directory).EnumerateFiles()
                .Where(file => IsSaveFile(file))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Select(file => new ProfileSaveFile(Path.GetFileNameWithoutExtension(file.Name), file.FullName, file.LastWriteTime))
                .ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    private FileInfo GetProfileSaveFile(GameProfile profile, ProfileSaveFile save)
    {
        var file = new FileInfo(save.FullPath);
        if (!ProfileEnvironmentService.SupportsGame(profile.GameId)
            || !string.Equals(file.DirectoryName, Path.GetFullPath(GetDirectory(profile)), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(file.Extension, Extension, StringComparison.OrdinalIgnoreCase))
            throw L(scope is null ? "InvalidProfileSave" : "SaveOutsideSelectedEngine").AsException(message => new IOException(message));

        files.RequireOwned(file.FullName);
        if (!File.Exists(file.FullName))
            throw L("TheSaveFileNoLongerExists").AsException(message => new FileNotFoundException(message, file.FullName));
        if (!IsSaveFile(file))
            throw L("SaveNotInProfile").AsException(message => new IOException(message));

        return file;
    }

    public ProfileSavePreview ReadPreview(GameProfile profile, ProfileSaveFile save)
        => ProfileSavePreview.Read(GetProfileSaveFile(profile, save).FullName);

    public string GetStartArgument(GameProfile profile, ProfileSaveFile save)
    {
        var file = GetProfileSaveFile(profile, save);
        var name = Path.GetFileNameWithoutExtension(file.Name);
        // IX-Ray scans its raw command line and ends the server argument at the first closing parenthesis.
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || name.Contains(')')
            || EngineOption().IsMatch(name))
            throw L("InvalidSaveName").AsException(message => new InvalidDataException(message));

        return $"server({name}/single/alife/load)";
    }

    private static bool IsSaveFile(FileInfo file)
        => string.Equals(file.Extension, Extension, StringComparison.OrdinalIgnoreCase)
            && (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    [GeneratedRegex(@"(?:^|\s)-[a-z]|-(?:fsltx|ltx|start|load)\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EngineOption();
}
