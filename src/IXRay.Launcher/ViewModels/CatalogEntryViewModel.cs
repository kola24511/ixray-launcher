using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public sealed record CatalogConflictLink(string PackageId, string Name);
public sealed record AddonVersionChoice(string Version, string Label, string Sources, bool IsCompatible, string EngineRequirement)
{
    public bool IsDownloaded { get; init; }
    public string MenuLabel => !IsCompatible && EngineRequirement.Length > 0 ? $"{Label} · {EngineRequirement}"
        : IsDownloaded ? $"{Label} ✓" : Label;
}

public sealed record CatalogEntryViewModel(
    string Name, string Version, LocalizedText Subtitle, LocalizedText Category, LocalizedText Compatibility, LocalizedText Details)
{
    public string PackageId { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public bool IsPackage { get; init; }
    public bool IsCollection { get; init; }
    public bool RequiresDownload { get; init; }
    public string BuildId { get; init; } = "";
    public bool ShowActions => IsPackage || IsCollection;
    public bool IsVerified { get; init; }
    public bool IsAddonInstalled { get; init; }
    public bool IsAddonCached { get; init; }
    public bool IsSharedAddon { get; init; }
    public bool IsLocalAddon { get; init; }
    public LocalizedText VersionLabel => IsLocalAddon ? L("LocalVersion") : Version;
    public LocalizedText OpenAddonFolderText => IsSharedAddon ? L("OpenSharedFolder") : L("OpenFolder");
    public string? PreferredAddonVersion { get; init; }
    public string? InstalledVersion { get; init; }
    public IReadOnlyList<AddonVersionChoice> AvailableVersions { get; init; } = [];
    public bool ShowAddonVersionPicker => AvailableVersions.Count > 1
        || IsAddonInstalled && AvailableVersions.Count == 1 && AvailableVersions[0].Version != InstalledVersion;
    public bool CanSelectAddonVersion { get; init; }
    public bool ShowDefaultDetailsAction => IsAddonInstalled || !ShowAddonVersionPicker;
    public bool IsAddonEnabled { get; init; }
    public bool HasAddonUpdate { get; init; }
    public bool IsAddonUnsupported { get; init; }
    public bool ShowPrimaryAction => ShowActions && !IsAddonInstalled;
    public LocalizedText Dependencies { get; init; } = "—";
    public LocalizedText Conflicts { get; init; } = "—";
    public IReadOnlyList<CatalogConflictLink> ActiveConflicts { get; init; } = [];
    public bool HasActiveConflict => ActiveConflicts.Count > 0;
    public LocalizedText ActiveConflictMessage => HasActiveConflict
        ? L("ConflictWithEnabledAddOns") + string.Join(", ", ActiveConflicts.Select(addon => addon.Name))
        : "";
    public bool HasDetailsText => Details.HasText;
    public LocalizedText DetailsTitle => IsPackage ? L("AddOnDetails") : L("BuildDetails");
    public LocalizedText DetailsTextLabel => IsPackage ? L("Sources") : L("BuildContents");
    public LocalizedText InstalledState { get; init; } = "";
    public LocalizedText ActionText { get; init; } = L("Download");
    public bool CanManage { get; init; }
    public bool CanRemove { get; init; }
    public bool ShowGitUpdate { get; init; }
    public bool CanUpdateFromGit { get; init; }
    public bool ShowRemove { get; init; }
    public ICommand? ActionCommand { get; init; }
    public ICommand? RemoveCommand { get; init; }
}
