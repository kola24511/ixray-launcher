using System.Net.Http.Json;
using System.Text.Json;
using IXRay.Launcher.Core.Models;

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
                var cached = JsonSerializer.Deserialize<RepositorySnapshot>(await File.ReadAllTextAsync(cachePath, cancellationToken), JsonOptions)
                    ?? throw new InvalidDataException("Пустой кэш каталога");
                Validate(cached);
                return new(cached, $"Каталог из кэша от {cached.FetchedAt.ToLocalTime():dd.MM.yyyy HH:mm}. GitHub недоступен — {exception.Message}", true);
            }
            catch (Exception cacheException) when (cacheException is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                return new(null, $"Не удалось загрузить каталог — {exception.Message}. Рабочий кэш отсутствует.");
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
            return new(snapshot, $"Каталог загружен с GitHub. Не удалось сохранить кэш — {exception.Message}");
        }
        return new(snapshot, $"Каталог загружен с GitHub · {snapshot.Packages.Official.Count} пакетов · {snapshot.Builds.Builds.Count} сборок");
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
                    throw new JsonException("GitHub API вернул некорректный файл");
                var encoded = content.GetString();
                return JsonSerializer.Deserialize<T>(Convert.FromBase64String(encoded ?? ""), JsonOptions)
                    ?? throw new InvalidDataException($"Пустой {fileName}");
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or FormatException or KeyNotFoundException)
            {
                // Raw remains usable if the unauthenticated API rate limit is exhausted.
            }
        }
        return await http.GetFromJsonAsync<T>(RawRoot + fileName, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException($"Пустой {fileName}");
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
            throw new InvalidDataException("Некорректная структура каталога");
    }
}
