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
        var saved = store.Load().Single(profile => profile.Id == "second");
        Assert.Equal("Переименован", saved.Name);
        Assert.Equal("custom-gamedata", saved.GamedataPath);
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
        Assert.True(viewModel.IsProfileEditorOpen);
        Assert.Contains("локальную сборку", viewModel.ProfileEditorError);
        Assert.DoesNotContain(viewModel.EngineChoices, choice => choice.Id == "auto");

        viewModel.SelectedEngineChoice = "local:beta";
        viewModel.SaveProfileCommand.Execute(null);

        Assert.False(viewModel.IsProfileEditorOpen);
        Assert.Same(active, viewModel.SelectedProfile);
        Assert.Equal("beta", store.Load().Single(profile => profile.Name == "Мой профиль").BuildId);
    }

    [Fact]
    public async Task ImportedBetaCanBeAssignedToTheExistingCopProfileAndReused()
    {
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "cop", Name = "Зов Припяти", CreatedFromManifest = true }]);
        var viewModel = new MainWindowViewModel(store);
        var beta = Path.Combine(root, "external", "beta-1.4");
        var binaries = Path.Combine(beta, "bin");
        var configs = Path.Combine(root, "manual-fsgame.ltx");
        Directory.CreateDirectory(binaries);
        File.WriteAllText(Path.Combine(binaries, "xrEngine.exe"), "test binary");
        File.WriteAllText(configs, "selected manually");

        viewModel.OpenProfileSettingsCommand.Execute(null);
        viewModel.OpenLocalBuildImportCommand.Execute(null);
        await viewModel.ImportLocalBuildCommand.ExecuteAsync(beta);
        Assert.True(viewModel.HasLocalBuildDraft);
        Assert.Equal(binaries, viewModel.ImportBuildBinariesPath);
        viewModel.ImportBuildFsConfigPath = configs;
        viewModel.SaveImportedBuildCommand.Execute(null);
        Assert.False(viewModel.IsLocalBuildImportOpen);

        var build = Assert.Single(store.LoadBuilds());
        Assert.Equal(configs, build.FsConfigPath);
        Assert.Equal("d1.4", build.Version);
        Assert.Equal($"local:{build.Id}", viewModel.SelectedEngineChoice);
        viewModel.SaveProfileCommand.Execute(null);
        Assert.Equal(build.Id, Assert.Single(store.Load()).BuildId);
        Assert.Contains("d1.4", viewModel.ActiveEngineLabel);

        var restarted = new MainWindowViewModel(store);
        restarted.OpenProfileSettingsCommand.Execute(null);
        Assert.Equal($"local:{build.Id}", restarted.SelectedEngineChoice);
        Assert.Contains(restarted.EngineChoices, choice => choice.Id == "auto");

        restarted.ClearProfileBuildCommand.Execute(null);
        restarted.SaveProfileCommand.Execute(null);
        restarted.OpenProfileSettingsCommand.Execute(null);
        Assert.DoesNotContain(restarted.EngineChoices, choice => choice.Id == $"local:{build.Id}");
        restarted.OpenLocalBuildImportCommand.Execute(null);
        restarted.LocalBuildToUse = Assert.Single(restarted.AvailableLocalBuilds);
        restarted.UseLocalBuildCommand.Execute(null);
        Assert.Equal($"local:{build.Id}", restarted.SelectedEngineChoice);

        restarted.NewProfileCommand.Execute(null);
        Assert.Equal($"local:{build.Id}", Assert.Single(restarted.EngineChoices).Id);
    }

    [Fact]
    public void ProfileWithoutAReleaseOffersLocalImportAndShowsTheSelectedLocalEngine()
    {
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "cs", GameId = "cs", Name = "Чистое Небо", CreatedFromManifest = true }]);
        store.SaveBuilds([new LocalEngineBuild { Id = "local-cs", GameId = "cs", Name = "Локальная сборка", Version = "d1.4" }]);
        var viewModel = new MainWindowViewModel(store);

        viewModel.OpenProfileSettingsCommand.Execute(null);
        Assert.False(viewModel.HasProfileEngineChoices);
        Assert.Equal("Нет подходящих релизов", viewModel.ProfileEngineEmptyText);

        viewModel.OpenLocalBuildImportCommand.Execute(null);
        viewModel.LocalBuildToUse = Assert.Single(viewModel.AvailableLocalBuilds);
        viewModel.UseLocalBuildCommand.Execute(null);
        Assert.True(viewModel.HasProfileEngineChoices);
        Assert.Equal("local:local-cs", viewModel.SelectedEngineChoice);
    }

    [Fact]
    public void FolderShortcutsFollowTheFoldersOfTheEditedProfile()
    {
        var (viewModel, _) = CreateProfiles();
        var edited = viewModel.Profiles[1];
        var profileFolder = Path.Combine(root, "profiles", edited.Id);
        var logsFolder = Path.Combine(profileFolder, "userdata", "logs");

        viewModel.EditProfileCommand.Execute(edited);
        Assert.False(viewModel.HasEditedProfileFolder);
        Assert.False(viewModel.HasEditedProfileLogsFolder);

        Directory.CreateDirectory(Path.GetDirectoryName(logsFolder)!);
        viewModel.CloseProfileEditorCommand.Execute(null);
        viewModel.EditProfileCommand.Execute(edited);
        Assert.True(viewModel.HasEditedProfileFolder);
        Assert.False(viewModel.HasEditedProfileLogsFolder);

        Directory.CreateDirectory(logsFolder);
        viewModel.RefreshLogsCommand.Execute(null);
        Assert.True(viewModel.HasEditedProfileLogsFolder);
        Assert.False(viewModel.HasProfileLogsFolder);

        viewModel.CloseProfileEditorCommand.Execute(null);
        Assert.False(viewModel.HasEditedProfileFolder);
        Assert.False(viewModel.HasEditedProfileLogsFolder);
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
            new GameProfile { Id = "second", Name = "Второй", GameId = "cop", GamedataPath = "custom-gamedata" }
        ]);
        store.SaveBuilds([new LocalEngineBuild { Id = "beta", Name = "Бета", Version = "d1.4" }]);
        return (new MainWindowViewModel(store), store);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
