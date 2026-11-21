using System;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;
using IXRay.Launcher.Localization;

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
            Status = $"Не удалось сохранить настройки — {exception.Message}";
            return;
        }

        launcherSettings = updated;
        UiLanguage.Current.IsEnglish = IsEnglish;
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsRussian));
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
                Status = $"Не удалось сохранить настройки — {exception.Message}";
                OnPropertyChanged(nameof(DeveloperMode));
                return;
            }

            launcherSettings = updated;
            if (!value && SelectedSettingsSection == "Движки")
                SelectedSettingsSection = "Главная";

            RebuildEngineChoices();
            OnPropertyChanged(nameof(DeveloperMode));
            OnPropertyChanged(nameof(IsBuildSettings));
            Status = value ? "Режим разработчика включён" : "Режим разработчика выключен";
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
            Status = $"Ошибка чтения настроек — {exception.Message}";
        }
    }
}
