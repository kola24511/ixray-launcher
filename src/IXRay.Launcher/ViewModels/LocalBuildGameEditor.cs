using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using IXRay.Launcher.Core;

namespace IXRay.Launcher.ViewModels;

public sealed partial class LocalBuildGameEditor(string gameId) : ObservableObject
{
    public string GameId { get; } = gameId;
    public string Name => GameId switch
    {
        "cop" => "Зов Припяти",
        "cs" => "Чистое Небо",
        "soc" => "Тень Чернобыля",
        _ => GameId
    };

    [ObservableProperty] private string gamedataPath = "";
    [ObservableProperty] private string fsConfigPath = "";

    public static IReadOnlyList<LocalBuildGameEditor> CreateAll()
        => LocalEngineBuild.SupportedGameIds.Select(id => new LocalBuildGameEditor(id)).ToArray();
}
