using System.Text.Json;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Tests.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Collections;

public sealed class CollectionServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-collection-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = CollectionPlannerTests.Profile;
    private readonly List<PackageInfo> catalog = [];
    private readonly HttpClient http;
    private int downloads;
    private string? brokenPackage;
    private CollectionService Service => new(http, root);
    private AddonService Addons => new(http, root);
    private string ProfileRoot => Path.Combine(root, "profiles", profile.Id);
    private string Active(string name) => Path.Combine(ProfileRoot, "addons", name);
    public CollectionServiceTests() => http = AddonCacheTests.Client(request =>
    {
        downloads++;
        if (brokenPackage is not null && request.RequestUri!.AbsolutePath.Contains(brokenPackage)) throw new HttpRequestException("download failed");
        return AddonCacheTests.Zip(("addon.init", request.RequestUri!.AbsolutePath), ("configs/test.ltx", "original"));
    });
    private PackageInfo Add(string id, params string[] versions)
    { var package = CollectionPlannerTests.Package(id, versions.Length == 0 ? ["1.0"] : versions); catalog.Add(package); return package; }
    private Task<InstalledCollection> Install(BuildInfo build, IProgress<LaunchProgress>? progress = null, CancellationToken token = default)
        => Service.InstallAsync(profile, build, "1.0", catalog, "r1.3.6", progress, token);
    private void Manual(string folder)
    { Directory.CreateDirectory(Active(folder)); File.WriteAllText(Path.Combine(Active(folder), "addon.init"), "manual-data"); }

    [Fact]
    public async Task InstallsExactVersionsWithDependenciesAndPreservesManualAddons()
    {
        var a = Add("community.a", "1.0", "2.0"); var b = Add("community.b"); var extra = Add("community.extra");
        a.Versions[0].Platforms[0].Dependencies.Add(b.Id);
        await Addons.InstallAsync(profile, catalog, extra.Id, "r1.3.6"); Addons.SetEnabled(profile, catalog, extra.Id, true, "r1.3.6");
        Manual("custom");
        var receipt = await Install(CollectionPlannerTests.Build((a.Id, "1.0")));
        var installed = Addons.GetInstalled(profile);
        Assert.Equal(3, installed.Count); Assert.All(installed, addon => Assert.True(addon.IsEnabled));
        Assert.Equal("1.0", installed.Single(p => p.PackageId == a.Id).Version);
        Assert.Equal("manual", installed.Single(p => p.PackageId == extra.Id).Origin);
        Assert.Equal("collection:collection.test", installed.Single(p => p.PackageId == a.Id).Origin);
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("custom"), "addon.init")));
        Assert.True(receipt.IsComplete(installed)); Assert.Equal(2, receipt.Packages.Count);
        Assert.True(Assert.Single(Service.GetInstalled(profile)).IsComplete(installed));
    }

    [Fact]
    public async Task RepeatedInstallAndRestoreReuseManualFilesAndCache()
    {
        var a = Add("community.a"); var build = CollectionPlannerTests.Build((a.Id, "1.0"));
        await Addons.InstallAsync(profile, catalog, a.Id, "r1.3.6"); Addons.SetEnabled(profile, catalog, a.Id, true, "r1.3.6");
        File.WriteAllText(Path.Combine(Active("a"), "configs/test.ltx"), "user-edit");
        await Install(build); await Install(build);
        Assert.Equal(1, downloads); Assert.Equal("manual", Assert.Single(Addons.GetInstalled(profile)).Origin);
        Addons.SetEnabled(profile, catalog, a.Id, false, "r1.3.6");
        Assert.False(Assert.Single(Service.GetInstalled(profile)).IsComplete(Addons.GetInstalled(profile)));
        await Install(build);
        Assert.Equal("user-edit", File.ReadAllText(Path.Combine(Active("a"), "configs/test.ltx")));
        Assert.Equal(1, downloads); Assert.Single(Service.GetInstalled(profile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictingManualPackageStopsBeforeDownloads(bool reverse)
    {
        var a = Add("community.a"); var extra = Add("community.extra");
        (reverse ? extra : a).Conflicts.Add((reverse ? a : extra).Id);
        await Addons.InstallAsync(profile, catalog, extra.Id, "r1.3.6"); Addons.SetEnabled(profile, catalog, extra.Id, true, "r1.3.6");
        var before = downloads;
        await Assert.ThrowsAsync<IOException>(() => Install(CollectionPlannerTests.Build((a.Id, "1.0"))));
        Assert.Equal(before, downloads); Assert.Single(Addons.GetInstalled(profile)); Assert.Empty(Service.GetInstalled(profile));
        Assert.True(Directory.Exists(Active("extra")));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("community.a")]
    public async Task RawManualFolderCollisionIsPreserved(string folder)
    {
        var a = Add("community.a"); Manual(folder);
        await Assert.ThrowsAsync<IOException>(() => Install(CollectionPlannerTests.Build((a.Id, "1.0"))));
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active(folder), "addon.init")));
        Assert.Equal(0, downloads); Assert.Empty(Addons.GetInstalled(profile));
    }

    [Fact]
    public async Task FailedDownloadOrCancelledPreparationLeavesProfileUnchanged()
    {
        var a = Add("community.a"); var b = Add("community.b"); var build = CollectionPlannerTests.Build((a.Id, "1.0"), (b.Id, "1.0"));
        Manual("custom"); brokenPackage = b.Id;
        await Assert.ThrowsAsync<IOException>(() => Install(build));
        Assert.Empty(Addons.GetInstalled(profile)); Assert.Empty(Service.GetInstalled(profile));
        brokenPackage = null;
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(build, new CancelAtApply(cancellation), cancellation.Token));
        Assert.Empty(Addons.GetInstalled(profile)); Assert.Empty(Service.GetInstalled(profile));
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("custom"), "addon.init")));
        await Install(build); Assert.Equal(2, Addons.GetInstalled(profile).Count);
    }

    [Fact]
    public async Task MoveFailureRollsBackPreviouslyEnabledPackages()
    {
        var a = Add("community.a"); var b = Add("community.b");
        var existing = await Addons.InstallAsync(profile, catalog, b.Id, "r1.3.6");
        var build = CollectionPlannerTests.Build((a.Id, "1.0"), (b.Id, "1.0"));
        using (var locked = new FileStream(Path.Combine(existing.Directory, "configs/test.ltx"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<IOException>(() => Install(build));
        var only = Assert.Single(Addons.GetInstalled(profile)); Assert.Equal(b.Id, only.PackageId); Assert.False(only.IsEnabled);
        Assert.Empty(Service.GetInstalled(profile)); Assert.False(Directory.Exists(Active("a")));
        Assert.False(File.Exists(Path.Combine(ProfileRoot, "collection-transaction.json")));
        await Install(build); Assert.Equal(2, Addons.GetInstalled(profile).Count);
    }

    [Fact]
    public async Task ProfileLeaseExcludesCollectionInstallation()
    {
        var a = Add("community.a"); using var lease = ProfileLaunchLease.Acquire(root, profile);
        await Assert.ThrowsAsync<IOException>(() => Install(CollectionPlannerTests.Build((a.Id, "1.0"))));
        Assert.Equal(0, downloads);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InterruptedActivationRecoversBeforeNextProfileAccess(bool readState, bool inFlight)
    {
        var a = Add("community.a"); var installed = await Addons.InstallAsync(profile, catalog, a.Id, "r1.3.6");
        var stage = "collection-staging/" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(Path.Combine(ProfileRoot, stage));
        Directory.CreateDirectory(Path.GetDirectoryName(Active("a"))!);
        Directory.Move(installed.Directory, Active("a"));
        File.WriteAllText(Path.Combine(ProfileRoot, "collection-transaction.json"), JsonSerializer.Serialize(new
        { Stage = stage, Committed = false, CompletedMoves = inFlight ? 0 : 1, InFlight = inFlight ? (int?)0 : null, Moves = new[] { new { From = Path.GetRelativePath(ProfileRoot, installed.Directory).Replace('\\', '/'), To = "addons/a", IsFile = false } } }));
        if (readState) Assert.False(Assert.Single(Addons.GetInstalled(profile)).IsEnabled);
        else { using var recovered = ProfileLaunchLease.Acquire(root, profile); }
        Assert.False(Assert.Single(Addons.GetInstalled(profile)).IsEnabled);
        Assert.False(File.Exists(Path.Combine(ProfileRoot, "collection-transaction.json")));
    }

    [Fact]
    public void RecoveryRejectsJournalPathsOutsideOwnedAddonDirectories()
    {
        Directory.CreateDirectory(ProfileRoot);
        var journal = Path.Combine(ProfileRoot, "collection-transaction.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(new
        { Stage = "collection-staging/" + Guid.NewGuid().ToString("N"), Committed = false, Moves = new[] { new { From = "../userdata", To = "addons/a", IsFile = false } } }));
        Assert.Throws<IOException>(() => { using var lease = ProfileLaunchLease.Acquire(root, profile); });
        Assert.True(File.Exists(journal));
    }
    [Fact]
    public async Task NativePayloadFolderCollisionIsDetectedAfterPreparation()
    {
        var a = Add("community.a"); a.FolderName = ""; Manual("native-payload");
        using var nativeHttp = AddonCacheTests.Client(_ => AddonCacheTests.Zip(("repo/ixr_addons/native-payload/addon.init", "payload")));
        await Assert.ThrowsAsync<IOException>(() => new CollectionService(nativeHttp, root).InstallAsync(profile,
            CollectionPlannerTests.Build((a.Id, "1.0")), "1.0", catalog, "r1.3.6"));
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("native-payload"), "addon.init")));
        Assert.Empty(Addons.GetInstalled(profile)); Assert.Empty(Service.GetInstalled(profile));
    }

    [Fact]
    public async Task NewCollectionVersionReplacesOnlyItsOwnPackageVersion()
    {
        var a = Add("community.a", "1.0", "2.0"); var extra = Add("community.extra");
        await Addons.InstallAsync(profile, catalog, extra.Id, "r1.3.6"); Addons.SetEnabled(profile, catalog, extra.Id, true, "r1.3.6");
        var build = CollectionPlannerTests.Build((a.Id, "1.0")); await Install(build);
        build.Versions.Add(new() { Version = "2.0", Packages = [new() { Id = a.Id, Version = "2.0" }] });
        await Service.InstallAsync(profile, build, "2.0", catalog, "r1.3.6");
        var installed = Addons.GetInstalled(profile);
        Assert.Equal("2.0", installed.Single(p => p.PackageId == a.Id).Version);
        Assert.Equal("manual", installed.Single(p => p.PackageId == extra.Id).Origin);
        Assert.Equal("2.0", Assert.Single(Service.GetInstalled(profile)).Version);
    }
    [Fact]
    public void RecoveryCanRetryCleanupAfterRollbackHasAlreadyCompleted()
    {
        var stage = "collection-staging/" + Guid.NewGuid().ToString("N");
        var stagePath = Path.Combine(ProfileRoot, stage); Directory.CreateDirectory(stagePath);
        Directory.CreateDirectory(Active("a")); File.WriteAllText(Path.Combine(Active("a"), "addon.init"), "new payload");
        var lockedPath = Path.Combine(stagePath, "z-locked.txt"); File.WriteAllText(lockedPath, "temporary");
        File.WriteAllText(Path.Combine(ProfileRoot, "collection-transaction.json"), JsonSerializer.Serialize(new
        { Stage = stage, Committed = false, CompletedMoves = 1, Moves = new[] { new { From = stage + "/a", To = "addons/a", IsFile = false } } }));
        using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => { using var lease = ProfileLaunchLease.Acquire(root, profile); });
        Assert.False(Directory.Exists(Active("a")));
        using (var recovered = ProfileLaunchLease.Acquire(root, profile)) { }
        Assert.False(File.Exists(Path.Combine(ProfileRoot, "collection-transaction.json")));
    }
    [Fact]
    public async Task UpdateRollsBackPayloadAndReceiptWhenCollectionReceiptIsLocked()
    {
        var a = Add("community.a", "1.0", "2.0"); var build = CollectionPlannerTests.Build((a.Id, "1.0"));
        await Install(build);
        File.WriteAllText(Path.Combine(Active("a"), "user-edit.txt"), "restore on failure");
        build.Versions.Add(new() { Version = "2.0", Packages = [new() { Id = a.Id, Version = "2.0" }] });
        var receiptPath = Directory.GetFiles(Path.Combine(ProfileRoot, "collections"), "*.json").Single();
        using (var locked = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<IOException>(() => Service.InstallAsync(profile, build, "2.0", catalog, "r1.3.6"));
        Assert.Equal("1.0", Assert.Single(Service.GetInstalled(profile)).Version);
        Assert.Equal("1.0", Assert.Single(Addons.GetInstalled(profile)).Version);
        Assert.Equal("restore on failure", File.ReadAllText(Path.Combine(Active("a"), "user-edit.txt")));
        await Service.InstallAsync(profile, build, "2.0", catalog, "r1.3.6");
        Assert.Equal("2.0", Assert.Single(Service.GetInstalled(profile)).Version);
    }
    [Fact]
    public void AmbiguousRecoveryKeepsOriginalBackupAndExternallyRecreatedFolder()
    {
        var stage = "collection-staging/" + Guid.NewGuid().ToString("N");
        var backup = Path.Combine(ProfileRoot, stage, "previous-a"); Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "original.txt"), "original user data");
        Manual("a");
        var journal = Path.Combine(ProfileRoot, "collection-transaction.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(new { Stage = stage, Committed = false, CompletedMoves = 1,
            Moves = new[] { new { From = "addons/a", To = stage + "/previous-a", IsFile = false } } }));
        Assert.Throws<IOException>(() => { using var lease = ProfileLaunchLease.Acquire(root, profile); });
        Assert.Equal("original user data", File.ReadAllText(Path.Combine(backup, "original.txt")));
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("a"), "addon.init")));
        Assert.True(File.Exists(journal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ExternalReplacementOfManagedSourceIsPreservedDuringPreparation(bool beforeApply, bool copyReceipt)
    {
        var a = Add("community.a", "1.0", "2.0"); var build = CollectionPlannerTests.Build((a.Id, "1.0")); await Install(build);
        build.Versions.Add(new() { Version = "2.0", Packages = [new() { Id = a.Id, Version = "2.0" }] });
        var progress = new ReplaceOnProgress(beforeApply ? "Применение сборки" : "Распаковка аддона", () =>
        {
            Directory.Move(Active("a"), Path.Combine(ProfileRoot, "saved-original"));
            Manual("a");
            if (copyReceipt) File.Copy(Path.Combine(ProfileRoot, "saved-original", AddonService.ReceiptName), Path.Combine(Active("a"), AddonService.ReceiptName));
        });
        await Assert.ThrowsAsync<IOException>(() => Service.InstallAsync(profile, build, "2.0", catalog, "r1.3.6", progress));
        Assert.True(progress.Replaced);
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("a"), "addon.init")));
        Assert.Equal(copyReceipt, File.Exists(Path.Combine(Active("a"), AddonService.ReceiptName)));
        Assert.Equal("1.0", Assert.Single(Service.GetInstalled(profile)).Version);
    }
    [Fact]
    public async Task InPlaceExternalPayloadChangesAreNotOverwritten()
    {
        var a = Add("community.a", "1.0", "2.0"); var build = CollectionPlannerTests.Build((a.Id, "1.0")); await Install(build);
        build.Versions.Add(new() { Version = "2.0", Packages = [new() { Id = a.Id, Version = "2.0" }] });
        var progress = new ReplaceOnProgress("Применение сборки", () => File.WriteAllText(Path.Combine(Active("a"), "addon.init"), "external manual replacement"));
        await Assert.ThrowsAsync<IOException>(() => Service.InstallAsync(profile, build, "2.0", catalog, "r1.3.6", progress));
        Assert.Equal("external manual replacement", File.ReadAllText(Path.Combine(Active("a"), "addon.init")));
        Assert.Equal("1.0", Assert.Single(Service.GetInstalled(profile)).Version);
    }
    private sealed class ReplaceOnProgress(string trigger, Action replace) : IProgress<LaunchProgress>
    {
        public bool Replaced { get; private set; }
        public void Report(LaunchProgress progress)
        {
            if (Replaced || !progress.Message.StartsWith(trigger, StringComparison.Ordinal)) return;
            replace(); Replaced = true;
        }
    }
    [Fact]
    public async Task BundleDownloadsBeforeExtractionThenInstallsAllComponentsOffline()
    {
        var package = Add("community.bundle");
        using var archiveHttp = AddonCacheTests.Client(_ =>
        {
            downloads++;
            return AddonCacheTests.Zip(
                ("ixr_addons/base/addon.init", "base"),
                ("ixr_addons/copy/addon.init", "copy"),
                ("ixr_addons/legs/addon.init", "legs"));
        });
        var build = CollectionPlannerTests.Build((package.Id, "1.0"));
        var collection = new CollectionService(archiveHttp, root);
        await collection.DownloadAsync(profile, build, "1.0", catalog, "r1.3.6");
        var cache = new AddonCacheService(archiveHttp, root);
        var version = package.Versions[0];
        Assert.True(cache.IsDownloaded(package, version, version.Platforms[0]));
        Assert.False(cache.IsPrepared(package, version, version.Platforms[0]));
        Assert.Empty(Addons.GetInstalled(profile));
        Manual("legs");
        await Assert.ThrowsAsync<IOException>(() => collection.InstallAsync(profile, build, "1.0", catalog, "r1.3.6", cachedOnly: true));
        Assert.Equal("manual-data", File.ReadAllText(Path.Combine(Active("legs"), "addon.init")));
        Directory.Move(Active("legs"), Path.Combine(ProfileRoot, "preserved-legs"));
        await collection.InstallAsync(profile, build, "1.0", catalog, "r1.3.6", cachedOnly: true);
        Assert.Equal(1, downloads);
        var addon = Assert.Single(Addons.GetInstalled(profile));
        Assert.All(new[] { "base", "copy", "legs" }, name =>
            Assert.Equal(name, File.ReadAllText(Path.Combine(addon.Directory, name, "addon.init"))));
    }

    private sealed class CancelAtApply(CancellationTokenSource cancellation) : IProgress<LaunchProgress>
    { public void Report(LaunchProgress progress) { if (progress.Message == "Применение сборки") cancellation.Cancel(); } }
    public void Dispose() { http.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
