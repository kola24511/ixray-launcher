using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Engine;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Core.Models;
using IXRay.Launcher.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed record EngineChoice(string Id, LocalizedText Label, bool IsCurrent = false);

public sealed record EngineVersionGroup(LocalizedText Title, IReadOnlyList<EngineChoice> Choices, bool InitiallyExpanded)
{
    public bool IsCurrent => Choices.Any(choice => choice.IsCurrent);
}

public partial class MainWindowViewModel
{
    private static readonly EngineChoice NoEngineChoice = new("none", L("NoEngineSelected"));
    private IReadOnlyList<EngineRelease> engineReleases = [];
    private IReadOnlyList<EngineRelease> installedEngineReleases = [];
    private bool engineCatalogOffline;
    private bool rebuildingEngineChoices;

    private void ApplyEngineReleases(EngineReleaseResult result)
    {
        engineCatalogOffline = result.IsOffline;
        var releases = result.IsOffline
            ? installedEngineReleases.Concat(result.Releases)
            : result.Releases.Concat(installedEngineReleases);
        engineReleases = releases.DistinctBy(release => (release.Tag.ToLowerInvariant(), release.GameId.ToLowerInvariant())).ToArray();
        EngineStatus = result.Releases.Count == 0 && installedEngineReleases.Count > 0
            ? L("InstalledEngineVersions") : result.Text;
        RebuildEngineChoices();
        RebuildCatalog();
    }
    public ObservableCollection<EngineChoice> EngineChoices { get; } = [];
    public bool HasProfileEngineChoices => EngineChoices.Any(choice => choice.Id != "auto");
    public LocalizedText ProfileEngineEmptyText => RequiresLocalProfileBuild ? L("AddABuildInTheEnginesSection")
        : IsCatalogLoading ? L("LoadingReleases")
        : L("NoCompatibleReleases");
    [ObservableProperty] private string selectedEngineChoice = "auto";
    [ObservableProperty] private LocalizedText engineStatus = L("LoadingEngineVersions");
    public LocalizedText ActiveEngineLabel => SelectedProfile is null ? ""
        : SelectedProfile.ActionsEngine is { } build ? build.DisplayName
        : GetEngineVersion(SelectedProfile) is { Length: > 0 } version
        ? L("EngineWithVersion", version)
        : SelectedProfile.EngineVersionPreference == NoEngineChoice.Id ? NoEngineChoice.Label
        : L("NoCompatibleEngineReleaseForThisGame");

    public IReadOnlyList<EngineChoice> QuickEngineVersions
    {
        get
        {
            if (SelectedProfile is not { ActionsEngine: null } profile) return [];
            var choices = GetOfficialEngineChoices(profile.GameId);
            IEnumerable<EngineChoice> official = choices.Count < 2 ? [] : choices.Select(choice => choice with
            {
                IsCurrent = string.IsNullOrEmpty(profile.BuildId)
                    && string.Equals(choice.Id, profile.EngineVersionPreference, StringComparison.OrdinalIgnoreCase)
            });
            var local = Builds.Where(build => build.GetGameFiles(profile.GameId) is not null)
                .Select(build => GetLocalEngineChoice(build, build.Id == profile.BuildId));
            if (string.IsNullOrEmpty(profile.BuildId) && profile.EngineVersionPreference == NoEngineChoice.Id)
                official = official.Prepend(NoEngineChoice with { IsCurrent = true });
            return official.Concat(local).ToArray();
        }
    }

    public IReadOnlyList<EngineChoice> QuickEngineStandaloneChoices
        => QuickEngineVersions.Where(choice => choice.Id is "auto" or "none").ToArray();

    public IReadOnlyList<EngineVersionGroup> QuickEngineVersionGroups
    {
        get
        {
            var choices = QuickEngineVersions.Where(choice => choice.Id is not ("auto" or "none")).ToArray();
            var hasCurrent = choices.Any(choice => choice.IsCurrent);
            return choices.GroupBy(choice => choice.Id.StartsWith("local:", StringComparison.Ordinal)
                    ? L("LocalBuildsLabel") : Version.Parse(choice.Id[1..]).ToString(2))
                .Select((group, index) => new EngineVersionGroup(group.Key, group.ToArray(),
                    group.Any(choice => choice.IsCurrent) || (!hasCurrent && index == 0)))
                .ToArray();
        }
    }

    public bool HasQuickEngineVersions => QuickEngineVersions.Count > 0;
    public LocalizedText QuickEngineVersionsEmptyText => SelectedProfile is null ? L("SelectAProfile")
        : IsActionsProfile ? L("ThisProfileIsTiedToASavedBuild")
        : IsCatalogLoading ? L("LoadingReleases")
        : L("NoEngineVersionsForGame");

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

        var updated = choice.Id.StartsWith("local:", StringComparison.Ordinal)
            ? profile.WithLocalEngine(choice.Id[6..]) : profile.WithOfficialEngine(choice.Id);
        try
        {
            store.Save(Profiles.Select(item => item == profile ? updated : item));
            Profiles[index] = updated;
            SelectedProfile = updated;
            Status = L("ProfileEngineChanged", UiLanguage.ProfileName(updated), choice.Label);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = L("CouldNotSaveTheEngineVersion", Describe(exception));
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
                ? L("NoRelease")
                : L("AutomaticEngineVersion", ResolveOfficialRelease("auto", gameId, support)?.Tag ?? releases[0].Tag)),
            .. releases.Select(release => new EngineChoice(release.Tag, release.Tag))
        ];
    }

    partial void OnGameIdChanged(string value)
    {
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
            {
                if (selection == NoEngineChoice.Id) EngineChoices.Add(NoEngineChoice);
                foreach (var release in GetOfficialEngineChoices(GameId)) EngineChoices.Add(release);
            }
            foreach (var build in Builds.Where(build => build.GetGameFiles(GameId) is not null
                         && (IsProfileEditorOpen || DeveloperMode || build.Id == ProfileBuildId)))
                EngineChoices.Add(GetLocalEngineChoice(build));
            if (!EngineChoices.Any(choice => choice.Id == selection))
            {
                if (RequiresLocalProfileBuild) selection = fallback;
                else EngineChoices.Add(new(selection, L("UnavailableForTheSelectedGame", selection)));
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
        OnPropertyChanged(nameof(QuickEngineStandaloneChoices));
        OnPropertyChanged(nameof(QuickEngineVersionGroups));
        OnPropertyChanged(nameof(HasQuickEngineVersions));
        OnPropertyChanged(nameof(QuickEngineVersionsEmptyText));
        OnPropertyChanged(nameof(LaunchButtonText));
        RefreshSaves();
        ClearShaderCacheCommand.NotifyCanExecuteChanged();
        RunPrimaryProfileActionCommand.NotifyCanExecuteChanged();
    }

    private static EngineChoice GetLocalEngineChoice(LocalEngineBuild build, bool isCurrent = false)
        => new("local:" + build.Id, L("Local", build.Name, build.Version), isCurrent);

    private LocalEngineBuild? FindLocalEngine(GameProfile profile)
        => Builds.FirstOrDefault(build => build.Id == profile.BuildId && build.GetGameFiles(profile.GameId) is not null);

    private EngineRelease? ResolveProfileRelease(GameProfile profile)
    {
        if (profile.ActionsEngine is not null || !string.IsNullOrEmpty(profile.BuildId)) return null;
        var support = Games.FirstOrDefault(game => game.Id == profile.GameId)?.EngineSupport;
        return ResolveOfficialRelease(profile.EngineVersionPreference, profile.GameId, support);
    }

    private EngineRelease? ResolveOfficialRelease(string preference, string gameId, EngineSupport? support)
    {
        if (preference == "auto" && engineCatalogOffline
            && EngineReleaseService.Resolve(engineReleases.Where(enginePackages.IsPrepared), preference, gameId, support) is { } installed)
            return installed;
        return EngineReleaseService.Resolve(engineReleases, preference, gameId, support);
    }

    private ProfileEngineScope? GetProfileEngineScope(GameProfile profile)
        => ProfileEngineScope.ForEngine(profile, ResolveProfileRelease(profile), FindLocalEngine(profile));

    private string GetEngineVersion(GameProfile profile)
        => profile.ActionsEngine?.Version ?? FindLocalEngine(profile)?.Version ?? ResolveProfileRelease(profile)?.Tag ?? "";
}
