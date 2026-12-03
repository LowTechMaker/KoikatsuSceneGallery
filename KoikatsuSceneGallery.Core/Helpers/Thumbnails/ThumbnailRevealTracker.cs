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
    /// <summary>
    /// The picture fading in over <see cref="ThumbnailRevealTracker.FadeDuration"/> on
    /// top of the placeholder, which goes only once the fade is done
    /// (<see cref="ThumbnailRevealTracker.FadeCompleted"/>).
    /// </summary>
    FadeIn,
}

/// <summary>
/// One gallery tile's picture, as an album shows it (user request 2026-12-03): a
/// thumbnail already decoded shows at once with no fade; one still being read or
/// decoded shows a skeleton until it is ready, then fades in over it. Each picture
/// bound gets a new generation, so a decode or a fade that finishes after the tile was
/// recycled for another card (or bound to another picture) is ignored rather than
/// revealing the wrong one. Pure .NET for tests; the UI side is <c>Controls/ThumbnailReveal</c>.
/// </summary>
/// <remarks>
/// A tile starts released, and is released again when it is unloaded or recycled:
/// only then does its next <c>Loaded</c> bind its picture again
/// (<see cref="NeedsBindOnLoad"/>). A <c>Loaded</c> for a tile still bound changes
/// nothing, so it can neither cut a fade short nor wait again on a bitmap that failed.
/// </remarks>
public sealed class ThumbnailRevealTracker
{
    /// <summary>How long a picture that arrives late takes to fade in.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(140);

    /// <summary>Changes with every picture bound and every release; a callback carries the one it was made for.</summary>
    public int Generation { get; private set; }

    /// <summary>A picture is bound and still being decoded.</summary>
    public bool IsPending { get; private set; }

    /// <summary>Nothing is bound: never yet, or unloaded or recycled since.</summary>
    public bool IsReleased { get; private set; } = true;

    /// <summary>The picture is shown (at once, or fading in).</summary>
    public bool IsRevealed { get; private set; }

    /// <summary>The picture is fading in over the placeholder, which is still up.</summary>
    public bool IsFading { get; private set; }

    /// <summary>The bound picture failed to decode; the placeholder stays and nothing is waited on.</summary>
    public bool HasFailed { get; private set; }

    /// <summary>Whether a <c>Loaded</c> must bind the picture again: only after a release.</summary>
    public bool NeedsBindOnLoad => IsReleased;

    /// <summary>
    /// Whether the placeholder should show: until the picture is revealed, and during
    /// its fade (it goes when the fade is done).
    /// </summary>
    public bool PlaceholderVisible => !IsRevealed || IsFading;

    /// <summary>
    /// The tile is bound to a picture (<paramref name="hasPicture"/>), already decoded
    /// or not (<paramref name="decoded"/>), or one already known to have failed
    /// (<paramref name="knownFailed"/>, never waited on again). No picture, a failed one
    /// or one not decoded yet shows the placeholder; a decoded one shows at once.
    /// </summary>
    public ThumbnailRevealStep Bind(bool hasPicture, bool decoded, bool knownFailed = false)
    {
        Generation++;
        IsReleased = false;
        IsFading = false;
        HasFailed = hasPicture && knownFailed;
        IsRevealed = hasPicture && decoded && !knownFailed;
        IsPending = hasPicture && !decoded && !knownFailed;
        return IsRevealed ? ThumbnailRevealStep.ShowNow : ThumbnailRevealStep.ShowPlaceholder;
    }

    /// <summary>
    /// The picture bound at <paramref name="generation"/> finished decoding. It fades in,
    /// or shows at once with the system's animations off; a stale one does nothing.
    /// </summary>
    public ThumbnailRevealStep Opened(int generation, bool animationsEnabled)
    {
        if (generation != Generation || !IsPending) return ThumbnailRevealStep.None;
        IsPending = false;
        IsRevealed = true;
        IsFading = animationsEnabled;
        return animationsEnabled ? ThumbnailRevealStep.FadeIn : ThumbnailRevealStep.ShowNow;
    }

    /// <summary>
    /// The fade started at <paramref name="generation"/> is done: true when the
    /// placeholder may go now, false for a fade the tile has moved on from.
    /// </summary>
    public bool FadeCompleted(int generation)
    {
        if (generation != Generation || !IsFading) return false;
        IsFading = false;
        return true;
    }

    /// <summary>The picture bound at <paramref name="generation"/> could not be decoded: the placeholder stays.</summary>
    public ThumbnailRevealStep Failed(int generation)
    {
        if (generation != Generation || !IsPending) return ThumbnailRevealStep.None;
        IsPending = false;
        HasFailed = true;
        return ThumbnailRevealStep.ShowPlaceholder;
    }

    /// <summary>The tile was recycled or unloaded: whatever is still decoding or fading for it no longer counts.</summary>
    public void Release()
    {
        Generation++;
        IsReleased = true;
        IsPending = false;
        IsRevealed = false;
        IsFading = false;
        HasFailed = false;
    }
}
