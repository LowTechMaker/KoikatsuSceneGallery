using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class ThumbnailCacheMaintenanceTests
{
    [Fact]
    public void MeasureAndClear_UseOnlyTopLevelJpegs()
    {
        using var directory = new TestDirectory();
        directory.Write("a.jpg", new byte[10]);
        directory.Write("b.jpg", new byte[20]);
        var original = directory.Write("original.png", new byte[40]);
        var pending = directory.Write("pending.tmp", new byte[50]);
        var nested = directory.Write("nested/keep.jpg", new byte[60]);

        Assert.Equal(new ThumbnailCacheUsage(2, 30), ThumbnailCacheMaintenance.Measure(directory.Path));
        Assert.Equal(new ThumbnailCacheClearResult(2, 0), ThumbnailCacheMaintenance.Clear(directory.Path));
        Assert.Equal(new ThumbnailCacheUsage(0, 0), ThumbnailCacheMaintenance.Measure(directory.Path));
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(pending));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void MissingFolder_IsEmpty()
    {
        using var directory = new TestDirectory();
        var missing = Path.Combine(directory.Path, "missing");
        Assert.Equal(default, ThumbnailCacheMaintenance.Measure(missing));
        Assert.Equal(default, ThumbnailCacheMaintenance.Clear(missing));
        Assert.Equal(default, ThumbnailCacheMaintenance.SweepOrphanTempFiles(missing, TimeSpan.FromHours(1)));
        Assert.Equal(default, ThumbnailCacheMaintenance.EnforceSizeLimit(missing, 1024));
    }

    [Fact]
    public void SweepOrphanTempFiles_DeletesOnlyTopLevelTempFilesOlderThanMinAge()
    {
        using var directory = new TestDirectory();
        var now = DateTime.UtcNow;
        var oldTmp = directory.Write("orphan.tmp", new byte[32]);
        var freshTmp = directory.Write("active.tmp", new byte[32]);
        var oldJpg = directory.Write("thumb.jpg", new byte[32]);
        var nestedOldTmp = directory.Write("nested/orphan.tmp", new byte[32]);

        File.SetLastWriteTimeUtc(oldTmp, now - TimeSpan.FromHours(2));
        File.SetLastWriteTimeUtc(freshTmp, now - TimeSpan.FromMinutes(15));
        File.SetLastWriteTimeUtc(oldJpg, now - TimeSpan.FromHours(5));
        File.SetLastWriteTimeUtc(nestedOldTmp, now - TimeSpan.FromHours(5));

        var result = ThumbnailCacheMaintenance.SweepOrphanTempFiles(directory.Path, TimeSpan.FromHours(1));

        Assert.Equal(new ThumbnailCacheClearResult(1, 0), result);
        Assert.False(File.Exists(oldTmp));
        Assert.True(File.Exists(freshTmp));
        Assert.True(File.Exists(oldJpg));
        Assert.True(File.Exists(nestedOldTmp));
    }

    [Fact]
    public void SweepOrphanTempFiles_LockedFileReportsPartialFailure()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var directory = new TestDirectory();
        var oldTime = DateTime.UtcNow - TimeSpan.FromHours(2);
        var lockedTmp = directory.Write("locked.tmp", new byte[16]);
        var freeTmp = directory.Write("free.tmp", new byte[16]);
        File.SetLastWriteTimeUtc(lockedTmp, oldTime);
        File.SetLastWriteTimeUtc(freeTmp, oldTime);

        var failures = new List<string>();
        using (var stream = new FileStream(lockedTmp, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = ThumbnailCacheMaintenance.SweepOrphanTempFiles(
                directory.Path,
                TimeSpan.FromHours(1),
                (_, path) => failures.Add(path));

            Assert.Equal(new ThumbnailCacheClearResult(1, 1), result);
            Assert.Equal([lockedTmp], failures);
            Assert.False(File.Exists(freeTmp));
            Assert.True(File.Exists(lockedTmp));
        }
    }

    [Fact]
    public void EnforceSizeLimit_WhenWithinLimit_DoesNotDeleteFiles()
    {
        using var directory = new TestDirectory();
        var a = directory.Write("a.jpg", new byte[10]);
        var b = directory.Write("b.jpg", new byte[20]);

        var result = ThumbnailCacheMaintenance.EnforceSizeLimit(directory.Path, maxBytes: 30);

        Assert.Equal(new ThumbnailCacheEvictionResult(0, 0), result);
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public void EnforceSizeLimit_EvictsLeastRecentlyUsedJpegsFirst()
    {
        using var directory = new TestDirectory();
        var now = DateTime.UtcNow;

        var oldest = directory.Write("oldest.jpg", new byte[40]);
        File.SetLastWriteTimeUtc(oldest, now - TimeSpan.FromHours(3));
        File.SetLastAccessTimeUtc(oldest, now - TimeSpan.FromHours(3));

        var recentlyAccessed = directory.Write("recently-accessed.jpg", new byte[40]);
        File.SetLastWriteTimeUtc(recentlyAccessed, now - TimeSpan.FromHours(4));
        File.SetLastAccessTimeUtc(recentlyAccessed, now - TimeSpan.FromMinutes(30));

        var recentlyWritten = directory.Write("recently-written.jpg", new byte[40]);
        File.SetLastWriteTimeUtc(recentlyWritten, now - TimeSpan.FromHours(1));
        File.SetLastAccessTimeUtc(recentlyWritten, now - TimeSpan.FromHours(5));

        var nonJpg = directory.Write("other.tmp", new byte[100]);
        File.SetLastWriteTimeUtc(nonJpg, now - TimeSpan.FromHours(10));
        File.SetLastAccessTimeUtc(nonJpg, now - TimeSpan.FromHours(10));

        var result = ThumbnailCacheMaintenance.EnforceSizeLimit(directory.Path, maxBytes: 70);

        Assert.Equal(new ThumbnailCacheEvictionResult(2, 80), result);
        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(recentlyWritten));
        Assert.True(File.Exists(recentlyAccessed));
        Assert.True(File.Exists(nonJpg));
        Assert.Equal(new ThumbnailCacheUsage(1, 40), ThumbnailCacheMaintenance.Measure(directory.Path));
    }

    [Fact]
    public void EnforceSizeLimit_SkipsLockedOldestFileAndEvictsNextOldest()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var directory = new TestDirectory();
        var now = DateTime.UtcNow;

        var oldestLocked = directory.Write("1-oldest.jpg", new byte[50]);
        File.SetLastWriteTimeUtc(oldestLocked, now - TimeSpan.FromHours(3));
        File.SetLastAccessTimeUtc(oldestLocked, now - TimeSpan.FromHours(3));

        var middle = directory.Write("2-middle.jpg", new byte[50]);
        File.SetLastWriteTimeUtc(middle, now - TimeSpan.FromHours(2));
        File.SetLastAccessTimeUtc(middle, now - TimeSpan.FromHours(2));

        var newest = directory.Write("3-newest.jpg", new byte[50]);
        File.SetLastWriteTimeUtc(newest, now - TimeSpan.FromHours(1));
        File.SetLastAccessTimeUtc(newest, now - TimeSpan.FromHours(1));

        var failures = new List<string>();
        using (var stream = new FileStream(oldestLocked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = ThumbnailCacheMaintenance.EnforceSizeLimit(
                directory.Path,
                maxBytes: 100,
                (_, path) => failures.Add(path));

            Assert.Equal(new ThumbnailCacheEvictionResult(1, 50), result);
            Assert.Equal([oldestLocked], failures);
            Assert.True(File.Exists(oldestLocked));
            Assert.False(File.Exists(middle));
            Assert.True(File.Exists(newest));
        }
    }

    [Fact]
    public void Clear_LockedFileReportsPartialFailureAndCanBeRetried()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix permits unlinking an open file.
        using var directory = new TestDirectory();
        var locked = directory.Write("locked.jpg", new byte[10]);
        directory.Write("free.jpg", new byte[20]);
        var failures = new List<string>();
        using (var stream = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = ThumbnailCacheMaintenance.Clear(directory.Path, (_, path) => failures.Add(path));
            Assert.Equal(new ThumbnailCacheClearResult(1, 1), result);
            Assert.Equal([locked], failures);
            Assert.Equal(new ThumbnailCacheUsage(1, 10), ThumbnailCacheMaintenance.Measure(directory.Path));
        }
        Assert.Equal(new ThumbnailCacheClearResult(1, 0), ThumbnailCacheMaintenance.Clear(directory.Path));
    }

    [Fact]
    public void Clear_CancellationPreservesFiles()
    {
        using var directory = new TestDirectory();
        var path = directory.Write("keep.jpg", new byte[10]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ThumbnailCacheMaintenance.Clear(directory.Path, cancellationToken: cancellation.Token));
        Assert.True(File.Exists(path));
    }
}
