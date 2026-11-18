namespace IXRay.Launcher.ViewModels;

public sealed record CatalogEntryViewModel(
    string Name, string Version, string Subtitle, string Category, string Compatibility, string Details);
