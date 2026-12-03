using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests.Launcher;

public class LauncherStageMachineTests
{
    [Fact]
    public void AStartPlaysTheTransitionThenHidesTheWallUntilTheGameEnds()
    {
        var stage = new LauncherStageMachine();

        Assert.True(stage.TryBeginLaunch(animate: true));
        Assert.Equal(LauncherStagePhase.LaunchingTransition, stage.Phase);
        Assert.True(stage.LocksLaunch);

        stage.LaunchStarted();
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: true));
        Assert.True(stage.LocksLaunch);

        Assert.Equal(LauncherStageChange.Hidden, stage.CompleteTransition());
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.False(stage.LocksLaunch);
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: true));

        Assert.Equal(LauncherStageChange.Restored, stage.Observe(gameRunning: false));
        Assert.Equal(LauncherStagePhase.Idle, stage.Phase);
    }

    [Fact]
    public void ASecondClickDuringALaunchChangesNothing()
    {
        var stage = new LauncherStageMachine();
        Assert.True(stage.TryBeginLaunch(animate: true));

        Assert.False(stage.TryBeginLaunch(animate: true));
        Assert.False(stage.TryBeginLaunch(animate: false));
        Assert.Equal(LauncherStagePhase.LaunchingTransition, stage.Phase);
    }

    [Fact]
    public void WithAnimationsOffTheWallGoesDownAtOnce()
    {
        var stage = new LauncherStageMachine();

        Assert.True(stage.TryBeginLaunch(animate: false));
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.Equal(LauncherStageChange.None, stage.CompleteTransition());
    }

    [Fact]
    public void AStartStillOnItsWayIsNotTakenForAGameThatEnded()
    {
        var stage = new LauncherStageMachine();
        stage.TryBeginLaunch(animate: false);

        // The service shows no game yet: the process is not up.
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: false));
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);

        stage.LaunchStarted();
        Assert.Equal(LauncherStageChange.Restored, stage.Observe(gameRunning: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedStartGoesStraightBack(bool animate)
    {
        var stage = new LauncherStageMachine();
        stage.TryBeginLaunch(animate);

        Assert.Equal(LauncherStageChange.Restored, stage.LaunchFailed());
        Assert.Equal(LauncherStagePhase.Idle, stage.Phase);
        Assert.False(stage.LocksLaunch);
        Assert.Equal(LauncherStageChange.None, stage.LaunchFailed());
        Assert.True(stage.TryBeginLaunch(animate));
    }

    [Fact]
    public void AGameThatEndsDuringTheTransitionCutsItShort()
    {
        var stage = new LauncherStageMachine();
        stage.TryBeginLaunch(animate: true);
        stage.LaunchStarted();

        Assert.Equal(LauncherStageChange.Restored, stage.Observe(gameRunning: false));
        // The transition's own end, arriving later, changes nothing.
        Assert.Equal(LauncherStageChange.None, stage.CompleteTransition());
        Assert.Equal(LauncherStagePhase.Idle, stage.Phase);
    }

    [Fact]
    public void AGameFoundRunningFromIdleHidesTheWall()
    {
        var stage = new LauncherStageMachine();

        Assert.Equal(LauncherStageChange.Hidden, stage.Observe(gameRunning: true));
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: true));
        Assert.Equal(LauncherStageChange.Restored, stage.Observe(gameRunning: false));
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: false));
    }
}

public class LaunchTransitionCurveTests
{
    private static LaunchTransitionFrame At(int ms) => LaunchTransitionCurve.Sample(TimeSpan.FromMilliseconds(ms));

    [Fact]
    public void ItStartsAtRestAndLastsAboutOnePointOneFiveSeconds()
    {
        var start = At(0);
        Assert.Equal(1, start.ChromeOpacity);
        Assert.Equal(0, start.Glow);
        Assert.Equal(0, start.TitleOpacity);
        Assert.Equal(1, start.StageOpacity);
        Assert.Equal(0, start.Spread);
        Assert.False(start.Finished);

        Assert.Equal(TimeSpan.FromMilliseconds(1150), LaunchTransitionCurve.Duration);
        Assert.False(At(1149).Finished);
        var end = At(1150);
        Assert.True(end.Finished);
        Assert.Equal(0, end.StageOpacity, 6);
        Assert.Equal(end, At(5000) with { });
    }

    [Fact]
    public void TheWallFliesOutByTheEndOfTheFirstPartNearestLayerFastest()
    {
        Assert.Equal(1, At(600).Spread);
        Assert.Equal(0, At(600).ChromeOpacity);
        var middle = At(400);
        Assert.InRange(middle.Spread, 0.01, 0.99);
        Assert.True(middle.LayerScale(2) > middle.LayerScale(1));
        Assert.True(middle.LayerScale(1) > middle.LayerScale(0));
        Assert.True(middle.LayerScale(0) > 1);
        Assert.Equal(1, LaunchTransitionFrame.Rest.LayerScale(2));
    }

    [Fact]
    public void TheTitleComesUpInTheSecondPartAndStaysUntilTheHandOff()
    {
        Assert.Equal(0, At(349).TitleOpacity);
        var rising = At(450);
        Assert.InRange(rising.TitleOpacity, 0.01, 0.99);
        Assert.True(rising.TitleOffsetY > 0);
        var shown = At(900);
        Assert.Equal(1, shown.TitleOpacity);
        Assert.Equal(0, shown.TitleOffsetY);
        Assert.Equal(1, shown.StageOpacity);
    }

    [Fact]
    public void TheHandOffIsAtPointNineFiveSecondsAndTheStageFadesAfterIt()
    {
        Assert.False(LaunchTransitionCurve.IsPastHandoff(TimeSpan.FromMilliseconds(949)));
        Assert.True(LaunchTransitionCurve.IsPastHandoff(TimeSpan.FromMilliseconds(950)));
        Assert.Equal(1, At(950).StageOpacity);
        var fading = At(1050);
        Assert.InRange(fading.StageOpacity, 0.01, 0.99);
        Assert.True(At(1100).StageOpacity < fading.StageOpacity);
    }

    [Fact]
    public void EveryValueStaysInRangeAndTheFadesNeverReverse()
    {
        var previous = At(0);
        for (var ms = 0; ms <= 1300; ms += 10)
        {
            var frame = At(ms);
            Assert.InRange(frame.ChromeOpacity, 0, 1);
            Assert.InRange(frame.Glow, 0, 1);
            Assert.InRange(frame.TitleOpacity, 0, 1);
            Assert.InRange(frame.StageOpacity, 0, 1);
            Assert.InRange(frame.Spread, 0, 1);
            Assert.True(frame.ChromeOpacity <= previous.ChromeOpacity);
            Assert.True(frame.Spread >= previous.Spread);
            Assert.True(frame.StageOpacity <= previous.StageOpacity);
            previous = frame;
        }
    }
}
