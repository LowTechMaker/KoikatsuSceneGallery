namespace KoikatsuSceneGallery.Helpers;

public readonly record struct ScrollObservation(
    bool IsScrolling,
    bool IsLargeJump,
    bool ShouldArmSettleTimer);

/// <summary>
/// Tracks ScrollViewer viewport changes to suppress disk-backed thumbnail work
/// during fast scrolling or large scrollbar jumps until the viewport settles.
/// </summary>
public sealed class ViewportScrollGate
{
    private readonly double _largeJumpViewportFactor;
    private readonly double _fallbackLargeJumpPixels;
    private readonly double _fastScrollVelocityPxPerMs;
    private readonly long _velocityWindowMs;

    private bool _hasSample;
    private double _lastOffset;
    private long _lastTimestampMs;
    private bool _isScrolling;
    private bool _pendingSettle;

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

    public ScrollObservation OnViewChanged(
        double verticalOffset,
        double viewportHeight,
        bool isIntermediate,
        long nowMs)
    {
        if (!double.IsFinite(verticalOffset))
            return new ScrollObservation(_isScrolling, false, false);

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
