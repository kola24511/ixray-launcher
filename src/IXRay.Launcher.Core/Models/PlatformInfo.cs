namespace IXRay.Launcher.Core.Models;

/// <summary>
/// One entry from <c>platforms.json</c> — a supported game in the catalogue.
/// This is the catalogue of games the user can create a profile against, not a
/// list of profiles.
/// </summary>
public class PlatformInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string ShortName { get; set; } = string.Empty;

    public string Status { get; set; } = "available";

    public string Gamedata { get; set; } = string.Empty;

    public EngineSupport EngineSupport { get; set; } = new();
}
