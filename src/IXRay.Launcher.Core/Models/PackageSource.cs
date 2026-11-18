using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

/// <summary>A downloadable archive for a package platform, with optional mirrors.</summary>
public class PackageSource
{
    public string Url { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public List<PackageSourceMirror> Mirrors { get; set; } = [];
}

public class PackageSourceMirror
{
    public string Url { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;
}
