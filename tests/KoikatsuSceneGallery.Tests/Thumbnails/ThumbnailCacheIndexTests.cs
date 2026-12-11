using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class ThumbnailCacheIndexTests
{
    [Fact]
    public void TryGetVerifiedPathReturnsNullWithoutTouchingDiskEvenWhenFileExists()
    {
        using var directory = new TestDirectory();
        var filePath = directory.Write("abc123.jpg", [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]);
        var index = new ThumbnailCacheIndex(directory.Path);

        // Even though abc123.jpg exists and is valid on disk, the index has not verified it yet.
        Assert.Null(index.TryGetVerifiedPath("abc123"));
        Assert.Equal(0, index.VerifiedCount);

        index.MarkVerified(filePath);
        Assert.Equal(filePath, index.TryGetVerifiedPath("abc123"));
        Assert.Equal(1, index.VerifiedCount);
    }

    [Fact]
    public void MarkVerifiedAndRemoveTrackFilesInActiveFolderOnly()
    {
        using var active = new TestDirectory();
        using var other = new TestDirectory();
        var index = new ThumbnailCacheIndex(active.Path);

        var activeFile = Path.Combine(active.Path, "key1.jpg");
        var otherFile = Path.Combine(other.Path, "key2.jpg");

        index.MarkVerified(otherFile);
        Assert.Null(index.TryGetVerifiedPath("key2"));
        Assert.Equal(0, index.VerifiedCount);

        index.MarkVerified(activeFile);
        Assert.Equal(activeFile, index.TryGetVerifiedPath("KEY1"), StringComparer.OrdinalIgnoreCase);
        Assert.True(index.Remove(activeFile.ToUpperInvariant()));
        Assert.False(index.Remove(activeFile));
        Assert.Null(index.TryGetVerifiedPath("key1"));
    }

    [Fact]
    public void ClearAndSetFolderBumpGenerationAndRejectStaleSnapshots()
    {
        using var folderA = new TestDirectory();
        using var folderB = new TestDirectory();
        var index = new ThumbnailCacheIndex(folderA.Path);

        var snapshotBeforeClear = index.Capture();
        var fileA = Path.Combine(folderA.Path, "k1.jpg");
        index.MarkVerified(snapshotBeforeClear, fileA);
        Assert.Equal(fileA, index.TryGetVerifiedPath("k1"));

        var genAfterClear = index.Clear();
        Assert.True(genAfterClear > snapshotBeforeClear.Generation);
        Assert.Null(index.TryGetVerifiedPath("k1"));

        // A stale background completion using the pre-clear snapshot must not pollute the cleared index.
        index.MarkVerified(snapshotBeforeClear, fileA);
        Assert.Null(index.TryGetVerifiedPath("k1"));

        var snapshotBeforeFolderChange = index.Capture();
        var genAfterSetFolder = index.SetFolder(folderB.Path);
        Assert.True(genAfterSetFolder > genAfterClear);
        Assert.Equal(folderB.Path, index.Folder);

        index.MarkVerified(snapshotBeforeFolderChange, fileA);
        Assert.Null(index.TryGetVerifiedPath("k1"));

        var fileB = Path.Combine(folderB.Path, "k2.jpg");
        index.MarkVerified(fileB);
        Assert.Equal(fileB, index.TryGetVerifiedPath("k2"));
    }

    [Fact]
    public void HandlesTrailingSlashAndRootFolderNormalization()
    {
        using var directory = new TestDirectory();
        var index = new ThumbnailCacheIndex(directory.Path + Path.DirectorySeparatorChar);
        var expected = Path.Combine(directory.Path, "same.jpg");

        index.MarkVerified(expected);
        Assert.Equal(expected, index.TryGetVerifiedPath("same"));

        var root = Path.GetPathRoot(directory.Path)!;
        Assert.Equal(root, ThumbnailCacheIndex.NormalizeFolder(root));
    }
}
