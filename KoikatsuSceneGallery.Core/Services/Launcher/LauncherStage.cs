namespace KoikatsuSceneGallery.Services;

/// <summary>Where the launcher page is between a click on start and the game's end.</summary>
public enum LauncherStagePhase
{
    /// <summary>The launcher as usual: the scene wall up and moving.</summary>
    Idle,
    /// <summary>The PS2-style launch transition is playing (about 1.55 s); the game is started after it.</summary>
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
/// <c>Idle → LaunchingTransition → GameRunningHidden → Idle</c>. The game's process is
/// started only once the transition has played to its last frame (user report: a game
/// started at the click took the focus and froze the transition's second half), so
/// <see cref="TryTakeStart"/> answers yes once, in <see cref="LauncherStagePhase.GameRunningHidden"/>.
/// A start still on its way (asked for, the process not up yet) is told apart from a
/// game that ended, so a check made in between does not bring the wall back too early.
/// Pure .NET for tests; the page calls it on the UI thread only.
/// </summary>
public sealed class LauncherStageMachine
{
    public LauncherStagePhase Phase { get; private set; } = LauncherStagePhase.Idle;

    /// <summary>A start was asked for and the game's process is not up yet.</summary>
    public bool LaunchPending { get; private set; }

    private bool _startTaken;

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
        _startTaken = false;
        Phase = animate ? LauncherStagePhase.LaunchingTransition : LauncherStagePhase.GameRunningHidden;
        return true;
    }

    /// <summary>
    /// Whether to start the game's process now: true once per launch, when the
    /// transition is over (or there is none) and the launcher is a dark field.
    /// </summary>
    public bool TryTakeStart()
    {
        if (!LaunchPending || _startTaken || Phase != LauncherStagePhase.GameRunningHidden) return false;
        _startTaken = true;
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

/// <summary>One frame of the launch transition; the opacities run from 0 to 1.</summary>
/// <param name="ChromeOpacity">Everything in front: the logo, the recommended panel, the character and the buttons.</param>
/// <param name="Glow">The light in the middle.</param>
/// <param name="TitleOpacity">The install's name and its subtitle.</param>
/// <param name="TitleOffsetY">The title rises into place by this many pixels.</param>
/// <param name="Darkness">The dark field over the wall and the picture; 1 at the end, the clean dark the game is handed over on.</param>
/// <param name="Spread">How far the wall has flown outward (0 at rest, 1 at the end of the fly-through).</param>
public readonly record struct LaunchTransitionFrame(
    double ChromeOpacity,
    double Glow,
    double TitleOpacity,
    double TitleOffsetY,
    double Darkness,
    double Spread,
    bool Finished)
{
    /// <summary>No transition: everything where it rests.</summary>
    public static LaunchTransitionFrame Rest { get; } = new(1, 0, 0, 0, 0, 0, false);

    /// <summary>
    /// How big each layer is at the end of the fly-through, back to front. Large enough
    /// that every card leaves the window (user report: at 1.15x / 1.4x / 2.0x the cards
    /// near the middle stayed on screen, since the layers grow about the middle).
    /// </summary>
    public static IReadOnlyList<double> LayerEndScales { get; } = [2.4, 3.4, 5.0];

    /// <summary>
    /// Of the fly-through's spread, how much has passed when each layer is gone, back to
    /// front: the nearest goes first, and all three are gone by its end (user report:
    /// cards were left behind), so no card is waiting under the dark field.
    /// </summary>
    private static readonly double[] LayerGoneAt = [1.0, 0.8, 0.6];

    private static int ClampLayer(int layer) => Math.Clamp(layer, 0, LayerEndScales.Count - 1);

    /// <summary>How much bigger <paramref name="layer"/> is drawn: the layers fly out past the viewer, the nearest fastest (0 back, 2 front).</summary>
    public double LayerScale(int layer)
        => 1 + Spread * (LayerEndScales[ClampLayer(layer)] - 1);

    /// <summary>Each layer fades as it rushes past, the nearest first; none is left when the fly-through ends.</summary>
    public double LayerOpacity(int layer)
    {
        var t = Math.Clamp(Spread / LayerGoneAt[ClampLayer(layer)], 0, 1);
        // Holds at first, then goes quickly, as a card passes the viewer.
        return 1 - t * t;
    }
}

/// <summary>
/// The PS2-style launch transition (user request 2026-12-03, lengthened after a
/// recording showed it cut short), about 1.55 s in three overlapping parts. The game
/// is started only after its last frame. Parts:
/// <list type="bullet">
/// <item>0–0.65 s, the fly-through: everything in front fades out, the wall's three
/// layers fly outward at their own speeds and fade, the nearest first, until no card
/// is left (2.4x / 3.4x / 5x, back to front), and the light
/// comes up in the middle.</item>
/// <item>0.45–1.25 s, the title: the install's name and subtitle come up and stay.</item>
/// <item>1.25–1.55 s, the close: title and light settle into a clean dark field.</item>
/// </list>
/// </summary>
public static class LaunchTransitionCurve
{
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(1550);
    public static readonly TimeSpan FlyThroughEnd = TimeSpan.FromMilliseconds(650);
    public static readonly TimeSpan TitleStart = TimeSpan.FromMilliseconds(450);
    /// <summary>The close: the title and the light fade into the dark field from here.</summary>
    public static readonly TimeSpan CloseStart = TimeSpan.FromMilliseconds(1250);

    /// <summary>How long everything in front takes to fade out; well inside the fly-through.</summary>
    private static readonly TimeSpan ChromeFade = TimeSpan.FromMilliseconds(400);
    /// <summary>How long the title takes to come up.</summary>
    private static readonly TimeSpan TitleRise = TimeSpan.FromMilliseconds(350);
    private const double TitleDrop = 18;
    /// <summary>How dark the field is by the end of the fly-through, so the title reads over the wall.</summary>
    private const double FlyThroughDarkness = 0.55;

    public static LaunchTransitionFrame Sample(TimeSpan elapsed)
    {
        var ms = Math.Max(0, elapsed.TotalMilliseconds);
        var flyEnd = FlyThroughEnd.TotalMilliseconds;
        var close = EaseInOut(Part(ms, CloseStart.TotalMilliseconds, Duration.TotalMilliseconds));

        var chrome = 1 - EaseOut(Part(ms, 0, ChromeFade.TotalMilliseconds));
        // Accelerating outward: slow at first, then rushing past.
        var spread = EaseIn(Part(ms, 0, flyEnd));
        var glow = EaseOut(Part(ms, 0, flyEnd)) * (1 - close);
        var rise = EaseOut(Part(ms, TitleStart.TotalMilliseconds, TitleStart.TotalMilliseconds + TitleRise.TotalMilliseconds));
        var darkness = FlyThroughDarkness * EaseOut(Part(ms, 0, flyEnd));
        darkness += (1 - darkness) * close;
        return new LaunchTransitionFrame(
            ChromeOpacity: chrome,
            Glow: glow,
            TitleOpacity: rise * (1 - close),
            TitleOffsetY: (1 - rise) * TitleDrop,
            Darkness: darkness,
            Spread: spread,
            Finished: ms >= Duration.TotalMilliseconds);
    }

    private static double Part(double ms, double from, double to) => Math.Clamp((ms - from) / (to - from), 0, 1);
    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
    private static double EaseIn(double t) => t * t * t;
    private static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
