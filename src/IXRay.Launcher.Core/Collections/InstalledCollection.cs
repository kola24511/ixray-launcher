using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;

namespace IXRay.Launcher.Core.Collections;

public sealed record InstalledCollection
{
    public string BuildId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string GameId { get; init; } = "";
    public DateTimeOffset AppliedAt { get; init; }
    public List<BuildPackageReference> Packages { get; init; } = [];
    public bool IsComplete(IReadOnlyList<InstalledAddon> installed) => Packages.Count > 0 && Packages.All(reference =>
        installed.Any(addon => addon.IsEnabled && addon.PackageId.Equals(reference.Id, StringComparison.OrdinalIgnoreCase)
            && addon.Version == reference.Version && addon.GameId.Equals(GameId, StringComparison.OrdinalIgnoreCase)));
}
