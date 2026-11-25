using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed partial class LocalBuildGameEditor(string gameId) : ObservableObject
{
    public string GameId { get; } = gameId;
    public LocalizedText Name => GameId switch
    {
        "cop" => L("CallOfPripyat"),
        "cs" => L("ClearSky"),
        "soc" => L("ShadowOfChernobyl"),
        _ => GameId
    };

    [ObservableProperty] private string gamedataPath = "";
    [ObservableProperty] private string fsConfigPath = "";

    public static IReadOnlyList<LocalBuildGameEditor> CreateAll()
        => LocalEngineBuild.SupportedGameIds.Select(id => new LocalBuildGameEditor(id)).ToArray();
}
