using System.Windows.Input;

namespace IXRay.Launcher.ViewModels;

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
    public string InstalledState { get; init; } = "";
    public string ActionText { get; init; } = "Скачать";
    public bool CanManage { get; init; }
    public bool CanRemove { get; init; }
    public bool ShowRemove { get; init; }
    public ICommand? ActionCommand { get; init; }
    public ICommand? RemoveCommand { get; init; }
}
