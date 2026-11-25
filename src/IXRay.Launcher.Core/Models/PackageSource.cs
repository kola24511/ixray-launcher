using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace IXRay.Launcher.Core.Models;

/// <summary>An archive or Git source for a package platform.</summary>
public class PackageSource
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ref { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GitZipMirror? ZipMirror { get; set; }

    [JsonIgnore]
    public bool IsGit => string.Equals(Type, "git", System.StringComparison.OrdinalIgnoreCase);


    public string Url { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public List<PackageSourceMirror> Mirrors { get; set; } = [];
}

public sealed class GitZipMirror
{
    public string Url { get; set; } = string.Empty;
    public string Commit { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
}

public class PackageSourceMirror
{
    public string Url { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;
}
