using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Views;

public sealed record LaunchDiagnosticPath(LocalizedText Label, string Value);

public sealed class LaunchDiagnosticsReport(LocalizedText profileName, LaunchDiagnostics result)
{
    public LocalizedText ProfileName { get; } = profileName;
    public IReadOnlyList<LocalizedText> Issues => result.Issues;
    public bool HasIssues => Issues.Count > 0;
    public IReadOnlyList<LaunchAddonDiagnostic> Addons => result.Addons;
    public bool HasAddons => Addons.Count > 0;
    public bool IsReady => !HasIssues && Addons.All(addon => !addon.HasIssue);
    public IReadOnlyList<LaunchDiagnosticPath> Paths { get; } =
    [
        PathRow("LaunchCheckGameFolder", result.GamePath),
        PathRow("LaunchCheckEngineFolder", result.EnginePath),
        PathRow("LaunchCheckBinaries", result.BinariesPath),
        PathRow("LaunchCheckExecutable", result.ExecutablePath),
        PathRow("LaunchCheckGamedata", result.GamedataPath),
        PathRow("LaunchCheckConfig", result.FsConfigPath)
    ];

    private static LaunchDiagnosticPath PathRow(string key, string? value)
        => new(L(key), string.IsNullOrWhiteSpace(value) ? "—" : value);
}

public partial class LaunchDiagnosticsDialog : Window
{
    public LaunchDiagnosticsDialog()
    {
        InitializeComponent();
        Opened += (_, _) => CloseButton.Focus();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
