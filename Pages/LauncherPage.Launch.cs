using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// Starting a game from the launcher (user request 2026-12-03): a PS2-style transition
/// (<see cref="LaunchTransitionCurve"/>, about 1.55 s) plays to its last frame first:
/// everything in front fades, the wall's three layers fly outward past the viewer at
/// their own speeds, the install's name comes up in a light, and it all settles into
/// a clean dark field. Only then is the game started (user report: a game started at
/// the click, with its BepInEx console, took the focus and froze the transition's
/// second half), and the window, if the user asked for it, steps aside as the game
/// comes up (MainWindow's handler for <see cref="LauncherService.GameStarted"/>).
/// While the game runs the launcher shows only the dark field, a quiet "running" note
/// and the button row, and draws nothing every frame; it comes back, wall and all, when
/// the game ends or the start fails. The phases are <see cref="LauncherStageMachine"/>'s.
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
    private string _launchName = string.Empty;
    /// <summary>Completes when the transition has played to its end (or was finished early by leaving the page).</summary>
    private TaskCompletionSource? _transitionDone;

    /// <summary>
    /// Plays the transition, then starts <paramref name="option"/>. The health check runs
    /// before this (it may ask), so nothing plays for a start the user then cancels.
    /// </summary>
    private async Task LaunchGameAsync(LaunchOption option)
    {
        var animate = _onPage && CardMotion.AnimationsEnabled;
        if (!_stage.TryBeginLaunch(animate)) return;
        _launchName = _viewModel.Active?.Name ?? string.Empty;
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
            await _viewModel.LaunchAsync(option);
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
        switch (_stage.Observe(_viewModel.Service.RunningInstallId is not null))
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
        LaunchTitle.FontSize = 40;
        LaunchTitle.Text = _launchName;
        LaunchSubtitle.Text = UiText.Get("Launcher_LaunchSubtitle");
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
        // Everything in front: logo, recommended panel and buttons, and the character.
        LauncherContent.Opacity = frame.ChromeOpacity;
        LauncherContent.IsHitTestVisible = false;
        CharaHost.Opacity = frame.ChromeOpacity;
        LaunchDark.Opacity = frame.Darkness;
        LaunchGlow.Opacity = frame.Glow;
        LaunchTitlePanel.Opacity = frame.TitleOpacity;
        LaunchTitleShift.Y = frame.TitleOffsetY;
        // A picture behind the launcher flies out as the middle layer would.
        _backgroundLaunchScale.ScaleX = frame.LayerScale(1);
        _backgroundLaunchScale.ScaleY = frame.LayerScale(1);
        BackgroundImage.Opacity = frame.LayerOpacity(1);
        ApplyWallPoses(now);
    }

    // ------------------------------------------------------------ the phases' looks

    /// <summary>
    /// While the game runs: the dark field with the install's name as a quiet note, and
    /// the button row; the wall, the logo, the recommended panel and the character
    /// stay hidden, and nothing is drawn every frame (the wall's and the transition's
    /// frame hooks are gone, the pointer's depth too, and the recommended cards rest).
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

        LauncherContent.Opacity = 1;
        LauncherContent.IsHitTestVisible = true;
        ShowRunningChrome(false);

        if (string.IsNullOrEmpty(_launchName)) _launchName = _viewModel.Active?.Name ?? string.Empty;
        LaunchTitle.FontSize = 26;
        LaunchTitle.Text = _launchName;
        LaunchSubtitle.Text = UiText.Get("Launcher_GameRunningNote");
        LaunchStage.Visibility = Visibility.Visible;
        LaunchDark.Opacity = 1;
        LaunchGlow.Opacity = 0;
        LaunchTitlePanel.Opacity = 0.85;
        LaunchTitleShift.Y = 0;
        ShowImmediateChrome();
    }

    /// <summary>The game ended or never started: the launcher as it was, the wall back with its entrance.</summary>
    private void RestoreFromGame()
    {
        UnhookLaunchFrame();
        Interlocked.Exchange(ref _transitionDone, null)?.TrySetResult();
        _launchName = string.Empty;
        _launchFrame = LaunchTransitionFrame.Rest;
        _backgroundLaunchScale.ScaleX = 1;
        _backgroundLaunchScale.ScaleY = 1;
        BackgroundImage.Opacity = 1;
        LaunchStage.Visibility = Visibility.Collapsed;
        LaunchDark.Opacity = 0;
        LauncherContent.Opacity = 1;
        LauncherContent.IsHitTestVisible = true;
        ShowRunningChrome(true);
        if (_onPage && !_loupe.IsOpen) _featured.Resume();
        PrepareSceneWallVisit();
        ApplySceneWall();
        ShowImmediateChrome();
    }

    /// <summary>The logo, the recommended panel and the character: hidden while the game runs, without moving the layout.</summary>
    private void ShowRunningChrome(bool show)
    {
        var opacity = show ? 1 : 0;
        InstallSwitcher.Opacity = opacity;
        InstallSwitcher.IsHitTestVisible = show;
        NewsPanel.Opacity = opacity;
        NewsPanel.IsHitTestVisible = show;
        CharaHost.Opacity = opacity;
    }

    /// <summary>Leaving the page during the transition: it ends where it would have, and the game is started.</summary>
    private void StopLaunchTransition()
    {
        if (_stage.Phase == LauncherStagePhase.LaunchingTransition) FinishLaunchTransition();
        UnhookLaunchFrame();
    }
}
