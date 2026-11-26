using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Engine;

public sealed class EngineReleaseService(HttpClient http, string dataDirectory)
{
    private const string RepositoryUrl = "https://github.com/ixray-team/ixray-1.6-stcop";
    private static readonly Regex TagPattern = new(@"^r(?<version>\d+\.\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase);
    private static readonly Regex AssetPattern = new(@"^ixray-1\.6-r(?<version>\d+\.\d+(?:\.\d+)?)-engine-x64-game(?:-(?<game>[a-z0-9]+))?\.zip$", RegexOptions.IgnoreCase);
    private readonly string cachePath = Path.Combine(dataDirectory, "repository", "engine-releases.json");

    public async Task<EngineReleaseResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EngineRelease> releases;
        LocalizedText source = "GitHub API";
        try
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/ixray-team/ixray-1.6-stcop/releases?per_page=100");
                request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
                using var response = await http.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                releases = Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (releases.Count == 0) throw L("ReleaseListHasNoEngineArchives").AsException(message => new InvalidDataException(message));
            }
            catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
            {
                releases = await ReadWebsiteAsync(cancellationToken);
                source = L("GithubReleasesPage");
                if (releases.Count == 0) throw L("ReleasesPageHasNoCompatibleEngine").AsException(message => new InvalidDataException(message));
            }
        }
        catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
        {
            return await LoadCachedAsync(cancellationToken)
                ?? new([], L("EngineVersionsUnavailable", Describe(exception))) { IsOffline = true };
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporaryPath = cachePath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(releases), cancellationToken);
            File.Move(temporaryPath, cachePath, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(releases, L("EngineVersionsCacheWriteFailed", Describe(exception)));
        }
        return new(releases, L("EngineVersionsFormat", source));
    }

    public async Task<EngineReleaseResult?> LoadCachedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var cached = JsonSerializer.Deserialize<List<EngineRelease>>(await File.ReadAllTextAsync(cachePath, cancellationToken)) ?? [];
            var valid = cached.Where(release => release is not null && IsSupportedTag(release.Tag)
                && Version.TryParse(release.Version, out _)
                && !string.IsNullOrWhiteSpace(release.GameId) && Uri.IsWellFormedUriString(release.DownloadUrl, UriKind.Absolute)).ToList();
            return valid.Count > 0 ? new(valid, L("EngineVersionsLoadedFromCache")) { IsOffline = true } : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<EngineRelease> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw L("ExpectedAListOfReleases").AsException(message => new JsonException(message));
        var releases = new List<EngineRelease>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            var tag = ReadString(release, "tag_name");
            if (!IsSupportedTag(tag) || IsTrue(release, "draft") || IsTrue(release, "prerelease")) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            foreach (var asset in assets.EnumerateArray())
                AddAsset(releases, tag, ReadString(asset, "name"), ReadString(asset, "browser_download_url"));
        }
        return Sort(releases);
    }

    public static EngineRelease? Resolve(IEnumerable<EngineRelease> releases, string preference, string gameId, EngineSupport? support)
        => releases.Where(release => string.Equals(release.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .Where(release => preference == "auto" || string.Equals(release.Tag, preference, StringComparison.OrdinalIgnoreCase))
            .Where(release => EngineCompatibilityService.SupportsEngine(support, release.Tag))
            .OrderByDescending(release => Version.Parse(release.Version)).FirstOrDefault();

    private async Task<IReadOnlyList<EngineRelease>> ReadWebsiteAsync(CancellationToken cancellationToken)
    {
        var feed = XDocument.Parse(await http.GetStringAsync(RepositoryUrl + "/releases.atom", cancellationToken));
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var releases = new List<EngineRelease>();
        foreach (var entry in feed.Descendants(atom + "entry").Take(20))
        {
            var link = entry.Elements(atom + "link").Select(element => (string?)element.Attribute("href"))
                .FirstOrDefault(value => value?.StartsWith(RepositoryUrl + "/releases/tag/", StringComparison.Ordinal) == true);
            var tag = link?.Split('/').Last() ?? "";
            if (!IsSupportedTag(tag)) continue;
            var page = await http.GetStringAsync(link!, cancellationToken);
            if (Regex.IsMatch(page, @">\s*Pre-release\s*</span>", RegexOptions.IgnoreCase)) continue;
            var assets = await http.GetStringAsync(RepositoryUrl + "/releases/expanded_assets/" + tag, cancellationToken);
            foreach (Match match in Regex.Matches(assets, "href=\"(?<path>/ixray-team/ixray-1\\.6-stcop/releases/download/[^\" ]+\\.zip)\""))
            {
                var path = WebUtility.HtmlDecode(match.Groups["path"].Value);
                AddAsset(releases, tag, path.Split('/').Last(), "https://github.com" + path);
            }
        }
        return Sort(releases);
    }

    private static void AddAsset(List<EngineRelease> releases, string tag, string name, string url)
    {
        var match = AssetPattern.Match(name);
        if (!match.Success || !Uri.IsWellFormedUriString(url, UriKind.Absolute)
            || !Version.TryParse(match.Groups["version"].Value, out var assetVersion)
            || !assetVersion.Equals(Version.Parse(tag[1..]))) return;
        var game = match.Groups["game"].Value.ToLowerInvariant();
        releases.Add(new(tag, tag[1..], game.Length == 0 ? "cop" : game, name, url));
    }

    private static IReadOnlyList<EngineRelease> Sort(IEnumerable<EngineRelease> releases)
        => releases.OrderByDescending(release => Version.Parse(release.Version))
            .ThenBy(release => release.AssetName.EndsWith("-game.zip", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .DistinctBy(release => (release.Tag.ToLowerInvariant(), release.GameId.ToLowerInvariant())).ToList();

    private static bool IsSupportedTag(string tag)
        => tag is not null && TagPattern.IsMatch(tag) && Version.TryParse(tag[1..], out var version) && version >= new Version(1, 3, 1);

    private static string ReadString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static bool IsTrue(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool IsSourceFailure(Exception exception, CancellationToken cancellationToken)
        => exception is HttpRequestException or IOException or InvalidDataException or JsonException or System.Xml.XmlException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested;
}
