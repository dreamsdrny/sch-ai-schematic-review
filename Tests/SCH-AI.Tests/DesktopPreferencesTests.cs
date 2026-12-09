using SchAi.Data.Settings;
using SchAi.Data.Storage;

namespace SchAi.Tests;

public sealed class DesktopPreferencesTests
{
    [Fact]
    public void PreferencesRoundTripAndDefaultsDoNotTouchWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-preferences-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DesktopPreferencesStore(root);
            Assert.Equal("zh-CN", store.Load().Language);
            Assert.False(Directory.Exists(root));
            var preferences = new DesktopPreferences { Language = "en-US", Theme = "Dark", Zoom = 1.25,
                BackgroundFile = new string('a', 32) + ".png", BackgroundOpacity = .25 };
            store.Save(preferences);
            var restored = store.Load();
            Assert.Equal("en-US", restored.Language);
            Assert.Equal("Dark", restored.Theme);
            Assert.Equal(1.25, restored.Zoom);
            Assert.Equal(preferences.BackgroundFile, restored.BackgroundFile);
            Assert.Equal(.25, restored.BackgroundOpacity);
            Assert.False(Directory.Exists(Path.Combine(root, "projects")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("../picture.png")]
    [InlineData("https://example.invalid/image.png")]
    [InlineData("C:\\image.png")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.png\n")]
    public void BackgroundStoredNameCannotEscapeSettings(string name)
    {
        var settings = new DesktopPreferences { BackgroundFile = name, Language = "invalid", Theme = "invalid", Zoom = 2,
            BackgroundOpacity = double.NaN };
        settings.Normalize();
        Assert.Null(settings.BackgroundFile);
        Assert.Equal("zh-CN", settings.Language);
        Assert.Equal("Light", settings.Theme);
        Assert.Equal(1, settings.Zoom);
        Assert.Equal(.18, settings.BackgroundOpacity);
        Assert.Throws<InvalidDataException>(() => new DesktopPreferencesStore(Path.GetTempPath()).BackgroundPath(name));
    }

    [Fact]
    public void CorruptPreferencesFallbackPreservesFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-preferences-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new DesktopPreferencesStore(root);
            File.WriteAllText(store.FilePath, "{");
            Assert.Equal("Light", store.Load().Theme);
            Assert.Equal("{", File.ReadAllText(store.FilePath));
        }
        finally { Directory.Delete(root, true); }
    }
}
