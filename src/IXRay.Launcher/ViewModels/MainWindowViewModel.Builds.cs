using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private bool buildsLoadFailed;
    public ObservableCollection<LocalEngineBuild> Builds { get; } = [];
    public bool HasNoBuilds => Builds.Count == 0;
    public bool CanDeleteBuild => SelectedEngineBuild is not null;
    [ObservableProperty] private LocalEngineBuild? selectedEngineBuild;
    [ObservableProperty] private string buildName = "";
    [ObservableProperty] private string buildVersion = "";
    [ObservableProperty] private string binariesPath = "";
    public IReadOnlyList<LocalBuildGameEditor> BuildGames { get; } = LocalBuildGameEditor.CreateAll();
    [ObservableProperty] private string profileBuildId = "";
    [ObservableProperty] private bool isBuildDeletePending;
    [ObservableProperty] private LocalizedText buildDeleteError = "";

    partial void OnIsBuildDeletePendingChanged(bool value) => BuildDeleteError = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuildListVisible), nameof(BuildEditorTitle))]
    private bool isBuildEditorOpen;
    public bool IsBuildListVisible => !IsBuildEditorOpen && !IsLocalBuildImportOpen;
    public LocalizedText BuildEditorTitle => SelectedEngineBuild is null ? L("NewLocalBuild") : L("BuildSettings");
    public bool IsBuildSettings => DeveloperMode && SelectedSettingsSection == "engines";

    private void LoadBuilds()
    {
        try
        {
            foreach (var build in store.LoadBuilds()) Builds.Add(build);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            buildsLoadFailed = true;
            Status = L("CouldNotReadBuilds", Describe(exception));
        }
    }

    partial void OnSelectedEngineBuildChanged(LocalEngineBuild? value)
    {
        BuildName = value?.Name ?? "";
        BuildVersion = value?.Version ?? "";
        BinariesPath = value?.BinariesPath ?? "";
        LoadBuildGameFiles(BuildGames, value);
        IsBuildDeletePending = false;
        OnPropertyChanged(nameof(CanDeleteBuild));
        OnPropertyChanged(nameof(BuildEditorTitle));
    }

    [RelayCommand]
    private void NewBuild()
    {
        if (!DeveloperMode) return;
        SelectedSettingsSection = "engines";
        CloseLocalBuildImport();
        CloseBuildEditor();
        IsBuildEditorOpen = true;
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void EditBuild(LocalEngineBuild build)
    {
        if (!DeveloperMode) return;
        SelectedSettingsSection = "engines";
        CloseLocalBuildImport();
        SelectedEngineBuild = build;
        IsBuildEditorOpen = true;
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseBuildEditor()
    {
        IsBuildEditorOpen = false;
        SelectedEngineBuild = null;
        BuildName = "";
        BuildVersion = "";
        BinariesPath = "";
        LoadBuildGameFiles(BuildGames, null);
        IsBuildDeletePending = false;
    }

    [RelayCommand]
    private void ClearProfileBuild() => SelectedEngineChoice = "auto";

    [RelayCommand]
    private void SaveBuild()
    {
        if (!IsBuildEditorOpen) return;
        if (buildsLoadFailed) { Status = L("ResolveTheBuildLoadingErrorFirst"); return; }
        if (string.IsNullOrWhiteSpace(BuildName) || string.IsNullOrWhiteSpace(BuildVersion))
        {
            Status = L("EnterABuildNameAndVersion");
            return;
        }
        var binaries = BinariesPath.Trim();
        if (ValidateBuildPaths(binaries, BuildGames) is { } error) { Status = error; return; }
        var build = new LocalEngineBuild
        {
            Id = SelectedEngineBuild?.Id ?? Guid.NewGuid().ToString("N"),
            Name = BuildName.Trim(), Version = BuildVersion.Trim(),
            BinariesPath = Path.GetFullPath(binaries), GameFiles = CollectBuildGameFiles(BuildGames)
        };
        try
        {
            PersistBuild(build);
            CloseBuildEditor();
            Status = L("BuildSaved");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = L("CouldNotSaveBuild", Describe(exception));
        }
    }

    [RelayCommand]
    private void RequestDeleteBuild() => IsBuildDeletePending = SelectedEngineBuild is not null;

    [RelayCommand]
    private void CancelDeleteBuild() => IsBuildDeletePending = false;

    [RelayCommand]
    private void DeleteBuild()
    {
        if (SelectedEngineBuild is not { } target || !IsBuildDeletePending) return;
        BuildDeleteError = "";
        if (buildsLoadFailed) { BuildDeleteError = L("ResolveTheBuildLoadingErrorFirst"); return; }
        if (loadFailed) { BuildDeleteError = L("ResolveTheProfileLoadingErrorFirst"); return; }
        try
        {
            // Persist the detachments first, so a failed build write cannot leave dangling references.
            var updated = Profiles.Select(profile => profile.BuildId == target.Id
                ? profile.WithOfficialEngine(NoEngineChoice.Id) : profile).ToArray();
            if (!updated.SequenceEqual(Profiles))
            {
                store.Save(updated);
                for (var index = 0; index < updated.Length; index++)
                {
                    var original = Profiles[index];
                    var profile = updated[index];
                    if (original == profile) continue;
                    Profiles[index] = profile;
                    if (SelectedProfile?.Id == profile.Id) SelectedProfile = profile;
                }
            }

            store.SaveBuilds(Builds.Where(build => build.Id != target.Id));
            Builds.Remove(target);
            CloseBuildEditor();
            NotifyBuildsChanged();
            Status = L("LocalBuildRemoved");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            BuildDeleteError = L("CouldNotDeleteBuild", Describe(exception));
        }
    }

    private static void LoadBuildGameFiles(IEnumerable<LocalBuildGameEditor> editors, LocalEngineBuild? build)
    {
        foreach (var editor in editors)
        {
            var files = build?.GetGameFiles(editor.GameId);
            editor.GamedataPath = files?.GamedataPath ?? "";
            editor.FsConfigPath = files?.FsConfigPath ?? "";
        }
    }

    private static LocalizedText? ValidateBuildPaths(string binaries, IEnumerable<LocalBuildGameEditor> editors)
    {
        var executable = LocalBuildImportService.UniversalExecutable;
        if (binaries.Length == 0 || LocalBuildImportService.FindUniversalBinaries(binaries) is null)
            return L("SelectTheFolderContaining", executable);
        foreach (var editor in editors)
        {
            var gamedata = editor.GamedataPath.Trim();
            var config = editor.FsConfigPath.Trim();
            if (gamedata.Length > 0 && !Directory.Exists(gamedata))
                return L("GameDataFolderNotFound", editor.Name);
            if (config.Length > 0 && !Directory.Exists(config)
                && !(File.Exists(config) && config.EndsWith(".ltx", StringComparison.OrdinalIgnoreCase)))
                return L("LtxFileOrFolderNotFound", editor.Name);
        }
        return null;
    }

    private static Dictionary<string, LocalEngineGameFiles> CollectBuildGameFiles(IEnumerable<LocalBuildGameEditor> editors)
        => editors.ToDictionary(editor => editor.GameId, editor => new LocalEngineGameFiles(
            FullPathOrEmpty(editor.GamedataPath), FullPathOrEmpty(editor.FsConfigPath)));

    private static string FullPathOrEmpty(string path)
        => string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path.Trim());

    private void PersistBuild(LocalEngineBuild build)
    {
        var existing = Builds.FirstOrDefault(item => item.Id == build.Id);
        var updated = existing is null ? Builds.Append(build) : Builds.Select(item => item == existing ? build : item);
        store.SaveBuilds(updated);
        if (existing is null) Builds.Add(build);
        else Builds[Builds.IndexOf(existing)] = build;
        NotifyBuildsChanged();
    }

    private void NotifyBuildsChanged()
    {
        OnPropertyChanged(nameof(HasNoBuilds));
        RebuildEngineChoices();
        RebuildCatalog();
    }
}
