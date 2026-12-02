using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Gallery;

public sealed class ViewportRangeEstimatorTests
{
    [Fact]
    public void EstimatesFirstViewportAtTop()
    {
        // 1000 px wide / 250 px tile = 4 columns; 500 px high / 250 px tile = rows 0..2 -> 0..11
        var (first, last) = ViewportRangeEstimator.EstimateVisibleRange(
            verticalOffset: 0,
            viewportHeight: 500,
            viewportWidth: 1000,
            itemWidth: 250,
            itemHeight: 250,
            itemCount: 100);

        Assert.Equal(0, first);
        Assert.Equal(11, last);
    }

    [Fact]
    public void EstimatesMidScrolledRangeWithRowBoundary()
    {
        // 4 columns; offset 1100 is row 4 (1000..1249), bottom 1700 is row 6 (1500..1749) -> rows 4..6 = 16..27
        var (first, last) = ViewportRangeEstimator.EstimateVisibleRange(
            verticalOffset: 1100,
            viewportHeight: 600,
            viewportWidth: 1000,
            itemWidth: 250,
            itemHeight: 250,
            itemCount: 100);

        Assert.Equal(16, first);
        Assert.Equal(27, last);
    }

    [Fact]
    public void ClampsToPartialLastRowAndItemCount()
    {
        var (first, last) = ViewportRangeEstimator.EstimateVisibleRange(
            verticalOffset: 2000,
            viewportHeight: 600,
            viewportWidth: 1000,
            itemWidth: 250,
            itemHeight: 250,
            itemCount: 14);

        Assert.Equal(13, first);
        Assert.Equal(13, last);
    }

    [Fact]
    public void FallsBackToSingleColumnWhenViewportNarrowerThanItem()
    {
        var (first, last) = ViewportRangeEstimator.EstimateVisibleRange(
            verticalOffset: 250,
            viewportHeight: 300,
            viewportWidth: 180,
            itemWidth: 250,
            itemHeight: 250,
            itemCount: 20);

        Assert.Equal(1, first);
        Assert.Equal(2, last);
    }

    [Theory]
    [InlineData(0, 600, 1000, 250, 250, 0)]
    [InlineData(0, 0, 1000, 250, 250, 10)]
    [InlineData(0, 600, 0, 250, 250, 10)]
    [InlineData(0, 600, 1000, 0, 250, 10)]
    [InlineData(0, 600, 1000, 250, double.NaN, 10)]
    public void ReturnsEmptyRangeForInvalidOrEmptyInputs(
        double offset,
        double viewportHeight,
        double viewportWidth,
        double itemWidth,
        double itemHeight,
        int itemCount)
    {
        var (first, last) = ViewportRangeEstimator.EstimateVisibleRange(
            offset, viewportHeight, viewportWidth, itemWidth, itemHeight, itemCount);

        Assert.Equal((-1, -1), (first, last));
    }
}
