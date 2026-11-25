using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal static class AddonNames
{
    private const string PreviousStcopId = "community.st-cop-3.7";
    private const string StcopId = "community.st-cop-wp";

    public static string CanonicalPackageId(string id)
        => string.Equals(id, PreviousStcopId, StringComparison.OrdinalIgnoreCase) ? StcopId : id;

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string RequireSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or ".." || value.Length > 150
            || value.EndsWith('.') || value.EndsWith(' ') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.Any(char.IsControl) || Regex.IsMatch(value, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?: *\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw (L("InvalidAddOnFileOrFolderName") + value).AsException(message => new IOException(message));
        return value;
    }

    public static string SevenZipEntryPath(string destination, string? name, bool isDirectory)
    {
        if (name is null) throw L("InvalidAddOnArchiveEntry").AsException(message => new IOException(message));
        var relative = name.Replace('\\', '/');
        if (isDirectory) relative = relative.TrimEnd('/');
        foreach (var segment in relative.Split('/'))
        {
            if (segment.IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0)
                throw (L("InvalidAddOnFileOrFolderName") + segment).AsException(message => new IOException(message));
            RequireSegment(segment);
        }

        var target = Path.GetFullPath(Path.Combine(destination, relative));
        if (!ManagedFiles.IsWithin(target, destination))
            throw L("ArchiveEntryOutsideDestination").AsException(message => new IOException(message));
        return target;
    }

    public static string Natural(PackageInfo package)
    {
        if (!string.IsNullOrWhiteSpace(package.FolderName)) return RequireSegment(package.FolderName.Trim());
        foreach (var source in package.Versions.SelectMany(v => v.Platforms).SelectMany(p => p.Sources))
            if (Uri.TryCreate(source.Url, UriKind.Absolute, out var uri)
                && uri.Host is "github.com" or "codeload.github.com")
            {
                var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1) return RequireSegment(parts[1]);
            }
        return RequireSegment(package.Id.Contains('.') ? package.Id[(package.Id.IndexOf('.') + 1)..] : package.Id);
    }

    public static IEnumerable<string> Aliases(PackageInfo package)
    {
        yield return Natural(package);
        yield return package.Id;
        yield return package.Id.Contains('.') ? package.Id[(package.Id.IndexOf('.') + 1)..] : package.Id;
        if (package.Id.Equals(StcopId, StringComparison.OrdinalIgnoreCase))
        {
            yield return PreviousStcopId;
            yield return PreviousStcopId["community.".Length..];
        }
    }
}
