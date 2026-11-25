using System.Runtime.InteropServices;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Packages;

public sealed class AddonServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-addon-service-tests", Guid.NewGuid().ToString("N"));
    private readonly HttpClient http;
    private int downloads;
    private readonly List<PackageInfo> catalog = [];
    private GameProfile Profile(string id = "cop", string gameId = "cop") => new() { Id = id, GameId = gameId };
    private AddonService Service => new(http, root);
    public AddonServiceTests() => http = AddonCacheTests.Client(_ => { downloads++; return AddonCacheTests.Zip(("addon.init", "addon"), ("configs/test.ltx", "original")); });
    private PackageInfo Add(string id = "community.weather")
    {
        var package = AddonCacheTests.Package(id); package.FolderName = id[(id.IndexOf('.') + 1)..]; catalog.Add(package); return package;
    }
    private Task<InstalledAddon> Install(string id = "community.weather", GameProfile? profile = null)
        => Service.InstallAsync(profile ?? Profile(), catalog, id, "r1.3.6");
    private string Active(string folder) => Path.Combine(root, "profiles", "cop", "addons", folder);
    private void Manual(string folder) { Directory.CreateDirectory(Active(folder)); File.WriteAllText(Path.Combine(Active(folder), "addon.init"), "manual"); }

    [Fact]
    public async Task InstallEnableDisableRemovePreservesManualFilesAndCachedPayload()
    {
        Add(); Manual("unrelated");
        var installed = await Install();
        Assert.False(installed.IsEnabled);
        Assert.False(Directory.Exists(Active("weather")));
        Service.SetEnabled(Profile(), catalog, installed.PackageId, true, "r1.3.6");
        Assert.True(Assert.Single(Service.GetInstalled(Profile())).IsEnabled);
        File.WriteAllText(Path.Combine(Active("weather"), "configs/test.ltx"), "profile-edit");
        Service.SetEnabled(Profile(), catalog, installed.PackageId, false, "r1.3.6");
        Assert.False(Assert.Single(Service.GetInstalled(Profile())).IsEnabled);
        Service.SetEnabled(Profile(), catalog, installed.PackageId, true, "r1.3.6");
        Assert.Equal("profile-edit", File.ReadAllText(Path.Combine(Active("weather"), "configs/test.ltx")));
        Service.SetEnabled(Profile(), catalog, installed.PackageId, false, "r1.3.6");
        Service.Remove(Profile(), installed.PackageId);
        Assert.Empty(Service.GetInstalled(Profile()));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(Active("unrelated"), "addon.init")));
        var again = await Install();
        Assert.Equal(1, downloads);
        Assert.Equal("original", File.ReadAllText(Path.Combine(again.Directory, "configs/test.ltx")));
    }

    [Fact]
    public async Task LocalImportSupportsSevenZipArchives()
    {
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "weather.7Z");
        File.WriteAllBytes(source, AddonCacheTests.SevenZipFixture());

        var progress = new ImportProgress();
        var addon = await Service.ImportAsync(Profile(), source, progress: progress);

        Assert.Contains(progress.Updates, update => update.Percent == 0);
        Assert.Contains(progress.Updates, update => update.Percent == 100);
        Assert.Equal("weather", addon.FolderName);
        Assert.Equal("verified 7z", File.ReadAllText(Path.Combine(addon.Directory, "addon.init")));
        Assert.False(addon.IsEnabled);
        Assert.True(File.Exists(source));
    }

    [Theory]
    [InlineData("../any.txt", "N3q8ryccAAOdO2FEFgAAAAAAAABsAAAAAAAAABzsF/AAOxlKq0CL4pO+kHXl9ddk//+nBgAAAQQGAAEJFgAHCwEAASMDAQEFXQAAgAAMCwAICgF5d75hAAAFAREXAC4ALgAvAGEAbgB5AC4AdAB4AHQAAAAUCgEA9osEiFV33QESCgEAb3gEiFV33QETCgEA9osEiFV33QEVBgEAIIC2gQAA")]
    [InlineData("CONIN$.txt", "N3q8ryccAANWsfptFgAAAAAAAABsAAAAAAAAAM9T/90AOxlKq0CL4pO+kHXl9ddk//+nBgAAAQQGAAEJFgAHCwEAASMDAQEFXQAAgAAMCwAICgF5d75hAAAFAREXAEMATwBOAEkATgAkAC4AdAB4AHQAAAAUCgEA9osEiFV33QESCgEAb3gEiFV33QETCgEA9osEiFV33QEVBgEAIIC2gQAA")]
    [InlineData("a.txt:tail", "N3q8ryccAAMmXRNGFgAAAAAAAABsAAAAAAAAAObSWEkAOxlKq0CL4pO+kHXl9ddk//+nBgAAAQQGAAEJFgAHCwEAASMDAQEFXQAAgAAMCwAICgF5d75hAAAFAREXAGEALgB0AHgAdAA6AHQAYQBpAGwAAAAUCgEA9osEiFV33QESCgEAb3gEiFV33QETCgEA9osEiFV33QEVBgEAIIC2gQAA")]
    public async Task LocalSevenZipRejectsUnsafeEntryNames(string entryName, string archive)
    {
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "invalid.7z");
        File.WriteAllBytes(source, Convert.FromBase64String(archive));

        var error = await Assert.ThrowsAsync<IOException>(() => Service.ImportAsync(Profile(), source));

        Assert.Contains("Недопустимое", error.Message);
        Assert.Contains(entryName.Split('/')[0], error.Message);
        Assert.Empty(Directory.EnumerateFiles(root, "any.txt", SearchOption.AllDirectories));
        Assert.Empty(Service.GetInstalled(Profile()));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "profiles", "cop", "inactive-addons")));
    }

    [Fact]
    public async Task NativeSevenZipRejectsUnixLinkEntries()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.X86))
            return;
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "link.7z");
        // Same fixture as the valid archive, with a Unix symlink mode in its attributes.
        File.WriteAllBytes(source, Convert.FromBase64String(
            "N3q8ryccAAOxsYVBFgAAAAAAAABsAAAAAAAAACwnUBEAOxlKq0CL4pO+kHXl9ddk//+nBgAAAQQGAAEJFgAHCwEAASMDAQEFXQAAgAAMCwAICgF5d75hAAAFAREXAGEAZABkAG8AbgAuAGkAbgBpAHQAAAAUCgEA9osEiFV33QESCgEAb3gEiFV33QETCgEA9osEiFV33QEVBgEAIID/oQAA"));

        var error = await Assert.ThrowsAsync<IOException>(() => Service.ImportAsync(Profile(), source));

        Assert.Contains("Недопустимая ссылка", error.Message);
        Assert.Empty(Service.GetInstalled(Profile()));
    }

    [Fact]
    public async Task CorruptLocalSevenZipIsReportedWithoutInstallingAnAddon()
    {
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "broken.7z");
        File.WriteAllText(source, "not an archive");

        await Assert.ThrowsAnyAsync<IOException>(() => Service.ImportAsync(Profile(), source));

        Assert.Empty(Service.GetInstalled(Profile()));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "profiles", "cop", "inactive-addons")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalImportUsesProfileCopyAndRejectsDuplicateFolder(bool fromZip)
    {
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, fromZip ? "weather-release.zip" : "weather");
        if (fromZip)
            File.WriteAllBytes(source, AddonCacheTests.Zip(("release/weather/addon.init", "test")));
        else
        {
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "addon.init"), "test");
        }

        var imported = await Service.ImportAsync(Profile(), source);
        Assert.Equal("weather", imported.FolderName);
        Assert.Equal(InstalledAddon.LocalOrigin, imported.Origin);
        Assert.False(imported.IsEnabled);
        Assert.Empty(Service.GetInstalled(Profile("other")));
        await Assert.ThrowsAsync<IOException>(() => Service.ImportAsync(Profile(), source));

        Service.SetEnabled(Profile(), catalog, imported.PackageId, true, "r1.3.6");
        Assert.Equal("test", File.ReadAllText(Path.Combine(Active("weather"), "addon.init")));
        Service.ValidateForLaunch(Profile(), "r1.3.6");
        Service.SetEnabled(Profile(), catalog, imported.PackageId, false, "r1.3.6");
        Service.Remove(Profile(), imported.PackageId);
        Assert.Empty(Service.GetInstalled(Profile()));
        Assert.True(fromZip ? File.Exists(source) : File.Exists(Path.Combine(source, "addon.init")));
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task LocalImportPreservesUnmanagedAddonAndRejectsArchiveTraversal()
    {
        Manual("weather");
        var source = Path.Combine(root, "weather.zip");
        File.WriteAllBytes(source, AddonCacheTests.Zip(("addon.init", "replacement")));
        await Assert.ThrowsAsync<IOException>(() => Service.ImportAsync(Profile(), source));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(Active("weather"), "addon.init")));

        File.WriteAllBytes(source, AddonCacheTests.Zip(("addon.init", "replacement"), ("../escaped.txt", "escape")));
        await Assert.ThrowsAsync<IOException>(() => Service.ImportAsync(Profile(), source));
        Assert.Empty(Service.GetInstalled(Profile()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "profiles", "cop", "inactive-addons")));
    }

    [Fact]
    public async Task ManualFolderCollisionIsNeverOverwritten()
    {
        Add(); Manual("weather"); await Install();
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.3.6"));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(Active("weather"), "addon.init")));
        Assert.False(Assert.Single(Service.GetInstalled(Profile())).IsEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictsInEitherDirectionPreventActivation(bool reverse)
    {
        var first = Add("community.first"); var second = Add("community.second");
        (reverse ? second : first).Conflicts.Add((reverse ? first : second).Id);
        await Install(first.Id); await Install(second.Id);
        Service.SetEnabled(Profile(), catalog, first.Id, true, "r1.3.6");
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, second.Id, true, "r1.3.6"));
        Assert.Single(Service.GetInstalled(Profile()), a => a.IsEnabled);
    }

    [Fact]
    public async Task ManualConflictingAddonIsDetectedByNaturalFolderName()
    {
        var first = Add("community.first"); var second = Add("community.second");
        second.Conflicts.Add(first.Id);
        Manual("second"); await Install(first.Id);
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, first.Id, true, "r1.3.6"));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(Active("second"), "addon.init")));
    }

    [Fact]
    public async Task DependenciesMustBeEnabledAndCannotBeDisabledUnderDependents()
    {
        var dependent = Add("community.dependent"); var dependency = Add("community.base");
        dependent.Versions[0].Platforms[0].Dependencies.Add(dependency.Id);
        await Install(dependent.Id);
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, dependent.Id, true, "r1.3.6"));
        await Install(dependency.Id);
        Service.SetEnabled(Profile(), catalog, dependency.Id, true, "r1.3.6");
        Service.SetEnabled(Profile(), catalog, dependent.Id, true, "r1.3.6");
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, dependency.Id, false, "r1.3.6"));
    }

    [Fact]
    public async Task EngineChangeBlocksActivationAndLaunch()
    {
        Add(); await Install();
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.2"));
        Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.3.6");
        Assert.Throws<IOException>(() => Service.ValidateForLaunch(Profile(), "r1.2"));
        Assert.Throws<IOException>(() => Service.Remove(Profile(), "community.weather"));
    }

    [Fact]
    public async Task SharedPlatformUsesOneDownloadButEachProfileOwnsItsFiles()
    {
        Add(); await Install(); await Install(profile: Profile("cs", "cs"));
        Assert.Equal(1, downloads);
        Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.3.6");
        Assert.False(Assert.Single(Service.GetInstalled(Profile("cs", "cs"))).IsEnabled);
        Assert.NotEqual(Assert.Single(Service.GetInstalled(Profile())).Directory, Assert.Single(Service.GetInstalled(Profile("cs", "cs"))).Directory);
    }

    [Fact]
    public async Task InstalledAddonReferenceMustPointInsideAnAddonCache()
    {
        var package = Add();
        var installed = await Service.InstallAsync(Profile(), catalog, package.Id, "r1.3.6", sharedPayload: true);
        var receipt = Path.Combine(installed.Directory, AddonService.ReceiptName);
        File.WriteAllText(receipt, System.Text.Json.JsonSerializer.Serialize(
            installed with { SharedPayload = "profiles/other/addons/weather" }));

        var error = Assert.Throws<IOException>(() => Service.GetInstalled(Profile()));
        Assert.Contains("кэш аддона", error.Message);
    }

    [Fact]
    public async Task ActiveProfileLeaseBlocksInstallationBeforeDownload()
    {
        Add(); using var lease = ProfileLaunchLease.Acquire(root, Profile());
        await Assert.ThrowsAsync<IOException>(() => Install());
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task CancelledInstallationDoesNotRegisterPartialAddon()
    {
        Add(); using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.InstallAsync(Profile(), catalog, "community.weather", "r1.3.6",
            new CancelAtCopy(cancellation), cancellation.Token));
        Assert.Empty(Service.GetInstalled(Profile()));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VersionSwitchReportsCopyProgressAndKeepsTheOldVersionIfCancelled(bool cancel)
    {
        var package = Add();
        var installed = await Install();
        Service.SetEnabled(Profile(), catalog, installed.PackageId, true, "r1.3.6");
        package.Versions.Add(new() { Version = "2.0", Platforms = package.Versions[0].Platforms });
        using var cancellation = new CancellationTokenSource();
        var progress = new ImportProgress(update =>
        {
            if (cancel && IsCopy(update) && update.Percent > 0) cancellation.Cancel();
        });

        var operation = Service.InstallAsync(Profile(), catalog, package.Id, "r1.3.6", progress,
            cancellation.Token, requestedVersion: "2.0");

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        else
            await operation;

        var copies = progress.Updates.Where(IsCopy).ToArray();
        Assert.NotEmpty(copies);
        if (!cancel) Assert.Equal(100, copies[^1].Percent);
        var active = Assert.Single(Service.GetInstalled(Profile()));
        Assert.True(active.IsEnabled);
        Assert.Equal(cancel ? "1.0" : "2.0", active.Version);

        static bool IsCopy(LaunchProgress update)
            => update.Message.StartsWith("Копирование файлов аддона", StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyManualAliasIsNotDuplicatedUnderAnotherFolderName()
    {
        Add(); Manual("community.weather"); await Install();
        Assert.Throws<IOException>(() => Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.3.6"));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(Active("community.weather"), "addon.init")));
    }

    [Fact]
    public async Task LaunchRejectsIncompatibleAddonBeforeDownloadingEngine()
    {
        Add(); await Install(); Service.SetEnabled(Profile(), catalog, "community.weather", true, "r1.3.6");
        var release = new IXRay.Launcher.Core.Engine.EngineRelease("r1.2", "1.2", "cop", "engine.zip", "https://example.test/engine.zip");
        var exception = await Assert.ThrowsAsync<IOException>(() => new GameLaunchService(http, root).StartAsync(Profile(), release, null));
        Assert.Contains("несовместим", exception.Message);
        Assert.Equal(1, downloads);
    }
    [Fact]
    public async Task LockedRemovalPreservesReceiptAndCanBeRetriedAfterUnlock()
    {
        Add(); var installed = await Install();
        using (var locked = new FileStream(Path.Combine(installed.Directory, "configs/test.ltx"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() => Service.Remove(Profile(), installed.PackageId));
            Assert.Single(Service.GetInstalled(Profile()));
            Assert.True(File.Exists(Path.Combine(installed.Directory, AddonService.ReceiptName)));
        }
        Service.Remove(Profile(), installed.PackageId);
        Assert.Empty(Service.GetInstalled(Profile()));
    }
    private sealed class ImportProgress(Action<LaunchProgress>? onReport = null) : IProgress<LaunchProgress>
    {
        public List<LaunchProgress> Updates { get; } = [];
        public void Report(LaunchProgress value)
        {
            Updates.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class CancelAtCopy(CancellationTokenSource cancellation) : IProgress<LaunchProgress>
    { public void Report(LaunchProgress update) { if (update.Message == "Подготовка аддона профиля") cancellation.Cancel(); } }
    public void Dispose() { http.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
