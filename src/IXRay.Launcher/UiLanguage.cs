using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.ComponentModel;
using IXRay.Launcher.Controls;
using IXRay.Launcher.Core;

namespace IXRay.Launcher.Localization;

public sealed partial class UiLanguage : ObservableObject
{
    public static UiLanguage Current { get; } = new();

    [ObservableProperty] private bool isEnglish;

    private static class EnglishText
    {
        internal static readonly IReadOnlyDictionary<string, string> Words = Strings
            .ToDictionary(entry => entry.Russian, entry => entry.English, StringComparer.Ordinal);
        internal static readonly Regex Phrases = new(
            @"(?<![\p{L}\p{N}])(?:" + string.Join("|", Words.Keys
                .Where(key => key.Length > 1 && !key.Contains("{"))
                .OrderByDescending(key => key.Length).Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
            RegexOptions.CultureInvariant);
    }

    public string Translate(string text) => Translate(text, IsEnglish);

    internal static string Translate(string text, bool english)
        => !english ? text : EnglishText.Words.TryGetValue(text, out var translation) ? translation
            : EnglishText.Phrases.Replace(text, match => EnglishText.Words[match.Value]);

    private static class Labels
    {
        internal static readonly IReadOnlyDictionary<string, (string? Key, string Russian, string English)> ByKey =
            Strings.Where(entry => entry.Key is not null).ToDictionary(entry => entry.Key!, StringComparer.Ordinal);
    }

    internal static string GetString(string key, bool english)
    {
        var entry = Labels.ByKey[key];
        return english ? entry.English : entry.Russian;
    }
}

public sealed class LExtension : MarkupExtension, IMultiValueConverter
{
    public string? Key { get; set; }
    public string? Path { get; set; }
    public bool IsProfileName { get; set; }
    public bool IsProfileStatus { get; set; }
    public bool TranslateHeadingOnly { get; set; }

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
        {
            var text = UiLanguage.GetString(key, english);
            return Path is null ? text : string.Format(culture, text, value);
        }
        if (IsProfileName)
        {
            if (value is not GameProfile profile) return UiLanguage.Translate("Профиль не выбран", english);
            return ManifestProfiles.IsProvided(profile) ? UiLanguage.Translate(profile.Name, english) : profile.Name;
        }
        if (IsProfileStatus)
            value = ProfileSidebar.ProfileStatus.Convert(value, typeof(string), null, culture);
        if (value is not string label) return value;
        var separator = TranslateHeadingOnly ? label.IndexOf(" · ", StringComparison.Ordinal) : -1;
        return separator < 0 ? UiLanguage.Translate(label, english)
            : UiLanguage.Translate(label[..separator], english) + label[separator..];
    }
}
