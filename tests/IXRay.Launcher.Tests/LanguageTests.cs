using System.Globalization;
using IXRay.Launcher.Core;
using IXRay.Launcher.Localization;
using IXRay.Launcher.ViewModels;
using Xunit;

namespace IXRay.Launcher.Tests;

public sealed class LanguageTests
{
    [Fact]
    public void LanguageSelectionSurvivesRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "ixray-language", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(root);
            var launcher = new MainWindowViewModel(store);
            Assert.True(launcher.IsRussian);

            launcher.ChangeLanguageCommand.Execute("en");
            var restarted = new MainWindowViewModel(store);
            Assert.True(restarted.IsEnglish);

            restarted.ChangeLanguageCommand.Execute("ru");
            Assert.Equal("ru", store.LoadSettings().Language);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DynamicLabelsFollowTheSelectedLanguage()
    {
        var caption = new LExtension { Key = "Close" };
        Assert.Equal("Close", caption.Convert([true], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Закрыть", caption.Convert([false], typeof(string), null, CultureInfo.InvariantCulture));

        var converter = new LExtension { Path = "LogsTabLabel" };
        Assert.Equal("LOGS 12", converter.Convert([true, "ЛОГИ 12"], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("ЛОГИ 12", converter.Convert([false, "ЛОГИ 12"], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("Не удалось запустить игру — В выбранной сборке отсутствует xrEngine.exe",
        "Could not launch the game — xrEngine.exe is missing from the selected build")]
    [InlineData(@"Не удалось распаковать архив 7z — Отказано в доступе к пути 'D:\Игры\Скачать.7z'.",
        @"Could not extract the 7z archive — Access to the path 'D:\Игры\Скачать.7z' is denied.")]
    [InlineData("Движок r1.3.6 готов к запуску", "Engine r1.3.6 is ready to launch")]
    [InlineData("Файл «Скачать.log» скопирован · вставьте его через Ctrl+V",
        "File «Скачать.log» copied · paste it with Ctrl+V")]
    [InlineData(@"Геймдата не найдена: D:\Игры\Чистое Небо\gamedata",
        @"Game data not found: D:\Игры\Чистое Небо\gamedata")]
    [InlineData("Файл лога не найден · Скачать.log", "Log file not found · Скачать.log")]
    [InlineData("Конфликт аддонов: weather-pack и other-weather", "Add-on conflict: weather-pack and other-weather")]
    [InlineData("Удалено 1 из 2 · Не удалось удалить weather.log",
        "Deleted 1 of 2 · Could not delete weather.log")]
    [InlineData("Для «weather-pack» сначала установите и включите: base-addon",
        "Install and enable the dependencies for «weather-pack» first: base-addon")]
    public void StatusMessagesTranslateWithoutChangingDiagnosticValues(string russian, string english)
    {
        var converter = new LExtension { Path = "Status" };
        Assert.Equal(english, converter.Convert([true, russian], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal(russian, converter.Convert([false, russian], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void UserProfileNamesArePreserved()
    {
        var profile = new GameProfile { Name = "Зов Припяти", CreatedFromManifest = false };
        var converter = new LExtension { Path = ".", IsProfileName = true };
        Assert.Equal(profile.Name, converter.Convert([true, profile], typeof(string), null, CultureInfo.InvariantCulture));
    }
}
