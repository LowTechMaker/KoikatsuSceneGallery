using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class CardStateServiceShutdownTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ksg-cardstate-shutdown").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task StopAsyncWaitsForInFlightMarkUsedAndRejectsSubsequentWork()
    {
        var fileA = Path.Combine(_root, "a.png");
        var fileB = Path.Combine(_root, "b.png");
        File.WriteAllBytes(fileA, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(fileB, [0x89, 0x50, 0x4E, 0x47]);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var service = new CardStateService(
            new CardStateStore(),
            () => [_root],
            new SilentLogger(),
            (path, _) =>
            {
                if (string.Equals(path, fileA, StringComparison.OrdinalIgnoreCase))
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                    return "hash-a";
                }
                return "hash-b";
            });

        service.MarkUsed([fileA]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var stopTask = service.StopAsync();
        Assert.False(stopTask.IsCompleted);

        service.MarkUsed([fileB]);
        Assert.Equal(1, await service.SetAsync([fileB], CardFlag.Liked, true));

        release.Set();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(15));
        service.Dispose();
        service.Dispose();

        Assert.Equal(1, service.Get(fileA)?.UseCount);
        Assert.Null(service.Get(fileB));
    }

    [Fact]
    public async Task StopAsyncWaitsForInFlightReconcileAndAllowsSafeDispose()
    {
        var oldFile = Path.Combine(_root, "old.png");
        var movedFile = Path.Combine(_root, "moved.png");
        File.WriteAllBytes(oldFile, [0x89, 0x50, 0x4E, 0x47]);

        var gateMoved = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var service = new CardStateService(
            new CardStateStore(),
            () => [_root],
            new SilentLogger(),
            (path, _) =>
            {
                if (gateMoved && string.Equals(path, movedFile, StringComparison.OrdinalIgnoreCase))
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                }
                return "hash-moved";
            });

        Assert.Equal(0, await service.SetAsync([oldFile], CardFlag.Liked, true));
        File.Delete(oldFile);
        File.WriteAllBytes(movedFile, [0x89, 0x50, 0x4E, 0x47]);

        gateMoved = true;
        var reconcileTask = service.ReconcileAsync([movedFile]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var stopTask = service.StopAsync();
        Assert.False(stopTask.IsCompleted);
        Assert.Equal(0, await service.ReconcileAsync([movedFile]));

        release.Set();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(1, await reconcileTask.WaitAsync(TimeSpan.FromSeconds(15)));

        service.Dispose();
        service.Dispose();
        Assert.True(service.Has(movedFile, CardFlag.Liked));
    }

    [Fact]
    public async Task StopAsyncEndsALongReconcileAfterTheCardInHand()
    {
        // User report: closing took ~5 s and the shutdown log named CardStates. A state
        // whose card was deleted is never found, so a reconcile hashes every other card;
        // stopping must not wait for all of them.
        var gone = Path.Combine(_root, "gone.png");
        File.WriteAllBytes(gone, [0x89, 0x50, 0x4E, 0x47]);
        string[] live = [.. Enumerable.Range(0, 50).Select(i =>
        {
            var path = Path.Combine(_root, $"live{i:D2}.png");
            File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
            return path;
        })];

        var hashed = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var gate = false;
        using var service = new CardStateService(
            new CardStateStore(),
            () => [_root],
            new SilentLogger(),
            (path, _) =>
            {
                if (string.Equals(path, gone, StringComparison.OrdinalIgnoreCase)) return "hash-gone";
                if (gate)
                {
                    Interlocked.Increment(ref hashed);
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                }
                return "hash-" + Path.GetFileName(path);
            });

        // A state for a card that is then deleted: an orphan nothing will match.
        Assert.Equal(0, await service.SetAsync([gone], CardFlag.Liked, true));
        File.Delete(gone);

        gate = true;
        var reconcile = service.ReconcileAsync(live);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var stop = service.StopAsync();
        release.Set();
        await stop.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await reconcile.WaitAsync(TimeSpan.FromSeconds(15)));

        // The card in hand finished; none of the other 49 was hashed.
        Assert.Equal(1, Volatile.Read(ref hashed));
        service.Dispose();
    }

    [Fact]
    public async Task MarkUsedCoalescesRapidCallsIntoASingleStoreWrite()
    {
        var fileA = Path.Combine(_root, "a.png");
        var fileB = Path.Combine(_root, "b.png");
        File.WriteAllBytes(fileA, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(fileB, [0x89, 0x50, 0x4E, 0x47]);

        var store = new CardStateStore();
        using var service = new CardStateService(
            store,
            () => [_root],
            new SilentLogger(),
            (path, _) => path.EndsWith("a.png", StringComparison.OrdinalIgnoreCase) ? "hash-a" : "hash-b",
            markUsedDebounce: TimeSpan.FromMilliseconds(50));

        service.MarkUsed([fileA]);
        service.MarkUsed([fileB]);
        service.MarkUsed([fileA]);

        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(1, store.WriteCount);
        Assert.Equal(2, service.Get(fileA)?.UseCount);
        Assert.Equal(1, service.Get(fileB)?.UseCount);
    }

    [Fact]
    public async Task StopAsyncFlushesBufferedMarkUsedBeforeDebounceExpires()
    {
        var fileA = Path.Combine(_root, "a.png");
        var fileB = Path.Combine(_root, "b.png");
        File.WriteAllBytes(fileA, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(fileB, [0x89, 0x50, 0x4E, 0x47]);

        var store = new CardStateStore();
        using var service = new CardStateService(
            store,
            () => [_root],
            new SilentLogger(),
            (path, _) => path.EndsWith("a.png", StringComparison.OrdinalIgnoreCase) ? "hash-a" : "hash-b",
            markUsedDebounce: TimeSpan.FromSeconds(30));

        service.MarkUsed([fileA]);
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        service.MarkUsed([fileB]);

        Assert.Equal(1, service.Get(fileA)?.UseCount);
        Assert.Null(service.Get(fileB));
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? context = null) { }
    }
}
