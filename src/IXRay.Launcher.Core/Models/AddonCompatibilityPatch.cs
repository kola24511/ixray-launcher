namespace IXRay.Launcher.Core.Models;

public sealed class AddonCompatibilityPatch
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string GameId { get; set; } = "";
    public List<AddonPatchRequirement> Requires { get; set; } = [];
    public PackageSource Source { get; set; } = new();
}

public sealed class AddonPatchRequirement
{
    public string PackageId { get; set; } = "";
    public string Version { get; set; } = "";
}

