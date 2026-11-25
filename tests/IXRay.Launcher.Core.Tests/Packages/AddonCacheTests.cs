using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Packages;

public sealed class AddonCacheTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-addon-cache-tests", Guid.NewGuid().ToString("N"));
    internal static PackageInfo Package(string id = "community.weather", string url = "https://codeload.github.com/team/weather/zip/refs/tags/v1")
        => new() { Id = id, Name = id, SupportedGameIds = ["cop, cs"], Versions = [new() { Version = "1.0", EngineSupport = new() { Min = "r1.3" }, Platforms = [new() { GameId = "cop", Sources = [new() { Url = url }] }] }] };
    internal static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var entry in entries)
            { using var writer = new StreamWriter(archive.CreateEntry(entry.Name).Open()); writer.Write(entry.Content); }
        return stream.ToArray();
    }
    internal static HttpClient Client(Func<HttpRequestMessage, byte[]> body) => new(new Handler(body));
    private Task<AddonPayload> Prepare(HttpClient http, PackageInfo package, CancellationToken token = default)
        => new AddonCacheService(http, root).PrepareAsync(package, package.Versions[0], package.Versions[0].Platforms[0], cancellationToken: token);

    [Fact]
    public async Task RenamedStcopReusesLegacyInstallationAndCollectionReceipt()
    {
        const string oldId = "community.st-cop-3.7";
        const string newId = "community.st-cop-wp";
        var profile = new GameProfile { Id = "cop", GameId = "cop" };
        var profileRoot = new ProfileEnvironmentService(root).GetProfileDirectory(profile);
        var directory = Path.Combine(profileRoot, "inactive-addons", AddonNames.Hash(oldId));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, AddonService.ReceiptName), JsonSerializer.Serialize(new InstalledAddon
        {
            PackageId = oldId, FolderName = "st-cop-3.7", Version = "1.0", GameId = "cop"
        }));
        File.WriteAllText(Path.Combine(directory, "addon.init"), "old");
        var collections = Directory.CreateDirectory(Path.Combine(profileRoot, "collections")).FullName;
        File.WriteAllText(Path.Combine(collections, AddonNames.Hash("official") + ".json"), JsonSerializer.Serialize(new InstalledCollection
        {
            BuildId = "official", Version = "1.0", GameId = "cop",
            Packages = [new() { Id = oldId, Version = "1.0" }]
        }));

        using var http = Client(_ => Zip(("addon.init", "new")));
        var service = new AddonService(http, root);
        var package = Package(newId);
        var existing = await service.InstallAsync(profile, [package], newId, "r1.4");
        Assert.Equal(newId, existing.PackageId);
        Assert.Equal(directory, existing.Directory);
        Assert.Single(service.GetInstalled(profile));

        service.SetEnabled(profile, [package], newId, true, "r1.4");
        var collection = Assert.Single(new CollectionService(http, root).GetInstalled(profile));
        Assert.True(collection.IsComplete(service.GetInstalled(profile)));
        service.SetEnabled(profile, [package], newId, false, "r1.4");
        Assert.Equal(directory, Assert.Single(service.GetInstalled(profile)).Directory);

        package.Versions.Add(new() { Version = "3.8", Platforms = package.Versions[0].Platforms });
        await service.InstallAsync(profile, [package], newId, "r1.4", requestedVersion: "3.8");
        var updated = Assert.Single(service.GetInstalled(profile));
        Assert.Equal(newId, updated.PackageId);
        Assert.Equal("3.8", updated.Version);
        Assert.False(updated.IsEnabled);
        Assert.False(Directory.Exists(directory));
        Assert.Equal("new", File.ReadAllText(Path.Combine(updated.Directory, "addon.init")));
    }

    [Fact]
    public async Task WrappedRepositoryIsNormalizedAndSharedAcrossProfilesAndGames()
    {
        var calls = 0;
        using var http = Client(_ => { calls++; return Zip(("weather-v1/addon.init", "addon"), ("weather-v1/configs/test.ltx", "data")); });
        var package = Package();
        var first = await Prepare(http, package);
        package.Versions[0].Platforms[0].GameId = "cs";
        var second = await Prepare(http, package);
        Assert.Equal("weather", first.FolderName);
        Assert.Equal(first, second);
        Assert.Equal(1, calls);
        Assert.Equal("data", File.ReadAllText(Path.Combine(first.Directory, "configs", "test.ltx")));
    }

    [Theory]
    [InlineData("https://github.com/team/weather.git", "--upload-pack=invalid")]
    [InlineData("https://github.com.evil.test/team/weather.git", "refs/heads/main")]
    [InlineData("https://user:token@github.com/team/weather.git", "refs/heads/main")]
    public async Task GitSourcesRejectUnsupportedUrlsAndRefsBeforeDownloading(string url, string gitRef)
    {
        using var http = Client(_ => throw new InvalidOperationException("Network was called"));
        var package = Package(url: url);
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Type = "git";
        source.Ref = gitRef;
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(http, package));
    }

    [Fact]
    public async Task GitSnapshotsAreSharedAndAnUpdatePreservesTheEnabledAddon()
    {
        using var http = Client(_ => throw new InvalidOperationException("Cached tags should not use the network"));
        var package = Package(url: "https://github.com/team/weather.git");
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Type = "git";
        source.Ref = "refs/tags/v1";
        var v1 = new string('a', 40);
        var v2 = new string('b', 40);
        StageTag("v1", v1, "old");
        StageTag("v2", v2, "new");

        var service = new AddonService(http, root);
        var cop = new GameProfile { GameId = "cop" };
        var cs = new GameProfile { GameId = "cs" };
        var first = await service.InstallAsync(cop, [package], package.Id, "r1.4");
        Assert.False(first.IsEnabled);
        Assert.Equal(v1, first.GitCommit);
        Assert.Equal(v1, (await service.InstallAsync(cs, [package], package.Id, "r1.4")).GitCommit);
        service.SetEnabled(cop, [package], package.Id, true, "r1.4");

        source.Ref = "refs/tags/v2";
        Assert.True(await service.UpdateFromGitAsync(cop, [package], package.Id, "r1.4"));
        Assert.False(await service.UpdateFromGitAsync(cop, [package], package.Id, "r1.4"));
        var updated = Assert.Single(service.GetInstalled(cop));
        Assert.True(updated.IsEnabled);
        Assert.Equal(v2, updated.GitCommit);
        Assert.Equal("new", File.ReadAllText(Path.Combine(updated.Directory, "addon.init")));
        Assert.Equal(v1, Assert.Single(service.GetInstalled(cs)).GitCommit);
    }

    [Fact]
    public async Task KnownTagsReuseTheSameCachedCommit()
    {
        using var http = Client(_ => throw new InvalidOperationException("A cached snapshot should not use the network."));
        var package = Package(url: "https://github.com/team/weather.git");
        var version = package.Versions[0];
        var platform = version.Platforms[0];
        var source = platform.Sources[0];
        source.Type = "git";
        var commit = new string('a', 40);
        var gitRoot = Path.Combine(root, "addon-git");
        var snapshot = Directory.CreateDirectory(Path.Combine(gitRoot, "repositories", AddonNames.Hash("team/weather"), "snapshots", commit));
        File.WriteAllText(Path.Combine(snapshot.FullName, "addon.init"), "cached");
        foreach (var tag in new[] { "refs/tags/v1", "refs/tags/v2" })
        {
            source.Ref = tag;
            var reference = Directory.CreateDirectory(Path.Combine(gitRoot, AddonNames.Hash("team/weather|" + tag)));
            File.WriteAllText(Path.Combine(reference.FullName, "observed"), commit);

            var cache = new AddonCacheService(http, root);
            Assert.True(cache.IsPrepared(package, version, platform));
            var payload = await cache.PrepareAsync(package, version, platform, cachedOnly: true);
            Assert.Equal(snapshot.FullName, payload.Directory);
            Assert.Equal(commit, payload.GitCommit);
        }
    }

    [Fact]
    public async Task UpdateCheckUsesOneSharedGitSourceAndContinuesAfterAnInvalidSource()
    {
        using var http = Client(_ => throw new InvalidOperationException("Cached tags should not use the network"));
        var archive = Package("archive");
        var bad = Package("invalid", "https://example.test/weather.git");
        var first = Package("first", "https://github.com/team/weather.git");
        var second = Package("second", "https://github.com/TEAM/weather");
        var badPlatform = bad.Versions[0].Platforms[0];
        var firstPlatform = first.Versions[0].Platforms[0];
        var secondPlatform = second.Versions[0].Platforms[0];
        foreach (var platform in new[] { badPlatform, firstPlatform, secondPlatform })
        {
            platform.Sources[0].Type = "git";
            platform.Sources[0].Ref = "refs/tags/v1";
        }
        var commit = new string('c', 40);
        StageTag("v1", commit, "cached");

        var cache = new AddonCacheService(http, root);
        var result = await cache.CheckGitUpdatesAsync([archive, bad, first, second]);
        Assert.Equal(1, result.Checked);
        Assert.Contains("invalid", Assert.Single(result.Errors).English);
        Assert.Equal(commit, cache.GetKnownGitCommit(firstPlatform));
        Assert.Equal(commit, cache.GetKnownGitCommit(secondPlatform));
        Assert.Null(cache.GetKnownGitCommit(archive.Versions[0].Platforms[0]));
    }

    [Fact]
    public async Task ImportedGitAddonRemembersItsSourceWithoutAManifest()
    {
        using var http = Client(_ => throw new InvalidOperationException("Cached tags should not use the network"));
        var commit = new string('d', 40);
        StageTag("v1", commit, "cached");
        var profile = new GameProfile { GameId = "cs" };
        var service = new AddonService(http, root);

        var imported = await service.ImportFromGitAsync(profile, "https://github.com/team/weather", "refs/tags/v1");
        Assert.False(imported.IsEnabled);
        Assert.Equal(InstalledAddon.LocalOrigin, imported.Origin);
        Assert.Equal("weather", imported.FolderName);
        Assert.Equal(commit, imported.GitCommit);
        var stored = Assert.Single(service.GetInstalled(profile));
        Assert.Equal("https://github.com/team/weather.git", stored.LocalGitSource?.Url);
        Assert.Equal("refs/tags/v1", stored.LocalGitSource?.Ref);
        Assert.False(await service.UpdateFromGitAsync(profile, [], stored.PackageId, ""));
        Assert.Throws<IOException>(() => service.SetEnabled(profile, [], stored.PackageId, true, ""));
        service.SetEnabled(profile, [], stored.PackageId, true, "r1.4");
        Assert.True(Assert.Single(service.GetInstalled(profile)).IsEnabled);
    }

    [Theory]
    [InlineData("https://github.com.evil.test/team/weather")]
    [InlineData("https://user:token@github.com/team/weather")]
    [InlineData("https://github.com/team/weather/tree/default")]
    public async Task BranchLookupValidatesTheRepositoryBeforePreparingMinGit(string url)
    {
        using var http = Client(_ => throw new InvalidOperationException("Network was called"));
        var service = new AddonService(http, root);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetGitBranchesAsync(url));
        Assert.False(Directory.Exists(Path.Combine(root, "tools")));
    }

    [Theory]
    [InlineData("remote: Counting objects: 100% (10/10), done.", "Сервер считает объекты Git", null, "100% (10/10)")]
    [InlineData("Receiving objects:  25% (10/40), 2.00 MiB | 3.00 MiB/s", "Получение объектов Git", 25, "3.00 MiB/s")]
    [InlineData("Resolving deltas: 100% (12/12), done.", "Применение изменений Git", 100, "100% (12/12)")]
    [InlineData("Unpacking objects: 40% (2/5)", "Распаковка объектов Git", 40, "40% (2/5)")]
    public void GitTransferReportsItsCurrentPhaseAndPercent(string line, string phase, int? percent, string detail)
    {
        var progress = Assert.IsType<IXRay.Launcher.Core.Launching.LaunchProgress>(new GitTransferProgress("weather").Parse(line));
        Assert.StartsWith($"{phase} · weather · ", progress.Message);
        Assert.Contains(detail, progress.Message);
        Assert.Equal((double?)percent, progress.Percent);
    }

    [Fact]
    public void GitErrorsAreKeptAsDiagnosticsRatherThanProgress()
        => Assert.Null(new GitTransferProgress("weather").Parse("fatal: remote error: repository not found"));

    [Fact]
    public void GitCompressionShowsObjectRateAndReceivingShowsNetworkRate()
    {
        var clock = new GitProgressClock();
        var progress = new GitTransferProgress("weather", clock);
        Assert.Equal("Сжатие объектов Git · weather · 8% (576/6776)",
            progress.Parse("remote: Compressing objects:   8% (576/6776)")?.Message);

        clock.Seconds = 2;
        var compression = progress.Parse("remote: Compressing objects:  10% (678/6776)");
        Assert.Equal("Сжатие объектов Git · weather · 10% (678/6776) · ≈51 об./с", compression?.Text.Russian);
        Assert.Equal("Compressing Git objects · weather · 10% (678/6776) · ≈51 objects/s", compression?.Text.English);

        Assert.Equal("Получение объектов Git · weather · 25% (10/40), 2.00 MiB · 3.00 MiB/s",
            progress.Parse("Receiving objects: 25% (10/40), 2.00 MiB | 3.00 MiB/s")?.Message);
        Assert.Equal("Получение объектов Git · weather · 50% (20/40)",
            progress.Parse("Receiving objects: 50% (20/40)")?.Message);
    }

    private sealed class GitProgressClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public void GitRecoveryOnlyClearsAnUnheldShallowLock()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var http = Client(_ => throw new InvalidOperationException("Network was called"));
        var cache = new GitAddonCache(http, root);
        var repository = Directory.CreateDirectory(Path.Combine(root, "addon-git", "repository.git")).FullName;
        var shallow = Path.Combine(repository, "shallow");
        var lockFile = shallow + ".lock";
        File.WriteAllText(shallow, "published boundary");
        File.WriteAllText(lockFile, "pending boundary");

        using (File.Open(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Throws<IOException>(() => cache.RemoveStaleShallowLock(repository));
            Assert.True(File.Exists(lockFile));
        }

        cache.RemoveStaleShallowLock(repository);
        cache.RemoveStaleShallowLock(repository);
        Assert.False(File.Exists(lockFile));
        Assert.Equal("published boundary", File.ReadAllText(shallow));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-checksum")]
    [InlineData("wrong-commit")]
    [InlineData("unavailable")]
    public async Task InitialGitZipPrefersOnlyTheVerifiedMirror(string scenario)
    {
        const string mirrorUrl = "https://mirror.example.test/weather.zip";
        var commit = new string('a', 40);
        var githubUrl = "https://codeload.github.com/team/weather/zip/" + commit;
        var zip = Zip(("weather/addon.init", "addon"));
        var requests = new List<string>();
        using var http = Client(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url == mirrorUrl && scenario == "unavailable") throw new HttpRequestException("offline");
            return url == mirrorUrl && scenario == "wrong-checksum" ? [1, 2, 3] : zip;
        });
        var source = new PackageSource
        {
            Type = "git",
            Url = "https://github.com/team/weather.git",
            Ref = "refs/heads/default",
            ZipMirror = new()
            {
                Url = mirrorUrl,
                Commit = scenario == "wrong-commit" ? new string('b', 40) : commit,
                Sha256 = Convert.ToHexString(SHA256.HashData(zip))
            }
        };
        Directory.CreateDirectory(root);
        var destination = Path.Combine(root, "snapshot.zip");
        var verifiedMirror = await new AddonCacheService(http, root).DownloadInitialGitZipAsync(source, githubUrl, commit,
            "Weather", destination, progress: null, CancellationToken.None);

        Assert.Equal(scenario == "valid", verifiedMirror);
        var expected = scenario switch
        {
            "valid" => new[] { mirrorUrl },
            "wrong-commit" => new[] { githubUrl },
            _ => new[] { mirrorUrl, githubUrl }
        };
        Assert.Equal(expected, requests);
        Assert.Equal(zip, await File.ReadAllBytesAsync(destination));
    }

    [Theory]
    [InlineData(600, true)]
    [InlineData(50, false)]
    public async Task ArchiveTimeoutMeasuresInactivityInsteadOfTotalDuration(int timeoutMilliseconds, bool completes)
    {
        var bytes = new byte[8];
        using var http = new HttpClient(new SlowArchiveHandler(bytes));
        Directory.CreateDirectory(root);
        var output = Path.Combine(root, "slow.zip");
        var download = new AddonCacheService(http, root).DownloadAsync("Weather", "https://mirror.example.test/weather.zip",
            "", output, progress: null, CancellationToken.None, inactivityTimeout: TimeSpan.FromMilliseconds(timeoutMilliseconds));

        if (completes)
        {
            await download;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(output));
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.False(File.Exists(output));
        }
    }

    private sealed class SlowArchiveHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new SlowArchiveStream(bytes))
            });
    }

    private sealed class SlowArchiveStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
            return await base.ReadAsync(buffer[..1], cancellationToken);
        }
    }

    [Fact]
    public void VerifiedZipCanBeUsedForItsCommitOnlyWithTheCompleteFileLayout()
    {
        Directory.CreateDirectory(root);
        var attrs = Path.Combine(root, ".gitattributes");
        File.WriteAllText(attrs, "*.ltx text eol=crlf");
        File.WriteAllText(Path.Combine(root, "addon.init"), "data");
        var tree = new Dictionary<string, string>
        {
            [".gitattributes"] = new string('a', 40),
            ["addon.init"] = new string('b', 40)
        };

        Assert.True(GitAddonCache.CanUseVerifiedZip(root, tree));
        File.WriteAllText(Path.Combine(root, "unexpected.txt"), "extra");
        Assert.False(GitAddonCache.CanUseVerifiedZip(root, tree));
        File.Delete(Path.Combine(root, "unexpected.txt"));
        File.WriteAllText(attrs, "*.ltx filter=lfs diff=lfs");
        Assert.Throws<IOException>(() => GitAddonCache.CanUseVerifiedZip(root, tree));
    }

    [Fact]
    public void GitSnapshotVerifiesExactTreePathsAndBlobIds()
    {
        var first = new string('a', 40);
        var second = new string('b', 40);
        var tree = GitAddonCache.ReadSnapshotTree($"100644 blob {first}\taddon.init\0"
            + $"100644 blob {second}\tconfigs/test.ltx\0");

        Assert.True(GitAddonCache.MatchesSnapshotTree(tree, ["configs/test.ltx", "addon.init"], [second, first]));
        Assert.False(GitAddonCache.MatchesSnapshotTree(tree, ["configs/test.ltx", "addon.init"], [first, second]));
        Assert.False(GitAddonCache.MatchesSnapshotTree(tree, ["configs/test.ltx"], [second]));
        Assert.False(GitAddonCache.MatchesSnapshotTree(tree, ["addon.init", "addon.init"], [first, first]));
        Assert.False(GitAddonCache.MatchesSnapshotTree(tree, ["configs/test.ltx", "Addon.init"], [second, first]));
        Assert.Throws<IOException>(() => GitAddonCache.ReadSnapshotTree($"160000 commit {first}\tmodule\0"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GitImportRecognizesAPlatformBundleWithAnInternalCommonDependency(bool linked)
    {
        using var http = Client(_ => throw new InvalidOperationException("The prepared snapshot should be reused."));
        var commit = new string('a', 40);
        var snapshot = StageTag("v1", commit, "temporary");
        File.Delete(Path.Combine(snapshot, "addon.init"));
        foreach (var platform in new[] { "common", "cop", "cs", "soc" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(snapshot, platform == "common" ? "weather-common" : "variant-" + platform));
            var metadata = platform == "common" ? "name: weather-common\nplatform: [cop, cs, soc]\n"
                : $"name: Weather {platform}\nplatform: {platform}\n";
            if (linked && platform != "common") metadata += "depends: weather-common\n";
            File.WriteAllText(Path.Combine(directory.FullName, "addon.init"), metadata);
        }
        var service = new AddonService(http, root);
        var profile = new GameProfile { GameId = "cs" };

        if (!linked)
        {
            await Assert.ThrowsAsync<IOException>(() =>
                service.ImportFromGitAsync(profile, "https://github.com/team/weather", "refs/tags/v1"));
            Assert.Empty(service.GetInstalled(profile));
            return;
        }

        var installed = await service.ImportFromGitAsync(profile, "https://github.com/team/weather", "refs/tags/v1");
        Assert.False(installed.IsEnabled);
        Assert.Equal(commit, installed.GitCommit);
        Assert.Equal(["variant-cop", "variant-cs", "variant-soc", "weather-common"], installed.ComponentFolders.Order());
        Assert.True(File.Exists(Path.Combine(installed.Directory, "variant-cs", "addon.init")));
    }

    private string StageTag(string name, string commit, string content)
    {
        var key = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("team/weather|refs/tags/" + name)));
        var cache = Path.Combine(root, "addon-git", key);
        var snapshot = Directory.CreateDirectory(Path.Combine(cache, commit)).FullName;
        File.WriteAllText(Path.Combine(snapshot, "addon.init"), content);
        File.WriteAllText(Path.Combine(cache, "current"), commit);
        return snapshot;
    }

    [Theory]
    [InlineData("", "st-cop-3.7")]
    [InlineData("custom-weapons", "custom-weapons")]
    public async Task NativeAddonFolderAndManifestOverrideArePreserved(string folderOverride, string expected)
    {
        using var http = Client(_ => Zip(("repo/ixr_addons/st-cop-3.7/addon.init", "addon")));
        var package = Package("community.st-cop-3.7"); package.FolderName = folderOverride;
        Assert.Equal(expected, (await Prepare(http, package)).FolderName);
    }

    [Fact]
    public async Task ChecksumMismatchFallsBackToVerifiedMirror()
    {
        var valid = Zip(("addon.init", "verified"));
        var calls = 0;
        using var http = Client(request => { calls++; return request.RequestUri!.Host == "mirror.test" ? valid : Zip(("addon.init", "wrong")); });
        var package = Package();
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Sha256 = Convert.ToHexString(SHA256.HashData(valid));
        source.Mirrors.Add(new() { Url = "https://mirror.test/addon.zip", Sha256 = source.Sha256 });
        var payload = await Prepare(http, package);
        Assert.Equal(2, calls);
        Assert.Equal("verified", File.ReadAllText(Path.Combine(payload.Directory, "addon.init")));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/escape.txt")]
    [InlineData("a/../../escape.txt")]
    [InlineData("NUL.txt")]
    [InlineData("folder./file.txt")]
    public async Task RejectsUnsafeArchivePaths(string entry)
    {
        using var http = Client(_ => Zip((entry, "unsafe"), ("addon.init", "addon")));
        await Assert.ThrowsAnyAsync<IOException>(() => Prepare(http, Package()));
        Assert.False(File.Exists(Path.Combine(root, "escape.txt")));
    }

    [Fact]
    public async Task SourceChangeDownloadsNewContentAndCancellationPublishesNothing()
    {
        var calls = 0;
        using var http = Client(_ => Zip(("addon.init", "payload-" + ++calls)));
        var package = Package();
        await Prepare(http, package);
        package.Versions[0].Platforms[0].Sources[0].Url += "-changed";
        Assert.Equal("payload-2", File.ReadAllText(Path.Combine((await Prepare(http, package)).Directory, "addon.init")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Prepare(http, package, new CancellationToken(true)));
    }

    [Fact]
    public async Task ResourceOnlyBundleIsRejectedInsteadOfDroppingOneAddon()
    {
        using var http = Client(_ => Zip(("first/configs/a.ltx", "a"), ("second/configs/b.ltx", "b")));
        await Assert.ThrowsAsync<IOException>(() => Prepare(http, Package()));
    }

    [Fact]
    public async Task InvalidPayloadFallsBackToMirrorAndRejectedZipCanBeRetried()
    {
        var package = Package();
        package.Versions[0].Platforms[0].Sources[0].Mirrors.Add(new() { Url = "https://mirror.test/valid.zip" });
        using var mirrored = Client(request => request.RequestUri!.Host == "mirror.test" ? Zip(("addon.init", "valid")) : Zip(("readme.txt", "not an addon")));
        Assert.Equal("valid", File.ReadAllText(Path.Combine((await Prepare(mirrored, package)).Directory, "addon.init")));
        var freshPackage = Package("community.retry", "https://example.test/retry.zip");
        var calls = 0;
        using var retry = Client(_ => ++calls == 1 ? Zip(("readme.txt", "invalid")) : Zip(("addon.init", "recovered")));
        await Assert.ThrowsAsync<IOException>(() => Prepare(retry, freshPackage));
        Assert.Equal("recovered", File.ReadAllText(Path.Combine((await Prepare(retry, freshPackage)).Directory, "addon.init")));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task MirrorWithoutDigestInheritsSourceDigest()
    {
        var valid = Zip(("addon.init", "expected"));
        using var http = Client(_ => Zip(("addon.init", "wrong")));
        var package = Package();
        var source = package.Versions[0].Platforms[0].Sources[0];
        source.Sha256 = Convert.ToHexString(SHA256.HashData(valid));
        source.Mirrors.Add(new() { Url = "https://mirror.test/unverified.zip" });
        await Assert.ThrowsAsync<IOException>(() => Prepare(http, package));
    }
    // A 7z archive with one addon.init, created using bsdtar.
    internal static byte[] SevenZipFixture() => Convert.FromBase64String(
        "N3q8ryccAAPrUeq4FgAAAAAAAABsAAAAAAAAAHt2Ac8AOxlKq0CL4pO+kHXl9ddk//+nBgAAAQQGAAEJFgAHCwEAASMDAQEFXQAAgAAMCwAICgF5d75hAAAFAREXAGEAZABkAG8AbgAuAGkAbgBpAHQAAAAUCgEA9osEiFV33QESCgEAb3gEiFV33QETCgEA9osEiFV33QEVBgEAIIC2gQAA");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SevenZipMirrorIsPreparedAndReusedWithoutNetwork(bool failFirstExtraction)
    {
        var archive = SevenZipFixture();
        var package = Package();
        var version = package.Versions[0];
        var platform = version.Platforms[0];
        platform.Sources[0].Mirrors.Add(new() { Url = "https://mirror.test/addon.7z" });
        var requests = 0;
        using var http = Client(request =>
        {
            requests++;
            return request.RequestUri!.Host == "mirror.test" ? archive : throw new HttpRequestException("404");
        });
        var cache = new AddonCacheService(http, root);
        await Assert.ThrowsAsync<IOException>(() => cache.PrepareAsync(package, version, platform, cachedOnly: true));
        Assert.Equal(0, requests);
        if (failFirstExtraction)
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                cache.PrepareAsync(package, version, platform, new FailDuringExtraction()));
            Assert.Contains("архив сохранён", error.Message);
            Assert.False(cache.IsPrepared(package, version, platform));
            Assert.Equal(2, requests);
        }
        var prepared = await cache.PrepareAsync(package, version, platform);
        Assert.Equal("verified 7z", File.ReadAllText(Path.Combine(prepared.Directory, "addon.init")));
        Assert.Equal(2, requests);
        Assert.Equal(prepared, await cache.PrepareAsync(package, version, platform, cachedOnly: true));
        Assert.Equal(2, requests);
    }

    private sealed class FailDuringExtraction : IProgress<IXRay.Launcher.Core.Launching.LaunchProgress>
    {
        public void Report(IXRay.Launcher.Core.Launching.LaunchProgress progress)
        {
            if (progress.Message.StartsWith("Распаковка аддона", StringComparison.Ordinal) && progress.Percent == 100)
                throw new IOException("Simulated interruption after reading the archive");
        }
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private sealed class Handler(Func<HttpRequestMessage, byte[]> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body(request)) });
    }
}
