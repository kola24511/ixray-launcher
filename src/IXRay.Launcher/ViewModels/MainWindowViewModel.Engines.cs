using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Engine;

namespace IXRay.Launcher.ViewModels;

public sealed record EngineChoice(string Id, string Label, bool IsCurrent = false);

public partial class MainWindowViewModel
{
    private IReadOnlyList<EngineRelease> engineReleases = [];
    private bool rebuildingEngineChoices;
    public ObservableCollection<EngineChoice> EngineChoices { get; } = [];
    public bool HasProfileEngineChoices => EngineChoices.Any(choice => choice.Id != "auto");
    public string ProfileEngineEmptyText => RequiresLocalProfileBuild ? "Добавьте локальную сборку"
        : IsCatalogLoading ? "Загрузка релизов…"
        : "Нет подходящих релизов";
    [ObservableProperty] private string selectedEngineChoice = "auto";
    [ObservableProperty] private string engineStatus = "Загрузка версий движка…";
    public string ActiveEngineLabel => SelectedProfile is null ? ""
        : SelectedProfile.ActionsEngine is { } build ? build.DisplayName
        : GetEngineVersion(SelectedProfile) is { Length: > 0 } version
        ? $"Движок · {version}" : "Для этой игры пока нет подходящего релиза движка";

    public IReadOnlyList<EngineChoice> QuickEngineVersions
    {
        get
        {
            if (SelectedProfile is not { ActionsEngine: null } profile) return [];
            var choices = GetOfficialEngineChoices(profile.GameId);
            if (choices.Count < 2) return [];
            return choices.Select(choice => choice with
            {
                IsCurrent = string.IsNullOrEmpty(profile.BuildId)
                    && string.Equals(choice.Id, profile.EngineVersionPreference, StringComparison.OrdinalIgnoreCase)
            }).ToArray();
        }
    }

    public bool HasQuickEngineVersions => QuickEngineVersions.Count > 0;
    public string QuickEngineVersionsEmptyText => SelectedProfile is null ? "Выберите профиль"
        : IsActionsProfile ? "За этим профилем закреплена сохранённая сборка."
        : IsCatalogLoading ? "Загрузка релизов…"
        : "Для этой игры нет доступных релизов.";

    public bool CanChangeProfileEngine => !loadFailed && SelectedProfile is { ActionsEngine: null }
        && !IsPreparingGame && !IsGameRunning && !IsAddonBusy && !IsCatalogLoading;

    [RelayCommand]
    private void SelectProfileRelease(string preference)
    {
        if (!CanChangeProfileEngine || SelectedProfile is not { } profile) return;
        var choice = QuickEngineVersions.FirstOrDefault(choice => choice.Id == preference);
        if (choice is null || choice.IsCurrent) return;
        var index = Profiles.IndexOf(profile);
        if (index < 0) return;

        var updated = profile.WithOfficialEngine(choice.Id);
        try
        {
            store.Save(Profiles.Select(item => item == profile ? updated : item));
            Profiles[index] = updated;
            SelectedProfile = updated;
            Status = $"Движок профиля «{updated.Name}» · {choice.Label}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось сохранить версию движка — {exception.Message}";
        }
    }

    private IReadOnlyList<EngineChoice> GetOfficialEngineChoices(string gameId)
    {
        var support = Games.FirstOrDefault(game => game.Id == gameId)?.EngineSupport;
        var releases = engineReleases.Where(release => string.Equals(release.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .Where(release => EngineCompatibilityService.SupportsEngine(support, release.Tag))
            .OrderByDescending(release => Version.Parse(release.Version)).ToArray();
        return
        [
            new("auto", releases.Length == 0
                ? "Без релиза"
                : $"Автоматически · {releases[0].Tag}"),
            .. releases.Select(release => new EngineChoice(release.Tag, release.Tag))
        ];
    }

    partial void OnGameIdChanged(string value)
    {
        CloseLocalBuildImport();
        NotifyAvailableLocalBuildsChanged();
        if (RequiresLocalProfileBuild) SelectedEngineChoice = "";
        RebuildEngineChoices();
    }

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
        var fallback = RequiresLocalProfileBuild ? "" : "auto";
        var selection = string.IsNullOrEmpty(SelectedEngineChoice) ? fallback : SelectedEngineChoice;
        rebuildingEngineChoices = true;
        try
        {
            EngineChoices.Clear();
            if (!RequiresLocalProfileBuild)
                foreach (var release in GetOfficialEngineChoices(GameId)) EngineChoices.Add(release);
            foreach (var build in Builds.Where(build => build.GameId == GameId
                         && (RequiresLocalProfileBuild || DeveloperMode || build.Id == ProfileBuildId)))
                EngineChoices.Add(new("local:" + build.Id, $"Локальная · {build.Name} · {build.Version}"));
            if (!EngineChoices.Any(choice => choice.Id == selection))
            {
                if (RequiresLocalProfileBuild) selection = fallback;
                else EngineChoices.Add(new(selection, $"{selection} — недоступна для выбранной игры"));
            }
            SelectedEngineChoice = selection;
            ProfileBuildId = selection.StartsWith("local:", StringComparison.Ordinal) ? selection[6..] : "";
        }
        finally
        {
            rebuildingEngineChoices = false;
        }
        OnPropertyChanged(nameof(HasProfileEngineChoices));
        OnPropertyChanged(nameof(ProfileEngineEmptyText));
        OnPropertyChanged(nameof(ActiveEngineLabel));
        OnPropertyChanged(nameof(QuickEngineVersions));
        OnPropertyChanged(nameof(HasQuickEngineVersions));
        OnPropertyChanged(nameof(QuickEngineVersionsEmptyText));
        OnPropertyChanged(nameof(LaunchButtonText));
        LaunchProfileCommand.NotifyCanExecuteChanged();
    }

    private LocalEngineBuild? FindLocalEngine(GameProfile profile)
        => Builds.FirstOrDefault(build => build.Id == profile.BuildId && build.GameId == profile.GameId);

    private EngineRelease? ResolveProfileRelease(GameProfile profile)
    {
        if (profile.ActionsEngine is not null || !string.IsNullOrEmpty(profile.BuildId)) return null;
        var support = Games.FirstOrDefault(game => game.Id == profile.GameId)?.EngineSupport;
        return EngineReleaseService.Resolve(engineReleases, profile.EngineVersionPreference, profile.GameId, support);
    }

    private string GetEngineVersion(GameProfile profile)
        => profile.ActionsEngine?.Version ?? FindLocalEngine(profile)?.Version ?? ResolveProfileRelease(profile)?.Tag ?? "";
}
