using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class ModUpdateSourceParsingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ksg-mod-defaults").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("https://example.test/mods", ModUpdateSourceKind.HttpDirectory, "https://example.test/mods/")]
    [InlineData("https://github.com/IllusionMods/KK_Plugins", ModUpdateSourceKind.GitHubRepo, "IllusionMods/KK_Plugins")]
    [InlineData("https://github.com/IllusionMods", ModUpdateSourceKind.GitHubOwner, "IllusionMods")]
    public void ParseSourceAcceptsHttpsLinks(string input, ModUpdateSourceKind expectedKind, string expectedLocation)
    {
        var parsed = ModUpdatesViewModel.ParseSource(input);

        Assert.NotNull(parsed);
        Assert.Equal(expectedKind, parsed!.Value.Kind);
        Assert.Equal(expectedLocation, parsed.Value.Location);
    }

    [Theory]
    [InlineData("http://example.test/mods")]
    [InlineData("http://github.com/IllusionMods/KK_Plugins")]
    [InlineData("http://github.com/IllusionMods")]
    public void ParseSourceRejectsPlainHttpLinks(string input)
    {
        Assert.Null(ModUpdatesViewModel.ParseSource(input));
    }

    [Fact]
    public void ModUpdateAutoCheckDefaultsToFalseForOfflineFirstStartup()
    {
        var defaults = new SettingsService.ConfigData();
        Assert.False(defaults.ModUpdateAutoCheck);
        Assert.True(defaults.ModUpdateBuiltInEnabled);

        var settingsService = new SettingsService(Path.Combine(_root, "config.json"));
        var logger = new SilentLogger();
        using var vm = new SettingsViewModel(settingsService, new ThumbnailCacheService(logger, Path.Combine(_root, "thumbs")), () => null, () => null, logger);
        Assert.False(vm.ModUpdateAutoCheck);
        Assert.True(vm.ModUpdateBuiltInEnabled);
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogInfo(string operation, string message) { }
        public void LogError(string operation, Exception exception, string? filePath = null) { }
    }
}
