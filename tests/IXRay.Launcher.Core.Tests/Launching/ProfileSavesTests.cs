using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileSavesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-saves-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(root, "launcher");
    private GameProfile Profile(string gameId)
        => new() { Id = gameId, GameId = gameId, GamePath = Path.Combine(root, "steam") };

    [Theory]
    [InlineData("cop")]
    [InlineData("cs")]
    [InlineData("soc")]
    public void ListsOnlySavesOwnedByTheSelectedProfileNewestFirst(string gameId)
    {
        var saves = new ProfileSaves(Data);
        var profile = Profile(gameId);
        var folder = saves.GetDirectory(profile);
        var first = Write(folder, "Припять - автосохранение.scop");
        var older = Write(folder, "Затон.SCOP");
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        Write(folder, "Припять - автосохранение.scop_data");
        Write(folder, "Припять - автосохранение.dds");
        Write(folder, "other.sav");
        Write(Path.Combine(folder, "backup"), "backup.scop");
        Write(Path.Combine(profile.GamePath, "_appdata_ixray_", "savedgames"), "steam.scop");
        Write(saves.GetDirectory(new GameProfile { Id = "another", GameId = "cop" }), "other.scop");

        var listed = saves.List(profile);
        Assert.Equal(new[] { first, older }, listed.Select(save => save.FullPath));
        Assert.Equal("Припять - автосохранение", listed[0].Name);
        Assert.Empty(saves.List(new GameProfile { Id = "empty", GameId = "cop" }));
    }

    [Theory]
    [InlineData("cop")]
    [InlineData("cs")]
    [InlineData("soc")]
    public void StartArgumentKeepsSpacesAndRequiresTheFileInTheActiveProfile(string gameId)
    {
        var saves = new ProfileSaves(Data);
        var profile = Profile(gameId);
        var path = Write(saves.GetDirectory(profile), "camp - ручной сейв.scop");
        var save = Assert.Single(saves.List(profile));

        Assert.Equal("server(camp - ручной сейв/single/alife/load)", saves.GetStartArgument(profile, save));
        Assert.Throws<IOException>(() => saves.GetStartArgument(new GameProfile { Id = "another", GameId = "cop" }, save));
        File.Delete(path);
        Assert.Throws<FileNotFoundException>(() => saves.GetStartArgument(profile, save));
    }

    [Theory]
    [InlineData("save)1.scop")]
    [InlineData("save -load option.scop")]
    public void RejectsNamesThatWouldChangeTheEngineCommand(string fileName)
    {
        var saves = new ProfileSaves(Data);
        var profile = Profile("cop");
        Write(saves.GetDirectory(profile), fileName);
        var save = Assert.Single(saves.List(profile));

        Assert.Throws<InvalidDataException>(() => saves.GetStartArgument(profile, save));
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
