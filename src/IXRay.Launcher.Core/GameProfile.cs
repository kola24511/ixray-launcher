namespace IXRay.Launcher.Core;

public sealed class GameProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string GameId { get; set; } = "cop";
    public string GamePath { get; set; } = "";
    public string WorkflowRunUrl { get; set; } = "";
    public string DisplayName => $"{Name} · {GameId.ToUpperInvariant()}";
}
