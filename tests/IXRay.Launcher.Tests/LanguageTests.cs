using System.Globalization;
using IXRay.Launcher.Core;
using IXRay.Launcher.Localization;
using IXRay.Launcher.ViewModels;
using Xunit;
using static IXRay.Launcher.Core.Localization.LocalizedText;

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
        Assert.Equal("LOGS 12", converter.Convert([true, L("LogsTabCount", 12)], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("ЛОГИ 12", converter.Convert([false, L("LogsTabCount", 12)], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("EngineIsReadyToLaunch", "r1.3.6", "Движок r1.3.6 готов к запуску", "Engine r1.3.6 is ready to launch")]
    [InlineData("FileCopiedPasteItWithCtrlV", "Скачать.log", "Файл «Скачать.log» скопирован · вставьте его через Ctrl+V", "File «Скачать.log» copied · paste it with Ctrl+V")]
    [InlineData("LogFileNotFound", "Скачать.log", "Файл лога не найден · Скачать.log", "Log file not found · Скачать.log")]
    [InlineData("GameDataNotFound", @"D:\Игры\Чистое Небо\gamedata", @"Геймдата не найдена: D:\Игры\Чистое Небо\gamedata", @"Game data not found: D:\Игры\Чистое Небо\gamedata")]
    public void DynamicMessagesPreserveDiagnosticArguments(string key, string argument, string russian, string english)
    {
        var message = L(key, argument);

        var converter = new LExtension { Path = "Status" };
        Assert.Equal(english, converter.Convert([true, message], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal(russian, converter.Convert([false, message], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AddOnConflictAndDependencyMessagesUseWholeTemplates()
    {
        var conflict = L("AddOnConflictAnd", "Погода", "Скачать");
        Assert.Equal("Add-on conflict: Погода and Скачать", conflict.English);
        Assert.Equal("Конфликт аддонов: Погода и Скачать", conflict.Russian);

        var dependencies = L("EnableAddOnDependenciesFirst", "Скачать", "base-addon");
        Assert.Equal("Install and enable the dependencies for «Скачать» first: base-addon", dependencies.English);
        Assert.Equal("Для «Скачать» сначала установите и включите: base-addon", dependencies.Russian);
    }

    [Fact]
    public void LocalizedErrorsPreservePathsAndNestedMessages()
    {
        const string detail = @"Отказано в доступе к пути 'D:\Игры\Скачать.7z'.";
        var inner = new UnauthorizedAccessException(detail);
        var exception = L("CouldNotExtractThe7zArchive", Describe(inner))
            .AsException(message => new IOException(message, inner));
        var result = L("CouldNotPrepareAddOn", "Скачать", Describe(exception));

        Assert.Equal(@"Could not prepare Скачать: Could not extract the 7z archive — Access to the path 'D:\Игры\Скачать.7z' is denied.",
            result.English);
        Assert.Equal("Не удалось подготовить Скачать: Не удалось распаковать архив 7z — " + detail, result.Russian);
        Assert.Same(inner, exception.InnerException);
    }

    [Fact]
    public async Task ProfileStatusLocalizesWithoutTranslatingTheProfileName()
    {
        var root = Path.Combine(Path.GetTempPath(), "ixray-language", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(root);
            store.Save([new GameProfile { Id = "custom", GameId = "cop", Name = "Профиль", BuildId = "beta" }]);
            store.SaveBuilds([new LocalEngineBuild { Id = "beta", GameId = "cop", Version = "d1.4" }]);
            var launcher = new MainWindowViewModel(store);
            await launcher.ClearShaderCacheCommand.ExecuteAsync(null);
            var converter = new LExtension { Path = "Status" };

            Assert.Equal("No shader cache · Профиль", converter.Convert(
                [true, launcher.Status], typeof(string), null, CultureInfo.InvariantCulture));
            Assert.Equal("Кэш шейдеров отсутствует · Профиль", converter.Convert(
                [false, launcher.Status], typeof(string), null, CultureInfo.InvariantCulture));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UserProfileNamesArePreserved()
    {
        var profile = new GameProfile { Name = "Зов Припяти", CreatedFromManifest = false };
        var converter = new LExtension { Path = ".", IsProfileName = true };
        Assert.Equal(profile.Name, converter.Convert([true, profile], typeof(string), null, CultureInfo.InvariantCulture));
    }
}
