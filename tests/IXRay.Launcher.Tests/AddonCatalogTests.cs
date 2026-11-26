using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class AddonCatalogTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-addon-ui-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = new() { Id = "cop", Name = "CoP", GameId = "cop" };
    private readonly PackageInfo package = new() { Id = "community.weather", Name = "Weather", SupportedGameIds = ["cop"], Versions = [new() { Version = "1.0", Platforms = [new() { GameId = "cop", Sources = [new() { Url = "https://example.test/addon.zip" }] }] }] };
    private readonly List<PackageInfo> catalog = [];
    private readonly HttpClient http;
    private TaskCompletionSource? archiveStarted;
    private TaskCompletionSource? releaseArchive;
    public AddonCatalogTests() { catalog.Add(package); http = new HttpClient(new Handler(this)); }

    [Theory]
    [InlineData("cop")]
    [InlineData("cs")]
    [InlineData("soc")]
    public async Task DownloadedAddonCanBeEnabledInAnotherCompatibleProfile(string gameId)
    {
        package.SupportedGameIds = ["cop", "cs", "soc"];
        package.Versions[0].Platforms[0].GameId = "";
        var store = new ProfileStore(root);
        var other = new GameProfile { Id = "secondary", Name = "Second profile", GameId = gameId };
        store.Save([profile, other]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        vm.SelectedProfile = vm.Profiles.First(item => item.Id == profile.Id);
        await vm.ManageAddonCommand.ExecuteAsync(Assert.Single(vm.CatalogPackages));
        var service = new AddonService(http, root);
        var first = Assert.Single(service.GetInstalled(profile));
        Assert.False(first.IsEnabled);
        Assert.NotEqual(first.Directory, first.ContentDirectory);

        vm.SelectedProfile = vm.Profiles.First(item => item.Id == other.Id);
        var available = Assert.Single(vm.CatalogPackages);
        Assert.Equal("Включить", available.ActionText.Russian);
        Assert.Contains("Скачан", available.InstalledState.Russian);
        Assert.Equal("Enable", available.ActionText.English);
        Assert.Contains("Downloaded", available.InstalledState.English);
        Assert.Empty(service.GetInstalled(other));
        await vm.ManageAddonCommand.ExecuteAsync(available);

        var second = Assert.Single(service.GetInstalled(other));
        Assert.True(second.IsEnabled);
        Assert.False(Assert.Single(service.GetInstalled(profile)).IsEnabled);
        Assert.Equal(first.ContentDirectory, second.ContentDirectory);
        Assert.False(File.Exists(Path.Combine(second.Directory, "addon.init")));
        service.Remove(profile, package.Id);
        Assert.True(File.Exists(Path.Combine(second.ContentDirectory, "addon.init")));
        Assert.True(Assert.Single(service.GetInstalled(other)).IsEnabled);
    }

    [Fact]
    public async Task TogglingAnInstalledAddonKeepsProgressHiddenAndUnchangedRowsInPlace()
    {
        var other = new PackageInfo { Id = "community.other", Name = "Other", SupportedGameIds = ["cop"] };
        catalog.Add(other);
        var store = new ProfileStore(root);
        store.Save([profile]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        var weather = vm.CatalogPackages.Single(row => row.PackageId == package.Id);
        await vm.ManageAddonCommand.ExecuteAsync(weather);

        var visible = vm.VisibleCatalog;
        var unchanged = vm.CatalogPackages.Single(row => row.PackageId == other.Id);
        var showedProgress = false;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.ShowAddonProgress) && vm.ShowAddonProgress)
                showedProgress = true;
        };

        for (var iteration = 0; iteration < 4; iteration++)
        {
            var installed = vm.CatalogPackages.Single(row => row.PackageId == package.Id);
            var command = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(installed.ActionCommand);
            await command.ExecuteAsync(installed);
            Assert.Equal(iteration % 2 == 0, vm.CatalogPackages.Single(row => row.PackageId == package.Id).IsAddonEnabled);
            Assert.Same(unchanged, vm.CatalogPackages.Single(row => row.PackageId == other.Id));
            Assert.Same(visible, vm.VisibleCatalog);
        }

        Assert.False(showedProgress);
    }

    [Fact]
    public async Task LocallyImportedAddonStaysInTheSamePositionAfterEnabling()
    {
        var store = new ProfileStore(root);
        store.Save([profile]);
        var service = new AddonService(http, root);
        foreach (var name in new[] { "Local A", "Local B", "Local C" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "sources", name)).FullName;
            File.WriteAllText(Path.Combine(folder, "addon.init"), "name: " + name);
            await service.ImportAsync(profile, folder);
        }
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        var initialOrder = vm.VisibleCatalog.Select(row => row.PackageId).ToArray();

        await vm.ToggleInstalledAddonCommand.ExecuteAsync(vm.CatalogPackages.Single(row => row.Name == "Local B"));

        Assert.True(vm.CatalogPackages.Single(row => row.Name == "Local B").IsAddonEnabled);
        Assert.Equal(initialOrder, vm.VisibleCatalog.Select(row => row.PackageId).ToArray());
    }

    [Fact]
    public async Task VersionPickerShowsNewerStcopWhenTheEngineCannotRunIt()
    {
        package.Versions[0].DisplayVersion = "3.7";
        package.Versions.Add(new()
        {
            Version = "3.8",
            EngineSupport = new() { Min = "r1.4" },
            Platforms = [new() { GameId = "cop", Sources = [new() { Url = "https://example.test/stcop38.zip" }] }]
        });
        var store = new ProfileStore(root);
        store.Save([profile]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.CatalogPackages);
        Assert.True(row.ShowAddonVersionPicker);
        Assert.Equal("3.7", row.Version);
        vm.OpenCatalogDetailsCommand.Execute(row);
        Assert.Equal("3.7", vm.SelectedAddonVersion?.Label);
        Assert.True(vm.CanApplyAddonVersion);

        vm.SelectedAddonVersion = Assert.Single(row.AvailableVersions, choice => choice.Version == "3.8");
        Assert.Equal("3.8 · IX-Ray r1.4+", vm.SelectedAddonVersion.MenuLabel);
        Assert.False(vm.CanApplyAddonVersion);
        await vm.ApplyAddonVersionCommand.ExecuteAsync(null);
        Assert.Empty(new AddonService(http, root).GetInstalled(profile));
    }

    [Fact]
    public async Task VersionPickerReplacesContentAndKeepsOneEnabledAddon()
    {
        package.Versions[0].DisplayVersion = "3.7";
        package.Versions[0].Platforms[0].Sources[0].Url = "https://example.test/stcop37.zip";
        const string branch = "refs/heads/v3.8";
        var branchCommit = new string('c', 40);
        StageGitSnapshot(branch, branchCommit,
            ("common/addon.init", "name: shared"),
            ("cop/campaign/addon.init", "name: cop"),
            ("cs/campaign/addon.init", "name: cs"));
        package.Versions.Add(new()
        {
            Version = "3.8",
            Platforms = [new() { GameId = "cop", Sources =
                [new() { Type = "git", Url = "https://github.com/team/weather.git", Ref = branch }] }]
        });
        package.Versions.Add(new()
        {
            Version = "3.9",
            SupportedGameIds = ["cs"],
            Platforms = [new() { Sources = [new() { Url = "https://example.test/stcop39.zip" }] }]
        });
        var store = new ProfileStore(root);
        store.Save([profile]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.CatalogPackages);
        Assert.Equal(new[] { "3.8", "3.7" }, row.AvailableVersions.Select(version => version.Label));
        vm.OpenCatalogDetailsCommand.Execute(row);
        vm.SelectedAddonVersion = row.AvailableVersions[1];
        await vm.ApplyAddonVersionCommand.ExecuteAsync(null);
        Assert.Equal("3.7", Assert.Single(vm.CatalogPackages).Version);

        await vm.ManageAddonCommand.ExecuteAsync(Assert.Single(vm.CatalogPackages));
        var service = new AddonService(http, root);
        var installed = Assert.Single(service.GetInstalled(profile));
        Assert.Equal("1.0", installed.Version);
        Assert.True(installed.IsEnabled);
        Assert.True(File.Exists(Path.Combine(installed.ContentDirectory, "scripts", "stcop37.script")));

        row = Assert.Single(vm.CatalogPackages);
        Assert.Contains(row.AvailableVersions, version => version.Version == "3.8" && version.IsCompatible);
        Assert.False(row.HasAddonUpdate);

        vm.SelectedAddonVersion = vm.SelectedCatalogEntry!.AvailableVersions[0];
        await vm.ApplyAddonVersionCommand.ExecuteAsync(null);
        installed = Assert.Single(service.GetInstalled(profile));
        Assert.Equal("3.8", installed.Version);
        Assert.True(installed.IsEnabled);
        Assert.False(File.Exists(Path.Combine(installed.ContentDirectory, "scripts", "stcop37.script")));
        Assert.Equal(branchCommit, installed.GitCommit);
        Assert.True(File.Exists(Path.Combine(installed.ContentDirectory, "cop", "campaign", "addon.init")));
        Assert.True(File.Exists(Path.Combine(installed.ContentDirectory, "common", "addon.init")));
        Assert.Equal("3.8", Assert.Single(vm.CatalogPackages).Version);
        Assert.False(vm.ShowApplyAddonVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitUpdateChangesOnlyTheUpdatedRowAndKeepsDetailsOpen(bool newCommit)
    {
        catalog.Add(new()
        {
            Id = "community.other", Name = "Other", SupportedGameIds = ["cop"],
            Versions = [new() { Version = "1.0", Platforms = [new() { GameId = "cop" }] }]
        });
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Type = "git";
        source.Url = "https://github.com/team/weather.git";
        source.Ref = "refs/tags/v1";
        var oldCommit = new string('a', 40);
        var latestCommit = newCommit ? new string('b', 40) : oldCommit;
        StageGitTag("v1", oldCommit);
        var store = new ProfileStore(root);
        store.Save([profile]);
        var service = new AddonService(http, root);
        await service.InstallAsync(profile, catalog, package.Id, "r1.3.6");
        if (newCommit)
        {
            StageGitTag("v2", latestCommit);
            source.Ref = "refs/tags/v2";
        }

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        var row = vm.VisibleCatalog.Single(entry => entry.PackageId == package.Id);
        vm.OpenCatalogDetailsCommand.Execute(row);
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedEventArgs>();
        vm.VisibleCatalog.CollectionChanged += (_, args) => changes.Add(args);

        await vm.UpdateGitAddonCommand.ExecuteAsync(row);

        Assert.Equal(latestCommit, Assert.Single(service.GetInstalled(profile)).GitCommit);
        Assert.Same(vm.VisibleCatalog.Single(entry => entry.PackageId == package.Id), vm.SelectedCatalogEntry);
        Assert.False(vm.SelectedCatalogEntry!.HasAddonUpdate);
        if (newCommit)
        {
            var change = Assert.Single(changes);
            Assert.Same(row, Assert.Single(change.OldItems!.Cast<CatalogEntryViewModel>()));
            Assert.Same(vm.SelectedCatalogEntry, Assert.Single(change.NewItems!.Cast<CatalogEntryViewModel>()));
        }
        else
        {
            Assert.Empty(changes);
            Assert.Same(row, vm.SelectedCatalogEntry);
        }
    }

    [Fact]
    public async Task CheckUpdatesMarksGitChangesWithoutReplacingInstalledFiles()
    {
        var store = new ProfileStore(root);
        store.Save([profile]);
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Type = "git";
        source.Url = "https://github.com/team/weather.git";
        source.Ref = "refs/tags/v1";
        var oldCommit = new string('a', 40);
        StageGitTag("v1", oldCommit);
        StageGitTag("v2", new string('b', 40));
        var service = new AddonService(http, root);
        await service.InstallAsync(profile, catalog, package.Id, "r1.3.6");

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(vm.CatalogPackages).HasAddonUpdate);

        source.Ref = "refs/tags/v2";
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.CatalogPackages);
        Assert.True(row.HasAddonUpdate);
        Assert.True(row.CanUpdateFromGit);
        Assert.Contains("1", vm.GitUpdateStatus.Russian);
        Assert.Equal(oldCommit, Assert.Single(service.GetInstalled(profile)).GitCommit);
    }

    [Fact]
    public async Task ManuallyAddedGitRepositoryIsCheckedFromAnotherProfile()
    {
        var store = new ProfileStore(root);
        var other = new GameProfile { Id = "cs", Name = "Clear Sky", GameId = "cs" };
        store.Save([profile, other]);
        var commit = new string('e', 40);
        StageGitTag("v1", commit);
        var vm = new MainWindowViewModel(store, http, http);
        vm.SelectedProfile = Assert.Single(vm.Profiles, item => item.Id == other.Id);

        await vm.ImportGitAddonCommand.ExecuteAsync(new GitAddonImportRequest("https://github.com/team/weather", "refs/tags/v1"));
        var imported = Assert.Single(vm.CatalogPackages);
        Assert.True(imported.ShowGitUpdate);
        Assert.True(imported.CanUpdateFromGit);
        Assert.False(imported.IsAddonEnabled);
        Assert.Contains("refs/tags/v1", imported.Details.Russian);

        vm.SelectedProfile = Assert.Single(vm.Profiles, item => item.Id == profile.Id);
        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("Проверено Git-источников · 1", vm.GitUpdateStatus.Russian);
        var stored = Assert.Single(new AddonService(http, root).GetInstalled(other));
        Assert.Equal(commit, stored.GitCommit);
        Assert.False(stored.IsEnabled);
    }

    private void StageGitTag(string tag, string commit)
        => StageGitSnapshot("refs/tags/" + tag, commit, ("addon.init", "cached"));

    private void StageGitSnapshot(string reference, string commit, params (string Path, string Content)[] files)
    {
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("team/weather|" + reference)));
        var cache = Path.Combine(root, "addon-git", key);
        var snapshot = Directory.CreateDirectory(Path.Combine(cache, commit)).FullName;
        foreach (var file in files)
        {
            var destination = Path.Combine(snapshot, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, file.Content);
        }
        File.WriteAllText(Path.Combine(cache, "current"), commit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledAddonRemainsManageableAfterCatalogRemovalOrWithdrawnSupport(bool withdrawSupport)
    {
        var store = new ProfileStore(root); store.Save([profile]);
        var service = new AddonService(http, root);
        await service.InstallAsync(profile, catalog, package.Id, "r1.3.6");
        service.SetEnabled(profile, catalog, package.Id, true, "r1.3.6");
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.Equal("Выключить", Assert.Single(vm.CatalogPackages).ActionText.Russian);
        if (withdrawSupport) { package.SupportedGameIds = ["cs"]; package.Versions[0].Platforms[0].GameId = "cs"; }
        else catalog.Clear();
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.CatalogPackages);
        Assert.True(row.CanManage);
        Assert.Equal("Выключить", row.ActionText.Russian);
        await vm.ManageAddonCommand.ExecuteAsync(row);
        Assert.False(Assert.Single(service.GetInstalled(profile)).IsEnabled);
        var disabled = Assert.Single(vm.CatalogPackages);
        Assert.True(disabled.CanRemove);
        await vm.RemoveAddonCommand.ExecuteAsync(disabled);
        Assert.Empty(service.GetInstalled(profile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveManifestConflictIsVisibleAndBlocksOnlyActivation(bool reverse)
    {
        var other = new PackageInfo
        {
            Id = "community.fog", Name = "Fog", SupportedGameIds = ["cop"], Versions = package.Versions
        };
        catalog.Add(other);
        (reverse ? other : package).Conflicts.Add((reverse ? package : other).Id);
        var store = new ProfileStore(root);
        store.Save([profile]);
        var service = new AddonService(http, root);
        await service.InstallAsync(profile, catalog, other.Id, "r1.3.6");

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        CatalogEntryViewModel Row(string id) => Assert.Single(vm.CatalogPackages, row => row.PackageId == id);
        Assert.Equal(other.Name, Row(package.Id).Conflicts);
        Assert.Equal(package.Name, Row(other.Id).Conflicts);
        Assert.False(Row(package.Id).HasActiveConflict);
        vm.OpenCatalogDetailsCommand.Execute(Row(package.Id));

        await vm.ManageAddonCommand.ExecuteAsync(Row(other.Id));
        Assert.True(Row(package.Id).HasActiveConflict);
        Assert.Contains(other.Name, vm.SelectedCatalogEntry?.ActiveConflictMessage.Russian);
        Assert.True(Row(package.Id).CanManage);

        vm.CatalogSearch = package.Name;
        Assert.DoesNotContain(vm.VisibleCatalog, item => item.PackageId == other.Id);
        var conflict = Assert.Single(Row(package.Id).ActiveConflicts);
        Assert.Equal(other.Name, conflict.Name);
        vm.OpenConflictingAddonCommand.Execute(conflict.PackageId);
        Assert.Equal(other.Id, vm.SelectedCatalogEntry?.PackageId);
        Assert.Equal(package.Name, vm.CatalogSearch);
        vm.CatalogSearch = "";

        await vm.ManageAddonCommand.ExecuteAsync(Row(package.Id));
        Assert.True(Row(package.Id).IsAddonInstalled);
        Assert.False(Row(package.Id).IsAddonEnabled);
        Assert.False(Row(package.Id).CanManage);

        await vm.ManageAddonCommand.ExecuteAsync(Row(other.Id));
        Assert.False(Row(package.Id).HasActiveConflict);
        Assert.True(Row(package.Id).CanManage);
        Assert.Equal(other.Name, Row(package.Id).Conflicts);
        await vm.ManageAddonCommand.ExecuteAsync(Row(package.Id));
        Assert.True(Row(package.Id).IsAddonEnabled);
    }

    [Fact]
    public async Task ImportedAddonStaysDisabledUntilManuallyEnabled()
    {
        var store = new ProfileStore(root);
        store.Save([profile]);
        var source = Path.Combine(root, "custom-addon.zip");
        File.WriteAllBytes(source, Archive(("addon.init", "test")));
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);

        await vm.ImportAddonCommand.ExecuteAsync(source);

        var service = new AddonService(http, root);
        var addon = Assert.Single(service.GetInstalled(profile));
        var active = Path.Combine(new ProfileEnvironmentService(root).GetProfileDirectory(profile), "addons");
        Assert.False(addon.IsEnabled);
        Assert.False(Directory.Exists(active));
        Assert.Contains("импортирован · выключен", vm.Status.Russian);
        var row = Assert.Single(vm.CatalogPackages, entry => entry.PackageId == addon.PackageId);
        Assert.False(row.IsAddonEnabled);
        Assert.Equal("Выключен · локально", row.InstalledState.Russian);
        Assert.Equal("Включить", row.ActionText.Russian);

        await vm.ManageAddonCommand.ExecuteAsync(row);

        Assert.True(Assert.Single(service.GetInstalled(profile)).IsEnabled);
        Assert.True(File.Exists(Path.Combine(active, addon.FolderName, "addon.init")));
    }

    [Fact]
    public async Task QuickReleaseSelectionRespectsGameAndSavesOnlyTheActiveProfileEngine()
    {
        var local = new LocalEngineBuild { Id = "local-engine", Name = "Local", Version = "d1.4" };
        var other = new GameProfile { Id = "other", Name = "Other", GameId = "cs", EngineVersionPreference = "r1.4" };
        profile.BuildId = local.Id;
        profile.GamedataPath = "custom-gamedata";
        var store = new ProfileStore(root);
        store.Save([profile, other]);
        store.SaveBuilds([local]);

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "auto", "r1.3.6", "r1.3.1", "local:local-engine" }, vm.QuickEngineVersions.Select(item => item.Id));

        Assert.Equal("auto", Assert.Single(vm.QuickEngineStandaloneChoices).Id);
        Assert.Collection(vm.QuickEngineVersionGroups, group =>
        {
            Assert.Equal("1.3", group.Title.Russian);
            Assert.Equal(new[] { "r1.3.6", "r1.3.1" }, group.Choices.Select(choice => choice.Id));
            Assert.False(group.IsCurrent);
        }, group =>
        {
            Assert.Equal("Локальные сборки", group.Title.Russian);
            Assert.Equal("local:local-engine", Assert.Single(group.Choices).Id);
            Assert.True(group.IsCurrent);
        });

        vm.SelectProfileReleaseCommand.Execute("r1.4");
        Assert.Equal(local.Id, vm.SelectedProfile?.BuildId);

        vm.ProfileName = "Unsaved editor value";
        vm.SelectProfileReleaseCommand.Execute("r1.3.1");
        var saved = Assert.Single(store.Load(), item => item.Id == profile.Id);
        Assert.Equal(profile.Name, saved.Name);
        Assert.Equal("custom-gamedata", saved.GamedataPath);
        Assert.Equal("r1.3.1", saved.EngineVersionPreference);
        Assert.Empty(saved.BuildId);
        Assert.Equal("r1.4", Assert.Single(store.Load(), item => item.Id == other.Id).EngineVersionPreference);
        Assert.Equal("r1.3.1", Assert.Single(vm.QuickEngineVersions, item => item.IsCurrent).Id);

        vm.SelectProfileReleaseCommand.Execute("auto");
        Assert.Contains("r1.3.6", vm.ActiveEngineLabel.Russian);
    }

    [Fact]
    public void ClearSkyCanSelectALocalEngineFromTheQuickMenu()
    {
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "cs", GameId = "cs" }]);
        store.SaveBuilds([
            new LocalEngineBuild { Id = "clear-sky-beta", GameId = "cs", Version = "b1.4" },
            new LocalEngineBuild { Id = "cop-beta", GameId = "cop", Version = "b1.4" }
        ]);
        var vm = new MainWindowViewModel(store, http, http);
        Assert.False(vm.LaunchProfileCommand.CanExecute(null));

        var beta = Assert.Single(vm.QuickEngineVersions);
        Assert.Equal("local:clear-sky-beta", beta.Id);
        vm.SelectProfileReleaseCommand.Execute(beta.Id);

        Assert.True(Assert.Single(vm.QuickEngineVersions).IsCurrent);
        Assert.True(vm.LaunchProfileCommand.CanExecute(null));
        Assert.Equal("clear-sky-beta", Assert.Single(store.Load()).BuildId);
    }

    [Fact]
    public async Task PrimaryButtonGuidesUnconfiguredShadowOfChernobyl()
    {
        var store = new ProfileStore(root);
        store.Save([new GameProfile { Id = "soc", GameId = "soc", Name = "Тень Чернобыля" }]);
        var vm = new MainWindowViewModel(store, http, http);
        vm.DeveloperMode = true;

        Assert.Equal("ДОБАВИТЬ ДВИЖОК", vm.LaunchButtonText.Russian);
        await vm.RunPrimaryProfileActionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBuildSettings);
        Assert.False(vm.IsProfileEditorOpen);

        store.SaveBuilds([new LocalEngineBuild { Id = "universal", GameFiles = new() { ["soc"] = new("", "") } }]);
        vm = new MainWindowViewModel(store, http, http);
        Assert.Equal("НАСТРОИТЬ ПРОФИЛЬ", vm.LaunchButtonText.Russian);
        await vm.RunPrimaryProfileActionCommand.ExecuteAsync(null);
        Assert.True(vm.IsProfileEditorOpen);
        Assert.Equal("soc", vm.EditingProfile?.Id);
        Assert.Empty(vm.GamePath);
    }

    [Fact]
    public async Task PrimaryButtonOpensTheAssignedBuildWhenItsSharedBinariesAreMissing()
    {
        var store = new ProfileStore(root);
        var missingBin = Directory.CreateDirectory(Path.Combine(root, "missing-bin")).FullName;
        var workingBin = Directory.CreateDirectory(Path.Combine(root, "working-bin")).FullName;
        File.WriteAllText(Path.Combine(workingBin, "xrEngine.exe"), "");
        var config = Path.Combine(workingBin, "fsgame.ltx");
        File.WriteAllText(config, "$app_data_root$ = true|false|_appdata_ixray_\n$game_data$ = false|true|$fs_root$|gamedata");
        store.Save([new GameProfile { Id = "cs", GameId = "cs", Name = "Чистое Небо", BuildId = "beta", GamePath = workingBin }]);
        store.SaveBuilds([
            new LocalEngineBuild { Id = "working", Name = "Working", BinariesPath = workingBin, GameFiles = new() { ["cs"] = new("", "") } },
            new LocalEngineBuild { Id = "beta", Name = "Beta", BinariesPath = missingBin, GameFiles = new() { ["cs"] = new(workingBin, config) } }
        ]);
        var vm = new MainWindowViewModel(store, http, http);
        vm.DeveloperMode = true;

        Assert.Equal("НАСТРОИТЬ ДВИЖОК", vm.LaunchButtonText.Russian);
        await vm.RunPrimaryProfileActionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBuildSettings);
        Assert.Equal("beta", vm.SelectedEngineBuild?.Id);
        Assert.Contains(missingBin, vm.Status.Russian);
        Assert.Equal("beta", Assert.Single(store.Load()).BuildId);

        File.WriteAllText(Path.Combine(missingBin, "xrEngine.exe"), "");
        Assert.Contains("ЗАПУСТИТЬ", vm.LaunchButtonText.Russian);
    }

    [Theory]
    [InlineData("gamedata")]
    [InlineData("ltx")]
    [InlineData("missing-folder")]
    public async Task IncompleteLocalBuildCanBeConfiguredWithoutFlashingLaunchProgress(string missing)
    {
        var data = Path.Combine(root, "data");
        var store = new ProfileStore(data);
        var game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var gamedata = Path.Combine(root, "gamedata");
        if (missing != "missing-folder") Directory.CreateDirectory(gamedata);
        var ltx = Path.Combine(root, "fsgame.ltx");
        File.WriteAllText(ltx, "$app_data_root$ = true|false|_appdata_ixray_\n$game_data$ = false|true|$fs_root$|gamedata");
        File.WriteAllText(Path.Combine(bin, "xrEngine.exe"), "");
        store.Save([new GameProfile { Id = "cop", GameId = "cop", BuildId = "beta", GamePath = game }]);
        store.SaveBuilds([new LocalEngineBuild { Id = "beta", BinariesPath = bin, GameFiles = new()
        {
            ["cop"] = new(missing == "gamedata" ? "" : gamedata, missing == "ltx" ? "" : ltx)
        } }]);
        var vm = new MainWindowViewModel(store, http, http) { DeveloperMode = true };
        var showedPreparation = false;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.IsPreparingGame) && vm.IsPreparingGame)
                showedPreparation = true;
        };

        for (var attempt = 0; attempt < 3; attempt++)
            await vm.RunPrimaryProfileActionCommand.ExecuteAsync(null);

        Assert.False(showedPreparation);
        Assert.Equal("НАСТРОИТЬ ДВИЖОК", vm.LaunchButtonText.Russian);
        Assert.True(vm.IsBuildEditorOpen);
        Assert.Equal("beta", vm.SelectedEngineBuild?.Id);
        Assert.Contains(missing == "ltx" ? "LTX" : "геймдат", vm.Status.Russian, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(data, "profiles", "cop", "launch.log")));
    }

    [Fact]
    public async Task SaveListFollowsTheEngineSelectedInTheSameProfile()
    {
        var store = new ProfileStore(root);
        var build = new LocalEngineBuild { Id = "default-build", GameId = "cop", Version = "d1.4" };
        var release = new IXRay.Launcher.Core.Engine.EngineRelease("r1.3.6", "1.3.6", "cop", "engine.zip", "https://example.test/engine.zip");
        store.Save([profile]);
        store.SaveBuilds([build]);
        WriteSave(new ProfileSaves(root), "legacy");
        WriteSave(new ProfileSaves(root, ProfileEngineScope.ForEngine(profile, release, null)), "release");
        WriteSave(new ProfileSaves(root, ProfileEngineScope.ForEngine(profile, null, build)), "local");

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.True(vm.HasLegacySaves);
        var releaseSave = Assert.Single(vm.ProfileSaveFiles);
        Assert.Equal("release", releaseSave.Name);

        vm.SelectProfileReleaseCommand.Execute("local:" + build.Id);
        Assert.Equal("local", Assert.Single(vm.ProfileSaveFiles).Name);
        Assert.False(vm.LaunchProfileCommand.CanExecute(releaseSave));

        vm.SelectProfileReleaseCommand.Execute("r1.3.6");
        Assert.Equal(releaseSave, Assert.Single(vm.ProfileSaveFiles));

        void WriteSave(ProfileSaves saves, string name)
            => File.WriteAllText(Path.Combine(saves.EnsureDirectory(profile), name + ".scop"), "fixture");
    }

    [Fact]
    public async Task PrimaryButtonDownloadsOnlyTheSelectedReleaseAndThenOffersLaunch()
    {
        profile.GamePath = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var store = new ProfileStore(root);
        store.Save([profile]);
        var vm = new MainWindowViewModel(store, http, http, http);
        Assert.False(vm.LaunchProfileCommand.CanExecute(null));
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.True(vm.LaunchProfileCommand.CanExecute(null));
        Assert.Equal("СКАЧАТЬ", vm.LaunchButtonText.Russian);

        vm.SelectProfileReleaseCommand.Execute("r1.3.1");
        archiveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseArchive = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var download = vm.LaunchProfileCommand.ExecuteAsync(null);
        try
        {
            await archiveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("СКАЧИВАНИЕ…", vm.LaunchButtonText.Russian);
            Assert.False(vm.LaunchProfileCommand.CanExecute(null));
        }
        finally
        {
            releaseArchive.TrySetResult();
            await download;
        }

        Assert.True(File.Exists(Path.Combine(root, "engines", "r1.3.1-cop", "bin", "xrEngine.exe")));
        Assert.Contains("ЗАПУСТИТЬ", vm.LaunchButtonText.Russian);
        Assert.False(vm.IsGameRunning);
        Assert.False(vm.IsSettingsOpen);
        Assert.False(Directory.Exists(new ProfileEnvironmentService(root).GetProfileDirectory(profile)));

        vm.SelectProfileReleaseCommand.Execute("auto");
        Assert.Equal("СКАЧАТЬ", vm.LaunchButtonText.Russian);
        vm.SelectProfileReleaseCommand.Execute("r1.3.1");
        Assert.Contains("ЗАПУСТИТЬ", vm.LaunchButtonText.Russian);
    }

    [Fact]
    public void QuickVersionsKeepsAnExistingCachedEnginePinned()
    {
        profile.ActionsEngine = new(new string('a', 64), 42, "abcdef1", "d1.4");
        var store = new ProfileStore(root);
        store.Save([profile]);
        var vm = new MainWindowViewModel(store, http, http);

        Assert.Empty(vm.QuickEngineVersions);
        vm.SelectProfileReleaseCommand.Execute("auto");
        Assert.Equal(profile.ActionsEngine, Assert.Single(store.Load()).ActionsEngine);
    }

    [Fact]
    public async Task PackageFilterUsesActiveProfileAndCurrentAddonState()
    {
        var other = new GameProfile { Id = "cs", Name = "Clear Sky", GameId = "cs" };
        var store = new ProfileStore(root);
        store.Save([profile, other]);
        var service = new AddonService(http, root);
        const string gitBranch = "refs/heads/main";
        var archiveVersion = package.Versions[0];
        package.Versions[0] = new()
        {
            Version = archiveVersion.Version,
            Platforms = [new() { GameId = "cop", Sources = [new() { Type = "git", Url = "https://github.com/team/weather.git", Ref = gitBranch }] }]
        };
        StageGitSnapshot(gitBranch, new string('a', 40), ("addon.init", "installed"));
        await service.InstallAsync(profile, catalog, package.Id, "r1.3.6");
        StageGitSnapshot(gitBranch, new string('b', 40), ("addon.init", "updated"));
        catalog.Add(new()
        {
            Id = "unsupported", Name = "Unsupported", SupportedGameIds = ["cop"],
            EngineSupport = new() { Min = "9.0" }, Versions = [package.Versions[0]]
        });
        catalog.Add(new() { Id = "new", Name = "New", SupportedGameIds = ["cop"], Versions = [archiveVersion] });

        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.VisibleCatalog.Count());

        vm.SelectedPackageFilter = CatalogPackageFilter.Updates;
        Assert.Equal(package.Id, Assert.Single(vm.VisibleCatalog).PackageId);
        vm.SelectedPackageFilter = CatalogPackageFilter.Unsupported;
        Assert.Equal("unsupported", Assert.Single(vm.VisibleCatalog).PackageId);
        vm.SelectedPackageFilter = CatalogPackageFilter.NotDownloaded;
        Assert.Equal("new", Assert.Single(vm.VisibleCatalog).PackageId);
        vm.SelectedPackageFilter = CatalogPackageFilter.Downloaded;
        var downloaded = Assert.Single(vm.VisibleCatalog);
        Assert.Equal(package.Id, downloaded.PackageId);

        await vm.ManageAddonCommand.ExecuteAsync(downloaded);
        Assert.Empty(vm.VisibleCatalog);
        Assert.True(vm.ShowEmptyContent);
        vm.SelectedPackageFilter = CatalogPackageFilter.Enabled;
        Assert.Equal(package.Id, Assert.Single(vm.VisibleCatalog).PackageId);

        vm.SelectedPackageFilter = CatalogPackageFilter.All;
        vm.SelectedProfile = other;
        Assert.Empty(vm.VisibleCatalog);
        vm.SelectedProfile = profile;
        Assert.Equal(3, vm.VisibleCatalog.Count());
    }

    [Fact]
    public async Task PackageDetailsFollowInstallAndToggleThenCloseOnProfileChange()
    {
        var other = new GameProfile { Id = "other", Name = "Другой профиль", GameId = "cop" };
        var store = new ProfileStore(root);
        store.Save([profile, other]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);

        vm.OpenCatalogDetailsCommand.Execute(Assert.Single(vm.CatalogPackages));
        var available = Assert.IsType<CatalogEntryViewModel>(vm.SelectedCatalogEntry);
        Assert.Equal("Скачать", available.ActionText.Russian);
        await vm.ManageAddonCommand.ExecuteAsync(available);

        var installed = Assert.IsType<CatalogEntryViewModel>(vm.SelectedCatalogEntry);
        Assert.Equal(available.PackageId, installed.PackageId);
        Assert.Equal("Включить", installed.ActionText.Russian);
        Assert.True(installed.CanRemove);
        await vm.ManageAddonCommand.ExecuteAsync(installed);

        var enabled = Assert.IsType<CatalogEntryViewModel>(vm.SelectedCatalogEntry);
        Assert.Equal("Выключить", enabled.ActionText.Russian);
        Assert.False(enabled.ShowRemove);

        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == other.Id);
        Assert.Null(vm.SelectedCatalogEntry);
        Assert.False(vm.HasCatalogDetails);
    }

    [Fact]
    public async Task SwitchingProfilesDuringDownloadKeepsInstallationInOriginalProfile()
    {
        var second = new GameProfile { Id = "second", Name = "Second", GameId = "cop" };
        var store = new ProfileStore(root); store.Save([profile, second]);
        var vm = new MainWindowViewModel(store, http, http);
        await vm.RefreshCatalogCommand.ExecuteAsync(null);
        archiveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseArchive = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = vm.ManageAddonCommand.ExecuteAsync(Assert.Single(vm.CatalogPackages));
        await archiveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == second.Id);
        releaseArchive.SetResult();
        await operation;
        var service = new AddonService(http, root);
        Assert.Single(service.GetInstalled(profile));
        Assert.Empty(service.GetInstalled(second));
        Assert.False(vm.IsAddonBusy);
    }
    private static byte[] Archive(params (string Path, string Content)[] files)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(file.Path).Open());
                writer.Write(file.Content);
            }
        return data.ToArray();
    }
    private sealed class Handler(AddonCatalogTests owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "example.test")
            {
                owner.archiveStarted?.TrySetResult();
                if (owner.releaseArchive is not null) await owner.releaseArchive.Task.WaitAsync(token);
                var archive = request.RequestUri.AbsolutePath == "/old.zip"
                    ? Archive(("bin/xrEngine.exe", "engine"), ("fsgame.ltx", "config"), ("gamedata/test.ltx", "data"))
                    : request.RequestUri.AbsolutePath == "/stcop37.zip"
                        ? Archive(("addon.init", "addon"), ("scripts/stcop37.script", "payload"))
                        : Archive(("addon.init", "addon"));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
            }
            var fileName = request.RequestUri.AbsolutePath.Split('/').Last();
            var json = fileName switch
            {
                "platforms.json" => """{"platforms":[{"id":"cop","name":"CoP"}]}""",
                "packages.json" => JsonSerializer.Serialize(new PackagesRoot { Official = owner.catalog }),
                "builds.json" => """{"builds":[]}""",
                _ => """
                [
                    {"tag_name":"r1.3.6","assets":[{"name":"ixray-1.6-r1.3.6-engine-x64-game-cop.zip","browser_download_url":"https://example.test/engine.zip"}]},
                    {"tag_name":"r1.3.1","assets":[{"name":"ixray-1.6-r1.3.1-engine-x64-game.zip","browser_download_url":"https://example.test/old.zip"}]},
                    {"tag_name":"r1.2.9","assets":[{"name":"ixray-1.6-r1.2.9-engine-x64-game-cop.zip","browser_download_url":"https://example.test/unsupported.zip"}]},
                    {"tag_name":"r1.4","assets":[{"name":"ixray-1.6-r1.4-engine-x64-game-cs.zip","browser_download_url":"https://example.test/cs.zip"},{"name":"ixray-1.6-r1.4-engine-x64-game-soc.zip","browser_download_url":"https://example.test/soc.zip"}]}
                ]
                """
            };
            if (fileName.EndsWith(".json")) json = JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
    public void Dispose() { http.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
