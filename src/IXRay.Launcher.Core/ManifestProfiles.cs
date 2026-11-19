using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core;

public static class ManifestProfiles
{
    // Older profiles have no origin marker. Locally created profiles used GUIDs.
    public static bool IsProvided(GameProfile profile)
        => profile.CreatedFromManifest ?? !Guid.TryParseExact(profile.Id, "N", out _);

    public static IReadOnlyList<GameProfile> GetMissing(
        IEnumerable<GameProfile> savedProfiles, IEnumerable<PlatformInfo> platforms)
    {
        var existingIds = savedProfiles.Select(profile => profile.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return platforms.Where(platform => existingIds.Add(platform.Id))
            .Select(platform => new GameProfile
            {
                Id = platform.Id,
                CreatedFromManifest = true,
                GameId = platform.Id,
                Name = platform.Name,
                GamedataPath = platform.Gamedata
            }).ToList();
    }
}
