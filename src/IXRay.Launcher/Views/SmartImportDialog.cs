using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Localization;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Views;

public sealed record SmartImportChoice(bool ImportEngine, IReadOnlyList<SmartImportAddon> Addons);

public sealed class SmartImportDialog : Window
{
    public SmartImportDialog(string path, SmartImportPreview preview, string? profileName, string? gameId, bool developerMode)
    {
        Title = UiLanguage.Current.Render(L("SmartImport"));
        Width = 540;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brush.Parse("#181A1C");
        Foreground = Brush.Parse("#E7E8EA");

        var body = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),
            FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });

        if (preview.EngineDirectory is { } directory)
        {
            body.Children.Add(new TextBlock
            {
                Text = UiLanguage.Current.Render(L("EngineBuildDetected")) + (directory.Length == 0 ? "" : $" · {directory}"),
                TextWrapping = TextWrapping.Wrap
            });
            var engine = new Button { Content = UiLanguage.Current.Render(developerMode ? L("ImportEngine") : L("EnableDevModeAndImportEngine")) };
            engine.Click += (_, _) => Close(new SmartImportChoice(true, []));
            body.Children.Add(engine);
        }

        var checkboxes = new List<(SmartImportAddon Addon, CheckBox CheckBox)>();
        if (preview.Addons.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = profileName is null ? UiLanguage.Current.Render(L("SelectAProfileBeforeImportingAddOns"))
                    : UiLanguage.Current.Render(L("ChooseComponentsForProfile", profileName)),
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
            });
            var recommended = preview.RecommendedFor(gameId).ToHashSet();
            var list = new StackPanel { Spacing = 4 };
            foreach (var addon in preview.Addons)
            {
                var check = new CheckBox
                {
                    Content = addon.Platforms.Count == 0 ? addon.Name
                        : $"{addon.Name} · {string.Join(", ", addon.Platforms.Select(id => id.ToUpperInvariant()))}",
                    IsChecked = recommended.Contains(addon), IsEnabled = profileName is not null
                };
                if (addon.RelativeDirectory.Length > 0) ToolTip.SetTip(check, addon.RelativeDirectory);
                checkboxes.Add((addon, check));
                list.Children.Add(check);
            }
            body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 290 });
            if (profileName is not null)
                body.Children.Add(new TextBlock
                {
                    Text = UiLanguage.Current.Render(L("ImportDependenciesAndActivationHint")),
                    TextWrapping = TextWrapping.Wrap
                });
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = UiLanguage.Current.Render(L("Cancel")), IsCancel = true };
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel);
        if (checkboxes.Count > 0 && profileName is not null)
        {
            var apply = new Button { Content = UiLanguage.Current.Render(L("ImportSelected")),
                IsEnabled = checkboxes.Any(entry => entry.CheckBox.IsChecked == true) };
            foreach (var item in checkboxes)
                item.CheckBox.IsCheckedChanged += (_, _) => apply.IsEnabled = checkboxes.Any(entry => entry.CheckBox.IsChecked == true);
            apply.Click += (_, _) =>
            {
                var selected = checkboxes.Where(item => item.CheckBox.IsChecked == true).Select(item => item.Addon).ToArray();
                if (selected.Length > 0) Close(new SmartImportChoice(false, preview.WithDependencies(selected)));
            };
            actions.Children.Add(apply);
        }
        body.Children.Add(actions);
        Content = body;
    }


}
