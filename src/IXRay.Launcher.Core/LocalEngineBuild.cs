namespace IXRay.Launcher.Core;

public sealed class LocalEngineBuild
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string GameId { get; set; } = "cop";
    public string BinariesPath { get; set; } = "";
    public string GamedataPath { get; set; } = "";
    public string FsConfigPath { get; set; } = "";
    public string DisplayName => $"{Name} · {Version} · {GameId.ToUpperInvariant()}";
}
