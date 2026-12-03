namespace KoikatsuSceneGallery.Services;

/// <summary>Where the launcher page is between a click on start and the game's end.</summary>
public enum LauncherStagePhase
{
    /// <summary>The launcher as usual: the scene wall up and moving.</summary>
    Idle,
    /// <summary>The PS2-style launch transition is playing (about 1.15 s).</summary>
    LaunchingTransition,
    /// <summary>The game runs: the wall is down and nothing is drawn every frame.</summary>
    GameRunningHidden,
}

/// <summary>What a step of <see cref="LauncherStageMachine"/> asks the page to do.</summary>
public enum LauncherStageChange
{
    None,
    /// <summary>Take the wall down and show that the game runs.</summary>
    Hidden,
    /// <summary>Bring the launcher and its wall back (the game ended, or never started).</summary>
    Restored,
}

/// <summary>
/// The launcher page's life around a game it starts (user request 2026-12-03):
/// <c>Idle → LaunchingTransition → GameRunningHidden → Idle</c>. A start still on its
/// way (the process not up yet) is told apart from a game that ended, so a check
/// made in between does not bring the wall back too early. Pure .NET for tests; the
/// page calls it on the UI thread only.
/// </summary>
public sealed class LauncherStageMachine
{
    public LauncherStagePhase Phase { get; private set; } = LauncherStagePhase.Idle;

    /// <summary>A start was asked for and the game's process is not up yet.</summary>
    public bool LaunchPending { get; private set; }

    /// <summary>Start and Studio are locked: a launch is under way or its transition plays.</summary>
    public bool LocksLaunch => LaunchPending || Phase == LauncherStagePhase.LaunchingTransition;

    /// <summary>
    /// A click on start. With <paramref name="animate"/> the transition plays first,
    /// else the wall goes down at once. False while a launch is already under way
    /// (a second click), and nothing changes.
    /// </summary>
    public bool TryBeginLaunch(bool animate)
    {
        if (Phase != LauncherStagePhase.Idle || LaunchPending) return false;
        LaunchPending = true;
        Phase = animate ? LauncherStagePhase.LaunchingTransition : LauncherStagePhase.GameRunningHidden;
        return true;
    }

    /// <summary>The start returned: the process is up (or already gone, which the next <see cref="Observe"/> finds).</summary>
    public void LaunchStarted() => LaunchPending = false;

    /// <summary>The start threw or the process never came up: straight back to the launcher.</summary>
    public LauncherStageChange LaunchFailed()
    {
        LaunchPending = false;
        if (Phase == LauncherStagePhase.Idle) return LauncherStageChange.None;
        Phase = LauncherStagePhase.Idle;
        return LauncherStageChange.Restored;
    }

    /// <summary>The transition ran to its end: the wall goes down, unless the game has ended meanwhile.</summary>
    public LauncherStageChange CompleteTransition()
    {
        if (Phase != LauncherStagePhase.LaunchingTransition) return LauncherStageChange.None;
        Phase = LauncherStagePhase.GameRunningHidden;
        return LauncherStageChange.Hidden;
    }

    /// <summary>
    /// What the service says now: <paramref name="gameRunning"/> when a game this app
    /// started is up. A game found running from idle (started from elsewhere, or
    /// while the page was away) hides the wall; no game, with no start on its way,
    /// brings the launcher back from any other phase, the transition included.
    /// </summary>
    public LauncherStageChange Observe(bool gameRunning)
    {
        if (gameRunning)
        {
            LaunchPending = false;
            if (Phase != LauncherStagePhase.Idle) return LauncherStageChange.None;
            Phase = LauncherStagePhase.GameRunningHidden;
            return LauncherStageChange.Hidden;
        }
        if (LaunchPending || Phase == LauncherStagePhase.Idle) return LauncherStageChange.None;
        Phase = LauncherStagePhase.Idle;
        return LauncherStageChange.Restored;
    }
}

/// <summary>One frame of the launch transition; every value runs from 0 to 1 except the scales and the offset.</summary>
/// <param name="ChromeOpacity">The panel, buttons and character.</param>
/// <param name="Glow">The light growing in the middle.</param>
/// <param name="TitleOpacity">The install's name and its subtitle.</param>
/// <param name="TitleOffsetY">The title rises into place by this many pixels.</param>
/// <param name="StageOpacity">Everything behind: the wall, the picture, the glow and the title fade out together at the end.</param>
/// <param name="Spread">How far the wall has flown outward (0 at rest, 1 at the end of the fly-through).</param>
public readonly record struct LaunchTransitionFrame(
    double ChromeOpacity,
    double Glow,
    double TitleOpacity,
    double TitleOffsetY,
    double StageOpacity,
    double Spread,
    bool Finished)
{
    /// <summary>No transition: everything where it rests.</summary>
    public static LaunchTransitionFrame Rest { get; } = new(1, 0, 0, 0, 1, 0, false);

    /// <summary>
    /// How much bigger <paramref name="layer"/> is drawn: the layers fly out past the
    /// viewer, the nearest fastest (0 back, 2 front).
    /// </summary>
    public double LayerScale(int layer)
    {
        var nearness = (Math.Clamp(layer, 0, SceneWallMotion.LayerCount - 1) + 1) / (double)SceneWallMotion.LayerCount;
        return 1 + Spread * (0.5 + 2.1 * nearness);
    }
}

/// <summary>
/// The PS2-style launch transition (user request 2026-12-03), about 1.15 s in three
/// overlapping parts: the fly-through of the wall (0–0.6 s), the install's name coming
/// up in the middle (0.35–0.95 s), and the fade out with the hand-over to the game
/// (0.95–1.15 s, when the window is minimised if the user asked for that).
/// </summary>
public static class LaunchTransitionCurve
{
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(1150);
    public static readonly TimeSpan FlyThroughEnd = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan TitleStart = TimeSpan.FromMilliseconds(350);
    /// <summary>The hand-over: the fade out starts, and the window steps aside.</summary>
    public static readonly TimeSpan Handoff = TimeSpan.FromMilliseconds(950);

    /// <summary>How long the panel and the character take to fade out at the start.</summary>
    private static readonly TimeSpan ChromeFade = TimeSpan.FromMilliseconds(300);
    /// <summary>How long the title takes to come up.</summary>
    private static readonly TimeSpan TitleRise = TimeSpan.FromMilliseconds(300);
    private const double TitleDrop = 18;

    public static LaunchTransitionFrame Sample(TimeSpan elapsed)
    {
        var ms = Math.Max(0, elapsed.TotalMilliseconds);
        var chrome = 1 - EaseOut(Part(ms, 0, ChromeFade.TotalMilliseconds));
        // Accelerating outward: slow at first, then rushing past.
        var spread = EaseIn(Part(ms, 0, FlyThroughEnd.TotalMilliseconds));
        var glow = EaseOut(Part(ms, 0, FlyThroughEnd.TotalMilliseconds));
        var rise = EaseOut(Part(ms, TitleStart.TotalMilliseconds, TitleStart.TotalMilliseconds + TitleRise.TotalMilliseconds));
        var stage = 1 - EaseInOut(Part(ms, Handoff.TotalMilliseconds, Duration.TotalMilliseconds));
        return new LaunchTransitionFrame(
            ChromeOpacity: chrome,
            Glow: glow,
            TitleOpacity: rise,
            TitleOffsetY: (1 - rise) * TitleDrop,
            StageOpacity: stage,
            Spread: spread,
            Finished: ms >= Duration.TotalMilliseconds);
    }

    /// <summary>Whether the hand-over point has been reached.</summary>
    public static bool IsPastHandoff(TimeSpan elapsed) => elapsed >= Handoff;

    private static double Part(double ms, double from, double to) => Math.Clamp((ms - from) / (to - from), 0, 1);
    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
    private static double EaseIn(double t) => t * t * t;
    private static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
