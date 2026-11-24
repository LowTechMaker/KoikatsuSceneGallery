using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.IntegrationTests;

/// <summary>
/// The settings file is replaced wholesale on every save, while the app may still be
/// reading it. Windows refuses a replace when the file is open elsewhere — once, or
/// for as long as the other handle lives — and the save must not be lost because of it.
/// </summary>
public sealed class SettingsSaveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ksg-settings").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string ConfigPath => Path.Combine(_root, "config.json");

    [Fact]
    public async Task ASaveSurvivesTheConfigBeingOpenElsewhere()
    {
        await File.WriteAllTextAsync(ConfigPath, "{}");
        var service = new SettingsService(ConfigPath);
        var config = await service.LoadConfigAsync();
        config.CacheLength = 321;

        // A reader that lets go shortly after the save starts: the replace is refused
        // until then, so it has to be retried.
        var reader = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () => { await Task.Delay(150); reader.Dispose(); });

        await service.SaveConfigAsync(config);
        await release;

        Assert.Equal(321, (await service.LoadConfigAsync()).CacheLength);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task WhenTheFileCannotBeReplacedTheSaveIsWrittenInPlace()
    {
        await File.WriteAllTextAsync(ConfigPath, "{}");
        var service = new SettingsService(ConfigPath);
        var config = await service.LoadConfigAsync();
        config.LocalFolderName = "Saved";

        using var reader = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await service.SaveConfigAsync(config);

        Assert.Equal("Saved", (await service.LoadConfigAsync()).LocalFolderName);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentSavesAllFinishWithoutFightingOverTheTempFile()
    {
        var service = new SettingsService(ConfigPath);

        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => service.SaveConfigAsync(
            new SettingsService.ConfigData { CacheLength = i })));

        Assert.InRange((await service.LoadConfigAsync()).CacheLength, 1, 8);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task AStuckOldTempFileDoesNotStopTheSave()
    {
        await File.WriteAllTextAsync(ConfigPath, "{}");
        // The fixed name an earlier build used, held open the way a scanner would hold it.
        using var stale = new FileStream(ConfigPath + ".tmp", FileMode.Create, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        var service = new SettingsService(ConfigPath);
        var config = await service.LoadConfigAsync();
        config.CacheLength = 77;

        await service.SaveConfigAsync(config);

        Assert.Equal(77, (await service.LoadConfigAsync()).CacheLength);
    }

    [Fact]
    public async Task WhenNothingCanBeWrittenTheErrorSaysWhichStepsFailed()
    {
        await File.WriteAllTextAsync(ConfigPath, "{}");
        var service = new SettingsService(ConfigPath);
        var config = await service.LoadConfigAsync();
        File.SetAttributes(ConfigPath, FileAttributes.ReadOnly);
        try
        {
            using var holder = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var error = await Assert.ThrowsAsync<SettingsSaveException>(() => service.SaveConfigAsync(config));
            Assert.Contains("write in place", error.Message);
            Assert.Contains("process integrity=", error.Message);
        }
        finally
        {
            File.SetAttributes(ConfigPath, FileAttributes.Normal);
        }
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }
}
