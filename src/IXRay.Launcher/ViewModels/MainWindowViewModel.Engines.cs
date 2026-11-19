using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Engine;

namespace IXRay.Launcher.ViewModels;

public sealed record EngineChoice(string Id, string Label);

public partial class MainWindowViewModel
{
    private IReadOnlyList<EngineRelease> engineReleases = [];
    private bool rebuildingEngineChoices;
    public ObservableCollection<EngineChoice> EngineChoices { get; } = [];
    [ObservableProperty] private string selectedEngineChoice = "auto";
    [ObservableProperty] private string engineStatus = "Загрузка версий движка…";
    public string ActiveEngineLabel => SelectedProfile is null ? "" : GetEngineVersion(SelectedProfile) is { Length: > 0 } version
        ? $"Движок · {version}" : "Для этой игры пока нет подходящего релиза движка";

    partial void OnGameIdChanged(string value) => RebuildEngineChoices();

    partial void OnSelectedEngineChoiceChanged(string value)
    {
        if (rebuildingEngineChoices) return;
        ProfileBuildId = value?.StartsWith("local:", StringComparison.Ordinal) == true ? value[6..] : "";
    }

    partial void OnProfileBuildIdChanged(string value)
    {
        if (rebuildingEngineChoices) return;
        if (!string.IsNullOrEmpty(value)) SelectedEngineChoice = "local:" + value;
        else if (SelectedEngineChoice?.StartsWith("local:", StringComparison.Ordinal) == true) SelectedEngineChoice = "auto";
    }

    private void RebuildEngineChoices()
    {
        var selection = string.IsNullOrEmpty(SelectedEngineChoice) ? "auto" : SelectedEngineChoice;
        var support = Games.FirstOrDefault(game => game.Id == GameId)?.EngineSupport;
        var automatic = EngineReleaseService.Resolve(engineReleases, "auto", GameId, support);
        rebuildingEngineChoices = true;
        try
        {
            EngineChoices.Clear();
            EngineChoices.Add(new("auto", automatic is null
                ? "Автоматически — подходящего релиза пока нет"
                : $"Автоматически — {automatic.Tag}"));
            foreach (var release in engineReleases.Where(release => string.Equals(release.GameId, GameId, StringComparison.OrdinalIgnoreCase))
                         .Where(release => EngineCompatibilityService.SupportsEngine(support, release.Tag)))
                EngineChoices.Add(new(release.Tag, release.Tag));
            foreach (var build in Builds.Where(build => build.GameId == GameId
                         && (DeveloperMode || build.Id == ProfileBuildId || build.Id == SelectedProfile?.BuildId)))
                EngineChoices.Add(new("local:" + build.Id, $"Локальная · {build.Name} · {build.Version}"));
            if (!EngineChoices.Any(choice => choice.Id == selection))
                EngineChoices.Add(new(selection, $"{selection} — недоступна для выбранной игры"));
            SelectedEngineChoice = selection;
        }
        finally
        {
            rebuildingEngineChoices = false;
        }
        OnPropertyChanged(nameof(ActiveEngineLabel));
    }

    private string GetEngineVersion(GameProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.BuildId))
            return Builds.FirstOrDefault(build => build.Id == profile.BuildId && build.GameId == profile.GameId)?.Version ?? "";
        var support = Games.FirstOrDefault(game => game.Id == profile.GameId)?.EngineSupport;
        return EngineReleaseService.Resolve(engineReleases, profile.EngineVersionPreference, profile.GameId, support)?.Tag ?? "";
    }
}
