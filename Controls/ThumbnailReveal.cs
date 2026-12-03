using System.Numerics;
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
/// rounded skeleton (its sibling marked <see cref="IsPlaceholderProperty"/>) until the
/// bitmap opens, then fades in over about 140 ms. The steps are
/// <see cref="ThumbnailRevealTracker"/>'s.
/// </summary>
/// <remarks>
/// <para>The picture is hidden and faded on its composition visual, never by XAML
/// <c>Opacity</c> or <c>Visibility</c>: XAML must go on rendering it, or the bitmap
/// would never be decoded and never open.</para>
/// <para>A recycled container gets a new picture through the binding; each binding is
/// a new generation, so an <c>ImageOpened</c> for the old picture, arriving late, is
/// ignored, and the handlers on the old bitmap are removed at once. Unloaded does the
/// same, and Loaded binds the current picture again.</para>
/// </remarks>
public static class ThumbnailReveal
{
    /// <summary>The picture to show: the tile's thumbnail from the shared bitmap cache, or null for none yet.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(ImageSource), typeof(ThumbnailReveal),
        new PropertyMetadata(null, (d, e) => { if (d is Border border) Bind(border, e.NewValue as ImageSource); }));

    /// <summary>Marks the skeleton the picture's border shows until the picture is ready (a sibling in the same panel).</summary>
    public static readonly DependencyProperty IsPlaceholderProperty = DependencyProperty.RegisterAttached(
        "IsPlaceholder", typeof(bool), typeof(ThumbnailReveal), new PropertyMetadata(false));

    public static ImageSource? GetSource(DependencyObject element) => (ImageSource?)element.GetValue(SourceProperty);
    public static void SetSource(DependencyObject element, ImageSource? value) => element.SetValue(SourceProperty, value);
    public static bool GetIsPlaceholder(DependencyObject element) => (bool)element.GetValue(IsPlaceholderProperty);
    public static void SetIsPlaceholder(DependencyObject element, bool value) => element.SetValue(IsPlaceholderProperty, value);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, State> States = new();

    /// <summary>One picture border's tracker, the bitmap it waits on, and its handlers on that bitmap.</summary>
    private sealed class State
    {
        public ThumbnailRevealTracker Tracker { get; } = new();
        public BitmapImage? Waiting { get; set; }
        public RoutedEventHandler? Opened { get; set; }
        public ExceptionRoutedEventHandler? Failed { get; set; }
    }

    private static State StateOf(Border border)
    {
        if (States.TryGetValue(border, out var state)) return state;
        state = new State();
        States.Add(border, state);
        // Unloaded: stop waiting (no ghost callback). Loaded: show the current picture again.
        border.Unloaded += (_, _) =>
        {
            Detach(state);
            state.Tracker.Release();
        };
        border.Loaded += (_, _) => Bind(border, GetSource(border));
        return state;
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
        var step = state.Tracker.Bind(source is not null, decoded);
        Apply(border, step);
        if (!state.Tracker.IsPending || bitmap is null) return;

        var generation = state.Tracker.Generation;
        state.Waiting = bitmap;
        state.Opened = (_, _) => OnOpened(border, state, generation);
        state.Failed = (_, _) => OnFailed(border, state, generation);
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
        Apply(border, step);
    }

    private static void OnFailed(Border border, State state, int generation)
    {
        var step = state.Tracker.Failed(generation);
        if (step == ThumbnailRevealStep.None) return;
        Detach(state);
        Apply(border, step);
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

    private static void Apply(Border border, ThumbnailRevealStep step)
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
                FadeIn(visual);
                // The picture covers it from the first faded frame; it goes with the fade.
                if (placeholder is not null) placeholder.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private static void FadeIn(Visual visual)
    {
        var compositor = visual.Compositor;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f)));
        fade.Duration = ThumbnailRevealTracker.FadeDuration;
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>The skeleton beside the picture in the same panel, if there is one.</summary>
    private static UIElement? PlaceholderOf(Border border)
    {
        if (VisualTreeHelper.GetParent(border) is not Panel panel) return null;
        foreach (var child in panel.Children)
        {
            if (GetIsPlaceholder(child)) return child;
        }
        return null;
    }
}
