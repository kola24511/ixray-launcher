using System.Text.Json;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core;

public sealed class ProfileStore
{
    private readonly string directory;

    public ProfileStore(string? directoryPath = null)
    {
        directory = directoryPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IXRayLauncherV2");
    }

    public string DirectoryPath => directory;

    public List<GameProfile> Load() => LoadFile<List<GameProfile>>("profiles.json", []);
    public void Save(IEnumerable<GameProfile> profiles) => SaveFile("profiles.json", profiles);
    public List<LocalEngineBuild> LoadBuilds() => LoadFile<List<LocalEngineBuild>>("builds.json", []);
    public void SaveBuilds(IEnumerable<LocalEngineBuild> builds) => SaveFile("builds.json", builds);

    public LauncherSettings LoadSettings() => LoadFile("settings.json", new LauncherSettings());
    public void SaveSettings(LauncherSettings settings) => SaveFile("settings.json", settings);

    private T LoadFile<T>(string fileName, T fallback) where T : class
    {
        var path = Path.Combine(directory, fileName);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<T>(File.ReadAllText(path))
                ?? throw L("CouldNotRead", fileName).AsException(message => new InvalidDataException(message))
            : fallback;
    }

    private void SaveFile<T>(string fileName, T value)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(value,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
