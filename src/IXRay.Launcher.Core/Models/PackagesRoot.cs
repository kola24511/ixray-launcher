using System.Collections.Generic;

namespace IXRay.Launcher.Core.Models;

public class PackagesRoot
{
    public List<PackageInfo> Official { get; set; } = [];

    public List<CommunityPackageSource> Community { get; set; } = [];
    public List<AddonCompatibilityPatch> CompatibilityPatches { get; set; } = [];
}
