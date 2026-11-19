using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileSavesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-saves-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(root, "launcher");
    private GameProfile Profile => new() { Id = "cop", GameId = "cop", GamePath = Path.Combine(root, "steam") };

    [Fact]
    public void ListsOnlyCopSavesOwnedByTheSelectedProfileNewestFirst()
    {
        var saves = new ProfileSaves(Data);
        var folder = saves.GetDirectory(Profile);
        var first = Write(folder, "Припять - автосохранение.scop");
        var older = Write(folder, "Затон.SCOP");
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        Write(folder, "Припять - автосохранение.scop_data");
        Write(folder, "Припять - автосохранение.dds");
        Write(folder, "other.sav");
        Write(Path.Combine(folder, "backup"), "backup.scop");
        Write(Path.Combine(Profile.GamePath, "_appdata_ixray_", "savedgames"), "steam.scop");
        Write(saves.GetDirectory(new GameProfile { Id = "another", GameId = "cop" }), "other.scop");

        var listed = saves.List(Profile);
        Assert.Equal(new[] { first, older }, listed.Select(save => save.FullPath));
        Assert.Equal("Припять - автосохранение", listed[0].Name);
        Assert.Empty(saves.List(new GameProfile { Id = "empty", GameId = "cop" }));
    }

    [Fact]
    public void StartArgumentKeepsSpacesAndRequiresTheFileInTheActiveProfile()
    {
        var saves = new ProfileSaves(Data);
        var path = Write(saves.GetDirectory(Profile), "Дегтярёв - Юпитер.scop");
        var save = Assert.Single(saves.List(Profile));

        Assert.Equal("server(Дегтярёв - Юпитер/single/alife/load)", saves.GetStartArgument(Profile, save));
        Assert.Throws<IOException>(() => saves.GetStartArgument(new GameProfile { Id = "another", GameId = "cop" }, save));
        File.Delete(path);
        Assert.Throws<FileNotFoundException>(() => saves.GetStartArgument(Profile, save));
    }

    [Theory]
    [InlineData("save)1.scop")]
    [InlineData("save -load option.scop")]
    public void RejectsNamesThatWouldChangeTheEngineCommand(string fileName)
    {
        var saves = new ProfileSaves(Data);
        Write(saves.GetDirectory(Profile), fileName);
        var save = Assert.Single(saves.List(Profile));

        Assert.Throws<InvalidDataException>(() => saves.GetStartArgument(Profile, save));
    }

    private static string Write(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "save");
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
