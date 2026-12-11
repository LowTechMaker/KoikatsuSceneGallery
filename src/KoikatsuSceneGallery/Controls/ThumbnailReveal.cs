using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// Puts a gallery tile's picture up the way an album does (user request 2026-12-03),
/// as attached properties on the tile's picture border (its background an
/// <see cref="ImageBrush"/>). A picture already decoded in the shared bitmap cache
/// shows at once with no fade. One still being read or decoded keeps the tile's
/// rounded skeleton (its sibling marked <see cref="IsPlaceholderProperty"/>, drawn
/// under the picture) until the bitmap opens; the picture then fades in over it for
/// about 140 ms, and the skeleton goes when the fade is done. The steps are
/// <see cref="ThumbnailRevealTracker"/>'s.
/// </summary>
/// <remarks>
/// <para>The picture is hidden and faded on its composition visual, never by XAML
/// <c>Opacity</c> or <c>Visibility</c>: XAML must go on rendering it, or the bitmap
/// would never be decoded and never open.</para>
/// <para>Released on <c>Unloaded</c> and when the grid recycles the container
/// (<see cref="ReleaseInContainer"/>; a recycled container gets no Unloaded): the
/// handlers on the shared bitmap are removed, the fade is stopped, the brush lets go
/// of the bitmap and the skeleton is back. A <c>Loaded</c> binds the picture again only
/// after such a release, so it never cuts a fade short or waits again on a bitmap
/// that failed. Every bind is a new generation, so a late callback for a picture the
/// tile has moved on from does nothing.</para>
/// </remarks>
public static class ThumbnailReveal
{
    /// <summary>The picture to show: the tile's thumbnail from the shared bitmap cache, or null for none yet.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(ImageSource), typeof(ThumbnailReveal),
        new PropertyMetadata(null, OnSourceChanged));

    /// <summary>Marks the skeleton the picture's border shows until the picture is ready (a sibling in the same panel, under the picture).</summary>
    public static readonly DependencyProperty IsPlaceholderProperty = DependencyProperty.RegisterAttached(
        "IsPlaceholder", typeof(bool), typeof(ThumbnailReveal), new PropertyMetadata(false));

    public static ImageSource? GetSource(DependencyObject element) => (ImageSource?)element.GetValue(SourceProperty);
    public static void SetSource(DependencyObject element, ImageSource? value) => element.SetValue(SourceProperty, value);
    public static bool GetIsPlaceholder(DependencyObject element) => (bool)element.GetValue(IsPlaceholderProperty);
    public static void SetIsPlaceholder(DependencyObject element, bool value) => element.SetValue(IsPlaceholderProperty, value);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, State> States = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compositor, ScalarKeyFrameAnimation> FadeAnimations = new();

    /// <summary>One picture border's tracker, the bitmap it waits on, its handlers on that bitmap, and the one that failed.</summary>
    private sealed class State
    {
        public ThumbnailRevealTracker Tracker { get; } = new();
        public BitmapImage? Waiting { get; set; }
        public RoutedEventHandler? Opened { get; set; }
        public ExceptionRoutedEventHandler? Failed { get; set; }
        /// <summary>A bitmap that failed for this border: never waited on again (it would not fire again).</summary>
        public BitmapImage? FailedBitmap { get; set; }
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Border border) Bind(border, e.NewValue as ImageSource);
    }

    private static State StateOf(Border border)
    {
        if (States.TryGetValue(border, out var state)) return state;
        state = new State();
        States.Add(border, state);
        // Static handlers: nothing in the table's value captures the border.
        border.Loaded += OnBorderLoaded;
        border.Unloaded += OnBorderUnloaded;
        return state;
    }

    private static void OnBorderLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border border || !States.TryGetValue(border, out var state)) return;
        if (state.Tracker.NeedsBindOnLoad)
        {
            // Back after an unload or a recycle: show the current picture again.
            Bind(border, GetSource(border));
            return;
        }
        // Still bound (a fade may be running, or the bitmap failed): change nothing but
        // the skeleton, which a bind before the tile was in a panel could not reach.
        if (PlaceholderOf(border) is { } placeholder)
            placeholder.Visibility = state.Tracker.PlaceholderVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OnBorderUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border border) Release(border, clearSource: false);
    }

    /// <summary>
    /// Releases every picture border inside <paramref name="container"/>; for the grid's
    /// recycle queue, where a container is not unloaded. Its sources are cleared too, so
    /// a later bind to the same bitmap still counts as a change.
    /// </summary>
    public static void ReleaseInContainer(DependencyObject? container)
    {
        if (container is null) return;
        var pending = new Stack<DependencyObject>();
        pending.Push(container);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            if (element is Border border && States.TryGetValue(border, out _))
                Release(border, clearSource: true);
            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < count; i++) pending.Push(VisualTreeHelper.GetChild(element, i));
        }
    }

    /// <summary>
    /// Lets go of everything the border holds: the handlers on its bitmap, the fade, the
    /// bitmap itself; the picture hidden and the skeleton back.
    /// </summary>
    public static void Release(Border border, bool clearSource)
    {
        if (!States.TryGetValue(border, out var state)) return;
        // First: clearing the source binds null, which the release below then supersedes.
        if (clearSource) border.ClearValue(SourceProperty);
        Detach(state);
        state.Tracker.Release();
        // An unload (a cached page left) keeps the bitmap that failed, so coming back
        // does not wait on it again; a recycle moves the border to another card.
        if (clearSource) state.FailedBitmap = null;
        if (border.Background is ImageBrush brush) brush.ImageSource = null;
        var visual = ElementCompositionPreview.GetElementVisual(border);
        visual.StopAnimation("Opacity");
        visual.Opacity = 0;
        if (PlaceholderOf(border) is { } placeholder) placeholder.Visibility = Visibility.Visible;
    }

    private static void Bind(Border border, ImageSource? source)
    {
        var state = StateOf(border);
        Detach(state);

        var brush = border.Background as ImageBrush;
        if (brush is null)
        {
            brush = new ImageBrush { Stretch = Stretch.UniformToFill };
            border.Background = brush;
        }
        if (!ReferenceEquals(brush.ImageSource, source)) brush.ImageSource = source;

        var bitmap = source as BitmapImage;
        // A bitmap that has opened knows its size; any other source is ready as it is.
        var decoded = source is not null && (bitmap is null || bitmap.PixelWidth > 0);
        var knownFailed = bitmap is not null && ReferenceEquals(bitmap, state.FailedBitmap) && !decoded;
        if (!knownFailed) state.FailedBitmap = null;
        var step = state.Tracker.Bind(source is not null, decoded, knownFailed);
        Apply(border, state, step);
        if (!state.Tracker.IsPending || bitmap is null) return;

        var generation = state.Tracker.Generation;
        state.Waiting = bitmap;
        state.Opened = (_, _) => OnOpened(border, state, generation);
        state.Failed = (_, _) => OnFailed(border, state, bitmap, generation);
        bitmap.ImageOpened += state.Opened;
        bitmap.ImageFailed += state.Failed;
        // It may have opened between the check above and the subscription.
        if (bitmap.PixelWidth > 0) OnOpened(border, state, generation);
    }

    private static void OnOpened(Border border, State state, int generation)
    {
        var step = state.Tracker.Opened(generation, CardMotion.AnimationsEnabled);
        if (step == ThumbnailRevealStep.None) return;
        Detach(state);
        Apply(border, state, step);
    }

    private static void OnFailed(Border border, State state, BitmapImage bitmap, int generation)
    {
        var step = state.Tracker.Failed(generation);
        if (step == ThumbnailRevealStep.None) return;
        Detach(state);
        state.FailedBitmap = bitmap;
        Apply(border, state, step);
    }

    private static void Detach(State state)
    {
        if (state.Waiting is { } bitmap)
        {
            if (state.Opened is not null) bitmap.ImageOpened -= state.Opened;
            if (state.Failed is not null) bitmap.ImageFailed -= state.Failed;
        }
        state.Waiting = null;
        state.Opened = null;
        state.Failed = null;
    }

    private static void Apply(Border border, State state, ThumbnailRevealStep step)
    {
        var visual = ElementCompositionPreview.GetElementVisual(border);
        var placeholder = PlaceholderOf(border);
        switch (step)
        {
            case ThumbnailRevealStep.ShowPlaceholder:
                visual.StopAnimation("Opacity");
                visual.Opacity = 0;
                if (placeholder is not null) placeholder.Visibility = Visibility.Visible;
                break;
            case ThumbnailRevealStep.ShowNow:
                visual.StopAnimation("Opacity");
                visual.Opacity = 1;
                if (placeholder is not null) placeholder.Visibility = Visibility.Collapsed;
                break;
            case ThumbnailRevealStep.FadeIn:
                FadeIn(border, state, visual, state.Tracker.Generation);
                break;
        }
    }

    /// <summary>
    /// Fades the picture in over the skeleton (which is drawn under it), and takes the
    /// skeleton away only once the fade is done, if the tile still shows this picture.
    /// </summary>
    private static void FadeIn(Border border, State state, Visual visual, int generation)
    {
        var compositor = visual.Compositor;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Windows.Foundation.TypedEventHandler<object, CompositionBatchCompletedEventArgs>? completed = null;
        completed = (_, _) =>
        {
            batch.Completed -= completed;
            // Done with: let go of the batch now rather than at the next collection.
            batch.Dispose();
            // A recycle, unload or new picture since: this fade no longer decides anything.
            if (!state.Tracker.FadeCompleted(generation)) return;
            if (PlaceholderOf(border) is { } placeholder) placeholder.Visibility = Visibility.Collapsed;
        };
        batch.Completed += completed;
        visual.StartAnimation("Opacity", FadeAnimation(compositor));
        batch.End();
    }

    /// <summary>One fade per compositor, shared by every tile: 0 to 1 over 140 ms, decelerating.</summary>
    private static ScalarKeyFrameAnimation FadeAnimation(Compositor compositor)
    {
        if (FadeAnimations.TryGetValue(compositor, out var cached)) return cached;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, CardMotion.Decelerate(compositor));
        fade.Duration = ThumbnailRevealTracker.FadeDuration;
        FadeAnimations.Add(compositor, fade);
        return fade;
    }

    /// <summary>
    /// The skeleton beside the picture in the same panel, if there is one: through the
    /// logical parent first, which is there before the tile is in the visual tree.
    /// </summary>
    private static UIElement? PlaceholderOf(Border border)
    {
        if ((border.Parent as Panel ?? VisualTreeHelper.GetParent(border) as Panel) is not { } panel) return null;
        foreach (var child in panel.Children)
        {
            if (GetIsPlaceholder(child)) return child;
        }
        return null;
    }
}
