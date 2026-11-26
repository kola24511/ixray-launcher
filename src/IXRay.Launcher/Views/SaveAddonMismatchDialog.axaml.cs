using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Core.Packages;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Views;

public enum SaveAddonDecision { Cancel, OpenAddons, Continue }

public sealed record SaveAddonChangeRow(SaveAddonChange Change)
{
    public string Name => (Change.Expected ?? Change.Current)!.Name;
    public LocalizedText Kind => L("SaveAddonChange" + Change.Kind);
    public LocalizedText Detail => (Change.Expected, Change.Current) switch
    {
        ({ } old, { } current) when old.Version != current.Version
            || !string.Equals(old.GitCommit, current.GitCommit, StringComparison.OrdinalIgnoreCase)
            => L("SaveAddonChangeVersions", FormatVersion(old), FormatVersion(current)),
        ({ } old, _) => L("SaveAddonExpectedVersion", FormatVersion(old)),
        (_, { } current) => L("SaveAddonCurrentVersion", FormatVersion(current)),
        _ => ""
    };

    private static LocalizedText FormatVersion(SaveAddonState addon)
    {
        LocalizedText version = addon.Version == InstalledAddon.LocalOrigin ? L("LocalVersion") : addon.Version;
        return addon.GitCommit is { Length: > 0 } commit
            ? Compose($"{version} · {commit[..Math.Min(7, commit.Length)]}")
            : version;
    }
}

public sealed record SaveAddonMismatchPrompt(SaveAddonMismatch Mismatch)
{
    public IReadOnlyList<SaveAddonChangeRow> Rows { get; } = Mismatch.Changes
        .OrderBy(change => change.Kind)
        .Select(change => new SaveAddonChangeRow(change))
        .ToArray();
}

public partial class SaveAddonMismatchDialog : Window
{
    public SaveAddonMismatchDialog()
    {
        InitializeComponent();
        Opened += (_, _) => CancelButton.Focus();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(SaveAddonDecision.Cancel);
    private void OnOpenAddons(object? sender, RoutedEventArgs e) => Close(SaveAddonDecision.OpenAddons);
    private void OnContinue(object? sender, RoutedEventArgs e) => Close(SaveAddonDecision.Continue);
}
