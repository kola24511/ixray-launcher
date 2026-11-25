using IXRay.Launcher.Core.Localization;

namespace IXRay.Launcher.Core.Launching;

public sealed record LaunchProgress(LocalizedText Text, double? Percent = null)
{
    public string Message => Text.ToString();
}
