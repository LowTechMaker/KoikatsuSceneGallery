using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Thumbnails;

public sealed class ThumbnailDiskOrderTests
{
    [Fact]
    public void OrderByFilePathSortsCaseInsensitivelyAndDeduplicates()
    {
        var items = new[]
        {
            @"D:\Cards\FolderB\z_card.png",
            @"D:\Cards\FolderA\b_card.png",
            @"d:\cards\foldera\B_CARD.png",
            @"D:\Cards\FolderA\a_card.png",
            @"D:\Cards\FolderC\m_card.png",
        };

        var ordered = ThumbnailDiskOrder.OrderByFilePath(items, static p => p);

        Assert.Equal(
            [
                @"D:\Cards\FolderA\a_card.png",
                @"D:\Cards\FolderA\b_card.png",
                @"D:\Cards\FolderB\z_card.png",
                @"D:\Cards\FolderC\m_card.png",
            ],
            ordered);
    }

    [Fact]
    public void OrderByFilePathHandlesEmptyAndWhitespacePaths()
    {
        var items = new[] { "", "   ", @"C:\Only\one.png" };

        var ordered = ThumbnailDiskOrder.OrderByFilePath(items, static p => p);

        Assert.Equal([@"C:\Only\one.png"], ordered);
        Assert.Empty(ThumbnailDiskOrder.OrderByFilePath(Array.Empty<string>(), static p => p));
    }
}
