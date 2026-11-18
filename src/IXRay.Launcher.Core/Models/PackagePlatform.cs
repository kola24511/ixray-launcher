using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

/// <summary>Per-game payload of a package version: dependencies + download sources.</summary>
public class PackagePlatform
{
    public string GameId { get; set; } = string.Empty;

    public List<string> Dependencies { get; set; } = [];

    public List<PackageSource> Sources { get; set; } = [];
}
