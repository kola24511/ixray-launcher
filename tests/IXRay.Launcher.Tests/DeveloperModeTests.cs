using IXRay.Launcher.Core;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class DeveloperModeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-dev-mode-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void ModePersistsAndUnlocksTheEngineSettingsSection()
    {
        var store = new ProfileStore(root);
        var viewModel = new MainWindowViewModel(store);
        Assert.False(viewModel.DeveloperMode);
        viewModel.SelectSettingsSectionCommand.Execute("engines");
        Assert.True(viewModel.IsGeneralSettings);

        viewModel.DeveloperMode = true;
        var restarted = new MainWindowViewModel(store);
        Assert.True(restarted.DeveloperMode);
        restarted.SelectSettingsSectionCommand.Execute("engines");
        Assert.True(restarted.IsBuildSettings);
        restarted.SelectSettingsSectionCommand.Execute("GitHub Actions");
        Assert.True(restarted.IsBuildSettings);

        restarted.DeveloperMode = false;
        Assert.True(restarted.IsGeneralSettings);
        Assert.False(new MainWindowViewModel(store).DeveloperMode);
    }

    [Fact]
    public void ExistingLocalEngineAndActionsLinkAreKeptWithModeOff()
    {
        const string run = "https://github.com/ixray-team/ixray-1.6-stcop/actions/runs/123";
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "test", Name = "Test", BuildId = "assigned", WorkflowRunUrl = run }]);
        store.SaveBuilds([
            new LocalEngineBuild { Id = "assigned", Name = "Nightly", Version = "d1.4" },
            new LocalEngineBuild { Id = "other", Name = "Other build", Version = "d1.5" }
        ]);

        var viewModel = new MainWindowViewModel(store);
        viewModel.OpenProfileSettingsCommand.Execute(null);
        Assert.Contains(viewModel.EngineChoices, choice => choice.Id == "local:assigned");
        Assert.Contains(viewModel.EngineChoices, choice => choice.Id == "local:other");
        Assert.Contains("d1.4", viewModel.ActiveEngineLabel.Russian);

        viewModel.ProfileName = "Renamed";
        viewModel.SaveProfileCommand.Execute(null);
        var saved = Assert.Single(store.Load());
        Assert.Equal("Renamed", saved.Name);
        Assert.Equal("assigned", saved.BuildId);
        Assert.Equal(run, saved.WorkflowRunUrl);

        viewModel.DeveloperMode = true;
        Assert.Contains(viewModel.EngineChoices, choice => choice.Id == "local:other");
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
