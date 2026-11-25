using System;
using System.Linq;
using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core.Packages;

/// <summary>
/// Maps a profile's game to the package <see cref="PackagePlatform"/> that serves it.
/// A package whose <c>supportedGameIds</c> lists the game but has no per-game platform
/// block falls back to a shared platform (empty <c>gameId</c>, or the only/first one) —
/// the repository is the same for every game unless a platform overrides it.
/// </summary>
public static class PackagePlatformResolver
{
    private static readonly char[] GameIdSeparators = [',', ';', ' ', '\t'];

    /// <summary>Whether <c>supportedGameIds</c> covers <paramref name="gameId"/> (tolerates <c>["cop, cs"]</c>).</summary>
    public static bool DeclaresGame(PackageInfo package, string gameId)
        => package.SupportedGameIds
            .Where(entry => !string.IsNullOrWhiteSpace(entry))
            .SelectMany(entry => entry.Split(GameIdSeparators, StringSplitOptions.RemoveEmptyEntries))
            .Any(id => string.Equals(id.Trim(), gameId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The platform block to install for <paramref name="gameId"/>: an exact per-game
    /// match, else — when the package declares the game — a shared platform. <c>null</c>
    /// when the version does not cover the game.
    /// </summary>
    public static PackagePlatform? ResolveForGame(PackageInfo package, PackageVersion version, string gameId)
    {
        if (version.SupportedGameIds.Count > 0 && !Repository.CatalogQuery.SupportsGame(version.SupportedGameIds, gameId))
            return null;

        var exact = version.Platforms
            .FirstOrDefault(platform => string.Equals(platform.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        if (!DeclaresGame(package, gameId))
        {
            return null;
        }

        return version.Platforms.FirstOrDefault(platform => string.IsNullOrWhiteSpace(platform.GameId))
            ?? version.Platforms.FirstOrDefault();
    }

    public static bool VersionSupportsGame(PackageInfo package, PackageVersion version, string gameId)
        => ResolveForGame(package, version, gameId) is not null;
}
