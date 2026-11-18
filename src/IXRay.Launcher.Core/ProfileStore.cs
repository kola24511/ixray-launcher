using System.Text.Json;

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

    public List<GameProfile> Load() => LoadFile<GameProfile>("profiles.json");
    public void Save(IEnumerable<GameProfile> profiles) => SaveFile("profiles.json", profiles);
    public List<LocalEngineBuild> LoadBuilds() => LoadFile<LocalEngineBuild>("builds.json");
    public void SaveBuilds(IEnumerable<LocalEngineBuild> builds) => SaveFile("builds.json", builds);

    private List<T> LoadFile<T>(string fileName)
    {
        var path = Path.Combine(directory, fileName);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path))
                ?? throw new InvalidDataException($"Не удалось прочитать {fileName}")
            : [];
    }

    private void SaveFile<T>(string fileName, IEnumerable<T> items)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(items,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
