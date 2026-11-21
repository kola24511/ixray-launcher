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

    [Fact]
    public void UserProfileNamesArePreserved()
    {
        var profile = new GameProfile { Name = "Зов Припяти", CreatedFromManifest = false };
        var converter = new LExtension { Path = ".", IsProfileName = true };
        Assert.Equal(profile.Name, converter.Convert([true, profile], typeof(string), null, CultureInfo.InvariantCulture));
    }
}
