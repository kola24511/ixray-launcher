using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class ProfileDeletionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-profile-deletion", Guid.NewGuid().ToString("N"));

    [Fact]
    public void RenamedLegacyManifestProfileIsProtectedBeforeTheCatalogLoads()
    {
        var store = new ProfileStore(root);
        var provided = new GameProfile { Id = "SOC", GameId = "cop", Name = "Renamed profile" };
        var custom = new GameProfile { GameId = "cop", Name = "Custom profile" };
        store.Save([provided, custom]);
        var vm = new MainWindowViewModel(store);
        vm.OpenProfileSettingsCommand.Execute(null);

        Assert.False(vm.IsProfileDeleteVisible);
        Assert.False(vm.RequestDeleteProfileCommand.CanExecute(null));
        vm.RequestDeleteProfileCommand.Execute(null);
        Assert.False(vm.IsDeletePending);
        vm.IsDeletePending = true;
        Assert.False(vm.DeleteProfileCommand.CanExecute(null));
        vm.DeleteProfileCommand.Execute(null);
        Assert.Equal(2, store.Load().Count);

        vm.EditProfileCommand.Execute(vm.Profiles.Single(item => item.Id == custom.Id));
        Assert.True(vm.IsProfileDeleteVisible);
        Assert.True(vm.RequestDeleteProfileCommand.CanExecute(null));
        vm.RequestDeleteProfileCommand.Execute(null);
        Assert.True(vm.DeleteProfileCommand.CanExecute(null));
        vm.DeleteProfileCommand.Execute(null);
        Assert.Equal(provided.Id, Assert.Single(store.Load()).Id);
        Assert.Equal(provided.Id, vm.SelectedProfile?.Id);
        Assert.False(vm.IsProfileEditorOpen);
    }

    [Fact]
    public void ManifestOriginSurvivesSavingAndRestarting()
    {
        var store = new ProfileStore(root);
        var id = Guid.NewGuid().ToString("N");
        store.Save(ManifestProfiles.GetMissing([], [new PlatformInfo { Id = id, Name = "Test game" }]));
        var vm = new MainWindowViewModel(store);
        vm.OpenProfileSettingsCommand.Execute(null);
        vm.ProfileName = "Renamed";
        vm.SaveProfileCommand.Execute(null);

        var restarted = new MainWindowViewModel(store);
        Assert.Equal("Renamed", restarted.SelectedProfile?.Name);
        restarted.OpenProfileSettingsCommand.Execute(null);
        Assert.False(restarted.IsProfileDeleteVisible);
        Assert.False(restarted.RequestDeleteProfileCommand.CanExecute(null));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
