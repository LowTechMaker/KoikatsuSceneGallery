using KoikatsuSceneGallery.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace KoikatsuSceneGallery;

/// <summary>
/// The launcher's look for the whole window (user request, after the CakePlease
/// launcher): while the launcher page is shown its art lies under the title bar
/// and the pane, the content area's fill and outline fade out, the pane folds
/// to its icons, the window goes dark so the words read on the art, and the
/// rating filter (a browsing control) steps aside. Every other page gets the
/// usual window back. The art and the content area cross-fade either way rather
/// than switching at once (user request: "too abrupt").
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan LauncherChromeFade = TimeSpan.FromMilliseconds(320);
    private bool _launcherChrome;
    private bool _paneOpenBeforeLauncher;
    private DispatcherQueueTimerHolder? _backdropHide;

    private void ShowLauncherChrome(LauncherPage? launcher)
    {
        HookLauncherEvents();
        var on = launcher is not null;
        if (on)
        {
            // Cosmetic: if the art cannot move, it stays in the page and the
            // window still opens (a throw here once kept it from ever showing).
            try
            {
                var backdrop = launcher!.TakeBackdrop();
                if (!LauncherBackdropSlot.Children.Contains(backdrop))
                {
                    LauncherBackdropSlot.Children.Clear();
                    LauncherBackdropSlot.Children.Add(backdrop);
                }
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<Services.IAppLogger>().LogError("MainWindow.LauncherBackdrop", ex);
                LauncherBackdropSlot.Children.Clear();
                launcher!.ReturnBackdrop();
            }
        }
        if (on == _launcherChrome) return;
        _launcherChrome = on;

        FadeBackdrop(on);
        foreach (var dictionary in NavView.Resources.ThemeDictionaries.Values.OfType<ResourceDictionary>())
        {
            foreach (var key in new[] { "NavigationViewContentBackground", "NavigationViewContentGridBorderBrush" })
                if (dictionary.TryGetValue(key, out var value) && value is Brush brush) FadeBrush(brush, on ? 0 : 1);
        }

        // Only the launcher folds the pane (user request); the pane comes back as it was.
        if (on)
        {
            _paneOpenBeforeLauncher = NavView.IsPaneOpen;
            NavView.IsPaneOpen = false;
        }
        else if (_paneOpenBeforeLauncher)
        {
            NavView.IsPaneOpen = true;
        }

        RootLayout.RequestedTheme = on ? ElementTheme.Dark : ElementTheme.Default;
        UpdateRatingFilterLayout();
    }

    private bool _launcherEventsHooked;
    private Services.LauncherService? _launcherService;
    private Action? _onLauncherGameStarted;
    private Action<Services.SessionReport>? _onLauncherSessionEnded;

    /// <summary>
    /// "Minimise while the game runs" (user request): the window steps aside when a
    /// game it started is up and comes back when it ends, showing how the run went.
    /// </summary>
    private void HookLauncherEvents()
    {
        if (_launcherEventsHooked) return;
        _launcherEventsHooked = true;
        try
        {
            var launcher = App.Services.GetRequiredService<Services.LauncherService>();
            _launcherService = launcher;
            _onLauncherGameStarted = () => DispatcherQueue.TryEnqueue(() =>
            {
                // The launcher page's transition steps the window aside at its hand-over.
                if (LaunchTransitionOwnsMinimize) return;
                MinimizeForRunningGame();
            });
            _onLauncherSessionEnded = _ => DispatcherQueue.TryEnqueue(() =>
            {
                if (!launcher.State.MinimizeWhileRunning || AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
                if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
                Activate();
            });
            launcher.GameStarted += _onLauncherGameStarted;
            launcher.SessionEnded += _onLauncherSessionEnded;
        }
        catch (Exception ex)
        {
            // Cosmetic: never let this keep the window from opening.
            App.Services.GetRequiredService<Services.IAppLogger>().LogError("MainWindow.LauncherEvents", ex);
        }
    }

    /// <summary>
    /// Set by the launcher page while its launch transition plays: the window is then
    /// minimised at the transition's hand-over (about 0.95 s in), not the moment the
    /// game is up. UI thread only.
    /// </summary>
    internal bool LaunchTransitionOwnsMinimize { get; set; }

    /// <summary>Minimises the window for a running game, when the user asked for that.</summary>
    internal void MinimizeForRunningGame()
    {
        if (_launcherService?.State.MinimizeWhileRunning != true) return;
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.Minimize();
    }

    /// <summary>A start that failed after the window stepped aside: the window comes back.</summary>
    internal void RestoreAfterFailedLaunch()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        if (presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) return;
        presenter.Restore();
        Activate();
    }

    internal void CleanupLauncherChrome()
    {
        _backdropHide?.Stop();
        _backdropHide = null;
        if (_launcherService is null) return;
        if (_onLauncherGameStarted is not null) _launcherService.GameStarted -= _onLauncherGameStarted;
        if (_onLauncherSessionEnded is not null) _launcherService.SessionEnded -= _onLauncherSessionEnded;
        _onLauncherGameStarted = null;
        _onLauncherSessionEnded = null;
        _launcherService = null;
    }

    /// <summary>The art fades in over the window, and out under the next page before it is let go.</summary>
    private void FadeBackdrop(bool show)
    {
        _backdropHide?.Stop();
        LauncherBackdropHost.OpacityTransition ??= new ScalarTransition { Duration = LauncherChromeFade };
        if (show)
        {
            LauncherBackdropHost.Opacity = 0;
            LauncherBackdropHost.Visibility = Visibility.Visible;
            // Set on the next frame, so the transition sees the change from 0.
            DispatcherQueue.TryEnqueue(() => { if (_launcherChrome) LauncherBackdropHost.Opacity = 1; });
            return;
        }
        LauncherBackdropHost.Opacity = 0;
        _backdropHide = DispatcherQueueTimerHolder.After(DispatcherQueue, LauncherChromeFade, () =>
        {
            if (_launcherChrome) return;
            LauncherBackdropHost.Visibility = Visibility.Collapsed;
            LauncherBackdropSlot.Children.Clear();
        });
    }

    private static void FadeBrush(Brush brush, double to)
    {
        if (!Controls.CardMotion.AnimationsEnabled)
        {
            brush.Opacity = to;
            return;
        }
        var fade = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(LauncherChromeFade),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, brush);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        // Hold the final value without leaving the animation in charge of it.
        story.Completed += (_, _) => { story.Stop(); brush.Opacity = to; };
        try
        {
            story.Begin();
        }
        catch (Exception)
        {
            // A theme resource that will not take an animation simply switches.
            brush.Opacity = to;
        }
    }

    /// <summary>A one-shot delay on the UI thread that can be called off.</summary>
    private sealed class DispatcherQueueTimerHolder
    {
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

        private DispatcherQueueTimerHolder(Microsoft.UI.Dispatching.DispatcherQueueTimer timer) => _timer = timer;

        public static DispatcherQueueTimerHolder After(Microsoft.UI.Dispatching.DispatcherQueue queue, TimeSpan delay, Action action)
        {
            var timer = queue.CreateTimer();
            timer.Interval = delay;
            timer.IsRepeating = false;
            timer.Tick += (_, _) => { timer.Stop(); action(); };
            timer.Start();
            return new DispatcherQueueTimerHolder(timer);
        }

        public void Stop() => _timer.Stop();
    }
}
