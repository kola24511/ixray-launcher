using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core;

public static class ManifestProfiles
{
    public static IReadOnlyList<GameProfile> GetMissing(
        IEnumerable<GameProfile> savedProfiles, IEnumerable<PlatformInfo> platforms)
    {
        var existingIds = savedProfiles.Select(profile => profile.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return platforms.Where(platform => existingIds.Add(platform.Id))
            .Select(platform => new GameProfile
            {
                Id = platform.Id,
                GameId = platform.Id,
                Name = platform.Name,
                GamedataPath = platform.Gamedata
            }).ToList();
    }
}
