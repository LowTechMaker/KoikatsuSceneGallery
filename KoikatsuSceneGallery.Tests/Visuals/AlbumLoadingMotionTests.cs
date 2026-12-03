using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Visuals;

public class AlbumLoadingMotionTests
{
    private static AlbumTilePose At(int row, int column, double ms, int size = 3)
        => AlbumLoadingMotion.Sample(row, column, size, size, TimeSpan.FromMilliseconds(ms));

    [Fact]
    public void OneBreathTakesAboutPointEightFiveSeconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(850), AlbumLoadingMotion.Period);
        for (var ms = 0; ms < 850; ms += 37)
        {
            var now = At(1, 2, ms);
            var later = At(1, 2, ms + 850 * 4);
            Assert.Equal(now.Scale, later.Scale, 9);
            Assert.Equal(now.Opacity, later.Opacity, 9);
        }
    }

    [Fact]
    public void EveryTileBreathesBetweenTheRequestedScalesAndOpacities()
    {
        double minScale = 1, maxScale = 0, minOpacity = 1, maxOpacity = 0;
        for (var ms = 0; ms <= 850; ms += 5)
        {
            for (var row = 0; row < 3; row++)
            {
                for (var column = 0; column < 3; column++)
                {
                    var pose = At(row, column, ms);
                    Assert.InRange(pose.Scale, 0.65, 1.0);
                    Assert.InRange(pose.Opacity, 0.35, 1.0);
                    minScale = Math.Min(minScale, pose.Scale);
                    maxScale = Math.Max(maxScale, pose.Scale);
                    minOpacity = Math.Min(minOpacity, pose.Opacity);
                    maxOpacity = Math.Max(maxOpacity, pose.Opacity);
                }
            }
        }
        // The whole range is used: 0.65x to 1.0x, 0.35 to 1.0.
        Assert.Equal(0.65, minScale, 2);
        Assert.Equal(1.0, maxScale, 2);
        Assert.Equal(0.35, minOpacity, 2);
        Assert.Equal(1.0, maxOpacity, 2);
    }

    [Fact]
    public void TilesOnOneDiagonalMoveTogether()
    {
        foreach (var ms in new[] { 0, 120, 400, 777 })
        {
            Assert.Equal(At(0, 2, ms), At(1, 1, ms));
            Assert.Equal(At(1, 1, ms), At(2, 0, ms));
            Assert.Equal(At(0, 1, ms), At(1, 0, ms));
        }
    }

    [Fact]
    public void TheWaveRunsFromTheTopLeftCornerToTheBottomRight()
    {
        Assert.Equal(0, AlbumLoadingMotion.Phase(0, 0, 3, 3));
        Assert.Equal(AlbumLoadingMotion.WaveSpread, AlbumLoadingMotion.Phase(2, 2, 3, 3), 9);
        Assert.True(AlbumLoadingMotion.Phase(0, 1, 3, 3) < AlbumLoadingMotion.Phase(1, 1, 3, 3));
        // Less than a whole cycle apart: the corners never breathe in step.
        Assert.InRange(AlbumLoadingMotion.WaveSpread, 0.1, 0.9);

        // A later diagonal reaches the same pose later, by its share of the period.
        var lag = AlbumLoadingMotion.Phase(2, 2, 3, 3) * AlbumLoadingMotion.Period.TotalMilliseconds;
        Assert.Equal(At(0, 0, 100).Scale, At(2, 2, 100 + lag).Scale, 9);
    }

    [Fact]
    public void TheCornerTileStartsSmallestAndDimmest()
    {
        var start = At(0, 0, 0);
        Assert.Equal(AlbumLoadingMotion.MinScale, start.Scale, 9);
        Assert.Equal(AlbumLoadingMotion.MinOpacity, start.Opacity, 9);
        var peak = At(0, 0, 425);
        Assert.Equal(AlbumLoadingMotion.MaxScale, peak.Scale, 9);
        Assert.Equal(AlbumLoadingMotion.MaxOpacity, peak.Opacity, 9);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void WithAnimationsOffTheTilesAreStillFullSizeAndKeepTheWaveAsAGradient(int size)
    {
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var still = AlbumLoadingMotion.Still(row, column, size, size);
                Assert.Equal(1, still.Scale);
                Assert.InRange(still.Opacity, 0.35, 1.0);
            }
        }
        Assert.True(AlbumLoadingMotion.Still(0, 0, size, size).Opacity > AlbumLoadingMotion.Still(size - 1, size - 1, size, size).Opacity);
    }

    [Fact]
    public void OddSizesAndOutOfRangeTilesStayDefined()
    {
        Assert.Equal(0, AlbumLoadingMotion.Phase(0, 0, 1, 1));
        var single = AlbumLoadingMotion.Sample(0, 0, 1, 1, TimeSpan.FromMilliseconds(300));
        Assert.InRange(single.Scale, 0.65, 1.0);
        Assert.Equal(AlbumLoadingMotion.Phase(2, 2, 3, 3), AlbumLoadingMotion.Phase(9, 9, 3, 3));
        Assert.Equal(0, AlbumLoadingMotion.Phase(-4, -1, 3, 3));
    }
}
