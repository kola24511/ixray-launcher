using IXRay.Launcher.Core;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class ProfileSettingsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-profile-settings", Guid.NewGuid().ToString("N"));

    [Fact]
    public void EditingAnInactiveProfileReturnsToListAndKeepsTheActiveProfile()
    {
        var (viewModel, store) = CreateProfiles();
        var active = viewModel.SelectedProfile;
        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.SelectSettingsSectionCommand.Execute("Профили");
        Assert.False(viewModel.IsProfileEditorOpen);

        viewModel.EditProfileCommand.Execute(viewModel.Profiles[1]);
        Assert.True(viewModel.IsProfileEditorOpen);
        Assert.Equal("Второй", viewModel.ProfileName);
        Assert.Same(active, viewModel.SelectedProfile);

        viewModel.ProfileName = "Переименован";
        viewModel.SaveProfileCommand.Execute(null);

        Assert.False(viewModel.IsProfileEditorOpen);
        Assert.Same(active, viewModel.SelectedProfile);
        Assert.Equal("Переименован", store.Load().Single(profile => profile.Id == "second").Name);
    }

    [Fact]
    public void CreateAndCancelUseTheSameEditorWithoutClearingTheActiveProfile()
    {
        var (viewModel, store) = CreateProfiles();
        var active = viewModel.SelectedProfile;
        viewModel.EditProfileCommand.Execute(viewModel.Profiles[1]);
        viewModel.ProfileName = "Черновик";
        viewModel.CloseProfileEditorCommand.Execute(null);

        viewModel.NewProfileCommand.Execute(null);
        Assert.True(viewModel.IsProfileEditorOpen);
        Assert.Null(viewModel.EditingProfile);
        Assert.Empty(viewModel.ProfileName);
        Assert.Same(active, viewModel.SelectedProfile);
        viewModel.ProfileName = "Мой профиль";
        viewModel.SaveProfileCommand.Execute(null);

        Assert.False(viewModel.IsProfileEditorOpen);
        Assert.Same(active, viewModel.SelectedProfile);
        Assert.Equal(new[] { "Первый", "Второй", "Мой профиль" }, store.Load().Select(profile => profile.Name));
    }

    [Fact]
    public void ShortcutEditsTheActiveProfileAndSavingRefreshesIt()
    {
        var (viewModel, _) = CreateProfiles();
        viewModel.OpenProfileSettingsCommand.Execute(null);
        Assert.Same(viewModel.SelectedProfile, viewModel.EditingProfile);
        viewModel.ProfileName = "Обновлённый";

        viewModel.SaveProfileCommand.Execute(null);

        Assert.Equal("Обновлённый", viewModel.ActiveProfileName);
        Assert.Equal("first", viewModel.SelectedProfile?.Id);
        Assert.False(viewModel.IsProfileEditorOpen);
    }

    private (MainWindowViewModel ViewModel, ProfileStore Store) CreateProfiles()
    {
        var store = new ProfileStore(root);
        store.Save([
            new GameProfile { Id = "first", Name = "Первый", GameId = "cop" },
            new GameProfile { Id = "second", Name = "Второй", GameId = "cop" }
        ]);
        return (new MainWindowViewModel(store), store);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
