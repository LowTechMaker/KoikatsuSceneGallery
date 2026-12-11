namespace KoikatsuSceneGallery.Helpers;

public readonly record struct ScrollObservation(
    bool IsScrolling,
    bool IsLargeJump,
    bool ShouldArmSettleTimer,
    bool ShouldRequestVisibleImmediately = false);

/// <summary>
/// Tracks ScrollViewer viewport changes to suppress disk-backed thumbnail work
/// during fast scrolling or large scrollbar jumps until the viewport settles,
/// while allowing programmatic scroll restores to trigger immediate visible loading.
/// </summary>
public sealed class ViewportScrollGate
{
    public const long DefaultProgrammaticWindowMs = 400;

    private readonly double _largeJumpViewportFactor;
    private readonly double _fallbackLargeJumpPixels;
    private readonly double _fastScrollVelocityPxPerMs;
    private readonly long _velocityWindowMs;

    private bool _hasSample;
    private double _lastOffset;
    private long _lastTimestampMs;
    private bool _isScrolling;
    private bool _pendingSettle;
    private bool _programmaticActive;
    private double? _programmaticTargetOffset;
    private long _programmaticStartedMs;
    private long _programmaticWindowMs = DefaultProgrammaticWindowMs;

    public ViewportScrollGate(
        double largeJumpViewportFactor = 1.5,
        double fallbackLargeJumpPixels = 800.0,
        double fastScrollVelocityPxPerMs = 1.8,
        long velocityWindowMs = 250)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(largeJumpViewportFactor, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(fallbackLargeJumpPixels, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(fastScrollVelocityPxPerMs, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(velocityWindowMs, 0);

        _largeJumpViewportFactor = largeJumpViewportFactor;
        _fallbackLargeJumpPixels = fallbackLargeJumpPixels;
        _fastScrollVelocityPxPerMs = fastScrollVelocityPxPerMs;
        _velocityWindowMs = velocityWindowMs;
    }

    public bool IsScrolling => _isScrolling;
    public bool IsProgrammaticRestoreActive => _programmaticActive;

    public void BeginProgrammaticScroll(
        double? targetOffset,
        long nowMs,
        long windowMs = DefaultProgrammaticWindowMs)
    {
        _isScrolling = false;
        _pendingSettle = false;
        _programmaticActive = true;
        _programmaticTargetOffset = targetOffset is { } v && double.IsFinite(v)
            ? Math.Max(0, v)
            : null;
        _programmaticStartedMs = nowMs;
        _programmaticWindowMs = Math.Max(1, windowMs);
    }

    public ScrollObservation OnViewChanged(
        double verticalOffset,
        double viewportHeight,
        bool isIntermediate,
        long nowMs,
        double scrollableHeight = double.NaN)
    {
        if (!double.IsFinite(verticalOffset))
            return new ScrollObservation(_isScrolling, false, false);

        if (_programmaticActive)
        {
            var withinWindow = nowMs >= _programmaticStartedMs
                && (nowMs - _programmaticStartedMs) <= _programmaticWindowMs;
            if (!withinWindow || isIntermediate)
            {
                _programmaticActive = false;
                _programmaticTargetOffset = null;
            }
            else
            {
                _hasSample = true;
                _lastOffset = verticalOffset;
                _lastTimestampMs = nowMs;
                _isScrolling = false;
                _pendingSettle = false;

                // Within half a viewport of the target the rows that will load are
                // the target's rows. "Anywhere past the top" was too loose: a small
                // layout settle on the way to a deep restore counted as arrival, so
                // the wrong rows were requested and then cancelled by the real jump.
                // A target past the end (the window got narrower, the list shorter)
                // is reached at the end.
                var reachedTarget = _programmaticTargetOffset is null
                    || Math.Abs(verticalOffset - _programmaticTargetOffset.Value)
                        <= ArrivalTolerance(viewportHeight)
                    || (double.IsFinite(scrollableHeight)
                        && _programmaticTargetOffset.Value > scrollableHeight
                        && verticalOffset >= scrollableHeight - 2.0);
                if (reachedTarget)
                {
                    _programmaticActive = false;
                    _programmaticTargetOffset = null;
                }

                return new ScrollObservation(
                    IsScrolling: false,
                    IsLargeJump: false,
                    ShouldArmSettleTimer: false,
                    ShouldRequestVisibleImmediately: reachedTarget);
            }
        }

        var delta = _hasSample ? Math.Abs(verticalOffset - _lastOffset) : 0.0;
        var dtMs = _hasSample ? Math.Max(1L, nowMs - _lastTimestampMs) : long.MaxValue;
        var jumpThreshold = viewportHeight > 0 && double.IsFinite(viewportHeight)
            ? viewportHeight * _largeJumpViewportFactor
            : _fallbackLargeJumpPixels;
        var isLargeJump = _hasSample && delta >= jumpThreshold;
        var isFastScroll = _hasSample
            && delta > 0
            && dtMs <= _velocityWindowMs
            && (delta / dtMs) >= _fastScrollVelocityPxPerMs;

        _hasSample = true;
        _lastOffset = verticalOffset;
        _lastTimestampMs = nowMs;

        if (isIntermediate || isLargeJump || isFastScroll)
        {
            _isScrolling = true;
            _pendingSettle = true;
            return new ScrollObservation(IsScrolling: true, IsLargeJump: isLargeJump, ShouldArmSettleTimer: true);
        }

        if (_isScrolling)
        {
            _pendingSettle = true;
            return new ScrollObservation(IsScrolling: true, IsLargeJump: false, ShouldArmSettleTimer: true);
        }

        if (delta > 0)
        {
            _pendingSettle = true;
            return new ScrollObservation(IsScrolling: false, IsLargeJump: false, ShouldArmSettleTimer: true);
        }

        return new ScrollObservation(IsScrolling: false, IsLargeJump: false, ShouldArmSettleTimer: false);
    }

    /// <summary>Half the viewport; 2px when the viewport height is not known yet.</summary>
    private static double ArrivalTolerance(double viewportHeight) =>
        viewportHeight > 0 && double.IsFinite(viewportHeight)
            ? Math.Max(2.0, viewportHeight / 2)
            : 2.0;

    public bool OnSettled()
    {
        var hadWork = _isScrolling || _pendingSettle;
        _isScrolling = false;
        _pendingSettle = false;
        return hadWork;
    }

    public void Reset(double initialOffset = double.NaN)
    {
        _isScrolling = false;
        _pendingSettle = false;
        _programmaticActive = false;
        _programmaticTargetOffset = null;
        if (double.IsFinite(initialOffset))
        {
            _hasSample = true;
            _lastOffset = initialOffset;
            _lastTimestampMs = 0;
        }
        else
        {
            _hasSample = false;
            _lastOffset = 0;
            _lastTimestampMs = 0;
        }
    }
}
