using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

public class PackageVersion
{
    public string Version { get; set; } = string.Empty;

    public EngineSupport? EngineSupport { get; set; }

    public List<PackagePlatform> Platforms { get; set; } = [];
}
