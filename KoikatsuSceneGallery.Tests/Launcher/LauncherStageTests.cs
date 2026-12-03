using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests.Launcher;

public class LauncherStageMachineTests
{
    [Fact]
    public void TheGameStartsOnlyAfterTheTransitionThenTheWallStaysDownUntilItEnds()
    {
        var stage = new LauncherStageMachine();

        Assert.True(stage.TryBeginLaunch(animate: true));
        Assert.Equal(LauncherStagePhase.LaunchingTransition, stage.Phase);
        Assert.True(stage.LocksLaunch);
        // No process during the transition (user report: it took the focus and froze it).
        Assert.False(stage.TryTakeStart());
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: false));

        Assert.Equal(LauncherStageChange.Hidden, stage.CompleteTransition());
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.True(stage.LocksLaunch);
        Assert.True(stage.TryTakeStart());
        Assert.False(stage.TryTakeStart());

        stage.LaunchStarted();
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

        stage.CompleteTransition();
        // Still on its way: the dark field is up, the process not yet.
        Assert.False(stage.TryBeginLaunch(animate: true));
    }

    [Fact]
    public void WithAnimationsOffTheWallGoesDownAndTheGameStartsAtOnce()
    {
        var stage = new LauncherStageMachine();

        Assert.True(stage.TryBeginLaunch(animate: false));
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.True(stage.TryTakeStart());
        Assert.Equal(LauncherStageChange.None, stage.CompleteTransition());
    }

    [Fact]
    public void AStartStillOnItsWayIsNotTakenForAGameThatEnded()
    {
        var stage = new LauncherStageMachine();
        stage.TryBeginLaunch(animate: false);
        stage.TryTakeStart();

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
        stage.CompleteTransition();
        Assert.True(stage.TryTakeStart());

        Assert.Equal(LauncherStageChange.Restored, stage.LaunchFailed());
        Assert.Equal(LauncherStagePhase.Idle, stage.Phase);
        Assert.False(stage.LocksLaunch);
        Assert.Equal(LauncherStageChange.None, stage.LaunchFailed());

        // A new launch can start again, once.
        Assert.True(stage.TryBeginLaunch(animate));
        stage.CompleteTransition();
        Assert.True(stage.TryTakeStart());
    }

    [Fact]
    public void AGameFoundRunningFromIdleHidesTheWall()
    {
        var stage = new LauncherStageMachine();

        Assert.Equal(LauncherStageChange.Hidden, stage.Observe(gameRunning: true));
        Assert.Equal(LauncherStagePhase.GameRunningHidden, stage.Phase);
        Assert.False(stage.TryTakeStart());
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: true));
        Assert.Equal(LauncherStageChange.Restored, stage.Observe(gameRunning: false));
        Assert.Equal(LauncherStageChange.None, stage.Observe(gameRunning: false));
    }
}

public class LaunchTransitionCurveTests
{
    private static LaunchTransitionFrame At(int ms) => LaunchTransitionCurve.Sample(TimeSpan.FromMilliseconds(ms));

    [Fact]
    public void ItStartsAtRestAndLastsAboutOnePointFiveFiveSeconds()
    {
        var start = At(0);
        Assert.Equal(1, start.ChromeOpacity);
        Assert.Equal(0, start.Glow);
        Assert.Equal(0, start.Darkness);
        Assert.Equal(0, start.Spread);
        Assert.False(start.Finished);

        Assert.Equal(TimeSpan.FromMilliseconds(1550), LaunchTransitionCurve.Duration);
        Assert.False(At(1549).Finished);
        Assert.True(At(1550).Finished);
        Assert.Equal(At(1550), At(5000));
    }

    [Fact]
    public void ItEndsOnACleanDarkField()
    {
        var end = At(1550);
        Assert.Equal(0, end.ChromeOpacity);
        Assert.Equal(1, end.Darkness, 6);
        Assert.Equal(0, end.Glow, 6);
    }

    [Fact]
    public void TheFrameHasNoTextAndNothingForTheLogo()
    {
        // User decision 2026-12-03: no centre title or subtitle, and the game's logo is
        // never faded, so the frame carries neither (only what fades, the light, the
        // dark field and the spread).
        var members = typeof(LaunchTransitionFrame).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.DoesNotContain(members, name => name.Contains("Title", StringComparison.Ordinal));
        Assert.DoesNotContain(members, name => name.Contains("Logo", StringComparison.Ordinal));
    }

    [Fact]
    public void TheFlyThroughHidesTheFrontAndSpreadsTheLayersToTheirOwnScales()
    {
        var flown = At(650);
        Assert.Equal(0, flown.ChromeOpacity);
        Assert.Equal(1, flown.Spread);
        Assert.Equal(2.4, flown.LayerScale(0), 6);
        Assert.Equal(3.4, flown.LayerScale(1), 6);
        Assert.Equal(5.0, flown.LayerScale(2), 6);
        // User report: cards were left behind. Every layer is gone by the end of the
        // fly-through, so nothing waits under the dark field.
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
            Assert.Equal(0, flown.LayerOpacity(layer), 6);
        Assert.True(flown.Glow > 0.99);

        // Everything in front is gone well inside the fly-through.
        Assert.Equal(0, At(400).ChromeOpacity);

        var middle = At(400);
        Assert.InRange(middle.Spread, 0.01, 0.99);
        Assert.True(middle.LayerScale(2) > middle.LayerScale(1));
        Assert.True(middle.LayerScale(1) > middle.LayerScale(0));
        Assert.True(middle.LayerScale(0) > 1);
        // The nearest goes first: it fades faster than the ones behind it.
        Assert.True(middle.LayerOpacity(2) < middle.LayerOpacity(1));
        Assert.True(middle.LayerOpacity(1) < middle.LayerOpacity(0));
        Assert.True(middle.LayerOpacity(0) > 0);
        Assert.Equal(1, LaunchTransitionFrame.Rest.LayerScale(2));
        Assert.Equal(1, LaunchTransitionFrame.Rest.LayerOpacity(2));
    }

    [Fact]
    public void TheLightHoldsOverTheDarkenedFieldUntilTheClose()
    {
        foreach (var ms in new[] { 700, 1000, 1250 })
        {
            var held = At(ms);
            Assert.True(held.Glow > 0.99);
            Assert.Equal(0, held.ChromeOpacity);
        }
        // Darkened, not yet dark: the light reads over what is behind it.
        Assert.InRange(At(1000).Darkness, 0.3, 0.8);
    }

    [Fact]
    public void TheCloseFadesTheLightIntoTheDarkAfterOnePointTwoFive()
    {
        var closing = At(1400);
        Assert.InRange(closing.Glow, 0.01, 0.99);
        Assert.True(closing.Darkness > At(1250).Darkness);
        Assert.True(At(1500).Glow < closing.Glow);
        Assert.True(At(1500).Darkness > closing.Darkness);
    }

    [Fact]
    public void EveryValueStaysInRangeAndTheFadesNeverReverse()
    {
        var previous = At(0);
        for (var ms = 0; ms <= 1700; ms += 10)
        {
            var frame = At(ms);
            Assert.InRange(frame.ChromeOpacity, 0, 1);
            Assert.InRange(frame.Glow, 0, 1);
            Assert.InRange(frame.Darkness, 0, 1);
            Assert.InRange(frame.Spread, 0, 1);
            Assert.True(frame.ChromeOpacity <= previous.ChromeOpacity);
            Assert.True(frame.Spread >= previous.Spread);
            Assert.True(frame.Darkness >= previous.Darkness - 1e-12);
            previous = frame;
        }
    }
}
