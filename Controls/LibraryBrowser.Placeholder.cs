using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// The pulse on a tile's skeleton, shown while its thumbnail does not exist yet or is
/// still being decoded (<see cref="ThumbnailReveal"/> shows and hides the skeleton).
/// </summary>
/// <remarks>
/// <para>Runs on the compositor: the scan's bottleneck is the UI thread, and a
/// storyboard or timer per tile would add to exactly that. Each placeholder
/// starts one composition animation when it appears and the UI thread does
/// nothing more for it.</para>
/// <para>Finite on purpose. A card whose thumbnail fails to generate never gets
/// one, and nothing marks the failure; an endless pulse would claim it is
/// still loading. After a few seconds the placeholder settles into a still
/// grey tile with a picture icon.</para>
/// </remarks>
public sealed partial class LibraryBrowser
{
    private const int PlaceholderPulses = 5;
    private static ScalarKeyFrameAnimation? _placeholderPulse;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> WatchedPlaceholders = new();

    /// <summary>
    /// The rating badge on the picture appears with the picture: on a placeholder
    /// it is the only thing a fast scroll would show, a coloured tag on a grey box.
    /// </summary>
    public static Visibility PictureBadgeVisibility(bool badgesOnPicture, Uri? thumbnail) =>
        badgesOnPicture && thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;

    private void Placeholder_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement placeholder) return;
        // Containers are recycled; a placeholder that comes back for another
        // card has to pulse again, not stay where the last animation left it.
        // Loaded fires again whenever the grid is re-entered, so register once.
        if (!WatchedPlaceholders.TryGetValue(placeholder, out _))
        {
            WatchedPlaceholders.Add(placeholder, new object());
            placeholder.RegisterPropertyChangedCallback(VisibilityProperty, (element, _) =>
            {
                var shown = (UIElement)element;
                if (shown.Visibility == Visibility.Visible) Pulse(shown);
                else StopPulse(shown);
            });
        }
        if (placeholder.Visibility == Visibility.Visible) Pulse(placeholder);
    }

    private static void Pulse(UIElement placeholder)
    {
        var visual = ElementCompositionPreview.GetElementVisual(placeholder);
        if (!CardMotion.AnimationsEnabled)
        {
            // A pulse started before animations were turned off must not run on.
            visual.StopAnimation("Opacity");
            visual.Opacity = 1;
            return;
        }

        if (_placeholderPulse is null || _placeholderPulse.Compositor != visual.Compositor)
        {
            var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, 1f);
            pulse.InsertKeyFrame(0.5f, 0.45f);
            pulse.InsertKeyFrame(1f, 1f);
            pulse.Duration = CardMotion.PulseDuration;
            pulse.IterationBehavior = AnimationIterationBehavior.Count;
            pulse.IterationCount = PlaceholderPulses;
            _placeholderPulse = pulse;
        }

        visual.StartAnimation("Opacity", _placeholderPulse);
    }

    /// <summary>A hidden skeleton stops pulsing, and is at full opacity for when it shows again.</summary>
    private static void StopPulse(UIElement placeholder)
    {
        var visual = ElementCompositionPreview.GetElementVisual(placeholder);
        visual.StopAnimation("Opacity");
        visual.Opacity = 1;
    }
}
