using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Models;

namespace IXRay.Launcher.Core.Packages;

internal static class AddonNames
{
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string RequireSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or ".." || value.Length > 150
            || value.EndsWith('.') || value.EndsWith(' ') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.Any(char.IsControl) || Regex.IsMatch(value, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase))
            throw new IOException("Недопустимое имя файла или папки аддона: " + value);
        return value;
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
    }
}
