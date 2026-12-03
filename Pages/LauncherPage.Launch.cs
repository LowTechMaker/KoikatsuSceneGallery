using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// Starting a game from the launcher (user request 2026-12-03): the start goes out at
/// once and a PS2-style transition plays beside it (<see cref="LaunchTransitionCurve"/>,
/// about 1.15 s): the wall's layers fly outward past the viewer, the install's name
/// comes up in a growing light, and everything fades as the window steps aside. Then
/// the wall is taken down and its frame hook removed, so the launcher draws nothing
/// while the game runs; it comes back, with its entrance, when the game ends or the
/// start fails. The phases are <see cref="LauncherStageMachine"/>'s.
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
    private bool _launchHandedOff;
    private string _launchName = string.Empty;

    /// <summary>
    /// Starts <paramref name="option"/> with the transition. The health check runs before
    /// (it may ask), so nothing plays for a start the user then cancels.
    /// </summary>
    private async Task LaunchGameAsync(LaunchOption option)
    {
        var animate = _onPage && CardMotion.AnimationsEnabled;
        if (!_stage.TryBeginLaunch(animate)) return;
        _launchName = _viewModel.Active?.Name ?? string.Empty;
        var window = MainWindow.Instance;
        if (animate)
        {
            if (window is not null) window.LaunchTransitionOwnsMinimize = true;
            StartLaunchTransition();
        }
        else
        {
            EnterGameRunning();
        }
        ShowImmediateChrome();

        try
        {
            await _viewModel.LaunchAsync(option);
            _stage.LaunchStarted();
        }
        catch
        {
            // Any failure, not only the ones the caller reports: the transition must
            // never be left locking the start button.
            AbortLaunch();
            throw;
        }
        SyncStageWithGame();
    }

    /// <summary>The start failed: the transition stops, the window comes back if it stepped aside, and the launcher returns.</summary>
    private void AbortLaunch()
    {
        var handedOff = _launchHandedOff;
        ReleaseMinimize();
        if (_stage.LaunchFailed() == LauncherStageChange.Restored) RestoreFromGame();
        if (handedOff) MainWindow.Instance?.RestoreAfterFailedLaunch();
        ShowImmediateChrome();
    }

    /// <summary>
    /// Reads the game's state off the service: a game found running hides the wall; a
    /// game that ended (with no start on its way) brings the launcher back, cutting a
    /// transition short if one still plays. UI thread, on the page only.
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
                ReleaseMinimize();
                RestoreFromGame();
                break;
        }
    }

    // ------------------------------------------------------------ the transition

    private void StartLaunchTransition()
    {
        _launchStart = null;
        _launchHandedOff = false;
        // The wall moves only to this transition's clock from here on.
        UnhookWallFrame();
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
        var elapsed = now - _launchStart.Value;
        var frame = LaunchTransitionCurve.Sample(elapsed);
        ApplyLaunchFrame(frame, now);
        if (!_launchHandedOff && LaunchTransitionCurve.IsPastHandoff(elapsed)) HandOff();
        if (frame.Finished) FinishLaunchTransition();
    }

    /// <summary>The hand-over: the window steps aside now, if the user asked for that.</summary>
    private void HandOff()
    {
        _launchHandedOff = true;
        MainWindow.Instance?.MinimizeForRunningGame();
        ReleaseMinimize();
    }

    /// <summary>The window's own minimise-on-start is back in charge.</summary>
    private static void ReleaseMinimize()
    {
        if (MainWindow.Instance is { } window) window.LaunchTransitionOwnsMinimize = false;
    }

    /// <summary>The transition's end, or the page leaving during it: the wall goes down.</summary>
    private void FinishLaunchTransition()
    {
        UnhookLaunchFrame();
        if (!_launchHandedOff) HandOff();
        if (_stage.CompleteTransition() == LauncherStageChange.Hidden) EnterGameRunning();
    }

    private void ApplyLaunchFrame(LaunchTransitionFrame frame, TimeSpan? now)
    {
        _launchFrame = frame;
        LauncherContent.Opacity = frame.ChromeOpacity;
        LauncherContent.IsHitTestVisible = frame.ChromeOpacity > 0.5;
        CharaHost.Opacity = frame.ChromeOpacity;
        LaunchGlow.Opacity = frame.Glow * frame.StageOpacity;
        LaunchTitlePanel.Opacity = frame.TitleOpacity * frame.StageOpacity;
        LaunchTitleShift.Y = frame.TitleOffsetY;
        SceneWallHost.Opacity = frame.StageOpacity;
        BackgroundImage.Opacity = frame.StageOpacity;
        // A picture behind the launcher flies out as the middle layer would.
        _backgroundLaunchScale.ScaleX = frame.LayerScale(1);
        _backgroundLaunchScale.ScaleY = frame.LayerScale(1);
        ApplyWallPoses(now);
    }

    // ------------------------------------------------------------ the phases' looks

    /// <summary>
    /// While the game runs: the wall down and its frame hook gone (nothing drawn every
    /// frame), the launcher's controls back, and the install's name as a quiet note.
    /// </summary>
    private void EnterGameRunning()
    {
        UnhookLaunchFrame();
        StopSceneWall();
        SceneWallHost.Visibility = Visibility.Collapsed;
        ResetLaunchLooks();
        if (string.IsNullOrEmpty(_launchName)) _launchName = _viewModel.Active?.Name ?? string.Empty;
        LaunchTitle.FontSize = 26;
        LaunchTitle.Text = _launchName;
        LaunchSubtitle.Text = UiText.Get("Launcher_GameRunningNote");
        LaunchStage.Visibility = Visibility.Visible;
        LaunchGlow.Opacity = 0;
        LaunchTitlePanel.Opacity = 0.85;
        LaunchTitleShift.Y = 0;
        ShowImmediateChrome();
    }

    /// <summary>The game ended or never started: the launcher as it was, the wall back with its entrance.</summary>
    private void RestoreFromGame()
    {
        UnhookLaunchFrame();
        _launchHandedOff = false;
        _launchName = string.Empty;
        LaunchStage.Visibility = Visibility.Collapsed;
        ResetLaunchLooks();
        PrepareSceneWallVisit();
        ApplySceneWall();
        ShowImmediateChrome();
    }

    private void ResetLaunchLooks()
    {
        _launchFrame = LaunchTransitionFrame.Rest;
        LauncherContent.Opacity = 1;
        LauncherContent.IsHitTestVisible = true;
        CharaHost.Opacity = 1;
        SceneWallHost.Opacity = 1;
        BackgroundImage.Opacity = 1;
        _backgroundLaunchScale.ScaleX = 1;
        _backgroundLaunchScale.ScaleY = 1;
    }

    /// <summary>Leaving the page during the transition: it ends where it would have, without the frames.</summary>
    private void StopLaunchTransition()
    {
        if (_stage.Phase == LauncherStagePhase.LaunchingTransition) FinishLaunchTransition();
        UnhookLaunchFrame();
    }
}
