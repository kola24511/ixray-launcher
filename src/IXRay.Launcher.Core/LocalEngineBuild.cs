namespace IXRay.Launcher.Core;

public sealed class LocalEngineBuild
{
    public static IReadOnlyList<string> SupportedGameIds { get; } = Array.AsReadOnly(new[] { "cop", "cs", "soc" });

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string GameId { get; set; } = "cop";
    public string BinariesPath { get; set; } = "";
    public string GamedataPath { get; set; } = "";
    public string FsConfigPath { get; set; } = "";
    public Dictionary<string, LocalEngineGameFiles>? GameFiles { get; set; }

    public string DisplayName => GameFiles is null
        ? $"{Name} · {Version} · {GameId.ToUpperInvariant()}" : $"{Name} · {Version}";

    public LocalEngineGameFiles? GetGameFiles(string? gameId)
    {
        if (string.IsNullOrEmpty(gameId)) return null;
        return GameFiles is { } files ? files.GetValueOrDefault(gameId)
            : GameId == gameId ? new(GamedataPath, FsConfigPath) : null;
    }
}

public sealed record LocalEngineGameFiles(string GamedataPath, string FsConfigPath);
