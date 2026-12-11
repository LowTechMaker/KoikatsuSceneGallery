using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Gallery;

public sealed class ViewportScrollGateTests
{
    [Fact]
    public void IntermediateScrollMarksScrollingAndArmsSettle()
    {
        var gate = new ViewportScrollGate();

        var first = gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: false, nowMs: 100);
        Assert.False(first.IsScrolling);
        Assert.False(first.IsLargeJump);
        Assert.False(first.ShouldArmSettleTimer);

        var drag = gate.OnViewChanged(verticalOffset: 120, viewportHeight: 800, isIntermediate: true, nowMs: 130);
        Assert.True(drag.IsScrolling);
        Assert.False(drag.IsLargeJump);
        Assert.True(drag.ShouldArmSettleTimer);
        Assert.True(gate.IsScrolling);
    }

    [Fact]
    public void LargeJumpFlagsLargeJumpAndKeepsScrollingUntilSettled()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 100, viewportHeight: 800, isIntermediate: false, nowMs: 100);

        // Delta = 1600 >= 800 * 1.5 (1200): track click / thumb jump.
        var jump = gate.OnViewChanged(verticalOffset: 1700, viewportHeight: 800, isIntermediate: false, nowMs: 2000);
        Assert.True(jump.IsScrolling);
        Assert.True(jump.IsLargeJump);
        Assert.True(jump.ShouldArmSettleTimer);
        Assert.True(gate.IsScrolling);

        var trailing = gate.OnViewChanged(verticalOffset: 1720, viewportHeight: 800, isIntermediate: false, nowMs: 2050);
        Assert.True(trailing.IsScrolling);
        Assert.False(trailing.IsLargeJump);
        Assert.True(trailing.ShouldArmSettleTimer);

        Assert.True(gate.OnSettled());
        Assert.False(gate.IsScrolling);
    }

    [Fact]
    public void FastVelocityScrollFlagsScrollingEvenWithoutIntermediate()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 200, viewportHeight: 1000, isIntermediate: false, nowMs: 1000);

        // 500 px in 100 ms = 5.0 px/ms >= 1.8 px/ms, while below 1.5x viewport (1500 px).
        var fast = gate.OnViewChanged(verticalOffset: 700, viewportHeight: 1000, isIntermediate: false, nowMs: 1100);
        Assert.True(fast.IsScrolling);
        Assert.False(fast.IsLargeJump);
        Assert.True(fast.ShouldArmSettleTimer);
    }

    [Fact]
    public void SmallIdleStepDoesNotMarkScrollingButStillArmsSettle()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 100, viewportHeight: 800, isIntermediate: false, nowMs: 1000);

        // Small wheel step after a long pause (1000 ms later, 120 px).
        var step = gate.OnViewChanged(verticalOffset: 220, viewportHeight: 800, isIntermediate: false, nowMs: 2000);
        Assert.False(step.IsScrolling);
        Assert.False(step.IsLargeJump);
        Assert.True(step.ShouldArmSettleTimer);
    }

    [Fact]
    public void OnSettledClearsScrollingAndIsIdempotent()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: false, nowMs: 10);
        gate.OnViewChanged(verticalOffset: 300, viewportHeight: 800, isIntermediate: true, nowMs: 30);

        Assert.True(gate.OnSettled());
        Assert.False(gate.IsScrolling);
        Assert.False(gate.OnSettled());
    }

    [Fact]
    public void ResetClearsPriorSampleAndScrollingState()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: true, nowMs: 10);
        Assert.True(gate.IsScrolling);

        gate.Reset(initialOffset: 5000);
        Assert.False(gate.IsScrolling);

        // Same offset as reset initial value should neither jump nor scroll.
        var obs = gate.OnViewChanged(verticalOffset: 5000, viewportHeight: 800, isIntermediate: false, nowMs: 100);
        Assert.False(obs.IsScrolling);
        Assert.False(obs.IsLargeJump);
        Assert.False(obs.ShouldArmSettleTimer);
    }

    [Fact]
    public void ProgrammaticScrollSkipsLargeJumpAndRequestsVisibleImmediately()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: false, nowMs: 100);

        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);
        Assert.True(gate.IsProgrammaticRestoreActive);

        var restored = gate.OnViewChanged(verticalOffset: 5000, viewportHeight: 800, isIntermediate: false, nowMs: 250);
        Assert.False(restored.IsScrolling);
        Assert.False(restored.IsLargeJump);
        Assert.False(restored.ShouldArmSettleTimer);
        Assert.True(restored.ShouldRequestVisibleImmediately);
        Assert.False(gate.IsProgrammaticRestoreActive);

        // A later user scrollbar jump behaves normally.
        var userJump = gate.OnViewChanged(verticalOffset: 500, viewportHeight: 800, isIntermediate: false, nowMs: 1000);
        Assert.True(userJump.IsScrolling);
        Assert.True(userJump.IsLargeJump);
        Assert.True(userJump.ShouldArmSettleTimer);
        Assert.False(userJump.ShouldRequestVisibleImmediately);
    }

    [Fact]
    public void ProgrammaticScrollIgnoresTransientZeroResetBeforeTargetRestore()
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);

        var transientZero = gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: false, nowMs: 220);
        Assert.False(transientZero.IsScrolling);
        Assert.False(transientZero.IsLargeJump);
        Assert.False(transientZero.ShouldArmSettleTimer);
        Assert.False(transientZero.ShouldRequestVisibleImmediately);
        Assert.True(gate.IsProgrammaticRestoreActive);

        var restored = gate.OnViewChanged(verticalOffset: 5000, viewportHeight: 800, isIntermediate: false, nowMs: 240);
        Assert.True(restored.ShouldRequestVisibleImmediately);
        Assert.False(gate.IsProgrammaticRestoreActive);
    }

    [Fact]
    public void ProgrammaticScrollAcceptsClampedNonZeroLanding()
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);

        // E.g. window resized narrower/wider while on another tab, so max offset clamped to 4200.
        var clamped = gate.OnViewChanged(
            verticalOffset: 4200, viewportHeight: 800, isIntermediate: false, nowMs: 250, scrollableHeight: 4200);
        Assert.False(clamped.IsScrolling);
        Assert.False(clamped.IsLargeJump);
        Assert.False(clamped.ShouldArmSettleTimer);
        Assert.True(clamped.ShouldRequestVisibleImmediately);
        Assert.False(gate.IsProgrammaticRestoreActive);
    }

    [Fact]
    public void ProgrammaticScrollIgnoresSmallLayoutSettleOnTheWayToADeepTarget()
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 50000, nowMs: 200);

        // Layout anchoring nudges the viewport before the restore lands: not arrival.
        var settle = gate.OnViewChanged(
            verticalOffset: 120, viewportHeight: 800, isIntermediate: false, nowMs: 210, scrollableHeight: 90000);
        Assert.False(settle.ShouldRequestVisibleImmediately);
        Assert.False(settle.IsScrolling);
        Assert.False(settle.ShouldArmSettleTimer);
        Assert.True(gate.IsProgrammaticRestoreActive);

        var landed = gate.OnViewChanged(
            verticalOffset: 50000, viewportHeight: 800, isIntermediate: false, nowMs: 230, scrollableHeight: 90000);
        Assert.True(landed.ShouldRequestVisibleImmediately);
        Assert.False(landed.IsLargeJump);
        Assert.False(gate.IsProgrammaticRestoreActive);
    }

    [Theory]
    [InlineData(4600, true)]   // 400px off: half of an 800px viewport
    [InlineData(4599, false)]  // just over half a viewport away
    [InlineData(5399, true)]
    public void ProgrammaticArrivalToleranceIsHalfTheViewport(double offset, bool arrived)
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);

        var observation = gate.OnViewChanged(
            verticalOffset: offset, viewportHeight: 800, isIntermediate: false, nowMs: 220, scrollableHeight: 90000);
        Assert.Equal(arrived, observation.ShouldRequestVisibleImmediately);
        Assert.Equal(!arrived, gate.IsProgrammaticRestoreActive);
    }

    [Fact]
    public void ProgrammaticArrivalFallsBackToTwoPixelsWithoutAViewportHeight()
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);

        Assert.False(gate.OnViewChanged(4990, viewportHeight: 0, isIntermediate: false, nowMs: 210).ShouldRequestVisibleImmediately);
        Assert.True(gate.OnViewChanged(4999, viewportHeight: 0, isIntermediate: false, nowMs: 220).ShouldRequestVisibleImmediately);
    }

    [Fact]
    public void ProgrammaticScrollExpiresAfterWindowAndFallsBackToLargeJump()
    {
        var gate = new ViewportScrollGate();
        gate.OnViewChanged(verticalOffset: 0, viewportHeight: 800, isIntermediate: false, nowMs: 100);
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200, windowMs: 400);

        var expired = gate.OnViewChanged(verticalOffset: 5000, viewportHeight: 800, isIntermediate: false, nowMs: 700);
        Assert.False(gate.IsProgrammaticRestoreActive);
        Assert.True(expired.IsScrolling);
        Assert.True(expired.IsLargeJump);
        Assert.True(expired.ShouldArmSettleTimer);
        Assert.False(expired.ShouldRequestVisibleImmediately);
    }

    [Fact]
    public void ProgrammaticScrollCancelledByIntermediateUserDrag()
    {
        var gate = new ViewportScrollGate();
        gate.BeginProgrammaticScroll(targetOffset: 5000, nowMs: 200);

        var drag = gate.OnViewChanged(verticalOffset: 300, viewportHeight: 800, isIntermediate: true, nowMs: 230);
        Assert.False(gate.IsProgrammaticRestoreActive);
        Assert.True(drag.IsScrolling);
        Assert.True(drag.ShouldArmSettleTimer);
        Assert.False(drag.ShouldRequestVisibleImmediately);
    }
}
