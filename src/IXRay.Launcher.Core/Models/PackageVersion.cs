using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

public class PackageVersion
{
    public string Version { get; set; } = string.Empty;
    public string? DisplayVersion { get; set; }
    public List<string> SupportedGameIds { get; set; } = [];

    public EngineSupport? EngineSupport { get; set; }

    public List<PackagePlatform> Platforms { get; set; } = [];
}
