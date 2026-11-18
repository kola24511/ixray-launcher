using IXRay.Launcher.Core.Collections;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Collections;

public sealed class CollectionPlannerTests
{
    internal static GameProfile Profile => new() { Id = "cop", GameId = "cop" };
    internal static PackageInfo Package(string id, params string[] versions) => new()
    {
        Id = id, Name = id, FolderName = id.Split('.').Last(), SupportedGameIds = ["cop, cs"],
        Versions = versions.Select(v => new PackageVersion { Version = v, EngineSupport = new() { Min = "r1.3" },
            Platforms = [new() { GameId = "cop", Sources = [new() { Url = "https://example.test/" + id + "-" + v + ".zip" }] }] }).ToList()
    };
    internal static BuildInfo Build(params (string Id, string Version)[] pins) => new()
    {
        Id = "collection.test", Name = "Test collection", SupportedGameIds = ["cop, cs"], EngineSupport = new() { Min = "r1.3" },
        Versions = [new() { Version = "1.0", Packages = pins.Select(p => new BuildPackageReference { Id = p.Id, Version = p.Version }).ToList() }]
    };
    private static CollectionPlan Plan(BuildInfo build, params PackageInfo[] packages)
        => CollectionPlanner.Create(Profile, build, "1.0", packages, "r1.3.6", []);

    [Fact]
    public void ExactPinsOverrideLatestAndDependenciesAreIncludedOnce()
    {
        var a = Package("community.a", "1.0", "2.0"); var b = Package("community.b", "1.0");
        a.Versions[0].Platforms[0].Dependencies.Add(b.Id);
        var plan = Plan(Build((a.Id, "1.0"), (b.Id, "1.0")), a, b);
        Assert.Equal(2, plan.Packages.Count);
        Assert.Equal("1.0", plan.Packages.Single(p => p.Package.Id == a.Id).Version.Version);
        Assert.Contains(plan.Packages, p => p.Package.Id == b.Id);
    }

    [Fact]
    public void UnpinnedDependencyKeepsCompatibleInstalledVersion()
    {
        var a = Package("community.a", "1.0"); var b = Package("community.b", "1.0", "2.0");
        a.Versions[0].Platforms[0].Dependencies.Add(b.Id);
        var existing = new InstalledAddon { PackageId = b.Id, Version = "1.0", GameId = "cop", FolderName = "b", Origin = "manual" };
        var plan = CollectionPlanner.Create(Profile, Build((a.Id, "1.0")), "1.0", [a, b], "r1.3.6", [existing]);
        Assert.Same(existing, plan.Packages.Single(p => p.Package.Id == b.Id).Existing);
        Assert.Equal("1.0", plan.Packages.Single(p => p.Package.Id == b.Id).Version.Version);
    }

    [Fact]
    public void MissingPinnedVersionAndDifferentInstalledVersionAreRejected()
    {
        var package = Package("community.a", "1.0", "2.0");
        Assert.Throws<IOException>(() => Plan(Build((package.Id, "9.0")), package));
        var existing = new InstalledAddon { PackageId = package.Id, Version = "2.0", GameId = "cop", Origin = "manual" };
        Assert.Throws<IOException>(() => CollectionPlanner.Create(Profile, Build((package.Id, "1.0")), "1.0", [package], "r1.3.6", [existing]));
    }

    [Fact]
    public void MissingDependenciesCyclesAndConflictingDuplicatePinsAreRejected()
    {
        var a = Package("community.a", "1.0"); var b = Package("community.b", "1.0");
        a.Versions[0].Platforms[0].Dependencies.Add(b.Id);
        Assert.Throws<IOException>(() => Plan(Build((a.Id, "1.0")), a));
        b.Versions[0].Platforms[0].Dependencies.Add(a.Id);
        Assert.Throws<IOException>(() => Plan(Build((a.Id, "1.0")), a, b));
        Assert.Throws<IOException>(() => Plan(Build((a.Id, "1.0"), (a.Id, "2.0")), a));
    }

    [Fact]
    public void GameAndEngineCompatibilityAreRequiredAndSharedPlatformsAreSupported()
    {
        var package = Package("community.a", "1.0"); var build = Build((package.Id, "1.0"));
        Assert.Throws<IOException>(() => CollectionPlanner.Create(Profile, build, "1.0", [package], "r1.2", []));
        Assert.Throws<IOException>(() => CollectionPlanner.Create(Profile, build, "1.0", [package], "", []));
        Assert.Throws<IOException>(() => CollectionPlanner.Create(new() { Id = "soc", GameId = "soc" }, build, "1.0", [package], "r1.3.6", []));
        var cs = CollectionPlanner.Create(new() { Id = "cs", GameId = "cs" }, build, "1.0", [package], "r1.3.6", []);
        Assert.Equal("cop", Assert.Single(cs.Packages).Platform.GameId);
    }
}
