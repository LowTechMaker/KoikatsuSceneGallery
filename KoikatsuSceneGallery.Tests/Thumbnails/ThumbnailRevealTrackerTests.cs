using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Thumbnails;

public class ThumbnailRevealTrackerTests
{
    [Fact]
    public void ADecodedPictureShowsAtOnceWithNoSkeletonAndNoFade()
    {
        // The album's "cache first": what is ready is on screen the moment it is bound.
        var tile = new ThumbnailRevealTracker();

        Assert.Equal(ThumbnailRevealStep.ShowNow, tile.Bind(hasPicture: true, decoded: true));
        Assert.False(tile.IsPending);
        // Nothing is waited on, so a stray "opened" changes nothing.
        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(tile.Generation, animationsEnabled: true));
    }

    [Fact]
    public void APictureStillDecodingShowsTheSkeletonThenFadesIn()
    {
        var tile = new ThumbnailRevealTracker();

        Assert.Equal(ThumbnailRevealStep.ShowPlaceholder, tile.Bind(hasPicture: true, decoded: false));
        Assert.True(tile.IsPending);
        var generation = tile.Generation;

        Assert.Equal(ThumbnailRevealStep.FadeIn, tile.Opened(generation, animationsEnabled: true));
        Assert.False(tile.IsPending);
        // Opened once only.
        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(generation, animationsEnabled: true));
    }

    [Fact]
    public void WithAnimationsOffALatePictureSwitchesWithoutAFade()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);

        Assert.Equal(ThumbnailRevealStep.ShowNow, tile.Opened(tile.Generation, animationsEnabled: false));
    }

    [Fact]
    public void NoPictureYetShowsTheSkeletonAndWaitsOnNothing()
    {
        var tile = new ThumbnailRevealTracker();

        Assert.Equal(ThumbnailRevealStep.ShowPlaceholder, tile.Bind(hasPicture: false, decoded: false));
        Assert.False(tile.IsPending);
    }

    [Fact]
    public void ADecodeThatFinishesAfterTheTileWasRebindIsIgnored()
    {
        // A recycled container: card A's bitmap opens after the tile shows card B.
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        var cardA = tile.Generation;

        tile.Bind(hasPicture: true, decoded: false);
        var cardB = tile.Generation;
        Assert.NotEqual(cardA, cardB);

        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(cardA, animationsEnabled: true));
        Assert.True(tile.IsPending);
        Assert.Equal(ThumbnailRevealStep.FadeIn, tile.Opened(cardB, animationsEnabled: true));
    }

    [Fact]
    public void AReleasedTileIgnoresEveryLateCallback()
    {
        // Unloaded or recycled: no ghost callback may reveal anything.
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        var before = tile.Generation;

        tile.Release();

        Assert.False(tile.IsPending);
        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(before, animationsEnabled: true));
        Assert.Equal(ThumbnailRevealStep.None, tile.Failed(before));
    }

    [Fact]
    public void AFailedDecodeKeepsTheSkeleton()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        var generation = tile.Generation;

        Assert.Equal(ThumbnailRevealStep.ShowPlaceholder, tile.Failed(generation));
        Assert.False(tile.IsPending);
        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(generation, animationsEnabled: true));
    }

    [Fact]
    public void TheSkeletonStaysUnderTheFadeAndGoesOnlyWhenItIsDone()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        Assert.True(tile.PlaceholderVisible);
        var generation = tile.Generation;

        Assert.Equal(ThumbnailRevealStep.FadeIn, tile.Opened(generation, animationsEnabled: true));
        Assert.True(tile.IsFading);
        Assert.True(tile.PlaceholderVisible);

        Assert.True(tile.FadeCompleted(generation));
        Assert.False(tile.PlaceholderVisible);
        Assert.False(tile.FadeCompleted(generation));
    }

    [Fact]
    public void AFadeThatEndsAfterARecycleDoesNotTouchTheNewPicturesSkeleton()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        var old = tile.Generation;
        tile.Opened(old, animationsEnabled: true);

        tile.Release();
        tile.Bind(hasPicture: true, decoded: false);

        Assert.False(tile.FadeCompleted(old));
        Assert.True(tile.PlaceholderVisible);
    }

    [Fact]
    public void ALoadedWhileStillBoundChangesNothingEvenMidFade()
    {
        // Phase 0 binds, the bitmap opens and starts its fade, then Loaded arrives: it
        // must neither cut the fade short (bind again) nor reset the state.
        var tile = new ThumbnailRevealTracker();
        Assert.True(tile.NeedsBindOnLoad);
        tile.Bind(hasPicture: true, decoded: false);
        var generation = tile.Generation;
        tile.Opened(generation, animationsEnabled: true);

        Assert.False(tile.NeedsBindOnLoad);
        Assert.Equal(generation, tile.Generation);
        Assert.True(tile.IsFading);
    }

    [Fact]
    public void AFailedBitmapIsNotWaitedOnAgainWhenBoundAgain()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: false);
        tile.Failed(tile.Generation);
        Assert.True(tile.HasFailed);

        // The same bitmap bound again (still not decoded): known to have failed.
        Assert.Equal(ThumbnailRevealStep.ShowPlaceholder, tile.Bind(hasPicture: true, decoded: false, knownFailed: true));
        Assert.False(tile.IsPending);
        Assert.True(tile.HasFailed);
        Assert.True(tile.PlaceholderVisible);
        Assert.Equal(ThumbnailRevealStep.None, tile.Opened(tile.Generation, animationsEnabled: true));
    }

    [Fact]
    public void AReleasedTileBindsAgainOnItsNextLoad()
    {
        var tile = new ThumbnailRevealTracker();
        tile.Bind(hasPicture: true, decoded: true);
        Assert.False(tile.NeedsBindOnLoad);

        tile.Release();
        Assert.True(tile.NeedsBindOnLoad);
        Assert.False(tile.IsRevealed);
        Assert.True(tile.PlaceholderVisible);

        Assert.Equal(ThumbnailRevealStep.ShowNow, tile.Bind(hasPicture: true, decoded: true));
        Assert.False(tile.NeedsBindOnLoad);
        Assert.False(tile.PlaceholderVisible);
    }

    [Fact]
    public void TheFadeLastsAboutOneHundredFortyMilliseconds()
        => Assert.InRange(ThumbnailRevealTracker.FadeDuration.TotalMilliseconds, 120, 150);
}

public class ViewportThumbnailPolicyTests
{
    [Fact]
    public void TilesOnScreenAskAsVisibleAndTheGridsCacheRowsAsPrefetch()
    {
        // Rows realized above and below the screen must never get ahead of one on it.
        Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(20, 20, 39, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(39, 20, 39, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(19, 20, 39, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(40, 20, 39, isScrolling: false));
        Assert.Equal(ViewportThumbnailLane.Prefetch, ViewportThumbnailPolicy.Lane(0, 20, 39, isScrolling: false));
    }

    [Fact]
    public void WhileScrollingEveryTileOnlyProbesTheCache()
    {
        foreach (var index in new[] { 0, 25, 99 })
            Assert.Equal(ViewportThumbnailLane.CachedOnly, ViewportThumbnailPolicy.Lane(index, 20, 39, isScrolling: true));
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(10, 5)]
    public void BeforeTheViewportIsKnownATileAsksAsVisible(int first, int last)
        => Assert.Equal(ViewportThumbnailLane.Visible, ViewportThumbnailPolicy.Lane(3, first, last, isScrolling: false));
}
