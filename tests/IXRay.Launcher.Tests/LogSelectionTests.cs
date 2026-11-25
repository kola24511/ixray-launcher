using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class LogSelectionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-log-selection", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("cop")]
    [InlineData("cs")]
    [InlineData("soc")]
    public async Task SelectAllOnlyIncludesVisibleFilesAndReportsPartialDeletion(string gameId)
    {
        var profile = new GameProfile { Id = gameId, GameId = gameId, GamePath = Path.Combine(root, "game") };
        var store = new ProfileStore(Path.Combine(root, "launcher"));
        store.Save([profile]);
        var directory = Path.Combine(new ProfileEnvironmentService(store.DirectoryPath).GetProfileDirectory(profile), "userdata", "logs");
        var first = Write(directory, "test-one.log");
        var changed = Write(directory, "test-two.log");
        var steamLog = Write(Path.Combine(profile.GamePath, "_appdata_ixray_", "logs"), "test-steam.log");
        var other = Write(directory, "other.log");

        var vm = new MainWindowViewModel(store);
        vm.ToggleLogSelectionCommand.Execute(vm.VisibleLogs.Single(log => log.File.FullPath == other));
        Assert.Null(vm.AllVisibleLogsSelected);
        vm.LogSearch = "test-";
        Assert.Empty(vm.GetSelectedLogs());
        Assert.Equal(false, vm.AllVisibleLogsSelected);

        vm.ToggleAllVisibleLogsCommand.Execute(null);
        Assert.Equal(true, vm.AllVisibleLogsSelected);
        var selection = vm.GetSelectedLogs();
        Assert.Equal(2, selection.Count);
        File.AppendAllText(changed, "new log output");
        await vm.DeleteLogFilesCommand.ExecuteAsync(selection);

        Assert.False(File.Exists(first));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(changed));
        Assert.True(File.Exists(steamLog));
        Assert.Contains("1 из 2", vm.Status.Russian);
        Assert.Contains("Deleted 1 of 2", vm.Status.English);
        Assert.Contains("test-two.log", vm.Status.Russian);
        Assert.Empty(vm.GetSelectedLogs());
    }

    [Fact]
    public async Task ConfirmedSelectionCannotBeDeletedAfterSwitchingProfiles()
    {
        var profile = new GameProfile { Id = "cs", GameId = "cs", GamePath = Path.Combine(root, "game") };
        var another = new GameProfile { Id = "soc", GameId = "soc", GamePath = profile.GamePath };
        var store = new ProfileStore(Path.Combine(root, "launcher"));
        store.Save([profile, another]);
        var environments = new ProfileEnvironmentService(store.DirectoryPath);
        var firstLog = Write(Path.Combine(environments.GetProfileDirectory(profile), "userdata", "logs"), "same.log");
        var secondLog = Write(Path.Combine(environments.GetProfileDirectory(another), "userdata", "logs"), "same.log");
        var vm = new MainWindowViewModel(store);
        vm.ToggleAllVisibleLogsCommand.Execute(null);
        var selection = vm.GetSelectedLogs();
        Assert.Single(selection);

        vm.SelectedProfile = vm.Profiles.Single(item => item.Id == another.Id);
        Assert.Empty(vm.GetSelectedLogs());
        await vm.DeleteLogFilesCommand.ExecuteAsync(selection);

        Assert.True(File.Exists(firstLog));
        Assert.True(File.Exists(secondLog));
        Assert.Equal(secondLog, Assert.Single(vm.VisibleLogs).File.FullPath);
    }

    private static string Write(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "log");
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
