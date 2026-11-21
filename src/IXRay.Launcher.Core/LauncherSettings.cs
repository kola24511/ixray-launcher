namespace IXRay.Launcher.Core;

public sealed record LauncherSettings
{
    public string Language { get; init; } = "ru";
    public bool DeveloperMode { get; init; }
}
