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
        viewModel.SelectSettingsSectionCommand.Execute("profiles");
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
        Assert.Contains("локальную сборку", viewModel.ProfileEditorError.Russian);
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
        Assert.False(viewModel.IsLocalBuildImportOpen);

        viewModel.DeveloperMode = true;
        viewModel.SelectSettingsSectionCommand.Execute("engines");
        viewModel.OpenLocalBuildImportCommand.Execute(null);
        Assert.True(viewModel.IsLocalBuildImportOpen);
        await viewModel.ImportLocalBuildCommand.ExecuteAsync(new EngineImportRequest(beta));
        Assert.True(viewModel.HasLocalBuildDraft);
        Assert.Equal(binaries, viewModel.ImportBuildBinariesPath);
        viewModel.ImportBuildGames.Single(game => game.GameId == "cop").FsConfigPath = configs;
        viewModel.SaveImportedBuildCommand.Execute(null);
        Assert.False(viewModel.IsLocalBuildImportOpen);

        var build = Assert.Single(store.LoadBuilds());
        Assert.Equal(configs, build.GetGameFiles("cop")?.FsConfigPath);
        Assert.Equal("", build.GetGameFiles("cs")?.FsConfigPath);
        Assert.NotNull(build.GetGameFiles("soc"));
        Assert.Equal("d1.4", build.Version);
        Assert.True(viewModel.IsBuildListVisible);
        Assert.Equal(build.Id, Assert.Single(viewModel.Builds).Id);
        Assert.Empty(Assert.Single(store.Load()).BuildId);

        viewModel.OpenProfileSettingsCommand.Execute(null);
        Assert.Contains(viewModel.EngineChoices, choice => choice.Id == $"local:{build.Id}");
        viewModel.SelectedEngineChoice = $"local:{build.Id}";
        viewModel.SaveProfileCommand.Execute(null);
        Assert.Equal(build.Id, Assert.Single(store.Load()).BuildId);
        Assert.Contains("d1.4", viewModel.ActiveEngineLabel.Russian);

        var restarted = new MainWindowViewModel(store);
        restarted.OpenProfileSettingsCommand.Execute(null);
        Assert.Equal($"local:{build.Id}", restarted.SelectedEngineChoice);
        Assert.Contains(restarted.EngineChoices, choice => choice.Id == "auto");

        restarted.ClearProfileBuildCommand.Execute(null);
        restarted.SaveProfileCommand.Execute(null);
        restarted.OpenProfileSettingsCommand.Execute(null);
        Assert.Contains(restarted.EngineChoices, choice => choice.Id == $"local:{build.Id}");
        restarted.SelectedEngineChoice = $"local:{build.Id}";
        Assert.Equal($"local:{build.Id}", restarted.SelectedEngineChoice);

        restarted.NewProfileCommand.Execute(null);
        Assert.Equal($"local:{build.Id}", Assert.Single(restarted.EngineChoices).Id);
    }

    [Fact]
    public void DeletingABuildClearsAllLinkedProfilesAndKeepsSourceFiles()
    {
        var store = new ProfileStore(root);
        var source = Directory.CreateDirectory(Path.Combine(root, "engine-source")).FullName;
        store.SaveBuilds([new LocalEngineBuild { Id = "beta", Name = "Beta", BinariesPath = source,
            GameFiles = new() { ["cs"] = new("", "") } }]);
        store.Save([
            new GameProfile { Id = "cs", GameId = "cs", Name = "Чистое Небо", BuildId = "beta" },
            new GameProfile { Id = "cop", Name = "Зов Припяти", BuildId = "beta" },
            new GameProfile { Id = "soc", GameId = "soc", Name = "Тень Чернобыля" }
        ]);
        var vm = new MainWindowViewModel(store) { DeveloperMode = true };
        var build = Assert.Single(vm.Builds);

        vm.EditBuildCommand.Execute(build);
        vm.RequestDeleteBuildCommand.Execute(null);
        vm.DeleteBuildCommand.Execute(null);
        Assert.Empty(store.LoadBuilds());
        Assert.True(vm.IsBuildListVisible);
        Assert.True(Directory.Exists(source));

        var profiles = store.Load();
        Assert.All(profiles.Where(profile => profile.Id != "soc"), profile =>
        {
            Assert.Empty(profile.BuildId);
            Assert.Equal("none", profile.EngineVersionPreference);
        });
        Assert.Equal("auto", profiles.Single(profile => profile.Id == "soc").EngineVersionPreference);
        Assert.Equal("none", vm.SelectedProfile?.EngineVersionPreference);
        Assert.Equal("Движок не выбран", vm.ActiveEngineLabel.Russian);
        Assert.False(vm.LaunchProfileCommand.CanExecute(null));

        vm.OpenProfileSettingsCommand.Execute(null);
        Assert.Equal("none", vm.SelectedEngineChoice);
        Assert.Contains(vm.EngineChoices, choice => choice.Id == "none" && choice.Label.Russian == "Движок не выбран");
    }

    [Fact]
    public void BuildSettingsReturnToTheListAndDiscardUnsavedEdits()
    {
        var store = new ProfileStore(root);
        store.SaveBuilds([new LocalEngineBuild { Id = "beta", Name = "Beta", Version = "b1.4" }]);
        var viewModel = new MainWindowViewModel(store) { DeveloperMode = true };
        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.SelectSettingsSectionCommand.Execute("engines");

        var build = Assert.Single(viewModel.Builds);
        viewModel.EditBuildCommand.Execute(build);
        Assert.Same(build, viewModel.SelectedEngineBuild);
        Assert.False(viewModel.IsBuildListVisible);
        viewModel.BuildName = "Unsaved";

        viewModel.SelectSettingsSectionCommand.Execute("engines");
        Assert.Null(viewModel.SelectedEngineBuild);
        Assert.True(viewModel.IsBuildListVisible);
        viewModel.EditBuildCommand.Execute(build);
        Assert.Equal("Beta", viewModel.BuildName);
        viewModel.CloseSettingsCommand.Execute(null);
        Assert.Null(viewModel.SelectedEngineBuild);
    }

    [Fact]
    public void ManualSharedBuildCanBeAssignedToAllThreeGames()
    {
        var store = new ProfileStore(root);
        store.Save(LocalEngineBuild.SupportedGameIds.Select(gameId => new GameProfile { Id = gameId, GameId = gameId, Name = gameId }));
        var viewModel = new MainWindowViewModel(store);
        viewModel.DeveloperMode = true;
        viewModel.NewBuildCommand.Execute(null);
        viewModel.BuildName = "Shared beta";
        viewModel.BuildVersion = "b1.4";
        var binaries = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        File.WriteAllText(Path.Combine(binaries, "xrEngine.exe"), "shared binary");
        viewModel.BinariesPath = binaries;

        foreach (var editor in viewModel.BuildGames)
        {
            editor.GamedataPath = Directory.CreateDirectory(Path.Combine(root, $"gamedata_{editor.GameId}")).FullName;
            editor.FsConfigPath = Path.Combine(root, $"fsgame_{editor.GameId}.ltx");
            File.WriteAllText(editor.FsConfigPath, editor.GameId);
        }
        viewModel.SaveBuildCommand.Execute(null);

        var build = Assert.Single(store.LoadBuilds());
        Assert.Equal(binaries, build.BinariesPath);
        foreach (var gameId in LocalEngineBuild.SupportedGameIds)
        {
            var files = Assert.IsType<LocalEngineGameFiles>(build.GetGameFiles(gameId));
            Assert.Equal(gameId, File.ReadAllText(files.FsConfigPath));
            Assert.Equal($"gamedata_{gameId}", Path.GetFileName(files.GamedataPath));
            viewModel.EditProfileCommand.Execute(viewModel.Profiles.Single(profile => profile.GameId == gameId));
            var choice = Assert.Single(viewModel.EngineChoices, item => item.Id == $"local:{build.Id}");
            viewModel.SelectedEngineChoice = choice.Id;
            viewModel.SaveProfileCommand.Execute(null);
        }
        Assert.All(store.Load(), profile => Assert.Equal(build.Id, profile.BuildId));
    }

    [Fact]
    public void ProfileWithoutAReleaseShowsOnlyTheEmptyState()
    {
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "cs", GameId = "cs", Name = "Чистое Небо", CreatedFromManifest = true }]);
        var viewModel = new MainWindowViewModel(store);

        viewModel.OpenProfileSettingsCommand.Execute(null);
        Assert.False(viewModel.HasProfileEngineChoices);
        Assert.Equal("Нет подходящих релизов", viewModel.ProfileEngineEmptyText.Russian);

        viewModel.OpenLocalBuildImportCommand.Execute(null);
        Assert.False(viewModel.IsLocalBuildImportOpen);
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
