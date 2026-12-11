using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class AsyncDebouncedSaverTests
{
    [Fact]
    public async Task CoalescesRapidSchedulesIntoSinglePersistCall()
    {
        var calls = 0;
        var persisted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var saver = new AsyncDebouncedSaver(
            _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    persisted.TrySetResult();
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(40));

        for (var i = 0; i < 10; i++)
            saver.Schedule();

        await persisted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);

        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task FlushAsyncRunsImmediatelyWithoutWaitingForDebounceDelay()
    {
        var calls = 0;
        using var saver = new AsyncDebouncedSaver(
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            },
            TimeSpan.FromSeconds(30));

        saver.Schedule();
        await saver.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task FlushAsyncWaitsForInFlightPersistAndDrainsDirtiedDuringSave()
    {
        var calls = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var saver = new AsyncDebouncedSaver(
            async _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.ConfigureAwait(false);
                }
            },
            TimeSpan.FromMilliseconds(10));

        saver.Schedule();
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        saver.Schedule();
        var flushTask = saver.FlushAsync();
        Assert.False(flushTask.IsCompleted);

        releaseFirst.TrySetResult();
        await flushTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task FlushAsyncWhenIdleDoesNotInvokePersist()
    {
        var calls = 0;
        using var saver = new AsyncDebouncedSaver(
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(10));

        await saver.FlushAsync();

        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task BackgroundErrorIsReportedToCallbackWithoutBreakingSubsequentSaves()
    {
        var calls = 0;
        var errors = new List<Exception>();
        using var saver = new AsyncDebouncedSaver(
            _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    throw new IOException("disk hiccup");
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(10),
            ex =>
            {
                lock (errors) errors.Add(ex);
            });

        saver.Schedule();
        await saver.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        saver.Schedule();
        await saver.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Volatile.Read(ref calls));
        var reported = Assert.Single(errors);
        Assert.IsType<IOException>(reported);
    }

    [Fact]
    public async Task DisposeIsIdempotentAndIgnoresSubsequentSchedules()
    {
        var calls = 0;
        var saver = new AsyncDebouncedSaver(
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(10));

        saver.Dispose();
        saver.Dispose();
        saver.Schedule();
        await saver.FlushNowAsync();
        await Task.Delay(50);

        Assert.Equal(0, Volatile.Read(ref calls));
    }
}
