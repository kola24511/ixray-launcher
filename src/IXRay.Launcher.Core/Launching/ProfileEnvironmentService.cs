using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

public sealed class ProfileEnvironmentService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);
    private static readonly string[] ArchiveDirectories = ["resources", "patches", "localization", "levels", "mp"];

    public static bool SupportsGame(string? gameId) => gameId is not null && LocalEngineBuild.SupportedGameIds.Contains(gameId);

    public string GetProfileDirectory(GameProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || !Regex.IsMatch(profile.Id, @"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$"))
            throw L("InvalidProfileId").AsException(message => new InvalidDataException(message));
        var path = Path.Combine(dataDirectory, "profiles", profile.Id);
        files.RequireOwned(path);
        files.RequireOwned(Path.Combine(path, ".check"));
        return path;
    }

    public bool ClearShaderCache(GameProfile profile, ProfileEngineScope? scope = null)
    {
        var root = GetProfileDirectory(profile);
        var cache = scope is null ? Path.Combine(root, "userdata", "shaders_cache") : ShaderCachePath(root, scope);
        files.RequireOwned(Path.Combine(cache, ".check"));
        if (!Directory.Exists(cache)) return false;

        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        if (!Directory.Exists(cache) || !Directory.EnumerateFileSystemEntries(cache).Any()) return false;
        files.DeleteTree(cache);
        if (scope is not null) Directory.CreateDirectory(cache);
        return true;
    }

    private static string ShaderCachePath(string profileDirectory, ProfileEngineScope scope)
        => Path.Combine(profileDirectory, "shader-caches", scope.DirectoryName);

    private void SelectShaderCache(string profileDirectory, string userdata, ProfileEngineScope scope)
    {
        var cache = Path.GetFullPath(ShaderCachePath(profileDirectory, scope));
        files.RequireOwned(Path.Combine(cache, ".check"));
        Directory.CreateDirectory(cache);

        // IX-Ray writes to shaders_cache under the shared app data root.
        var active = Path.Combine(userdata, "shaders_cache");
        if (Path.Exists(active))
        {
            var directory = new DirectoryInfo(active);
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var target = directory.ResolveLinkTarget(returnFinalTarget: false)?.FullName;
                var cacheRoot = Path.GetDirectoryName(cache);
                if (target is null || !string.Equals(Path.GetDirectoryName(target), cacheRoot, StringComparison.OrdinalIgnoreCase)
                    || !ProfileEngineScope.IsEngineDirectoryName(Path.GetFileName(target)))
                    throw (L("UnexpectedShaderCacheLink") + active).AsException(message => new IOException(message));
                if (string.Equals(target, cache, StringComparison.OrdinalIgnoreCase)) return;
                Directory.Delete(active, recursive: false);
            }
            else
            {
                if (!directory.Exists)
                    throw (L("UnexpectedShaderCacheLink") + active).AsException(message => new IOException(message));
                var legacy = Path.Combine(profileDirectory, "shader-caches", "legacy");
                if (Path.Exists(legacy)) legacy += "-" + Guid.NewGuid().ToString("N");
                files.RequireOwned(legacy);
                Directory.Move(active, legacy);
            }
        }
        DirectoryJunction.Create(active, cache);
    }

    public Task<string> PrepareAsync(GameProfile profile, string engineRoot, bool localBuild = false,
        string? fsConfigPath = null, IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default,
        string? buildGamedataPath = null)
        => PrepareAsync(profile, engineRoot, [], localBuild, fsConfigPath, progress, cancellationToken, buildGamedataPath);

    internal async Task<string> PrepareAsync(GameProfile profile, string engineRoot, IReadOnlyList<PreparedAddonPatch> patches,
        bool localBuild = false, string? fsConfigPath = null, IProgress<LaunchProgress>? progress = null,
        CancellationToken cancellationToken = default, string? buildGamedataPath = null,
        IReadOnlyList<InstalledAddon>? activeAddons = null, ProfileEngineScope? engineScope = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var original = ResolveOriginalGame(profile);
        var runtime = GetRuntimeDirectory(profile);
        var profileDirectory = Path.GetDirectoryName(runtime)!;
        var bin = RequireBinaries(engineRoot, profile.GameId);
        var fs = ResolveFsConfig(engineRoot, fsConfigPath, localBuild, profile.GameId)
            ?? throw L("BuildMissingFsgame").AsException(message => new InvalidDataException(message));
        var gamedata = ResolveGamedata(profile, engineRoot, localBuild, buildGamedataPath);
        RequireGamedataDirectory(gamedata);
        var (archiveFolders, looseArchives) = ResolveGameArchives(original);

        Directory.CreateDirectory(profileDirectory);
        var userdata = Path.Combine(profileDirectory, "userdata");
        var addons = Path.Combine(profileDirectory, "addons");
        files.RequireOwned(Path.Combine(userdata, ".check"));
        files.RequireOwned(Path.Combine(addons, ".check"));
        Directory.CreateDirectory(userdata);
        Directory.CreateDirectory(addons);
        if (engineScope is not null)
        {
            new ProfileSaves(dataDirectory, engineScope).EnsureDirectory(profile);
            new ProfileLogs(dataDirectory).EnsureEngineDirectory(profile, engineScope);
        }
        var staging = runtime + ".preparing";
        files.DeleteTree(staging);
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new(L("PreparingProfileBinaries")));
            await files.CopyTreeAsync(bin, Path.Combine(staging, "bin"), cancellationToken);
            progress?.Report(new(L("PreparingProfileGameData")));
            await files.CopyTreeAsync(gamedata, Path.Combine(staging, "gamedata"), cancellationToken);
            var runtimeConfig = Path.Combine(staging, "fsgame.ltx");
            foreach (var config in Directory.EnumerateFiles(Path.GetDirectoryName(fs)!).Where(path =>
                         (path.EndsWith(".ltx", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path) == ".xrignore")
                         && !string.Equals(Path.GetFileName(path), "fsgame.ltx", StringComparison.OrdinalIgnoreCase)))
                await files.CopyFileAsync(config, Path.Combine(staging, Path.GetFileName(config)), cancellationToken);
            await files.CopyFileAsync(fs, runtimeConfig, cancellationToken);
            await PrepareFsConfigAsync(runtimeConfig, engineScope, cancellationToken);
            progress?.Report(new(L("LinkingOriginalArchives")));
            foreach (var name in archiveFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DirectoryJunction.Create(Path.Combine(staging, name), Path.Combine(original, name));
            }
            // CoP normally keeps archives in directories. Loose archives are copied when present,
            // so deployment also works across volumes without privileged file symlinks.
            foreach (var archive in looseArchives)
                await files.CopyFileAsync(archive, Path.Combine(staging, Path.GetFileName(archive)), cancellationToken);
            if (File.Exists(Path.Combine(original, "steam_appid.txt")))
                await files.CopyFileAsync(Path.Combine(original, "steam_appid.txt"), Path.Combine(staging, "steam_appid.txt"), cancellationToken);
            DirectoryJunction.Create(Path.Combine(staging, "_appdata_ixray_"), userdata);
            await AddonCompatibilityService.MountAsync(files, addons, Path.Combine(staging, "ixr_addons"),
                patches, progress, cancellationToken, activeAddons);
            cancellationToken.ThrowIfCancellationRequested();
            if (engineScope is not null) SelectShaderCache(profileDirectory, userdata, engineScope);
            files.PublishDirectory(staging, runtime);
            return runtime;
        }
        finally { files.DeleteTree(staging); }
    }

    internal string ResolveOriginalGame(GameProfile profile)
    {
        if (!SupportsGame(profile.GameId)) throw L("LaunchingThisGameIsNotSupportedYet").AsException(message => new InvalidDataException(message));
        if (string.IsNullOrWhiteSpace(profile.GamePath) || !Directory.Exists(profile.GamePath))
            throw L("ProfileGameFolderRequired").AsException(message => new DirectoryNotFoundException(message));
        var original = Path.GetFullPath(profile.GamePath);
        if (ManagedFiles.IsWithin(original, dataDirectory) || ManagedFiles.IsWithin(dataDirectory, original))
            throw L("GameFolderOverlapsLauncherData").AsException(message => new IOException(message));
        return original;
    }

    internal string GetRuntimeDirectory(GameProfile profile)
    {
        var runtime = Path.Combine(GetProfileDirectory(profile), "game");
        if (Directory.Exists(runtime) && File.GetAttributes(runtime).HasFlag(FileAttributes.ReparsePoint))
            throw L("GameWorkingFolderIsLink").AsException(message => new IOException(message));
        return runtime;
    }

    internal static (List<string> Folders, List<string> Files) ResolveGameArchives(string original)
    {
        var folders = ArchiveDirectories.Where(name => Directory.Exists(Path.Combine(original, name))).ToList();
        var files = Directory.EnumerateFiles(original).Where(IsGameArchive).ToList();
        if (folders.Count == 0 && files.Count == 0)
            throw L("GameArchivesMissing").AsException(message => new InvalidDataException(message));
        return (folders, files);
    }

    internal static string RequireBinaries(string engineRoot, string gameId)
    {
        if (!string.IsNullOrWhiteSpace(engineRoot)
            && LocalBuildImportService.FindBinaries(engineRoot, gameId) is { } binaries)
            return binaries;

        var issue = L(gameId == "soc" ? "LaunchCheckMissingSocExecutable" : "BuildMissingEngineExecutable");
        if (!string.IsNullOrWhiteSpace(engineRoot)) issue += $" · {engineRoot}";
        throw issue.AsException(message => new InvalidDataException(message));
    }

    internal static void RequireGamedataDirectory(string gamedata)
    {
        if (!Directory.Exists(gamedata))
            throw L("GameDataNotFound", gamedata).AsException(message => new DirectoryNotFoundException(message));
    }

    internal static string? ResolveFsConfig(string engineRoot, string? fsConfigPath, bool localBuild, string gameId)
    {
        if (string.IsNullOrWhiteSpace(fsConfigPath))
        {
            if (localBuild)
                throw L("LocalBuildLtxRequired").AsException(message => new InvalidDataException(message));
            return LocalBuildImportService.FindConfig(engineRoot, gameId);
        }

        var configuredPath = Path.GetFullPath(fsConfigPath);
        var selectedConfig = Directory.Exists(configuredPath)
            ? LocalBuildImportService.FindConfig(configuredPath, gameId)
            : File.Exists(configuredPath) ? configuredPath : null;
        if (selectedConfig is null)
            throw (L("BuildMissingFsgame") + $" {configuredPath}").AsException(message => new InvalidDataException(message));

        if (string.Equals(Path.GetFileName(selectedConfig), "fs.ltx", StringComparison.OrdinalIgnoreCase)
            && File.ReadLines(selectedConfig).Any(line => line.TrimStart().StartsWith("$sdk_root$", StringComparison.OrdinalIgnoreCase)))
            throw L("LocalBuildSdkLtx", selectedConfig).AsException(message => new InvalidDataException(message));
        return selectedConfig;
    }

    internal static string ResolveGamedata(GameProfile profile, string engineRoot, bool localBuild, string? buildGamedataPath)
    {
        if (localBuild)
        {
            if (string.IsNullOrWhiteSpace(buildGamedataPath))
                throw L("LocalBuildGamedataRequired").AsException(message => new DirectoryNotFoundException(message));
            return Path.GetFullPath(buildGamedataPath);
        }

        var path = (profile.GamedataPath?.Trim() ?? "").TrimEnd('\\', '/');
        var variant = "gamedata_" + profile.GameId;
        if (path.Length > 0 && !path.Equals("gamedata", StringComparison.OrdinalIgnoreCase)
            && !path.Equals(variant, StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(profile.GamePath, path));

        var specific = Path.Combine(engineRoot, variant);
        return Directory.Exists(specific) ? specific : Path.Combine(engineRoot, "gamedata");
    }

    private static bool IsGameArchive(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.StartsWith(".db", StringComparison.OrdinalIgnoreCase) || extension.StartsWith(".xdb", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task PrepareFsConfigAsync(string path, ProfileEngineScope? engineScope, CancellationToken cancellationToken)
    {
        var lines = await File.ReadAllLinesAsync(path, cancellationToken);
        await File.WriteAllLinesAsync(path, BuildFsConfigLines(lines, engineScope), cancellationToken);
    }

    internal static IEnumerable<string> BuildFsConfigLines(string[] lines, ProfileEngineScope? engineScope = null)
    {
        var saveDirectory = ProfileSaves.RelativeDirectory(engineScope).Replace('/', '\\');
        var logDirectory = ProfileLogs.RelativeDirectory(engineScope).Replace('/', '\\');
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["$app_data_root$"] = @"true|false|_appdata_ixray_\",
            ["$game_data$"] = @"false|true|$fs_root$|gamedata\",
            ["$arch_dir_addons$"] = @"true|true|$fs_root$|ixr_addons\",
            ["$logs$"] = $@"true|false|$app_data_root$|{logDirectory}\",
            ["$screenshots$"] = @"true|false|$app_data_root$|screenshots\",
            ["$game_saves$"] = $@"true|false|$app_data_root$|{saveDirectory}\",
            ["$downloads$"] = @"false|false|$app_data_root$"
        };
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], @"^\s*(\$[^$]+\$)\s*=");
            if (match.Success && replacements.TryGetValue(match.Groups[1].Value, out var value))
            {
                var key = match.Groups[1].Value;
                lines[i] = key + " = " + value;
                found.Add(key);
            }
        }
        var missingRequired = new[] { "$app_data_root$", "$game_data$" }.Where(key => !found.Contains(key)).ToArray();
        if (missingRequired.Length > 0)
            throw (L("FsgameMissingRequiredPaths") + $" ({string.Join(", ", missingRequired)})")
                .AsException(message => new InvalidDataException(message));
        var missing = replacements.Where(pair => !found.Contains(pair.Key)).Select(pair => pair.Key + " = " + pair.Value);
        return lines.Concat(missing);
    }
}
