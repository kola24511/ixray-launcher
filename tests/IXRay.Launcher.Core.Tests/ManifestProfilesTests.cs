using IXRay.Launcher.Core.Models;
using Xunit;

namespace IXRay.Launcher.Core.Tests;

public sealed class ManifestProfilesTests
{
    private static readonly PlatformInfo[] Platforms =
    [
        new() { Id = "cop", Name = "Зов Припяти", Gamedata = "gamedata" },
        new() { Id = "cs", Name = "Чистое Небо", Gamedata = "gamedata_cs", Status = "soon" },
        new() { Id = "soc", Name = "Тень Чернобыля", Gamedata = "gamedata_soc", Status = "soon" }
    ];

    [Fact]
    public void FirstLaunchCreatesProfilesForEveryRemotePlatform()
    {
        var missing = ManifestProfiles.GetMissing([], Platforms);
        Assert.Equal(["cop", "cs", "soc"], missing.Select(profile => profile.Id));
        Assert.Equal("Чистое Небо", missing[1].Name);
        Assert.Equal("gamedata_soc", missing[2].GamedataPath);
    }

    [Fact]
    public void RepeatedRefreshDoesNotDuplicateProfiles()
    {
        var profiles = ManifestProfiles.GetMissing([], Platforms);
        Assert.Empty(ManifestProfiles.GetMissing(profiles, Platforms));
    }

    [Fact]
    public void ExistingSettingsAndCustomProfilesArePreserved()
    {
        var saved = new GameProfile
        {
            Id = "COP", Name = "Мой ЗП", GameId = "cop", GamePath = @"D:\Games\CoP",
            GamedataPath = @"D:\Dev\gamedata", BuildId = "local", WorkflowRunUrl = "https://github.com/o/r/actions/runs/1"
        };
        var custom = new GameProfile { Id = "custom", Name = "Dev", GameId = "cs" };
        var missing = ManifestProfiles.GetMissing([saved, custom], Platforms);
        Assert.Equal(["cs", "soc"], missing.Select(profile => profile.Id));
        Assert.Equal("Мой ЗП", saved.Name);
        Assert.Equal(@"D:\Games\CoP", saved.GamePath);
        Assert.Equal(@"D:\Dev\gamedata", saved.GamedataPath);
        Assert.Equal("local", saved.BuildId);
        Assert.Equal("Dev", custom.Name);
    }

    [Fact]
    public void NewPlatformAddsOnlyItsOwnProfile()
    {
        var saved = ManifestProfiles.GetMissing([], Platforms);
        var expanded = Platforms.Append(new PlatformInfo { Id = "coc", Name = "Call of Chernobyl" });
        Assert.Equal("coc", Assert.Single(ManifestProfiles.GetMissing(saved, expanded)).Id);
    }
}
