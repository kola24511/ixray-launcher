using IXRay.Launcher.Core.Localization;

namespace IXRay.Launcher.Core.Engine;

public sealed record EngineRelease(string Tag, string Version, string GameId, string AssetName, string DownloadUrl);
public sealed record EngineReleaseResult(IReadOnlyList<EngineRelease> Releases, LocalizedText Text)
{
    public bool IsOffline { get; init; }
    public string Message => Text.ToString();
}
