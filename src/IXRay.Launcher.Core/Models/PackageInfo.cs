using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace IXRay.Launcher.Core.Models;

public class PackageInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string SourceType { get; set; } = string.Empty;

    public string PageUrl { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Optional on-disk addon folder name override (under <c>ixr_addons/</c>). Manifest
    /// escape hatch for when the id-derived name would not match the archive's natural
    /// folder name (see <c>SafeName.ForAddonFolder</c>).
    /// </summary>
    public string FolderName { get; set; } = string.Empty;

    public EngineSupport? EngineSupport { get; set; }

    public List<string> SupportedGameIds { get; set; } = [];

    public List<string> Conflicts { get; set; } = [];

    public List<PackageVersion> Versions { get; set; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageSource? Source { get; set; }
}
