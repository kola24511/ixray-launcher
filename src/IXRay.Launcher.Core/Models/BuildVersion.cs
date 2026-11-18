using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

public class BuildVersion
{
    public string Version { get; set; } = string.Empty;

    public EngineSupport? EngineSupport { get; set; }

    public List<BuildPackageReference> Packages { get; set; } = [];
}
