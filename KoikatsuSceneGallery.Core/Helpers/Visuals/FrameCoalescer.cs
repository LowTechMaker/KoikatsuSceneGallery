namespace KoikatsuSceneGallery.Helpers;

/// <summary>What a frame callback should do after asking <see cref="FrameCoalescer{T}"/>.</summary>
public enum FrameStep
{
    /// <summary>A new value arrived since the last frame: apply it once.</summary>
    Apply,
    /// <summary>Nothing new for a whole frame: stop listening for frames.</summary>
    Unsubscribe,
}

/// <summary>
/// Folds a stream of input (a 1000 Hz mouse sends several moves per display frame)
/// into at most one application per frame, with the newest value. Not thread-safe:
/// post and take on the UI thread. The host listens for frames only while
/// <see cref="IsListening"/>, so an idle surface costs nothing per frame.
/// </summary>
public sealed class FrameCoalescer<T>
{
    private T _latest = default!;
    private bool _dirty;

    public bool IsListening { get; private set; }

    public bool IsDirty => _dirty;

    /// <summary>
    /// Records the newest value. Returns true exactly when the caller must start
    /// listening for frames (it was not already).
    /// </summary>
    public bool Post(T value)
    {
        _latest = value;
        _dirty = true;
        if (IsListening)
            return false;
        IsListening = true;
        return true;
    }

    /// <summary>
    /// Called once per frame while listening. <see cref="FrameStep.Apply"/> hands out
    /// the newest value once; a frame with nothing new ends the listening.
    /// </summary>
    public FrameStep OnFrame(out T value)
    {
        if (_dirty)
        {
            _dirty = false;
            value = _latest;
            return FrameStep.Apply;
        }

        value = default!;
        IsListening = false;
        return FrameStep.Unsubscribe;
    }

    /// <summary>
    /// Takes a value not yet applied, for a final apply outside the frame loop (the
    /// pointer was released between frames). Listening is left to the next frame.
    /// </summary>
    public bool TryFlush(out T value)
    {
        if (!_dirty)
        {
            value = default!;
            return false;
        }

        _dirty = false;
        value = _latest;
        return true;
    }

    /// <summary>
    /// Drops any pending value and stops listening. Returns whether the caller was
    /// listening and must unsubscribe now.
    /// </summary>
    public bool Reset()
    {
        _dirty = false;
        _latest = default!;
        var wasListening = IsListening;
        IsListening = false;
        return wasListening;
    }
}

/// <summary>
/// How much queued UI work one display frame may take: at least one item so the
/// queue always moves, then more while under both the item cap and the time budget.
/// At 144 Hz a frame is 6.9 ms; the budget leaves most of it to layout and input.
/// </summary>
public readonly record struct FrameWorkBudget(int MaxItems, TimeSpan Budget)
{
    public bool ShouldContinue(int doneThisFrame, TimeSpan elapsed) =>
        doneThisFrame == 0 || (doneThisFrame < MaxItems && elapsed < Budget);
}
