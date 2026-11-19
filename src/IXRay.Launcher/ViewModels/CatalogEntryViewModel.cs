using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace IXRay.Launcher.ViewModels;

public sealed record CatalogConflictLink(string PackageId, string Name);

public sealed record CatalogEntryViewModel(
    string Name, string Version, string Subtitle, string Category, string Compatibility, string Details)
{
    public string PackageId { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public bool IsPackage { get; init; }
    public bool IsCollection { get; init; }
    public bool RequiresDownload { get; init; }
    public string BuildId { get; init; } = "";
    public bool ShowActions => IsPackage || IsCollection;
    public string Initials => Name.Length <= 2 ? Name.ToUpperInvariant() : Name[..2].ToUpperInvariant();
    public bool IsVerified { get; init; }
    public bool IsAddonInstalled { get; init; }
    public bool IsAddonEnabled { get; init; }
    public bool HasAddonUpdate { get; init; }
    public bool IsAddonUnsupported { get; init; }
    public bool ShowPrimaryAction => ShowActions && !IsAddonInstalled;
    public string Dependencies { get; init; } = "—";
    public string Conflicts { get; init; } = "—";
    public IReadOnlyList<CatalogConflictLink> ActiveConflicts { get; init; } = [];
    public bool HasActiveConflict => ActiveConflicts.Count > 0;
    public string ActiveConflictMessage => HasActiveConflict
        ? "Конфликт с включёнными аддонами — " + string.Join(", ", ActiveConflicts.Select(addon => addon.Name))
        : "";
    public bool HasDetailsText => !string.IsNullOrWhiteSpace(Details);
    public string DetailsTitle => IsPackage ? "ДЕТАЛИ ПАКЕТА" : "ДЕТАЛИ СБОРКИ";
    public string DetailsTextLabel => IsPackage ? "ИСТОЧНИКИ" : "СОСТАВ СБОРКИ";
    public string InstalledState { get; init; } = "";
    public string ActionText { get; init; } = "Скачать";
    public bool CanManage { get; init; }
    public bool CanRemove { get; init; }
    public bool ShowRemove { get; init; }
    public ICommand? ActionCommand { get; init; }
    public ICommand? RemoveCommand { get; init; }
}
