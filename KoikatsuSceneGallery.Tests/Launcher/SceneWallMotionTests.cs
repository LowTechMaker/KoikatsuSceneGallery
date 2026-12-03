using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests.Launcher;

public class SceneWallMotionTests
{
    [Fact]
    public void TheDefaultLookIsTheClassicFlatStillWall()
    {
        var tuning = new SceneWallTuning();

        Assert.Equal(SceneWallPreset.Classic, SceneWallMotion.MatchPreset(tuning));
        Assert.False(SceneWallMotion.Moves(tuning));
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            // Flat and still: every layer full size, in place and opaque at any time.
            Assert.Equal(new SceneWallLayerPose(1, 0, 0, 1), SceneWallMotion.Pose(layer, tuning, seconds: 12.3, 0, 0, entrance: 1));
            Assert.Equal(1, SceneWallMotion.CoverageScale(layer, tuning));
        }
    }

    [Theory]
    [InlineData(SceneWallPreset.Classic)]
    [InlineData(SceneWallPreset.DepthPulse)]
    [InlineData(SceneWallPreset.Immersive)]
    public void EachPresetIsRecognisedAndATunedLookIsNone(SceneWallPreset preset)
    {
        var tuning = SceneWallMotion.Preset(preset);
        Assert.Equal(preset, SceneWallMotion.MatchPreset(tuning));
        Assert.Null(SceneWallMotion.MatchPreset(tuning with { Dim = tuning.Dim + 0.1 }));
    }

    [Fact]
    public void TheLayerIsFixedByThePlaceAndEveryLayerIsUsed()
    {
        var counts = new int[SceneWallMotion.LayerCount];
        for (var row = -10; row <= 10; row++)
        {
            for (var column = -10; column <= 10; column++)
            {
                var layer = SceneWallMotion.Layer(row, column);
                Assert.InRange(layer, 0, SceneWallMotion.LayerCount - 1);
                Assert.Equal(layer, SceneWallMotion.Layer(row, column));
                counts[layer]++;
            }
        }
        // Spread about evenly, so no layer is empty or swamps the others.
        Assert.All(counts, count => Assert.InRange(count, 441 / 3 - 15, 441 / 3 + 15));
    }

    [Fact]
    public void FartherLayersAreSmallerDimmerAndNeedMoreTilesWithDepth()
    {
        var tuning = SceneWallMotion.Preset(SceneWallPreset.Immersive);
        var back = SceneWallMotion.Pose(0, tuning, 0, 0, 0, entrance: 1);
        var middle = SceneWallMotion.Pose(1, tuning, 0, 0, 0, entrance: 1);
        var front = SceneWallMotion.Pose(2, tuning, 0, 0, 0, entrance: 1);

        Assert.True(back.Scale < middle.Scale && middle.Scale < front.Scale);
        Assert.True(back.Opacity < middle.Opacity && middle.Opacity < front.Opacity);
        Assert.True(SceneWallMotion.CoverageScale(0, tuning) > SceneWallMotion.CoverageScale(2, tuning));
    }

    [Fact]
    public void NearerLayersFollowThePointerMore()
    {
        var tuning = SceneWallMotion.Preset(SceneWallPreset.Immersive);
        var back = SceneWallMotion.Pose(0, tuning, 0, 1, 0, entrance: 1).OffsetX - SceneWallMotion.Pose(0, tuning, 0, 0, 0, entrance: 1).OffsetX;
        var front = SceneWallMotion.Pose(2, tuning, 0, 1, 0, entrance: 1).OffsetX - SceneWallMotion.Pose(2, tuning, 0, 0, 0, entrance: 1).OffsetX;

        Assert.True(back > 0);
        Assert.True(front > back);
    }

    [Fact]
    public void TheEntranceRunsInAboutAHalfSecondAndConvergesFromLarger()
    {
        Assert.Equal(0, SceneWallMotion.EntranceProgress(TimeSpan.Zero));
        Assert.Equal(1, SceneWallMotion.EntranceProgress(SceneWallMotion.EntranceDuration));
        Assert.Equal(1, SceneWallMotion.EntranceProgress(TimeSpan.FromSeconds(5)));
        Assert.InRange(SceneWallMotion.EntranceDuration.TotalMilliseconds, 500, 700);

        var tuning = SceneWallMotion.Preset(SceneWallPreset.DepthPulse);
        var start = SceneWallMotion.Pose(2, tuning, 0, 0, 0, entrance: 0);
        var halfway = SceneWallMotion.Pose(2, tuning, 0, 0, 0, entrance: 0.5);
        var settled = SceneWallMotion.Pose(2, tuning, 0, 0, 0, entrance: 1);
        Assert.Equal(0, start.Opacity);
        Assert.True(start.Scale > halfway.Scale && halfway.Scale > settled.Scale);
        Assert.True(halfway.Opacity > 0 && halfway.Opacity < settled.Opacity);
    }

    [Theory]
    [InlineData(SceneWallPreset.Classic)]
    [InlineData(SceneWallPreset.DepthPulse)]
    [InlineData(SceneWallPreset.Immersive)]
    public void TheLaunchFlyThroughScalesEachLayerOnTopOfItsLook(SceneWallPreset preset)
    {
        // The page draws a layer at its pose times the launch frame's scale and opacity.
        var tuning = SceneWallMotion.Preset(preset);
        var flown = LaunchTransitionCurve.Sample(LaunchTransitionCurve.FlyThroughEnd);
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var pose = SceneWallMotion.Pose(layer, tuning, 0, 0, 0, entrance: 1);
            Assert.Equal(pose.Scale * LaunchTransitionFrame.LayerEndScales[layer], pose.Scale * flown.LayerScale(layer), 6);
        }
        // Nearest grows most and is gone; the back layer barely moves.
        var front = SceneWallMotion.Pose(2, tuning, 0, 0, 0, 1).Scale * flown.LayerScale(2);
        var back = SceneWallMotion.Pose(0, tuning, 0, 0, 0, 1).Scale * flown.LayerScale(0);
        Assert.True(front > back * 1.5);
        Assert.Equal(0, SceneWallMotion.Pose(2, tuning, 0, 0, 0, 1).Opacity * flown.LayerOpacity(2), 6);
    }

    [Fact]
    public void TheFloatIsPeriodicAndOutOfRangeValuesAreClamped()
    {
        var tuning = SceneWallMotion.Preset(SceneWallPreset.DepthPulse);
        var now = SceneWallMotion.Pose(1, tuning, 3, 0, 0, 1);
        var later = SceneWallMotion.Pose(1, tuning, 3 + SceneWallMotion.FloatPeriodSeconds * 10, 0, 0, 1);
        Assert.Equal(now.OffsetX, later.OffsetX, 6);
        Assert.NotEqual(0, now.OffsetX);

        var wild = new SceneWallTuning { Depth = 7, Motion = -3, Dim = 2 }.Clamped();
        Assert.Equal(new SceneWallTuning { Depth = 1, Motion = 0, Dim = 1 }, wild);
    }
}
