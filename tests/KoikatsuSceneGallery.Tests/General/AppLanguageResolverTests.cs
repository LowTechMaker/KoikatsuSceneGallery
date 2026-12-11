using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class AppLanguageResolverTests
{
    [Theory]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-MO", "zh-Hant")]
    [InlineData("zh-Hant", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("zh-Hant-HK", "zh-Hant")]
    [InlineData("zh_TW", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("zh-Hans-CN", "zh-Hans")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("en-US", "en-US")]
    [InlineData("en-GB", "en-US")]
    [InlineData("en", "en-US")]
    [InlineData("ja-JP", null)]
    [InlineData("fr-FR", null)]
    [InlineData("ko-KR", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void TryMapToSupported_MapsExpectedTags(string? input, string? expected)
        => Assert.Equal(expected, AppLanguageResolver.TryMapToSupported(input));

    [Theory]
    [InlineData(new[] { "zh-TW", "en-US" }, "zh-Hant")]
    [InlineData(new[] { "zh-HK", "en-US" }, "zh-Hant")]
    [InlineData(new[] { "zh-Hant-TW" }, "zh-Hant")]
    [InlineData(new[] { "zh-CN", "en-US" }, "zh-Hans")]
    [InlineData(new[] { "en-US" }, "en-US")]
    [InlineData(new[] { "ja-JP", "ko-KR" }, "en-US")]
    [InlineData(new[] { "ja-JP", "zh-TW", "en-US" }, "zh-Hant")]
    [InlineData(new[] { "fr-FR", "zh-CN" }, "zh-Hans")]
    [InlineData(new string[0], "en-US")]
    public void ResolveEffective_FollowSystem_PicksFirstSupportedOrEnglishFallback(string[] systemLanguages, string expected)
        => Assert.Equal(expected, AppLanguageResolver.ResolveEffective("", systemLanguages));

    [Theory]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("en-US", "en-US")]
    [InlineData("ja-JP", "en-US")]
    public void ResolveEffective_ExplicitConfiguredLanguage_OverridesSystem(string configured, string expected)
        => Assert.Equal(expected, AppLanguageResolver.ResolveEffective(configured, ["zh-CN", "en-US"]));

    [Theory]
    [InlineData("zh-Hant", "zh-Hant\0zh-TW\0\0")]
    [InlineData("zh-Hans", "zh-Hans\0zh-CN\0\0")]
    [InlineData("en-US", "en-US\0\0")]
    [InlineData("ja-JP", "en-US\0\0")]
    public void ToWin32PreferredLanguageBuffer_FormatsDoubleNullTerminatedBuffer(string effective, string expected)
        => Assert.Equal(expected, AppLanguageResolver.ToWin32PreferredLanguageBuffer(effective));
}
