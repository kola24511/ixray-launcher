using System.Text.RegularExpressions;

namespace IXRay.Launcher.Core.Launching;

public sealed class ProfileEnvironmentService(string dataDirectory)
{
    private readonly ManagedFiles files = new(dataDirectory);
    private static readonly string[] ArchiveDirectories = ["resources", "patches", "localization", "levels", "mp"];

    public string GetProfileDirectory(GameProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || !Regex.IsMatch(profile.Id, @"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$"))
            throw new InvalidDataException("Некорректный идентификатор профиля");
        var path = Path.Combine(dataDirectory, "profiles", profile.Id);
        files.RequireOwned(path);
        files.RequireOwned(Path.Combine(path, ".check"));
        return path;
    }

    public bool ClearShaderCache(GameProfile profile)
    {
        var cache = Path.Combine(GetProfileDirectory(profile), "userdata", "shaders_cache");
        files.RequireOwned(Path.Combine(cache, ".check"));
        if (!Directory.Exists(cache)) return false;

        using var lease = ProfileLaunchLease.Acquire(dataDirectory, profile);
        files.DeleteTree(cache);
        return true;
    }

    public async Task<string> PrepareAsync(GameProfile profile, string engineRoot, bool localBuild = false,
        string? fsConfigPath = null, IProgress<LaunchProgress>? progress = null, CancellationToken cancellationToken = default,
        string? buildGamedataPath = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.GameId != "cop") throw new InvalidDataException("Пока реализован запуск только Зова Припяти");
        if (string.IsNullOrWhiteSpace(profile.GamePath) || !Directory.Exists(profile.GamePath))
            throw new DirectoryNotFoundException("Укажите папку установленной игры в настройках профиля");
        var original = Path.GetFullPath(profile.GamePath);
        if (ManagedFiles.IsWithin(original, dataDirectory) || ManagedFiles.IsWithin(dataDirectory, original))
            throw new IOException("Папка оригинальной игры пересекается с каталогом данных лаунчера");
        var profileDirectory = GetProfileDirectory(profile);
        var runtime = Path.Combine(profileDirectory, "game");
        if (Directory.Exists(runtime) && File.GetAttributes(runtime).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Рабочая папка игры не должна быть внешней ссылкой");
        var bin = LocalBuildImportService.FindBinaries(engineRoot, profile.GameId)
            ?? throw new InvalidDataException("В выбранной сборке отсутствует xrEngine.exe");
        var fs = ResolveFsConfig(engineRoot, fsConfigPath, localBuild)
            ?? throw new InvalidDataException("В сборке отсутствует fsgame.ltx. Укажите файл LTX в настройках локальной сборки.");
        var gamedata = ResolveGamedata(profile, engineRoot, localBuild, buildGamedataPath);
        if (!Directory.Exists(gamedata)) throw new DirectoryNotFoundException("Геймдата не найдена: " + gamedata);
        var archiveFolders = ArchiveDirectories.Where(name => Directory.Exists(Path.Combine(original, name))).ToList();
        var looseArchives = Directory.EnumerateFiles(original).Where(IsGameArchive).ToList();
        if (archiveFolders.Count == 0 && looseArchives.Count == 0)
            throw new InvalidDataException("В выбранной папке не найдены каталоги игровых архивов ЗП");

        Directory.CreateDirectory(profileDirectory);
        var userdata = Path.Combine(profileDirectory, "userdata");
        var addons = Path.Combine(profileDirectory, "addons");
        files.RequireOwned(Path.Combine(userdata, ".check"));
        files.RequireOwned(Path.Combine(addons, ".check"));
        Directory.CreateDirectory(userdata);
        Directory.CreateDirectory(addons);
        var staging = runtime + ".preparing";
        files.DeleteTree(staging);
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new("Подготовка бинарников профиля"));
            await files.CopyTreeAsync(bin, Path.Combine(staging, "bin"), cancellationToken);
            progress?.Report(new("Подготовка геймдаты профиля"));
            await files.CopyTreeAsync(gamedata, Path.Combine(staging, "gamedata"), cancellationToken);
            var runtimeConfig = Path.Combine(staging, "fsgame.ltx");
            foreach (var config in Directory.EnumerateFiles(Path.GetDirectoryName(fs)!).Where(path =>
                         (path.EndsWith(".ltx", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path) == ".xrignore")
                         && !string.Equals(Path.GetFileName(path), "fsgame.ltx", StringComparison.OrdinalIgnoreCase)))
                await files.CopyFileAsync(config, Path.Combine(staging, Path.GetFileName(config)), cancellationToken);
            await files.CopyFileAsync(fs, runtimeConfig, cancellationToken);
            await PrepareFsConfigAsync(runtimeConfig, cancellationToken);
            progress?.Report(new("Подключение оригинальных архивов"));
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
            DirectoryJunction.Create(Path.Combine(staging, "ixr_addons"), addons);
            cancellationToken.ThrowIfCancellationRequested();
            files.PublishDirectory(staging, runtime);
            return runtime;
        }
        finally { files.DeleteTree(staging); }
    }

    private static string? ResolveFsConfig(string engineRoot, string? fsConfigPath, bool localBuild)
    {
        if (!string.IsNullOrWhiteSpace(fsConfigPath))
            return File.Exists(fsConfigPath) ? Path.GetFullPath(fsConfigPath) : LocalBuildImportService.FindConfig(fsConfigPath);

        var config = LocalBuildImportService.FindConfig(engineRoot);
        if (config is null && localBuild && IsBinariesDirectory(engineRoot))
            config = LocalBuildImportService.FindConfig(Directory.GetParent(Path.GetFullPath(engineRoot))!.FullName);
        return config;
    }

    private static bool IsBinariesDirectory(string path)
        => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).ToLowerInvariant() is "bin" or "bins";

    private static string ResolveGamedata(GameProfile profile, string engineRoot, bool localBuild, string? buildGamedataPath)
    {
        var path = profile.GamedataPath?.Trim() ?? "";
        if (path.Length == 0 || string.Equals(path.TrimEnd('\\', '/'), "gamedata", StringComparison.OrdinalIgnoreCase))
        {
            if (localBuild && !string.IsNullOrWhiteSpace(buildGamedataPath)) return buildGamedataPath;
            var bundled = Path.Combine(engineRoot, "gamedata");
            if (localBuild && !Directory.Exists(bundled) && IsBinariesDirectory(engineRoot))
                bundled = Path.Combine(Directory.GetParent(Path.GetFullPath(engineRoot))!.FullName, "gamedata");
            return !localBuild || Directory.Exists(bundled) ? bundled : Path.Combine(profile.GamePath, "gamedata");
        }
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(profile.GamePath, path));
    }

    private static bool IsGameArchive(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.StartsWith(".db", StringComparison.OrdinalIgnoreCase) || extension.StartsWith(".xdb", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task PrepareFsConfigAsync(string path, CancellationToken cancellationToken)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["$app_data_root$"] = @"true|false|_appdata_ixray_\",
            ["$game_data$"] = @"false|true|$fs_root$|gamedata\",
            ["$arch_dir_addons$"] = @"true|true|$fs_root$|ixr_addons\",
            ["$logs$"] = @"true|false|$app_data_root$|logs\",
            ["$screenshots$"] = @"true|false|$app_data_root$|screenshots\",
            ["$game_saves$"] = @"true|false|$app_data_root$|savedgames\",
            ["$downloads$"] = @"false|false|$app_data_root$"
        };
        var lines = await File.ReadAllLinesAsync(path, cancellationToken);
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
        if (!found.Contains("$app_data_root$") || !found.Contains("$game_data$"))
            throw new InvalidDataException("В fsgame.ltx отсутствуют обязательные пути геймдаты или пользовательских данных");
        var missing = replacements.Where(pair => !found.Contains(pair.Key)).Select(pair => pair.Key + " = " + pair.Value);
        await File.WriteAllLinesAsync(path, lines.Concat(missing), cancellationToken);
    }
}
