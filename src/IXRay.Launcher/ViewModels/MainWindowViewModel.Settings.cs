using System;
using System.IO;
using System.Text.Json;
using IXRay.Launcher.Core;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel
{
    private LauncherSettings launcherSettings = new();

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
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Status = $"Ошибка чтения настроек — {exception.Message}";
        }
    }
}
