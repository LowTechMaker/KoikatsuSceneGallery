using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class JpegCacheFileTests
{
    [Fact]
    public void IsComplete_RequiresBothJpegMarkers()
    {
        using var directory = new TestDirectory();
        var complete = directory.Write("complete.jpg", [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]);
        var incomplete = directory.Write("incomplete.jpg", [0xFF, 0xD8, 0x01, 0x02]);

        Assert.True(JpegCacheFile.IsComplete(complete));
        Assert.False(JpegCacheFile.IsComplete(incomplete));
    }

    [Fact]
    public void IsCompleteSpan_RequiresBothJpegMarkersAndMinimumLength()
    {
        Assert.True(JpegCacheFile.IsComplete([0xFF, 0xD8, 0xFF, 0xD9]));
        Assert.True(JpegCacheFile.IsComplete([0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]));
        Assert.False(JpegCacheFile.IsComplete(ReadOnlySpan<byte>.Empty));
        Assert.False(JpegCacheFile.IsComplete([0xFF, 0xD8, 0xD9]));
        Assert.False(JpegCacheFile.IsComplete([0x00, 0xD8, 0xFF, 0xD9]));
        Assert.False(JpegCacheFile.IsComplete([0xFF, 0xD8, 0x01, 0x02]));
    }

    [Fact]
    public void Inspect_SeparatesMissingCompleteAndConfirmedIncomplete()
    {
        using var directory = new TestDirectory();
        var complete = directory.Write("complete.jpg", [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]);
        var incomplete = directory.Write("incomplete.jpg", [0xFF, 0xD8, 0x01, 0x02]);
        var tiny = directory.Write("tiny.jpg", [0xFF, 0xD8]);

        Assert.Equal(JpegCacheFileState.Complete, JpegCacheFile.Inspect(complete));
        Assert.Equal(JpegCacheFileState.Incomplete, JpegCacheFile.Inspect(incomplete));
        Assert.Equal(JpegCacheFileState.Incomplete, JpegCacheFile.Inspect(tiny));
        Assert.Equal(JpegCacheFileState.Missing, JpegCacheFile.Inspect(Path.Combine(Path.GetDirectoryName(complete)!, "absent.jpg")));
        Assert.Equal(JpegCacheFileState.Missing, JpegCacheFile.Inspect(Path.Combine(Path.GetDirectoryName(complete)!, "no-dir", "absent.jpg")));
    }

    [Fact]
    public void Inspect_ReportsALockedFileAsUnreadableNotIncomplete()
    {
        using var directory = new TestDirectory();
        var locked = directory.Write("locked.jpg", [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]);

        // An antivirus scan or an atomic replace holding the file exclusively.
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(JpegCacheFileState.Unreadable, JpegCacheFile.Inspect(locked));
            Assert.False(JpegCacheFile.IsComplete(locked));
        }

        Assert.Equal(JpegCacheFileState.Complete, JpegCacheFile.Inspect(locked));
    }
}
