using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using IXRay.Launcher.Core.Packages;
using IXRay.Launcher.Localization;
using IXRay.Launcher.ViewModels;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Views;

public sealed class GitRepositoryDialog : Window
{
    private sealed record BranchOption(string Label, string? Reference = null, bool Manual = false)
    {
        public override string ToString() => Label;
    }

    public GitRepositoryDialog(Func<string, CancellationToken, Task<GitRemoteBranches>> getBranches)
    {
        Title = UiLanguage.Current.Render(L("AddRepository"));
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brush.Parse("#181A1C");
        Foreground = Brush.Parse("#E7E8EA");

        var address = new TextBox { PlaceholderText = "https://github.com/owner/repository" };
        var branches = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 240 };
        var manualRef = new TextBox { PlaceholderText = "default / refs/tags/v1.0", IsVisible = false };
        var status = new TextBlock { Foreground = Brush.Parse("#A6ADB4"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetName(address, UiLanguage.Current.Render(L("PublicGithubRepositoryUrl")));
        AutomationProperties.SetName(branches, UiLanguage.Current.Render(L("Branch")));
        AutomationProperties.SetName(manualRef, UiLanguage.Current.Render(L("BranchOrTag")));
        var defaultOption = new BranchOption(UiLanguage.Current.Render(L("DefaultBranch")));
        var manualOption = new BranchOption(UiLanguage.Current.Render(L("EnterABranchOrTagManually")), Manual: true);
        var add = new Button { Content = UiLanguage.Current.Render(L("AddRepository")), IsDefault = true };
        CancellationTokenSource? pending = null;

        void ShowStatus(string message)
        {
            status.Text = message;
            status.IsVisible = message.Length > 0;
        }

        void UpdateActions()
        {
            branches.IsEnabled = pending is null && !string.IsNullOrWhiteSpace(address.Text);
            manualRef.IsVisible = branches.SelectedItem is BranchOption { Manual: true };
            add.IsEnabled = pending is null && !string.IsNullOrWhiteSpace(address.Text)
                && branches.SelectedItem is BranchOption option
                && (!option.Manual || !string.IsNullOrWhiteSpace(manualRef.Text));
        }

        void FillBranches(GitRemoteBranches? remote)
        {
            var options = remote?.Branches.Select(branch => new BranchOption(
                branch == remote.DefaultBranch ? $"{branch} · {UiLanguage.Current.Render(L("DefaultBranch"))}" : branch,
                "refs/heads/" + branch)).ToList() ?? [];
            if (remote?.DefaultBranch is null) options.Insert(0, defaultOption);
            options.Add(manualOption);
            branches.ItemsSource = options;
            branches.SelectedIndex = 0;
        }

        FillBranches(null);
        UpdateActions();
        branches.SelectionChanged += (_, _) => UpdateActions();
        manualRef.TextChanged += (_, _) => UpdateActions();
        address.TextChanged += async (_, _) =>
        {
            pending?.Cancel();
            pending = null;
            var url = address.Text?.Trim() ?? "";
            FillBranches(null);
            ShowStatus("");
            if (url.Length == 0)
            {
                UpdateActions();
                return;
            }

            using var lookup = new CancellationTokenSource();
            pending = lookup;
            UpdateActions();
            ShowStatus(UiLanguage.Current.Render(L("LoadingBranches")));
            try
            {
                await Task.Delay(350, lookup.Token);
                var remote = await getBranches(url, lookup.Token);
                if (!ReferenceEquals(pending, lookup) || lookup.IsCancellationRequested) return;
                FillBranches(remote);
                ShowStatus(remote.Branches.Count == 0 ? UiLanguage.Current.Render(L("GitRepositoryHasNoBranches")) : "");
            }
            catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                            or HttpRequestException or OperationCanceledException)
            {
                if (ReferenceEquals(pending, lookup))
                    ShowStatus(UiLanguage.Current.Render(L("CouldNotLoadBranches")) + " · " + UiLanguage.Current.Render(Describe(exception)));
            }
            finally
            {
                if (ReferenceEquals(pending, lookup))
                {
                    pending = null;
                    UpdateActions();
                }
            }
        };
        add.Click += (_, _) =>
        {
            if (add.IsEnabled && address.Text?.Trim() is { Length: > 0 } url && branches.SelectedItem is BranchOption option)
                Close(new GitAddonImportRequest(url, option.Manual ? manualRef.Text?.Trim() : option.Reference));
        };
        var cancel = new Button { Content = UiLanguage.Current.Render(L("Cancel")), IsCancel = true };
        cancel.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = UiLanguage.Current.Render(L("PublicGithubRepositoryUrl")), FontWeight = FontWeight.SemiBold },
                address,
                new TextBlock { Text = UiLanguage.Current.Render(L("Branch")), FontWeight = FontWeight.SemiBold },
                branches,
                manualRef,
                status,
                new TextBlock { Text = UiLanguage.Current.Render(L("GitImportActivationHint")), TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
                    Children = { cancel, add }
                }
            }
        };
        Opened += (_, _) => address.Focus();
        Closed += (_, _) =>
        {
            pending?.Cancel();
            pending = null;
        };
    }


}
