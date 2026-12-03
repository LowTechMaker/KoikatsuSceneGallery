using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Gallery;

public sealed class ViewportThumbnailPolicyTests
{
    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(39)]
    public void TilesInsideTheVisibleRangeAskAsVisible(int index)
        => Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(index, 20, 39, isScrolling: false));

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    [InlineData(40)]
    [InlineData(int.MaxValue)]
    public void TheGridsCacheRowsAboveAndBelowTheScreenPrefetch(int index)
        // Rows realized above and below the screen must never get ahead of one on it.
        => Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(index, 20, 39, isScrolling: false));

    [Fact]
    public void ASingleTileViewportMakesOnlyThatTileVisible()
    {
        Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(5, 5, 5, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(4, 5, 5, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(6, 5, 5, isScrolling: false));
    }

    [Fact]
    public void AViewportStartingAtTheTopIsAKnownRange()
    {
        // Index 0 is a real first row, not the "unknown" marker.
        Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(0, 0, 11, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(12, 0, 11, isScrolling: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(99)]
    public void WhileScrollingEveryTileOnlyProbesTheCache(int index)
        => Assert.Equal(ViewportThumbnailLane.CachedOnly, ViewportThumbnailPolicy.Lane(index, 20, 39, isScrolling: true));

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(-1, 10)]
    [InlineData(10, 5)]
    public void ScrollingWinsEvenBeforeTheViewportIsKnown(int first, int last)
        => Assert.Equal(ViewportThumbnailLane.CachedOnly, ViewportThumbnailPolicy.Lane(3, first, last, isScrolling: true));

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(-1, 10)]
    [InlineData(-5, -2)]
    [InlineData(10, 5)]
    public void BeforeTheViewportIsKnownEveryTileAsksAsVisible(int first, int last)
    {
        // Unknown range: no tile waits behind the prefetch, wherever it sits.
        foreach (var index in new[] { 0, 3, 7, 50 })
            Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(index, first, last, isScrolling: false));
    }
}
