using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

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

    [Fact]
    public async Task SettingsViewModelFlushAsyncWaitsForInFlightAndQueuedSaves()
    {
        var settings = new GatedSettingsService(ConfigPath);
        var logger = new SilentLogger();
        var viewModel = new SettingsViewModel(
            settings,
            new ThumbnailCacheService(logger, Path.Combine(_root, "thumbs")),
            () => null,
            () => null,
            logger);
        viewModel.Load(new SettingsService.ConfigData());

        viewModel.CacheLength = 123;
        await settings.FirstEntered.WaitAsync(TimeSpan.FromSeconds(15));

        viewModel.LocalFolderName = "Updated";
        var flushTask = viewModel.FlushAsync();
        Assert.False(flushTask.IsCompleted);

        settings.ReleaseFirst();
        await flushTask.WaitAsync(TimeSpan.FromSeconds(15));

        var saved = await settings.LoadConfigAsync();
        Assert.Equal(123, saved.CacheLength);
        Assert.Equal("Updated", saved.LocalFolderName);
    }

    [Fact]
    public async Task SettingsViewModelCoalescesBurstPropertyChangesIntoSingleDiskSave()
    {
        var settings = new CountingSettingsService(ConfigPath);
        var logger = new SilentLogger();
        using var viewModel = new SettingsViewModel(
            settings,
            new ThumbnailCacheService(logger, Path.Combine(_root, "thumbs")),
            () => null,
            () => null,
            logger,
            saveDebounce: TimeSpan.FromMilliseconds(150));
        viewModel.Load(new SettingsService.ConfigData());

        viewModel.CacheLength = 250;
        viewModel.LocalFolderName = "BurstLocal";
        viewModel.ShowFileNames = false;
        viewModel.ScrollToTopOnSort = false;
        viewModel.ImportSubfolder = "BurstImport";

        await viewModel.FlushAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(1, settings.SaveCount);
        var saved = await settings.LoadConfigAsync();
        Assert.Equal(250, saved.CacheLength);
        Assert.Equal("BurstLocal", saved.LocalFolderName);
        Assert.False(saved.ShowFileNames);
        Assert.False(saved.ScrollToTopOnSort);
        Assert.Equal("BurstImport", saved.ImportSubfolder);
    }

    private sealed class CountingSettingsService(string configPath) : SettingsService(configPath)
    {
        private int _saveCount;
        public int SaveCount => Volatile.Read(ref _saveCount);

        public override Task SaveConfigAsync(ConfigData config)
        {
            Interlocked.Increment(ref _saveCount);
            return base.SaveConfigAsync(config);
        }
    }

    private sealed class GatedSettingsService(string configPath) : SettingsService(configPath)
    {
        private readonly TaskCompletionSource _firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public Task FirstEntered => _firstEntered.Task;

        public void ReleaseFirst() => _firstRelease.TrySetResult();

        public override async Task SaveConfigAsync(ConfigData config)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _firstEntered.TrySetResult();
                await _firstRelease.Task.ConfigureAwait(false);
            }
            await base.SaveConfigAsync(config).ConfigureAwait(false);
        }
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? context = null) { }
    }
}
