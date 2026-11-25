using System.Text;
using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileLogsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-logs-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(root, "launcher");
    private GameProfile Profile => new() { Id = "cop", GamePath = Path.Combine(root, "game") };

    [Theory]
    [InlineData("cop", ".dmp")]
    [InlineData("cs", ".MDMP")]
    [InlineData("soc", ".mdmp")]
    public void ListsOnlyActiveProfileLogsEvenWhenGameAndOtherProfilesHaveLogs(string gameId, string dumpExtension)
    {
        var service = new ProfileLogs(Data);
        var profile = new GameProfile { Id = gameId, GameId = gameId, GamePath = Profile.GamePath };
        var userdata = Path.Combine(new ProfileEnvironmentService(Data).GetProfileDirectory(profile), "userdata");
        var legacy = Path.Combine(profile.GamePath, "_appdata_ixray_");
        var profileLog = Write(Path.Combine(userdata, "logs", "same.log"));
        var legacyLog = Write(Path.Combine(legacy, "logs", "same.log"));
        Write(Path.Combine(legacy, "old.log"));
        var crashDump = Write(Path.Combine(userdata, "crash" + dumpExtension));
        Write(Path.Combine(userdata, "user.ltx"));
        var other = new GameProfile { Id = "other" };
        Write(Path.Combine(new ProfileEnvironmentService(Data).GetProfileDirectory(other), "userdata", "logs", "other.log"));
        File.SetLastWriteTimeUtc(profileLog, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(legacyLog, new DateTime(2026, 1, 1, 11, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(crashDump, new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc));

        var logs = service.List(profile);
        Assert.Equal(new[] { profileLog, crashDump }, logs.Select(log => log.FullPath));
        Assert.True(logs[0].IsText);
        Assert.False(logs[1].IsText);
        Assert.Equal(Path.GetDirectoryName(profileLog), service.GetLogsFolder(profile));
        service.Delete(profile, logs[1]);
        Assert.False(File.Exists(crashDump));
        Assert.True(File.Exists(legacyLog));
    }

    [Fact]
    public void UsesUserdataAsTheLogsFolderOnlyWhenItContainsLogsOrDumps()
    {
        var service = new ProfileLogs(Data);
        var userdata = Path.Combine(new ProfileEnvironmentService(Data).GetProfileDirectory(Profile), "userdata");
        Write(Path.Combine(userdata, "user.ltx"));
        Assert.Null(service.GetLogsFolder(Profile));

        Write(Path.Combine(userdata, "crash.dmp"));
        Assert.Equal(userdata, service.GetLogsFolder(Profile));
    }

    [Fact]
    public void ReaderKeepsTailAndOriginalLineNumbersWhileFileIsOpenForWriting()
    {
        var log = Write(Path.Combine(root, "engine.log"), "older\n[13:45:00] # warning\n! fatal error\nforward pass\n");
        using var writer = new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        var result = ProfileLogs.Read(log, maxLines: 3);

        Assert.Equal(4, result.TotalLines);
        Assert.Equal(new[] { 2, 3, 4 }, result.Lines.Select(line => line.Number));
        Assert.Equal(new[] { LogSeverity.Warning, LogSeverity.Error, LogSeverity.Info }, result.Lines.Select(line => line.Severity));
        Assert.Equal("[13:45:00] # warning", result.Lines[0].Text);
    }

    [Fact]
    public void ReaderSupportsWindows1251()
    {
        var log = Write(Path.Combine(root, "engine.log"));
        File.WriteAllText(log, "! Ошибка запуска", CodePagesEncodingProvider.Instance.GetEncoding(1251)!);
        Assert.Equal("! Ошибка запуска", Assert.Single(ProfileLogs.Read(log).Lines).Text);
    }

    [Fact]
    public void DeleteNeverTouchesTheSteamCopyOfAProfileLog()
    {
        var service = new ProfileLogs(Data);
        var profileDirectory = new ProfileEnvironmentService(Data).GetProfileDirectory(Profile);
        var steamLog = new FileInfo(Write(Path.Combine(Profile.GamePath, "_appdata_ixray_", "logs", "same.log")));
        var logOutsideProfile = new ProfileLogFile(steamLog.Name, steamLog.FullName, steamLog.Length, steamLog.LastWriteTime);
        Assert.Throws<IOException>(() => service.Delete(Profile, logOutsideProfile));
        Assert.Null(service.GetLogsFolder(Profile));

        var profileLog = Write(Path.Combine(profileDirectory, "userdata", "logs", "same.log"));
        service.Delete(Profile, Assert.Single(service.List(Profile)));

        Assert.False(File.Exists(profileLog));
        Assert.True(File.Exists(steamLog.FullName));
        Assert.Empty(service.List(Profile));
    }

    [Fact]
    public void DeleteRejectsLogsFromAnotherProfileAndFilesChangedSinceListing()
    {
        var service = new ProfileLogs(Data);
        var other = new GameProfile { Id = "other" };
        var profileDirectory = new ProfileEnvironmentService(Data).GetProfileDirectory(other);
        var path = Write(Path.Combine(profileDirectory, "userdata", "logs", "engine.log"));
        var log = Assert.Single(service.List(other));
        Assert.Throws<IOException>(() => service.Delete(Profile, log));

        File.AppendAllText(path, "new output");
        Assert.Throws<IOException>(() => service.Delete(other, log));
        Assert.Equal("lognew output", File.ReadAllText(path));
    }

    private static string Write(string path, string text = "log")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
