using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Windows.Graphics.Imaging;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class ThumbnailPipelineTests
{
    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }

    [Fact]
    public async Task TryGetVerifiedCachedPathDoesNotReadDiskUntilEnsureThumbnailVerifiesInBackground()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "card.png");
        var modified = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var cacheKey = FileVersionCacheKey.Compute(sourcePath, modified);
        var cachePath = Path.Combine(harness.CacheFolder, $"{cacheKey}.jpg");
        byte[] validMarkerBytes = [0xFF, 0xD8, 0x11, 0x22, 0xFF, 0xD9];
        await File.WriteAllBytesAsync(cachePath, validMarkerBytes);

        // Pure in-memory index must not touch disk synchronously for unverified files.
        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));

        var resolved = await service.EnsureThumbnailAsync(sourcePath, modified)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(cachePath, resolved);
        Assert.Equal(validMarkerBytes, await File.ReadAllBytesAsync(cachePath));

        // Once verified in background, subsequent UI lookups hit in memory.
        Assert.Equal(cachePath, service.TryGetVerifiedCachedPath(sourcePath, modified));
    }

    [Fact]
    public async Task EnsureThumbnailAsyncGeneratesCompleteJpegWithFileStreamAndAtomicReplace()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "scene.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);

        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));

        var generated = await service.EnsureThumbnailAsync(sourcePath, modified)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(generated);
        Assert.True(File.Exists(generated));
        Assert.True(JpegCacheFile.IsComplete(generated!));
        Assert.Empty(Directory.GetFiles(harness.CacheFolder, "*.tmp"));
        Assert.Equal(generated, service.TryGetVerifiedCachedPath(sourcePath, modified));
    }

    [Fact]
    public async Task EnsureThumbnailAsyncDeletesCorruptCacheAndRegeneratesValidJpeg()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "scene.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);
        var cacheKey = FileVersionCacheKey.Compute(sourcePath, modified);
        var cachePath = Path.Combine(harness.CacheFolder, $"{cacheKey}.jpg");
        await File.WriteAllBytesAsync(cachePath, [0xFF, 0xD8, 0x01, 0x02]);

        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));

        var generated = await service.EnsureThumbnailAsync(sourcePath, modified)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(cachePath, generated);
        Assert.True(JpegCacheFile.IsComplete(cachePath));
        Assert.Equal(cachePath, service.TryGetVerifiedCachedPath(sourcePath, modified));
    }

    [Fact]
    public async Task LockedCacheFileIsNeverDeletedAndTheSourceIsNotRead()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        // No source PNG on disk: reaching it would log a failure and return null, so
        // the cache file surviving is what this checks, plus no generation output.
        var sourcePath = Path.Combine(harness.SourceFolder, "absent.png");
        var modified = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var cachePath = Path.Combine(harness.CacheFolder, $"{FileVersionCacheKey.Compute(sourcePath, modified)}.jpg");
        byte[] valid = [0xFF, 0xD8, 0x11, 0x22, 0xFF, 0xD9];
        await File.WriteAllBytesAsync(cachePath, valid);

        using (new FileStream(cachePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(service.TryGetCachedPath(sourcePath, modified));
            Assert.Null(await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Null(await service.EnsureThumbnailAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));
        }

        Assert.True(File.Exists(cachePath), "a locked cache file must not be deleted");
        Assert.Equal(valid, await File.ReadAllBytesAsync(cachePath));
        Assert.Equal(cachePath, await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ProbeDeletesOnlyAConfirmedIncompleteFileAndNeverReadsTheSource()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "scene.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);
        var cachePath = Path.Combine(harness.CacheFolder, $"{FileVersionCacheKey.Compute(sourcePath, modified)}.jpg");
        await File.WriteAllBytesAsync(cachePath, [0xFF, 0xD8, 0x01, 0x02]);

        Assert.Null(await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(File.Exists(cachePath), "a confirmed incomplete file is deleted");
        // The probe is cache-only: it did not generate a replacement from the PNG.
        Assert.Empty(Directory.GetFiles(harness.CacheFolder));
    }

    [Fact]
    public async Task UndecodableCacheFileIsRegeneratedByOverwriteAndReported()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "scene.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);
        var cachePath = Path.Combine(harness.CacheFolder, $"{FileVersionCacheKey.Compute(sourcePath, modified)}.jpg");
        // Both markers present, garbage between them: passes the marker check, fails to decode.
        byte[] garbage = [0xFF, 0xD8, 0x00, 0x00, 0x00, 0xFF, 0xD9];
        await File.WriteAllBytesAsync(cachePath, garbage);
        Assert.Equal(cachePath, await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));

        var reported = new List<string>();
        service.ThumbnailFileFailed += reported.Add;
        service.ReportUndecodable(cachePath);
        service.ReportUndecodable(Path.Combine(harness.Root, "elsewhere", "preview.png"));

        Assert.Equal(new[] { cachePath }, reported);
        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));
        Assert.Null(await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(File.Exists(cachePath), "an undecodable file is overwritten, not deleted first");

        var regenerated = await service.EnsureThumbnailAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(cachePath, regenerated);
        Assert.NotEqual(garbage, await File.ReadAllBytesAsync(cachePath));
        Assert.True(JpegCacheFile.IsComplete(cachePath));
        // Trusted again once rewritten.
        Assert.Equal(cachePath, await service.ProbeCachedPathAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task UndecodableSourceIsNotReadAgainUntilItsWriteTimeChanges()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "broken.png");
        await File.WriteAllBytesAsync(sourcePath, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        var brokenTime = File.GetLastWriteTimeUtc(sourcePath);

        Assert.Null(await service.EnsureThumbnailAsync(sourcePath, brokenTime).WaitAsync(TimeSpan.FromSeconds(10)));

        // Replace it with a good card but keep the old write time: if the service
        // read the source again it would now succeed. It must not read it.
        await WritePngAsync(sourcePath, 8, 6);
        File.SetLastWriteTimeUtc(sourcePath, brokenTime);
        Assert.Null(await service.EnsureThumbnailAsync(sourcePath, brokenTime).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(Directory.GetFiles(harness.CacheFolder, "*.jpg"));

        // The card was rewritten (a new write time): it is tried again.
        var fixedTime = brokenTime.AddMinutes(1);
        File.SetLastWriteTimeUtc(sourcePath, fixedTime);
        var generated = await service.EnsureThumbnailAsync(sourcePath, fixedTime).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(generated);
        Assert.True(JpegCacheFile.IsComplete(generated!));
    }

    [Fact]
    public async Task LockedSourceIsRetriedNotRememberedAsBroken()
    {
        using var harness = new TempFolders();
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "busy.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);

        // The game or a copy holds the card: a passing condition, not a broken file.
        using (new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(await service.EnsureThumbnailAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10)));

        var generated = await service.EnsureThumbnailAsync(sourcePath, modified).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(generated);
    }

    [Fact]
    public async Task ClearCacheAndSetCacheFolderInvalidateIndexAndRaiseEvent()
    {
        using var harness = new TempFolders();
        var otherFolder = Path.Combine(harness.Root, "other-cache");
        var service = new ThumbnailCacheService(new SilentLogger(), harness.CacheFolder);
        var sourcePath = Path.Combine(harness.SourceFolder, "scene.png");
        await WritePngAsync(sourcePath, 8, 6);
        var modified = File.GetLastWriteTimeUtc(sourcePath);

        var invalidated = 0;
        service.CacheInvalidated += () => Interlocked.Increment(ref invalidated);

        var generated = await service.EnsureThumbnailAsync(sourcePath, modified)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(generated);
        Assert.Equal(generated, service.TryGetVerifiedCachedPath(sourcePath, modified));

        var gen1 = service.CacheGeneration;
        await service.ClearCacheAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(service.CacheGeneration > gen1);
        Assert.Equal(1, Volatile.Read(ref invalidated));
        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));

        var regenerated = await service.EnsureThumbnailAsync(sourcePath, modified)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(regenerated);

        var gen2 = service.CacheGeneration;
        service.SetCacheFolder(otherFolder);
        Assert.True(service.CacheGeneration > gen2);
        Assert.Equal(2, Volatile.Read(ref invalidated));
        Assert.Null(service.TryGetVerifiedCachedPath(sourcePath, modified));

        // Setting the same folder again is a no-op and must not raise CacheInvalidated.
        service.SetCacheFolder(otherFolder);
        Assert.Equal(2, Volatile.Read(ref invalidated));
    }

    private static async Task WritePngAsync(string path, uint width, uint height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x20;
            pixels[i + 1] = 0x80;
            pixels[i + 2] = 0xC0;
            pixels[i + 3] = 0xFF;
        }

        await using var stream = new FileStream(
            path,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        using var randomAccess = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomAccess);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            width,
            height,
            96,
            96,
            pixels);
        await encoder.FlushAsync();
    }

    private sealed class TempFolders : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "thumbnail-pipeline-" + Guid.NewGuid().ToString("N"));

        public string SourceFolder => Path.Combine(Root, "src");
        public string CacheFolder => Path.Combine(Root, "cache");

        public TempFolders()
        {
            Directory.CreateDirectory(SourceFolder);
            Directory.CreateDirectory(CacheFolder);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
