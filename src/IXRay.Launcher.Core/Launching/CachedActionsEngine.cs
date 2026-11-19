using System.Text.RegularExpressions;

namespace IXRay.Launcher.Core.Launching;

public sealed record ActionsEngineBuild(string CacheKey, int RunNumber, string Commit, string Version)
{
    public string DisplayName => $"Сохранённая сборка · #{RunNumber} · {(Commit is { Length: > 7 } sha ? sha[..7] : Commit)}";
}

public static class CachedActionsEngine
{
    public static LocalEngineBuild Resolve(ActionsEngineBuild build, string dataDirectory)
    {
        if (build.CacheKey is not { } key || !Regex.IsMatch(key, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Некорректный ключ сохранённой сборки");

        var path = Path.Combine(dataDirectory, "actions-engines", key);
        new ManagedFiles(dataDirectory).RequireOwned(Path.Combine(path, ".check"));
        if (!File.Exists(Path.Combine(path, "bin", "xrEngine.exe"))
            || !File.Exists(Path.Combine(path, "fsgame.ltx"))
            || !Directory.Exists(Path.Combine(path, "gamedata")))
            throw new InvalidDataException("Файлы сохранённой сборки не найдены");

        return new LocalEngineBuild
        {
            Id = key,
            Name = build.DisplayName,
            Version = build.Version,
            GameId = "cop",
            BinariesPath = path,
            FsConfigPath = path
        };
    }
}
