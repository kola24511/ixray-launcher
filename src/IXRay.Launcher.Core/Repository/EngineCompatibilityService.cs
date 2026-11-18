using System;
using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core.Engine;

/// <summary>
/// Checks whether an <see cref="EngineSupport"/> window admits a given engine
/// tag. Tags are normalised (a leading <c>r</c> is dropped). Missing data means
/// "compatible".
/// </summary>
public static class EngineCompatibilityService
{
    public static bool SupportsEngine(EngineSupport? support, string engineVersion)
    {
        if (support is null || string.IsNullOrWhiteSpace(engineVersion))
        {
            return true;
        }

        if (!TryParseEngineVersion(engineVersion, out var currentVersion))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(support.Min)
            && TryParseEngineVersion(support.Min, out var minVersion)
            && currentVersion.CompareTo(minVersion) < 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(support.Max)
            && TryParseEngineVersion(support.Max, out var maxVersion)
            && currentVersion.CompareTo(maxVersion) > 0)
        {
            return false;
        }

        return true;
    }

    private static bool TryParseEngineVersion(string value, out Version version)
    {
        version = new Version();
        var normalized = value.Trim();
        if (normalized.Length > 0 && normalized[0] is 'r' or 'R' or 'd' or 'D')
        {
            normalized = normalized[1..];
        }

        if (!Version.TryParse(normalized, out var parsed) || parsed is null)
        {
            return false;
        }

        version = parsed;
        return true;
    }
}
