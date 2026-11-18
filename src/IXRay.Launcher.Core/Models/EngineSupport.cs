namespace IXRay.Launcher.Core.Models;

/// <summary>Inclusive engine version window a package / build / platform supports.</summary>
public class EngineSupport
{
    public string Min { get; set; } = string.Empty;

    public string Max { get; set; } = string.Empty;
}
