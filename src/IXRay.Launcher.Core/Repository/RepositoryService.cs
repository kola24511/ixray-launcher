using System.Net.Http.Json;
using System.Text.Json;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Repository;

public sealed class RepositoryService
{
    private const string RawRoot = "https://raw.githubusercontent.com/kola24511/launcher-manifest/main/";
    private const string ApiRoot = "https://api.github.com/repos/kola24511/launcher-manifest/contents/";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private readonly HttpClient http;
    private readonly string cachePath;

    public RepositoryService(HttpClient httpClient, string dataDirectory)
    {
        http = httpClient;
        cachePath = Path.Combine(dataDirectory, "repository", "catalog.json");
    }

    public async Task<RepositoryResult> LoadAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        RepositorySnapshot snapshot;
        try
        {
            // Publish one complete snapshot so a failed file never replaces half of the catalog.
            var platforms = await ReadManifestAsync<PlatformsRoot>("platforms.json", forceRefresh, cancellationToken);
            var packages = await ReadManifestAsync<PackagesRoot>("packages.json", forceRefresh, cancellationToken);
            var builds = await ReadManifestAsync<BuildsRoot>("builds.json", forceRefresh, cancellationToken);
            snapshot = new RepositorySnapshot
            {
                FetchedAt = DateTimeOffset.UtcNow, Platforms = platforms, Packages = packages, Builds = builds
            };
            Validate(snapshot);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or JsonException
            or UnauthorizedAccessException || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                var cached = await ReadCacheAsync(cancellationToken);
                return new(cached, L("CatalogCachedOnGithubIsUnavailable", cached.FetchedAt.ToLocalTime(), Describe(exception)), true);
            }
            catch (Exception cacheException) when (cacheException is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                return new(null, L("CatalogUnavailableWithoutCache", Describe(exception)));
            }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporaryPath = cachePath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(snapshot, JsonOptions), cancellationToken);
            File.Move(temporaryPath, cachePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(snapshot, L("CatalogLoadedCacheWriteFailed", Describe(exception)));
        }
        return new(snapshot, L("CatalogLoadedFromGithubAddOnsBuilds", snapshot.Packages.Official.Count, snapshot.Builds.Builds.Count));
    }

    public async Task<RepositoryResult?> LoadCachedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var cached = await ReadCacheAsync(cancellationToken);
            return new(cached, L("CatalogLoadedFromCache", cached.FetchedAt.ToLocalTime()), true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private async Task<RepositorySnapshot> ReadCacheAsync(CancellationToken cancellationToken)
    {
        var cached = JsonSerializer.Deserialize<RepositorySnapshot>(await File.ReadAllTextAsync(cachePath, cancellationToken), JsonOptions)
            ?? throw L("TheCatalogCacheIsEmpty").AsException(message => new InvalidDataException(message));
        Validate(cached);
        return cached;
    }

    private async Task<T> ReadManifestAsync<T>(string fileName, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ApiRoot + fileName + "?ref=main");
                request.Headers.UserAgent.ParseAdd("IXRay-Launcher/2.0");
                using var response = await http.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                if (body.RootElement.ValueKind != JsonValueKind.Object
                    || !body.RootElement.TryGetProperty("content", out var content)
                    || content.ValueKind != JsonValueKind.String)
                    throw L("TheGithubApiReturnedAnInvalidFile").AsException(message => new JsonException(message));
                var encoded = content.GetString();
                return JsonSerializer.Deserialize<T>(Convert.FromBase64String(encoded ?? ""), JsonOptions)
                    ?? throw L("Empty", fileName).AsException(message => new InvalidDataException(message));
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or FormatException or KeyNotFoundException)
            {
                // Raw remains usable if the unauthenticated API rate limit is exhausted.
            }
        }
        return await http.GetFromJsonAsync<T>(RawRoot + fileName, JsonOptions, cancellationToken)
            ?? throw L("Empty", fileName).AsException(message => new InvalidDataException(message));
    }

    private static void Validate(RepositorySnapshot snapshot)
    {
        if (snapshot.Platforms?.Platforms is not { Count: > 0 } platforms
            || platforms.Any(platform => platform is null || string.IsNullOrWhiteSpace(platform.Id) || string.IsNullOrWhiteSpace(platform.Name))
            || platforms.Select(platform => platform.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != platforms.Count
            || snapshot.Packages?.Official is null || snapshot.Packages.Community is null || snapshot.Builds?.Builds is null
            || snapshot.Packages.Official.Any(package => package is null || string.IsNullOrWhiteSpace(package.Id) || package.Versions is null
                || package.SupportedGameIds is null || package.Versions.Any(version => version is null || version.Platforms is null
                    || version.Platforms.Any(platform => platform is null || platform.Sources is null || platform.Dependencies is null
                    || platform.Sources.Any(source => source is null || source.Mirrors is null))))
            || snapshot.Builds.Builds.Any(build => build is null || string.IsNullOrWhiteSpace(build.Id) || build.SupportedGameIds is null
                || build.Versions is null || build.Versions.Any(version => version is null || version.Packages is null || version.Packages.Any(package => package is null))))
            throw L("InvalidCatalogStructure").AsException(message => new InvalidDataException(message));

        ValidatePatches(snapshot.Packages.CompatibilityPatches);

        foreach (var package in snapshot.Packages.Official)
        {
            package.Id = AddonNames.CanonicalPackageId(package.Id);
            if (package.Conflicts is { } conflicts)
                package.Conflicts = conflicts.Select(AddonNames.CanonicalPackageId).ToList();
            NormalizeSource(package);
            foreach (var platform in package.Versions.SelectMany(version => version.Platforms))
                platform.Dependencies = platform.Dependencies.Select(AddonNames.CanonicalPackageId).ToList();
        }
        foreach (var reference in snapshot.Builds.Builds.SelectMany(build => build.Versions).SelectMany(version => version.Packages))
            reference.Id = AddonNames.CanonicalPackageId(reference.Id);
        foreach (var requirement in snapshot.Packages.CompatibilityPatches.SelectMany(patch => patch.Requires))
            requirement.PackageId = AddonNames.CanonicalPackageId(requirement.PackageId);
    }

    private static void NormalizeSource(PackageInfo package)
    {
        if (package.Source is not { } source) return;
        if (package.Versions.Count != 0 || !source.IsGit || source.Ref is not { } reference
            || !GitAddonCache.IsSupportedRef(reference) || string.IsNullOrWhiteSpace(source.Url)
            || source.Mirrors is not { Count: 0 } || !string.IsNullOrEmpty(source.Sha256)
            || package.SupportedGameIds.Count == 0)
            throw (L("InvalidGitAddOnSource") + package.Id).AsException(message => new InvalidDataException(message));

        var label = reference.Split('/', 3)[2];
        if (reference.StartsWith("refs/tags/", StringComparison.Ordinal)
            && label[0] is 'r' or 'R' or 'v' or 'V' && Version.TryParse(label[1..], out _))
            label = label[1..];

        package.Versions = [new() { Version = label, Platforms = [new() { Sources = [source] }] }];
        package.Source = null;
    }

    private static void ValidatePatches(List<AddonCompatibilityPatch> patches)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (patches is null || patches.Any(patch => patch is null
            || string.IsNullOrWhiteSpace(patch.Id) || !ids.Add(patch.Id)
            || string.IsNullOrWhiteSpace(patch.Name) || string.IsNullOrWhiteSpace(patch.GameId)
            || patch.Requires is not { Count: >= 2 }
            || patch.Requires.Any(requirement => requirement is null || string.IsNullOrWhiteSpace(requirement.PackageId)
                || string.IsNullOrWhiteSpace(requirement.Version))
            || patch.Requires.Select(requirement => AddonNames.CanonicalPackageId(requirement.PackageId))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != patch.Requires.Count
            || patch.Source is not { Type: "archive", Sha256.Length: 64, Mirrors.Count: 0 } source
            || !source.Sha256.All(Uri.IsHexDigit) || !Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https"))
            throw L("InvalidAddOnCompatibilityPatchRule").AsException(message => new InvalidDataException(message));
    }
}
