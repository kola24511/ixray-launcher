using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class SaveAddonHistoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-save-addons-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = new() { Id = "cop", GameId = "cop" };
    private static readonly EngineRelease Release = new("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");
    private ProfileSaves Saves => new(root, ProfileEngineScope.ForEngine(profile, Release, null));

    [Fact]
    public void ReportsMissingDisabledUpdatedAndExtraAddonsForTheRecordedSave()
    {
        var old = WriteSave("legacy", "old game");
        var played = new[]
        {
            Addon("disabled"), Addon("missing"), Addon("updated", "1"), Addon("git", commit: "aaaa"), Addon("same")
        };
        var commit = Saves.CaptureAddonHistory(profile, played, catalog: null);
        var created = WriteSave("new", "new game");
        commit();

        var installed = new[]
        {
            Addon("disabled") with { IsEnabled = false }, Addon("updated", "2"), Addon("git", commit: "bbbb"),
            Addon("extra"), Addon("same")
        };
        var mismatch = Assert.IsType<SaveAddonMismatch>(Saves.CompareAddons(profile, created, installed, catalog: null));
        var byId = mismatch.Changes.ToDictionary(change => change.Expected?.PackageId ?? change.Current!.PackageId);
        Assert.Equal(5, byId.Count);
        Assert.Equal(SaveAddonChangeKind.Disabled, byId["disabled"].Kind);
        Assert.Equal(SaveAddonChangeKind.Missing, byId["missing"].Kind);
        Assert.Equal(SaveAddonChangeKind.Changed, byId["updated"].Kind);
        Assert.Equal("2", byId["updated"].Current!.Version);
        Assert.Equal(SaveAddonChangeKind.Changed, byId["git"].Kind);
        Assert.Equal("bbbb", byId["git"].Current!.GitCommit);
        Assert.Equal(SaveAddonChangeKind.Extra, byId["extra"].Kind);
        Assert.Null(Saves.CompareAddons(profile, old, installed, catalog: null));
        Assert.Null(Saves.CompareAddons(profile, created, played, catalog: null));
    }

    [Fact]
    public void RewritingOneSaveDoesNotChangeTheOthersAndExternalEditsInvalidateTheRecord()
    {
        var firstSession = Saves.CaptureAddonHistory(profile, [Addon("first")], catalog: null);
        var untouched = WriteSave("untouched", "first game");
        var updated = WriteSave("updated", "first game");
        firstSession();

        var secondSession = Saves.CaptureAddonHistory(profile, [], catalog: null);
        updated = WriteSave(updated.Name, "second game with no add-ons");
        secondSession();

        Assert.Null(Saves.CompareAddons(profile, updated, [], catalog: null));
        Assert.Equal(SaveAddonChangeKind.Extra,
            Assert.Single(Saves.CompareAddons(profile, updated, [Addon("first")], catalog: null)!.Changes).Kind);
        Assert.Equal(SaveAddonChangeKind.Missing,
            Assert.Single(Saves.CompareAddons(profile, untouched, [], catalog: null)!.Changes).Kind);

        var replaced = WriteSave(untouched.Name, "copied from a different system");
        Assert.Null(Saves.CompareAddons(profile, replaced, [], catalog: null));
    }

    [Fact]
    public async Task DecliningAnAddonMismatchStopsBeforePreparingOrStartingTheGame()
    {
        var finish = Saves.CaptureAddonHistory(profile, [Addon("missing")], catalog: null);
        var save = WriteSave("checkpoint", "game");
        finish();
        using var http = new HttpClient(new RejectDownloads());
        var launch = new GameLaunchService(http, root);
        var prompted = false;

        await Assert.ThrowsAsync<OperationCanceledException>(() => launch.StartAsync(profile, Release, null,
            save: save, confirmSaveAddons: (mismatch, _) =>
            {
                prompted = true;
                Assert.Equal(save.Name, mismatch.SaveName);
                Assert.Equal(SaveAddonChangeKind.Missing, Assert.Single(mismatch.Changes).Kind);
                return Task.FromResult(false);
            }));

        Assert.True(prompted);
        var launcherLog = Path.Combine(new ProfileEnvironmentService(root).GetProfileDirectory(profile), "launch.log");
        Assert.DoesNotContain("Starting ", File.ReadAllText(launcherLog));
    }

    private static InstalledAddon Addon(string id, string version = "1", string? commit = null)
        => new() { PackageId = id, FolderName = id, Version = version, GitCommit = commit, IsEnabled = true };

    private ProfileSaveFile WriteSave(string name, string text)
    {
        File.WriteAllText(Path.Combine(Saves.EnsureDirectory(profile), name + ".scop"), text);
        return Saves.List(profile).Single(save => save.Name == name);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private sealed class RejectDownloads : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The launch must not attempt a download.");
    }
}
