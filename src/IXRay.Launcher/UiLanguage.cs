using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.ComponentModel;
using IXRay.Launcher.Controls;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Localization;
using IXRay.Launcher.Core.Models;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Localization;

public sealed partial class UiLanguage : ObservableObject
{
    public static UiLanguage Current { get; } = new();

    [ObservableProperty] private bool isEnglish;

    public string Render(LocalizedText text) => text.For(IsEnglish);

    internal static LocalizedText ProfileName(GameProfile? profile)
        => profile is null ? L("NoProfileSelected")
            : ManifestProfiles.IsProvided(profile) ? GameName(profile.GameId, profile.Name) : profile.Name;

    internal static LocalizedText GameName(string gameId, string? name = null)
    {
        var known = gameId switch
        {
            "cop" => L("CallOfPripyat"),
            "cs" => L("ClearSky"),
            "soc" => L("ShadowOfChernobyl"),
            _ => null
        };
        return known is not null && (string.IsNullOrEmpty(name) || name == gameId || name == known.Russian || name == known.English)
            ? known : name ?? gameId;
    }
}

public sealed class LExtension : MarkupExtension, IMultiValueConverter
{
    public string? Key { get; set; }
    public string? Path { get; set; }
    public bool IsProfileName { get; set; }
    public bool IsProfileStatus { get; set; }
    public bool IsGameName { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Converter = this, Mode = BindingMode.OneWay };
        binding.Bindings.Add(new Binding(nameof(UiLanguage.IsEnglish)) { Source = UiLanguage.Current });
        if (Path is not null) binding.Bindings.Add(new Binding(Path));
        return binding;
    }

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var english = values.Count > 0 && values[0] is true;
        var value = values.Count > 1 ? values[1] : null;
        if (value == AvaloniaProperty.UnsetValue) return null;
        if (Key is { } key)
            return (Path is null ? L(key) : L(key, value)).For(english);
        if (IsProfileName)
            value = UiLanguage.ProfileName(value as GameProfile);
        if (IsProfileStatus)
            value = ProfileSidebar.ProfileStatus.Convert(value, typeof(LocalizedText), null, culture);
        if (IsGameName && value is PlatformInfo game)
            value = UiLanguage.GameName(game.Id, game.Name);
        return value is LocalizedText localized ? localized.For(english) : value;
    }
}
