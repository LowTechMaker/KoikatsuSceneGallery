namespace KoikatsuSceneGallery.Helpers;

/// <summary>What a tile does with its picture and its placeholder after a step.</summary>
public enum ThumbnailRevealStep
{
    /// <summary>Nothing: the step was for a picture the tile no longer shows.</summary>
    None,
    /// <summary>The placeholder (a rounded grey skeleton), the picture hidden.</summary>
    ShowPlaceholder,
    /// <summary>The picture at once, no fade, the placeholder gone.</summary>
    ShowNow,
    /// <summary>The picture fading in over <see cref="ThumbnailRevealTracker.FadeDuration"/>, then the placeholder gone.</summary>
    FadeIn,
}

/// <summary>
/// One gallery tile's picture, as an album shows it (user request 2026-12-03): a
/// thumbnail already decoded shows at once with no fade; one still being read or
/// decoded shows a skeleton until it is ready, then fades in. Each picture bound
/// gets a new generation, so a decode that finishes after the tile was recycled for
/// another card (or bound to another picture) is ignored rather than revealing the
/// wrong one. Pure .NET for tests; the UI side is <c>Controls/ThumbnailReveal</c>.
/// </summary>
public sealed class ThumbnailRevealTracker
{
    /// <summary>How long a picture that arrives late takes to fade in.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(140);

    /// <summary>Changes with every picture bound and every release; a callback carries the one it was made for.</summary>
    public int Generation { get; private set; }

    /// <summary>A picture is bound and still being decoded.</summary>
    public bool IsPending { get; private set; }

    /// <summary>
    /// The tile is bound to a picture (<paramref name="hasPicture"/>), already decoded
    /// or not (<paramref name="decoded"/>). No picture, or one not decoded yet, shows
    /// the placeholder; a decoded one shows at once.
    /// </summary>
    public ThumbnailRevealStep Bind(bool hasPicture, bool decoded)
    {
        Generation++;
        IsPending = hasPicture && !decoded;
        return hasPicture && decoded ? ThumbnailRevealStep.ShowNow : ThumbnailRevealStep.ShowPlaceholder;
    }

    /// <summary>
    /// The picture bound at <paramref name="generation"/> finished decoding. It fades in,
    /// or shows at once with the system's animations off; a stale one does nothing.
    /// </summary>
    public ThumbnailRevealStep Opened(int generation, bool animationsEnabled)
    {
        if (generation != Generation || !IsPending) return ThumbnailRevealStep.None;
        IsPending = false;
        return animationsEnabled ? ThumbnailRevealStep.FadeIn : ThumbnailRevealStep.ShowNow;
    }

    /// <summary>The picture bound at <paramref name="generation"/> could not be decoded: the placeholder stays.</summary>
    public ThumbnailRevealStep Failed(int generation)
    {
        if (generation != Generation || !IsPending) return ThumbnailRevealStep.None;
        IsPending = false;
        return ThumbnailRevealStep.ShowPlaceholder;
    }

    /// <summary>The tile was recycled or unloaded: whatever is still decoding for it no longer counts.</summary>
    public void Release()
    {
        Generation++;
        IsPending = false;
    }
}
