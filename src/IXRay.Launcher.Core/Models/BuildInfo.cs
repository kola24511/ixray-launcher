using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

/// <summary>A build is a pinned set of package versions for a game.</summary>
public class BuildInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Status { get; set; } = "available";

    public EngineSupport? EngineSupport { get; set; }

    public List<string> SupportedGameIds { get; set; } = [];

    public List<BuildVersion> Versions { get; set; } = [];
}
