using System.Runtime.InteropServices;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class DialogGateTests
{
    [Fact]
    public async Task SerializesConcurrentCallsInOrder()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);
        var events = new List<string>();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = gate.RunAsync<int>(async _ =>
        {
            Assert.True(gate.IsDialogOpen);
            events.Add("enter-1");
            firstEntered.SetResult();
            await releaseFirst.Task;
            events.Add("exit-1");
            return 1;
        }, "Test.First");

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = gate.RunAsync<int>(_ =>
        {
            events.Add("enter-2");
            events.Add("exit-2");
            return Task.FromResult<int?>(2);
        }, "Test.Second");

        await Task.Delay(30);
        Assert.Equal(["enter-1"], events);

        releaseFirst.SetResult();

        Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["enter-1", "exit-1", "enter-2", "exit-2"], events);
        Assert.False(gate.IsDialogOpen);
        Assert.Empty(logger.Errors);
    }

    [Fact]
    public async Task RejectsReentrantCallInsideActiveDialogScopeAndLogs()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);

        var outerResult = await gate.RunAsync<int>(async _ =>
        {
            var innerResult = await gate.RunAsync<int>(_ => Task.FromResult<int?>(99), "Test.Inner");
            Assert.Null(innerResult);
            return 42;
        }, "Test.Outer");

        Assert.Equal(42, outerResult);
        var error = Assert.Single(logger.Errors);
        Assert.Equal("Test.Inner.Reentrancy", error.Operation);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.False(gate.IsDialogOpen);
    }

    [Fact]
    public async Task CatchesComExceptionLogsAndReleasesGate()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);

        var failed = await gate.RunAsync<int>(_ => throw new COMException("Async operation was started twice.", unchecked((int)0x80000019)), "Test.Boom");

        Assert.Null(failed);
        Assert.False(gate.IsDialogOpen);
        var error = Assert.Single(logger.Errors);
        Assert.Equal("Test.Boom", error.Operation);
        Assert.IsType<COMException>(error.Exception);

        var next = await gate.RunAsync<int>(_ => Task.FromResult<int?>(7), "Test.AfterBoom");
        Assert.Equal(7, next);
    }

    [Fact]
    public async Task HonorsCancellationWhileWaitingInQueue()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = gate.RunAsync<int>(async _ =>
        {
            firstEntered.SetResult();
            await releaseFirst.Task;
            return 1;
        }, "Test.First");

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var secondInvoked = false;
        var second = gate.RunAsync<int>(_ =>
        {
            secondInvoked = true;
            return Task.FromResult<int?>(2);
        }, "Test.Queued", cts.Token);

        cts.Cancel();
        Assert.Null(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(secondInvoked);

        releaseFirst.SetResult();
        Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(logger.Errors);
    }

    [Fact]
    public async Task HonorsCancellationWhileActive()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = gate.RunAsync<int>(async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 1;
        }, "Test.Active", cts.Token);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        Assert.Null(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(gate.IsDialogOpen);
        Assert.Empty(logger.Errors);
    }

    [Fact]
    public async Task PreservesSynchronizationContextAcrossGateWait()
    {
        var logger = new RecordingLogger();
        using var gate = new DialogGate(logger);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = gate.RunAsync<int>(async _ =>
        {
            firstEntered.SetResult();
            await releaseFirst.Task;
            return 1;
        }, "Test.Blocker");

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var syncContext = new DedicatedSyncContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncContext);
        try
        {
            var queuedTask = gate.RunAsync<int>(_ =>
            {
                Assert.Same(syncContext, SynchronizationContext.Current);
                Assert.Equal(syncContext.ThreadId, Environment.CurrentManagedThreadId);
                return Task.FromResult<int?>(5);
            }, "Test.SyncAffine");

            releaseFirst.SetResult();
            Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(5, await queuedTask.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            syncContext.Dispose();
        }
    }

    [Fact]
    public async Task ReturnsNullAfterDispose()
    {
        var logger = new RecordingLogger();
        var gate = new DialogGate(logger);
        gate.Dispose();
        gate.Dispose();

        var invoked = false;
        var result = await gate.RunAsync<int>(_ =>
        {
            invoked = true;
            return Task.FromResult<int?>(1);
        }, "Test.Disposed");

        Assert.Null(result);
        Assert.False(invoked);
        Assert.False(gate.IsDialogOpen);
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public List<(string Operation, Exception Exception)> Errors { get; } = [];
        public void LogError(string operation, Exception exception, string? path = null) => Errors.Add((operation, exception));
    }

    private sealed class DedicatedSyncContext : SynchronizationContext, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public int ThreadId => _thread.ManagedThreadId;

        public DedicatedSyncContext()
        {
            _thread = new Thread(Pump) { IsBackground = true };
            _thread.Start();
        }

        private void Pump()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
                _queue.Add((d, state));
        }

        public void Dispose() => _queue.CompleteAdding();
    }
}
