using IXRay.Launcher.Core.Launching;

namespace IXRay.Launcher.Core;

public sealed class GameProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool? CreatedFromManifest { get; init; }
    public string GameId { get; set; } = "cop";
    public string GamePath { get; set; } = "";
    public string GamedataPath { get; set; } = "";
    public string EngineVersionPreference { get; set; } = "auto";
    public string BuildId { get; set; } = "";
    public string WorkflowRunUrl { get; set; } = "";
    public ActionsEngineBuild? ActionsEngine { get; set; }
    public string DisplayName => Name;

    public GameProfile WithLocalEngine(string buildId)
    {
        var profile = (GameProfile)MemberwiseClone();
        profile.BuildId = buildId;
        return profile;
    }

    public GameProfile WithOfficialEngine(string preference)
    {
        var profile = (GameProfile)MemberwiseClone();
        profile.EngineVersionPreference = preference;
        profile.BuildId = "";
        return profile;
    }
}
