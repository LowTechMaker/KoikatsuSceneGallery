using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.IntegrationTests;

[Collection("UiText")]
public sealed class LocalizationOverrideTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "sg-localization-" + Guid.NewGuid().ToString("N"));

    public LocalizationOverrideTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void LoadLanguageSync_ReturnsTrimmedSavedLanguage()
    {
        var configPath = Path.Combine(_tempRoot, "config.json");
        File.WriteAllText(configPath, """{ "Language": " zh-Hans " }""");

        var settings = new SettingsService(configPath);

        Assert.Equal("zh-Hans", settings.LoadLanguageSync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not valid json")]
    [InlineData("""{ "Theme": "Dark" }""")]
    [InlineData("""{ "Language": null }""")]
    [InlineData("[]")]
    public void LoadLanguageSync_ReturnsEmptyWhenMissingCorruptOrWithoutLanguage(string? content)
    {
        var configPath = Path.Combine(_tempRoot, $"config-{Guid.NewGuid():N}.json");
        if (content is not null)
            File.WriteAllText(configPath, content);

        var settings = new SettingsService(configPath);

        Assert.Equal("", settings.LoadLanguageSync());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   \t ", "")]
    [InlineData(" zh-Hant ", "zh-Hant")]
    public void AppLanguageNormalize_TrimsAndHandlesNullOrWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, AppLanguage.Normalize(input));
    }

    [Theory]
    [InlineData("en-US", "en-US")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("ja-JP", "en-US")]
    public void UiText_MapsLocaleAndRegionalTagsToExpectedPriResources(string inputTag, string expectedMetaLanguage)
    {
        var priPath = Path.Combine(AppContext.BaseDirectory, "XamlHost", "KoikatsuSceneGallery.XamlTestHost.pri");
        Assert.True(File.Exists(priPath), $"Expected compiled PRI file at {priPath}");

        try
        {
            UiText.ConfigureLanguage(inputTag, priPath);
            Assert.Equal(expectedMetaLanguage, UiText.Get("Meta_LanguageTag"));
            var header = UiText.Get("Settings_LanguageHeader.Text");
            Assert.False(string.IsNullOrEmpty(header));
            Assert.NotEqual("Settings_LanguageHeader.Text", header);
        }
        finally
        {
            UiText.ConfigureLanguage("");
        }
    }

    [Fact]
    public void AppLanguage_ParseMultiSz_ReadsAllEntriesBeforeDoubleNull()
    {
        var buffer = "zh-TW\0en-US\0\0ignored\0".ToCharArray();
        Assert.Equal(["zh-TW", "en-US"], AppLanguage.ParseMultiSz(buffer));
    }

    [Fact]
    public void UiText_ResolvesLocalizedStringsFromCompiledPriForEachLanguage()
    {
        var priPath = Path.Combine(AppContext.BaseDirectory, "XamlHost", "KoikatsuSceneGallery.XamlTestHost.pri");
        Assert.True(File.Exists(priPath), $"Expected compiled PRI file at {priPath}");

        try
        {
            UiText.ConfigureLanguage("en-US", priPath);
            Assert.Equal("en-US", UiText.Get("Meta_LanguageTag"));
            Assert.Equal("OK", UiText.Get("Common_OK"));
            var enHeader = UiText.Get("Settings_LanguageHeader.Text");
            Assert.False(string.IsNullOrEmpty(enHeader));
            Assert.NotEqual("Settings_LanguageHeader.Text", enHeader);

            UiText.ConfigureLanguage("zh-Hant", priPath);
            Assert.Equal("zh-Hant", UiText.Get("Meta_LanguageTag"));
            var hantOk = UiText.Get("Common_OK");
            Assert.False(string.IsNullOrEmpty(hantOk));
            Assert.NotEqual("Common_OK", hantOk);
            Assert.NotEqual("OK", hantOk);
            var hantHeader = UiText.Get("Settings_LanguageHeader.Text");
            Assert.False(string.IsNullOrEmpty(hantHeader));
            Assert.NotEqual("Settings_LanguageHeader.Text", hantHeader);

            UiText.ConfigureLanguage("zh-Hans", priPath);
            Assert.Equal("zh-Hans", UiText.Get("Meta_LanguageTag"));
            var hansHeader = UiText.Get("Settings_LanguageHeader.Text");
            Assert.False(string.IsNullOrEmpty(hansHeader));
            Assert.NotEqual("Settings_LanguageHeader.Text", hansHeader);
            Assert.NotEqual(enHeader, hansHeader);
            Assert.NotEqual(hantHeader, hansHeader);
        }
        finally
        {
            UiText.ConfigureLanguage("");
        }
    }

    [Fact]
    public void UiText_MissingKey_ReturnsVisibleKeyNameForGetAndFormat()
    {
        var priPath = Path.Combine(AppContext.BaseDirectory, "XamlHost", "KoikatsuSceneGallery.XamlTestHost.pri");
        Assert.True(File.Exists(priPath), $"Expected compiled PRI file at {priPath}");

        try
        {
            UiText.ConfigureLanguage("en-US", priPath);
            const string missingKey = "Missing_Key_Audit_Probe";
            Assert.Equal(missingKey, UiText.Get(missingKey));
            Assert.Equal(missingKey, UiText.Format(missingKey, 123, "arg"));
        }
        finally
        {
            UiText.ConfigureLanguage("");
        }
    }
}
