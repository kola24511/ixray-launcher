using System.Text.Json;

namespace IXRay.Launcher.Core;

public sealed class ProfileStore
{
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IXRayLauncherV2");

    public List<GameProfile> Load()
    {
        var path = Path.Combine(directory, "profiles.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<List<GameProfile>>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Не удалось прочитать профили")
            : [];
    }

    public void Save(IEnumerable<GameProfile> profiles)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "profiles.json");
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(profiles,
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
