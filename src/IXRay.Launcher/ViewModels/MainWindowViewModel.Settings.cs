using System;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Localization;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private LauncherSettings launcherSettings = new();

    public bool IsEnglish => launcherSettings.Language == "en";
    public bool IsRussian => !IsEnglish;

    [RelayCommand]
    private void ChangeLanguage(string language)
    {
        if (language is not ("ru" or "en") || launcherSettings.Language == language) return;
        var updated = launcherSettings with { Language = language };
        try { store.SaveSettings(updated); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = L("CouldNotSaveSettings", Describe(exception));
            return;
        }

        launcherSettings = updated;
        UiLanguage.Current.IsEnglish = IsEnglish;
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsRussian));
        OnPropertyChanged(nameof(ActiveProfileName));
    }

    public bool DeveloperMode
    {
        get => launcherSettings.DeveloperMode;
        set
        {
            if (value == DeveloperMode) return;
            var updated = launcherSettings with { DeveloperMode = value };
            try
            {
                store.SaveSettings(updated);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Status = L("CouldNotSaveSettings", Describe(exception));
                OnPropertyChanged(nameof(DeveloperMode));
                return;
            }

            launcherSettings = updated;
            if (!value && SelectedSettingsSection == "engines")
                SelectedSettingsSection = "general";

            RebuildEngineChoices();
            OnPropertyChanged(nameof(DeveloperMode));
            OnPropertyChanged(nameof(IsBuildSettings));
            Status = value ? L("DeveloperModeEnabled") : L("DeveloperModeDisabled");
        }
    }

    private void LoadSettings()
    {
        try
        {
            launcherSettings = store.LoadSettings();
            UiLanguage.Current.IsEnglish = IsEnglish;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Status = L("CouldNotReadSettings", Describe(exception));
        }
    }
}
