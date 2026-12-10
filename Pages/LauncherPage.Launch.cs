using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// Starting a game from the launcher (user request 2026-12-03): a PS2-style transition
/// (<see cref="LaunchTransitionCurve"/>, about 1.55 s) plays to its last frame first:
/// the panel, character and buttons fade, the wall's three layers fly outward past the
/// viewer at their own speeds, a soft light comes up, and it all settles into a clean
/// dark field. There is no text, and the game's logo stays on throughout (user decision
/// 2026-12-03). Only then is the game started (user report: a game started at the
/// click, with its BepInEx console, took the focus and froze the transition's second
/// half), and the window, if the user asked for it, steps aside as the game comes up
/// (MainWindow's handler for <see cref="LauncherService.GameStarted"/>). While the game
/// runs the launcher shows only the dark field, the logo and the button row, and draws
/// nothing every frame; it comes back, wall and all, when the game ends or the start
/// fails. The phases are <see cref="LauncherStageMachine"/>'s.
/// </summary>
/// <remarks>
/// The game's end is the service's to watch (<see cref="LauncherService"/> follows the
/// process's <c>Exited</c>, with a check for a process gone before the subscription);
/// the page reads it from the service's change events on the UI thread
/// (<see cref="SyncStageWithGame"/>), and again when it is navigated back to.
/// </remarks>
public sealed partial class LauncherPage
{
    private readonly LauncherStageMachine _stage = new();
    private readonly ScaleTransform _backgroundLaunchScale = new();
    private LaunchTransitionFrame _launchFrame = LaunchTransitionFrame.Rest;
    private bool _launchFrameHooked;
    private TimeSpan? _launchStart;
    /// <summary>Completes when the transition has played to its end (or was finished early by leaving the page).</summary>
    private TaskCompletionSource? _transitionDone;

    /// <summary>
    /// Plays the transition, then starts <paramref name="option"/>. The health check runs
    /// before this (it may ask), so nothing plays for a start the user then cancels.
    /// </summary>
    private async Task LaunchGameAsync(LaunchOption option)
    {
        if (_stage.Phase == LauncherStagePhase.GameRunningHidden)
        {
            var outcome = await _viewModel.LaunchAsync(option);
            if (outcome == LaunchOutcome.AlreadyRunning)
                ShowAlreadyRunningToast(option.Slot);
            ShowImmediateChrome();
            SyncStageWithGame();
            return;
        }

        var animate = _onPage && CardMotion.AnimationsEnabled;
        if (!_stage.TryBeginLaunch(animate)) return;
        if (animate)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _transitionDone = done;
            StartLaunchTransition();
            ShowImmediateChrome();
            // No game process yet: the transition runs at the display's full rate.
            await done.Task;
        }
        else
        {
            EnterGameRunning();
        }

        // Once per launch, and only from the dark field the transition ends on.
        if (!_stage.TryTakeStart()) return;
        try
        {
            var outcome = await _viewModel.LaunchAsync(option);
            if (outcome != LaunchOutcome.Started)
            {
                if (_stage.LaunchFailed() == LauncherStageChange.Restored) RestoreFromGame();
                if (outcome == LaunchOutcome.AlreadyRunning) ShowAlreadyRunningToast(option.Slot);
                ShowImmediateChrome();
                return;
            }
            _stage.LaunchStarted();
        }
        catch
        {
            // Any failure, not only the ones the caller reports: the launcher must
            // never be left dark with its start button locked.
            if (_stage.LaunchFailed() == LauncherStageChange.Restored) RestoreFromGame();
            ShowImmediateChrome();
            throw;
        }
        SyncStageWithGame();
    }

    /// <summary>
    /// Reads the game's state off the service: a game found running hides the wall; a
    /// game that ended (with no start on its way) brings the launcher back. UI thread,
    /// on the page only.
    /// </summary>
    private void SyncStageWithGame()
    {
        if (!_onPage) return;
        switch (_stage.Observe(_viewModel.Service.IsAnyRunning))
        {
            case LauncherStageChange.Hidden:
                EnterGameRunning();
                break;
            case LauncherStageChange.Restored:
                RestoreFromGame();
                break;
        }
    }

    // ------------------------------------------------------------ the transition

    private void StartLaunchTransition()
    {
        _launchStart = null;
        // The wall moves only to this transition's clock from here on, and the
        // pointer no longer moves the layers.
        UnhookWallFrame();
        StopDepth();
        _wallWaiting.Clear();
        LaunchStage.Visibility = Visibility.Visible;
        BackgroundImage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        BackgroundImage.RenderTransform = _backgroundLaunchScale;
        ApplyLaunchFrame(LaunchTransitionCurve.Sample(TimeSpan.Zero), null);
        if (_launchFrameHooked) return;
        _launchFrameHooked = true;
        CompositionTarget.Rendering += LaunchFrame;
    }

    private void UnhookLaunchFrame()
    {
        if (!_launchFrameHooked) return;
        _launchFrameHooked = false;
        CompositionTarget.Rendering -= LaunchFrame;
    }

    private void LaunchFrame(object? sender, object e)
    {
        if (_stage.Phase != LauncherStagePhase.LaunchingTransition)
        {
            UnhookLaunchFrame();
            return;
        }
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        _launchStart ??= now;
        var frame = LaunchTransitionCurve.Sample(now - _launchStart.Value);
        ApplyLaunchFrame(frame, now);
        if (frame.Finished) FinishLaunchTransition();
    }

    /// <summary>The transition's last frame (or the page leaving during it): the dark field, then the game.</summary>
    private void FinishLaunchTransition()
    {
        UnhookLaunchFrame();
        if (_stage.CompleteTransition() == LauncherStageChange.Hidden) EnterGameRunning();
        Interlocked.Exchange(ref _transitionDone, null)?.TrySetResult();
    }

    private void ApplyLaunchFrame(LaunchTransitionFrame frame, TimeSpan? now)
    {
        _launchFrame = frame;
        // The panel, character, buttons and notices fade; the game's logo stays on
        // (user decision 2026-12-03). Nothing in front takes a click meanwhile.
        LauncherContent.IsHitTestVisible = false;
        SetFrontOpacity(frame.ChromeOpacity, buttons: frame.ChromeOpacity);
        LaunchDark.Opacity = frame.Darkness;
        LaunchGlow.Opacity = frame.Glow;
        // A picture behind the launcher flies out as the middle layer would.
        _backgroundLaunchScale.ScaleX = frame.LayerScale(1);
        _backgroundLaunchScale.ScaleY = frame.LayerScale(1);
        BackgroundImage.Opacity = frame.LayerOpacity(1);
        ApplyWallPoses(now);
    }

    // ------------------------------------------------------------ the phases' looks

    /// <summary>
    /// While the game runs: a clean dark field, the game's logo and the button row (its
    /// start button reads "running"); no text over the field (user decision 2026-12-03).
    /// The wall, the recommended panel, the character and the notices stay hidden, and
    /// nothing is drawn every frame (the wall's and the transition's frame hooks are
    /// gone, the pointer's depth too, and the recommended cards rest).
    /// </summary>
    private void EnterGameRunning()
    {
        UnhookLaunchFrame();
        StopDepth();
        StopSceneWall();
        _featured.Suspend();
        SceneWallHost.Visibility = Visibility.Collapsed;
        _launchFrame = LaunchTransitionFrame.Rest;
        _backgroundLaunchScale.ScaleX = 1;
        _backgroundLaunchScale.ScaleY = 1;
        BackgroundImage.Opacity = 1;

        LauncherContent.IsHitTestVisible = true;
        SetFrontOpacity(0, buttons: 1);

        LaunchStage.Visibility = Visibility.Visible;
        LaunchDark.Opacity = 1;
        LaunchGlow.Opacity = 0;
        ShowImmediateChrome();
    }

    /// <summary>The game ended or never started: the launcher as it was, the wall back with its entrance.</summary>
    private void RestoreFromGame()
    {
        UnhookLaunchFrame();
        Interlocked.Exchange(ref _transitionDone, null)?.TrySetResult();
        _launchFrame = LaunchTransitionFrame.Rest;
        _backgroundLaunchScale.ScaleX = 1;
        _backgroundLaunchScale.ScaleY = 1;
        BackgroundImage.Opacity = 1;
        LaunchStage.Visibility = Visibility.Collapsed;
        LaunchDark.Opacity = 0;
        LaunchGlow.Opacity = 0;
        LauncherContent.IsHitTestVisible = true;
        SetFrontOpacity(1, buttons: 1);
        if (_onPage && !_loupe.IsOpen) _featured.Resume();
        PrepareSceneWallVisit();
        ApplySceneWall();
        ShowImmediateChrome();
    }

    /// <summary>
    /// Everything in front except the game's logo, which is never touched here: the
    /// recommended panel, the character, the notices and the low-integrity warning at
    /// <paramref name="opacity"/>, the button row at <paramref name="buttons"/>. By
    /// opacity, so hiding them never moves the layout.
    /// </summary>
    /// <remarks>
    /// Set on each element's composition visual, not its XAML <c>Opacity</c>: the page's
    /// entrance (<see cref="CardMotion.Entrance(UIElement, float, TimeSpan)"/>) animates
    /// the visual's opacity, and an animated visual property keeps its value over the XAML
    /// one (user report: the recommended panel stayed on while the game ran).
    /// </remarks>
    private void SetFrontOpacity(double opacity, double buttons)
    {
        var shown = opacity > 0.5;
        SetVisualOpacity(NewsPanel, opacity);
        NewsPanel.IsHitTestVisible = shown;
        SetVisualOpacity(NoticeStack, opacity);
        NoticeStack.IsHitTestVisible = shown;
        SetVisualOpacity(LowIntegrityBar, opacity);
        SetVisualOpacity(CharaHost, opacity);
        SetVisualOpacity(StartArea, buttons);
        StartArea.IsHitTestVisible = buttons > 0.5;
    }

    /// <summary>The element's composition opacity, any running opacity animation on it stopped first.</summary>
    private static void SetVisualOpacity(UIElement element, double opacity)
    {
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.Opacity = (float)opacity;
    }

    /// <summary>Leaving the page during the transition: it ends where it would have, and the game is started.</summary>
    private void StopLaunchTransition()
    {
        if (_stage.Phase == LauncherStagePhase.LaunchingTransition) FinishLaunchTransition();
        UnhookLaunchFrame();
    }
}
