using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.ViewModels;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Controls;

public partial class ProfileSidebar : UserControl
{
    private static readonly Lazy<Bitmap> CopIcon = new(() => LoadIcon("cop"));
    private static readonly Lazy<Bitmap> CsIcon = new(() => LoadIcon("cs"));
    private static readonly Lazy<Bitmap> SocIcon = new(() => LoadIcon("soc"));

    public static FuncValueConverter<string, Bitmap?> GameIcon { get; } = new(id => id?.ToLowerInvariant() switch
    {
        "cop" => CopIcon.Value,
        "cs" => CsIcon.Value,
        "soc" => SocIcon.Value,
        _ => null
    });

    public static FuncValueConverter<string, bool> IsComingSoon { get; } = new(id => !CanLaunch(id));

    public static FuncValueConverter<GameProfile, bool> HasGameFolder { get; } =
        new(profile => profile is not null && CanLaunch(profile.GameId) && Directory.Exists(profile.GamePath));

    public static FuncValueConverter<GameProfile, LocalizedText> ProfileStatus { get; } = new(profile =>
    {
        if (profile is null) return "";
        if (!CanLaunch(profile.GameId)) return L("ComingSoon");
        if (string.IsNullOrWhiteSpace(profile.GamePath)) return L("SelectTheGameFolder");
        return Directory.Exists(profile.GamePath) ? L("GameFolderFound") : L("GameFolderUnavailable");
    });

    public ProfileSidebar() => InitializeComponent();

    private static bool CanLaunch(string? gameId) => ProfileEnvironmentService.SupportsGame(gameId);

    private static Bitmap LoadIcon(string id)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://IXRay.Launcher/Assets/logo/{id}.png"));
        return new Bitmap(stream);
    }

    private void OnCommunityClick(object? sender, RoutedEventArgs e)
    {
        var url = ((sender as Button)?.Tag as string) switch
        {
            "Discord" => "https://discord.gg/hWTbHxaYWz",
            "GitHub" => "https://github.com/ixray-team",
            _ => null
        };
        if (url is null) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (DataContext is MainWindowViewModel viewModel)
                viewModel.Status = L("CouldNotOpenTheLink") + Describe(exception);
        }
    }
}
