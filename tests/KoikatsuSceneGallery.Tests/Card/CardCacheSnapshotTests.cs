using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class CardCacheSnapshotTests
{
    private sealed record TestCard(
        string FilePath,
        long FileSize,
        DateTime DateModified,
        int Width,
        int Height,
        string? ThumbnailPath,
        DateTime DateCreated);

    private static CachedCardEntry Entry(
        string path,
        long size = 100,
        long modifiedTicks = 1000,
        int width = 252,
        int height = 352,
        string? thumbnailPath = null,
        long createdTicks = 500)
        => new(path, size, modifiedTicks, width, height, thumbnailPath, createdTicks);

    [Fact]
    public void FilterByRootsMatchesCaseInsensitivelyAndRespectsDirectoryBoundaries()
    {
        var cached = new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\lib\sub\a.png"] = Entry(@"C:\lib\sub\a.png"),
            [@"c:\LIB\b.png"] = Entry(@"c:\LIB\b.png"),
            [@"C:\lib2\other.png"] = Entry(@"C:\lib2\other.png"),
            [@"C:\lib_extra\c.png"] = Entry(@"C:\lib_extra\c.png"),
            ["D:/alt/d.png"] = Entry("D:/alt/d.png"),
            [""] = Entry(""),
        };

        var filtered = CardCacheSnapshot.FilterByRoots(
            cached,
            [@"", "   ", @"C:\lib\", @"C:\LIB", "D:/alt/"]);

        Assert.Equal(3, filtered.Count);
        Assert.True(filtered.ContainsKey(@"C:\lib\sub\a.png"));
        Assert.True(filtered.ContainsKey(@"c:\LIB\b.png"));
        Assert.True(filtered.ContainsKey("D:/alt/d.png"));
        Assert.False(filtered.ContainsKey(@"C:\lib2\other.png"));
        Assert.False(filtered.ContainsKey(@"C:\lib_extra\c.png"));
    }

    [Fact]
    public void FilterByRootsReturnsEmptyWhenRootsOrCacheAreEmpty()
    {
        var cached = new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\lib\a.png"] = Entry(@"C:\lib\a.png"),
        };

        Assert.Empty(CardCacheSnapshot.FilterByRoots(cached, ["", "   "]));
        Assert.Empty(CardCacheSnapshot.FilterByRoots(
            new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase),
            [@"C:\lib"]));
    }

    [Fact]
    public void BuildEntriesFallsBackToScanTrackerCreatedTimeAndMatchesSameEntries()
    {
        var modified1 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Local);
        var created1 = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Local);
        var modified2 = new DateTime(2026, 11, 2, 11, 0, 0, DateTimeKind.Local);
        var seenCreated2 = new DateTime(2026, 10, 2, 8, 30, 0, DateTimeKind.Local);

        var cards = new[]
        {
            new TestCard(@"C:\lib\first.png", 100, modified1, 252, 352, @"C:\thumb\first.jpg", created1),
            new TestCard(@"C:\lib\second.png", 200, modified2, 512, 768, null, default),
            new TestCard(@"C:\lib\third.png", 300, modified2, 640, 480, null, default),
        };

        var tracker = new CardScanTracker(new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase));
        tracker.MarkRead(@"C:\LIB\SECOND.PNG", seenCreated2);

        var entries = CardCacheSnapshot.BuildEntries(
            cards,
            c => c.FilePath,
            c => c.FileSize,
            c => c.DateModified,
            c => c.Width,
            c => c.Height,
            c => c.ThumbnailPath,
            c => c.DateCreated,
            tracker);

        Assert.Equal(3, entries.Count);
        Assert.Equal(created1.Ticks, entries[@"C:\lib\first.png"].DateCreatedTicks);
        Assert.Equal(@"C:\thumb\first.jpg", entries[@"C:\lib\first.png"].ThumbnailPath);
        Assert.Equal(seenCreated2.Ticks, entries[@"C:\lib\second.png"].DateCreatedTicks);
        Assert.Equal(0, entries[@"C:\lib\third.png"].DateCreatedTicks);

        var sameOrderInsensitive = new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\LIB\THIRD.PNG"] = entries[@"C:\lib\third.png"],
            [@"C:\LIB\FIRST.PNG"] = entries[@"C:\lib\first.png"],
            [@"C:\LIB\SECOND.PNG"] = entries[@"C:\lib\second.png"],
        };
        Assert.True(CardCacheReuse.SameEntries(entries, sameOrderInsensitive));
    }

    [Fact]
    public void BuildEntriesHonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var tracker = new CardScanTracker(new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase));
        var card = new TestCard(@"C:\lib\a.png", 1, DateTime.UnixEpoch, 10, 10, null, DateTime.UnixEpoch);

        Assert.Throws<OperationCanceledException>(() =>
            CardCacheSnapshot.BuildEntries(
                [card],
                c => c.FilePath,
                c => c.FileSize,
                c => c.DateModified,
                c => c.Width,
                c => c.Height,
                c => c.ThumbnailPath,
                c => c.DateCreated,
                tracker,
                cts.Token));
    }
}
