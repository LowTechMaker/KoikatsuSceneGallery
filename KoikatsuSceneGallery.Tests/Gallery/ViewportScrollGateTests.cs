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
}
