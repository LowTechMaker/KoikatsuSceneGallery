using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class FrameCoalescerTests
{
    [Fact]
    public void BurstOfMovesWithinOneFrameAppliesOnceWithTheNewest()
    {
        var frames = new FrameCoalescer<int>();
        var subscribeRequests = 0;

        // A 1000 Hz mouse: eight moves before the next 144 Hz frame.
        for (var x = 1; x <= 8; x++)
        {
            if (frames.Post(x))
                subscribeRequests++;
        }

        Assert.Equal(1, subscribeRequests);
        Assert.True(frames.IsListening);
        Assert.Equal(FrameStep.Apply, frames.OnFrame(out var applied));
        Assert.Equal(8, applied);

        // Nothing new for a whole frame: stop listening.
        Assert.Equal(FrameStep.Unsubscribe, frames.OnFrame(out _));
        Assert.False(frames.IsListening);
    }

    [Fact]
    public void MovesAcrossFramesApplyOncePerFrameAndResubscribeAfterIdle()
    {
        var frames = new FrameCoalescer<int>();
        Assert.True(frames.Post(1));
        Assert.Equal(FrameStep.Apply, frames.OnFrame(out var first));
        Assert.Equal(1, first);

        // Still listening: a move during the next frame needs no new subscription.
        Assert.False(frames.Post(2));
        Assert.False(frames.Post(3));
        Assert.Equal(FrameStep.Apply, frames.OnFrame(out var second));
        Assert.Equal(3, second);

        Assert.Equal(FrameStep.Unsubscribe, frames.OnFrame(out _));
        Assert.True(frames.Post(4));
    }

    [Fact]
    public void FlushAppliesThePendingValueOnceAndTheFrameThenFindsNothing()
    {
        var frames = new FrameCoalescer<int>();
        frames.Post(5);

        Assert.True(frames.TryFlush(out var flushed));
        Assert.Equal(5, flushed);
        Assert.False(frames.TryFlush(out _));
        Assert.Equal(FrameStep.Unsubscribe, frames.OnFrame(out _));
    }

    [Fact]
    public void ResetDropsThePendingValueAndReportsWhetherToUnsubscribe()
    {
        var frames = new FrameCoalescer<int>();
        Assert.False(frames.Reset());

        frames.Post(7);
        Assert.True(frames.Reset());
        Assert.False(frames.IsListening);
        Assert.False(frames.IsDirty);
        Assert.False(frames.TryFlush(out _));
        // The next move subscribes again from scratch.
        Assert.True(frames.Post(8));
    }

    [Theory]
    [InlineData(0, 50.0, true)]   // the first item always goes, however slow
    [InlineData(3, 1.0, true)]
    [InlineData(3, 2.0, false)]   // budget spent
    [InlineData(8, 0.1, false)]   // item cap reached
    [InlineData(7, 1.9, true)]
    public void FrameWorkBudgetTakesAtLeastOneThenStopsAtTheCapOrTheBudget(int done, double elapsedMs, bool expected)
    {
        var budget = new FrameWorkBudget(MaxItems: 8, Budget: TimeSpan.FromMilliseconds(2));
        Assert.Equal(expected, budget.ShouldContinue(done, TimeSpan.FromMilliseconds(elapsedMs)));
    }
}
