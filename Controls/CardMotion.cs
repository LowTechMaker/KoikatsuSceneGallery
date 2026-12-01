using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// The app's one place for motion: the tempo (durations, easing), whether
/// animation is on at all, and the few movements everything uses.
/// </summary>
/// <remarks>
/// <para>
/// Extracted first from <see cref="StagedCardFlightAnimator"/>, so a second
/// animation could not quietly drift to a different tempo. It became the
/// app's motion scheduler when the user found the library opening, a group
/// opening and the loupe each moving (or not moving) in their own way: every
/// animation now takes its timing and its on/off from here.
/// </para>
/// <list type="bullet">
/// <item><see cref="Entrance"/>: content arriving (a library tab, a page's grid) fades in and settles up.</item>
/// <item><see cref="DrillIn"/>: going into something (a group) grows the new content out of where it was opened.</item>
/// <item>The card flights (<see cref="StagedCardFlightAnimator"/>, the loupe, the group collapse) use
/// <see cref="FlyDuration"/> / <see cref="ReturnDuration"/> and <see cref="Decelerate"/>.</item>
/// </list>
/// </remarks>
internal static class CardMotion
{
    public static readonly TimeSpan FlyDuration = TimeSpan.FromMilliseconds(260);
    public static readonly TimeSpan ReturnDuration = TimeSpan.FromMilliseconds(180);
    /// <summary>Content arriving: shorter than a flight, it should not hold the eye.</summary>
    public static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan Stagger = TimeSpan.FromMilliseconds(18);

    // ---- fades
    /// <summary>Something small appearing (a hint, a badge).</summary>
    public static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(150);
    /// <summary>Something small leaving on its own, unhurried (the loupe's key hints).</summary>
    public static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(600);
    /// <summary>One picture giving way to the next in the same place (stepping in the loupe).</summary>
    public static readonly TimeSpan CrossfadeDuration = TimeSpan.FromMilliseconds(140);

    // ---- a panel flying into the control that opened it (the import page's add-files card)
    public static readonly TimeSpan CollapseIntoDuration = TimeSpan.FromMilliseconds(300);

    // ---- ambient motion: loops and slow cycles that are not a response to a click
    /// <summary>An author tile turning to its next picture.</summary>
    public static readonly TimeSpan AmbientDuration = TimeSpan.FromMilliseconds(600);
    /// <summary>One breath of a loading placeholder.</summary>
    public static readonly TimeSpan PulseDuration = TimeSpan.FromMilliseconds(1400);

    // ---- the tag cloud (TagCloudMotion): its own, slower choreography, kept here with the rest
    public static readonly TimeSpan TagRevealDuration = TimeSpan.FromMilliseconds(460);
    public static readonly TimeSpan TagEnterStagger = TimeSpan.FromMilliseconds(26);
    public static readonly TimeSpan TagSwapOutDuration = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan CloudArrivalDuration = TimeSpan.FromMilliseconds(700);
    public static readonly TimeSpan CloudArrivalBudget = TimeSpan.FromMilliseconds(700);
    public static readonly TimeSpan CloudSwapDuration = TimeSpan.FromMilliseconds(320);
    public static readonly TimeSpan CloudSwapStagger = TimeSpan.FromMilliseconds(10);
    public static readonly TimeSpan CloudSwapBudget = TimeSpan.FromMilliseconds(220);

    /// <summary>A XAML storyboard's duration from one of the tempos above.</summary>
    public static Microsoft.UI.Xaml.Duration Xaml(TimeSpan duration) => new(duration);

    /// <summary>XAML storyboard easings matching <see cref="Decelerate"/> (arriving) and an accelerating leave.</summary>
    public static Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase XamlDecelerate()
        => new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
    public static Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase XamlAccelerate()
        => new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn };

    /// <summary>
    /// Total time the staggered launches may span. Beyond this the per-item
    /// delay shrinks, so a full viewport does not take seconds to settle.
    /// </summary>
    public static readonly TimeSpan StaggerBudget = TimeSpan.FromMilliseconds(120);

    /// <summary>Windows' own "show animations" setting; off means everything simply appears.</summary>
    public static bool AnimationsEnabled
        => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>Standard: accelerates out, settles in. For things moving between two places.</summary>
    public static CompositionEasingFunction Ease(Compositor compositor)
        => compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f));

    /// <summary>Decelerate: fast start, soft landing. For things arriving.</summary>
    public static CompositionEasingFunction Decelerate(Compositor compositor)
        => compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

    /// <summary>
    /// Content arriving: fades in while settling up from <paramref name="rise"/> pixels below.
    /// </summary>
    public static void Entrance(UIElement element, float rise = 16) => Entrance(element, rise, TimeSpan.Zero);

    /// <summary>The same arrival, after <paramref name="delay"/> (hidden until then).</summary>
    public static void Entrance(UIElement element, float rise, TimeSpan delay)
    {
        if (!AnimationsEnabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = EnterDuration;
        fade.DelayTime = delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(0, rise, 0));
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = EnterDuration;
        move.DelayTime = delay;
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
    }

    /// <summary>
    /// Leaving what was drilled into: the content shrinks back towards
    /// <paramref name="origin"/> (where it was opened from) and fades, then
    /// <paramref name="done"/> runs, which puts up what it returns to. Without
    /// animation <paramref name="done"/> runs at once.
    /// </summary>
    public static void DrillOut(UIElement element, Vector2 origin, Action done)
    {
        if (!AnimationsEnabled)
        {
            done();
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = Ease(compositor);
        visual.CenterPoint = new Vector3(origin, 0);

        var shrink = compositor.CreateVector3KeyFrameAnimation();
        shrink.InsertKeyFrame(1, new Vector3(0.85f, 0.85f, 1), ease);
        shrink.Duration = ReturnDuration;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, 0, ease);
        fade.Duration = ReturnDuration;

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Scale", shrink);
        visual.StartAnimation("Opacity", fade);
        batch.End();
        batch.Completed += (_, _) => done();
    }

    /// <summary>
    /// Arriving back where a drill-in started: the content settles in from a
    /// little larger, around <paramref name="origin"/>, as if the camera pulled back.
    /// </summary>
    public static void PullBack(UIElement element, Vector2 origin)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AnimationsEnabled)
        {
            visual.Scale = Vector3.One;
            visual.Opacity = 1;
            return;
        }
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);
        visual.CenterPoint = new Vector3(origin, 0);

        var settle = compositor.CreateVector3KeyFrameAnimation();
        settle.InsertKeyFrame(0, new Vector3(1.08f, 1.08f, 1));
        settle.InsertKeyFrame(1, Vector3.One, ease);
        settle.Duration = FlyDuration;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = FlyDuration;

        visual.StartAnimation("Scale", settle);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>Stops any of these movements on <paramref name="element"/> and puts it back as laid out.</summary>
    /// <summary>
    /// A card dealt into the holder (random discovery's hand): it drops in from
    /// <paramref name="drop"/> pixels above and fades in, after
    /// <paramref name="delay"/> so a hand arrives card by card. From above,
    /// as cards are put into a rack (user request; it used to rise from below).
    /// </summary>
    public static void Deal(UIElement element, float drop, TimeSpan delay)
    {
        if (!AnimationsEnabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = FlyDuration;
        fade.DelayTime = delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(0, -drop, 0));
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = FlyDuration;
        move.DelayTime = delay;
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
    }

    /// <summary>The pause between two panels of a dashboard arriving (the home page).</summary>
    public static readonly TimeSpan PanelStagger = TimeSpan.FromMilliseconds(45);
    /// <summary>The most a group of panels waits in all, however many there are.</summary>
    public static readonly TimeSpan PanelStaggerBudget = TimeSpan.FromMilliseconds(320);

    /// <summary>
    /// Several things arriving one after another (the home page's panels, or
    /// the themes after a reroll): each the <see cref="Entrance"/> move, each
    /// a little later than the one before, within <see cref="PanelStaggerBudget"/>.
    /// </summary>
    public static void EnterStaggered(IReadOnlyList<UIElement> elements, float rise = 16)
    {
        if (!AnimationsEnabled || elements.Count == 0) return;
        var step = elements.Count > 1
            ? TimeSpan.FromTicks(Math.Min(PanelStagger.Ticks, PanelStaggerBudget.Ticks / (elements.Count - 1)))
            : TimeSpan.Zero;
        for (var i = 0; i < elements.Count; i++) Entrance(elements[i], rise, step * i);
    }

    /// <summary>
    /// A group of things going away together before they are replaced (the
    /// themes on a reroll): a quick fade and a small sink, then
    /// <paramref name="done"/>, which swaps them and brings them back in.
    /// Without animation <paramref name="done"/> runs at once.
    /// </summary>
    public static void LeaveTogether(IReadOnlyList<UIElement> elements, Action done, float sink = 8)
    {
        if (!AnimationsEnabled || elements.Count == 0)
        {
            done();
            return;
        }
        var compositor = ElementCompositionPreview.GetElementVisual(elements[0]).Compositor;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        foreach (var element in elements)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var ease = Ease(compositor);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, 0, ease);
            fade.Duration = CrossfadeDuration;
            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, new Vector3(0, sink, 0), ease);
            move.Duration = CrossfadeDuration;
            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Translation", move);
        }
        batch.End();
        batch.Completed += (_, _) => done();
    }

    /// <summary>
    /// The next of a set taking the place of the last (the home page's featured
    /// card turning): it comes in from <paramref name="shift"/> pixels to the
    /// side while it fades up. Negative <paramref name="shift"/> for going back.
    /// </summary>
    public static void Turn(UIElement element, float shift = 24) => Slide(element, new Vector3(shift, 0, 0));

    /// <summary>Comes in from <paramref name="from"/> (an offset) to its place while fading up.</summary>
    private static void Slide(UIElement element, Vector3 from)
    {
        if (!AnimationsEnabled) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = FlyDuration;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, from);
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = FlyDuration;
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
    }

    /// <summary>How far a tab's content comes in from the side when tabs are switched.</summary>
    public const float TabShift = 32;

    /// <summary>
    /// Switching tabs (the library's kinds, the authors' platforms, the
    /// settings' categories): the new tab's content comes in from the side of
    /// the tab it went to, <paramref name="step"/> tabs along: from the right
    /// for a tab further right, from the left for one further left. Down and
    /// up instead for a list of tabs stacked vertically (the settings).
    /// </summary>
    public static void SwitchTab(UIElement element, int step, bool vertical = false)
    {
        if (step == 0) return;
        var shift = Math.Sign(step) * TabShift;
        Slide(element, vertical ? new Vector3(0, shift, 0) : new Vector3(shift, 0, 0));
    }

    /// <summary>
    /// A bar filling from the left over <paramref name="duration"/>: how long
    /// until something changes by itself (the featured card's next turn).
    /// <see cref="Countdown(UIElement, TimeSpan?)"/> with null empties it and
    /// stops (paused). Always linear: it is a clock, not a movement.
    /// </summary>
    public static void Countdown(UIElement bar, TimeSpan? duration)
    {
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.StopAnimation("Scale");
        visual.Scale = new Vector3(0, 1, 1);
        if (duration is not { } length || !AnimationsEnabled) return;
        var compositor = visual.Compositor;
        var fill = compositor.CreateVector3KeyFrameAnimation();
        fill.InsertKeyFrame(0, new Vector3(0, 1, 1));
        fill.InsertKeyFrame(1, Vector3.One, compositor.CreateLinearEasingFunction());
        fill.Duration = length;
        visual.StartAnimation("Scale", fill);
    }

    /// <summary>The pause between two cards of a dealt hand.</summary>
    public static readonly TimeSpan DealStagger = TimeSpan.FromMilliseconds(35);
    public static readonly TimeSpan DealStaggerBudget = TimeSpan.FromMilliseconds(320);
    public static readonly TimeSpan CollectDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan CollectStaggerBudget = TimeSpan.FromMilliseconds(110);
    public static readonly TimeSpan DrawOutDuration = TimeSpan.FromMilliseconds(140);
    public static readonly TimeSpan DeckPulseDuration = TimeSpan.FromMilliseconds(150);

    public static TimeSpan StaggerStep(int count, TimeSpan preferred, TimeSpan budget)
        => count <= 1
            ? TimeSpan.Zero
            : TimeSpan.FromTicks(Math.Min(preferred.Ticks, budget.Ticks / (count - 1)));

    public static void ApplyRestPose(UIElement visualElement, float restAngle, float opacity = 1f)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(visualElement);
        visual.StopAnimation("Translation");
        visual.StopAnimation("Scale");
        visual.StopAnimation("RotationAngleInDegrees");
        visual.StopAnimation("Opacity");
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
        visual.Scale = Vector3.One;
        visual.RotationAngleInDegrees = restAngle;
        visual.Opacity = opacity;
    }

    /// <summary>
    /// Places a card smoothly down into its rack slot from slightly above.
    /// </summary>
    public static void DealIntoRack(UIElement visualElement, float dropY, float targetAngle, TimeSpan delay)
    {
        if (!AnimationsEnabled)
        {
            ApplyRestPose(visualElement, targetAngle);
            return;
        }
        ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(visualElement);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0f);
        fade.InsertKeyFrame(1, 1f, ease);
        fade.Duration = FlyDuration;
        fade.DelayTime = delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(0, -dropY, 0));
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = FlyDuration;
        move.DelayTime = delay;
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(1.05f, 1.05f, 1f));
        scale.InsertKeyFrame(1, Vector3.One, ease);
        scale.Duration = FlyDuration;
        scale.DelayTime = delay;
        scale.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var rotate = compositor.CreateScalarKeyFrameAnimation();
        rotate.InsertKeyFrame(0, targetAngle * 0.4f);
        rotate.InsertKeyFrame(1, targetAngle, ease);
        rotate.Duration = FlyDuration;
        rotate.DelayTime = delay;
        rotate.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
        visual.StartAnimation("Scale", scale);
        visual.StartAnimation("RotationAngleInDegrees", rotate);
    }

    /// <summary>
    /// Deals a card visibly out of the bottom deck with a subtle upward arc into its rack slot.
    /// </summary>
    public static void DealFromDeck(
        UIElement visualElement,
        Vector3 deckDelta,
        float startScale,
        float targetAngle,
        TimeSpan delay)
    {
        if (!AnimationsEnabled)
        {
            ApplyRestPose(visualElement, targetAngle);
            return;
        }
        ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(visualElement);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);
        var duration = TimeSpan.FromMilliseconds(320);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0f);
        fade.InsertKeyFrame(0.25f, 1f, ease);
        fade.InsertKeyFrame(1, 1f);
        fade.Duration = duration;
        fade.DelayTime = delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var mid = new Vector3(deckDelta.X * 0.35f, Math.Min(deckDelta.Y * 0.25f, -26f), 0);
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, deckDelta);
        move.InsertKeyFrame(0.55f, mid, ease);
        move.InsertKeyFrame(1, Vector3.Zero, ease);
        move.Duration = duration;
        move.DelayTime = delay;
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(startScale, startScale, 1f));
        scale.InsertKeyFrame(1, Vector3.One, ease);
        scale.Duration = duration;
        scale.DelayTime = delay;
        scale.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var rotate = compositor.CreateScalarKeyFrameAnimation();
        rotate.InsertKeyFrame(0, 0f);
        rotate.InsertKeyFrame(1, targetAngle, ease);
        rotate.Duration = duration;
        rotate.DelayTime = delay;
        rotate.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
        visual.StartAnimation("Scale", scale);
        visual.StartAnimation("RotationAngleInDegrees", rotate);
    }

    /// <summary>
    /// Collects all cards currently on the rack downward into the bottom deck before reshuffling.
    /// </summary>
    public static void CollectToDeck(
        IReadOnlyList<(UIElement Visual, Vector3 DeckDelta, float EndScale)> items,
        Action onCompleted)
    {
        if (!AnimationsEnabled || items.Count == 0)
        {
            onCompleted();
            return;
        }
        var compositor = ElementCompositionPreview.GetElementVisual(items[0].Visual).Compositor;
        var ease = Ease(compositor);
        var step = StaggerStep(items.Count, TimeSpan.FromMilliseconds(16), CollectStaggerBudget);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        for (var i = 0; i < items.Count; i++)
        {
            var (element, deckDelta, endScale) = items[i];
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var delay = step * i;

            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, deckDelta, ease);
            move.Duration = CollectDuration;
            move.DelayTime = delay;

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(1, new Vector3(endScale, endScale, 1f), ease);
            scale.Duration = CollectDuration;
            scale.DelayTime = delay;

            var rotate = compositor.CreateScalarKeyFrameAnimation();
            rotate.InsertKeyFrame(1, 0f, ease);
            rotate.Duration = CollectDuration;
            rotate.DelayTime = delay;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0.85f, 0.9f);
            fade.InsertKeyFrame(1, 0f, ease);
            fade.Duration = CollectDuration;
            fade.DelayTime = delay;

            visual.StartAnimation("Translation", move);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("RotationAngleInDegrees", rotate);
            visual.StartAnimation("Opacity", fade);
        }

        batch.End();
        batch.Completed += (_, _) => onCompleted();
    }

    /// <summary>
    /// Briskly sweeps the current hand down off the rack before dealing the next hand from the deck.
    /// </summary>
    public static void SweepOffRack(IReadOnlyList<UIElement> visuals, float dropY, Action onCompleted)
    {
        if (!AnimationsEnabled || visuals.Count == 0)
        {
            onCompleted();
            return;
        }
        var compositor = ElementCompositionPreview.GetElementVisual(visuals[0]).Compositor;
        var ease = Ease(compositor);
        var duration = CrossfadeDuration;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        foreach (var element in visuals)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);

            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, new Vector3(0, dropY * 0.45f, 0), ease);
            move.Duration = duration;

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(1, new Vector3(0.94f, 0.94f, 1f), ease);
            scale.Duration = duration;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, 0f, ease);
            fade.Duration = duration;

            visual.StartAnimation("Translation", move);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", fade);
        }

        batch.End();
        batch.Completed += (_, _) => onCompleted();
    }

    /// <summary>
    /// Lifts a card smoothly under the pointer/focus, straightens its fan angle, and enlarges it.
    /// </summary>
    public static void HoverCard(
        UIElement visualElement,
        bool lifted,
        float riseY,
        float scaleFactor,
        float restAngle,
        Action? onSettled = null)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(visualElement);
        var targetMove = lifted ? new Vector3(0, -riseY, 0) : Vector3.Zero;
        var targetScale = lifted ? new Vector3(scaleFactor, scaleFactor, 1f) : Vector3.One;
        var targetAngle = lifted ? 0f : restAngle;

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Scale");
            visual.StopAnimation("RotationAngleInDegrees");
            visual.Properties.InsertVector3("Translation", targetMove);
            visual.Scale = targetScale;
            visual.RotationAngleInDegrees = targetAngle;
            if (!lifted)
                onSettled?.Invoke();
            return;
        }

        var compositor = visual.Compositor;
        var ease = lifted ? Decelerate(compositor) : Ease(compositor);
        var duration = lifted ? ReturnDuration : FlyDuration;

        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(1, targetMove, ease);
        move.Duration = duration;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1, targetScale, ease);
        scale.Duration = duration;

        var rotate = compositor.CreateScalarKeyFrameAnimation();
        rotate.InsertKeyFrame(1, targetAngle, ease);
        rotate.Duration = duration;

        if (!lifted && onSettled is not null)
        {
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Translation", move);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("RotationAngleInDegrees", rotate);
            batch.End();
            batch.Completed += (_, _) => onSettled();
        }
        else
        {
            visual.StartAnimation("Translation", move);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("RotationAngleInDegrees", rotate);
        }
    }

    /// <summary>
    /// Plays a quick draw-out beat upward before handing off to the detail zoom flight.
    /// </summary>
    public static void DrawOutCard(UIElement visualElement, float riseY, float scaleFactor, Action onCompleted)
    {
        if (!AnimationsEnabled)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
            var v = ElementCompositionPreview.GetElementVisual(visualElement);
            v.StopAnimation("Translation");
            v.StopAnimation("Scale");
            v.StopAnimation("RotationAngleInDegrees");
            v.Properties.InsertVector3("Translation", new Vector3(0, -riseY, 0));
            v.Scale = new Vector3(scaleFactor, scaleFactor, 1f);
            v.RotationAngleInDegrees = 0f;
            onCompleted();
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(visualElement, true);
        var visual = ElementCompositionPreview.GetElementVisual(visualElement);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(1, new Vector3(0, -riseY, 0), ease);
        move.Duration = DrawOutDuration;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1, new Vector3(scaleFactor, scaleFactor, 1f), ease);
        scale.Duration = DrawOutDuration;

        var rotate = compositor.CreateScalarKeyFrameAnimation();
        rotate.InsertKeyFrame(1, 0f, ease);
        rotate.Duration = DrawOutDuration;

        visual.StartAnimation("Translation", move);
        visual.StartAnimation("Scale", scale);
        visual.StartAnimation("RotationAngleInDegrees", rotate);
        batch.End();
        batch.Completed += (_, _) => onCompleted();
    }

    /// <summary>
    /// Animates the bottom draw deck: a brief recoil tap when dealing next hand,
    /// or a two-card riffle pulse when reshuffling.
    /// </summary>
    public static void PulseDeck(
        UIElement topCard,
        UIElement? secondCard,
        bool shuffleRiffle,
        Action? onCompleted = null)
    {
        if (!AnimationsEnabled)
        {
            onCompleted?.Invoke();
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(topCard, true);
        var topVisual = ElementCompositionPreview.GetElementVisual(topCard);
        var compositor = topVisual.Compositor;
        var ease = Decelerate(compositor);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        if (shuffleRiffle)
        {
            var topMove = compositor.CreateVector3KeyFrameAnimation();
            topMove.InsertKeyFrame(0, Vector3.Zero);
            topMove.InsertKeyFrame(0.45f, new Vector3(-14f, -3f, 0), ease);
            topMove.InsertKeyFrame(1, Vector3.Zero, ease);
            topMove.Duration = DeckPulseDuration;
            topVisual.StartAnimation("Translation", topMove);

            if (secondCard is not null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(secondCard, true);
                var secondVisual = ElementCompositionPreview.GetElementVisual(secondCard);
                var secondMove = compositor.CreateVector3KeyFrameAnimation();
                secondMove.InsertKeyFrame(0, Vector3.Zero);
                secondMove.InsertKeyFrame(0.45f, new Vector3(14f, 0f, 0), ease);
                secondMove.InsertKeyFrame(1, Vector3.Zero, ease);
                secondMove.Duration = DeckPulseDuration;
                secondVisual.StartAnimation("Translation", secondMove);
            }
        }
        else
        {
            var topMove = compositor.CreateVector3KeyFrameAnimation();
            topMove.InsertKeyFrame(0, Vector3.Zero);
            topMove.InsertKeyFrame(0.45f, new Vector3(0, 4f, 0), ease);
            topMove.InsertKeyFrame(1, Vector3.Zero, ease);
            topMove.Duration = TimeSpan.FromMilliseconds(130);

            var topScale = compositor.CreateVector3KeyFrameAnimation();
            topScale.InsertKeyFrame(0, Vector3.One);
            topScale.InsertKeyFrame(0.45f, new Vector3(0.97f, 0.97f, 1f), ease);
            topScale.InsertKeyFrame(1, Vector3.One, ease);
            topScale.Duration = TimeSpan.FromMilliseconds(130);

            topVisual.StartAnimation("Translation", topMove);
            topVisual.StartAnimation("Scale", topScale);
        }

        batch.End();
        if (onCompleted is not null)
            batch.Completed += (_, _) => onCompleted();
    }

    /// <summary>
    /// A card drawn up out of the holder under the pointer (<paramref name="up"/>
    /// true), or settling back into its slot. Goes from wherever it is, so a
    /// quick pass over several cards never jumps.
    /// </summary>
    public static void Lift(UIElement element, bool up, float rise)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var target = up ? new Vector3(0, -rise, 0) : Vector3.Zero;
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", target);
            return;
        }
        var compositor = visual.Compositor;
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(1, target, Ease(compositor));
        move.Duration = up ? ReturnDuration : FlyDuration;
        visual.StartAnimation("Translation", move);
    }

    public static void Reset(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Scale");
        visual.StopAnimation("Opacity");
        visual.Scale = Vector3.One;
        visual.Opacity = 1;
    }

    /// <summary>One picture giving way to the next in the same place: a quick fade up from dim.</summary>
    public static void Crossfade(UIElement element)
    {
        if (!AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.35f);
        fade.InsertKeyFrame(1, 1, Decelerate(visual.Compositor));
        fade.Duration = CrossfadeDuration;
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// Going into something: the new content grows out of <paramref name="origin"/>
    /// (in the element's own coordinates, e.g. the centre of the tile that was opened)
    /// while it fades in.
    /// </summary>
    public static void DrillIn(UIElement element, Vector2 origin)
    {
        if (!AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = Decelerate(compositor);
        visual.CenterPoint = new Vector3(origin, 0);

        var grow = compositor.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0, new Vector3(0.85f, 0.85f, 1));
        grow.InsertKeyFrame(1, Vector3.One, ease);
        grow.Duration = FlyDuration;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = FlyDuration;

        visual.StartAnimation("Scale", grow);
        visual.StartAnimation("Opacity", fade);
    }
}
