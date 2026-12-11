namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Prepares items in parallel, a bounded number at a time, and commits their results
/// strictly in the items' order, one at a time. The plugin loader uses it so plugins
/// load and initialize side by side while their capabilities are still registered in
/// id order, which decides who wins a provider clash and the order capabilities are
/// listed in (startup performance phase 2). Pure .NET for tests.
/// </summary>
public static class OrderedParallel
{
    /// <summary>
    /// Runs <paramref name="prepare"/> for each item on the thread pool, at most
    /// <paramref name="maxParallel"/> at once, starting them in order; calls
    /// <paramref name="commit"/> for each result in item order as soon as that item and
    /// every one before it are done. Commits never overlap.
    /// </summary>
    /// <remarks>
    /// On cancellation no further item is started; the ones already started still finish
    /// and are committed (they form a prefix of the list, so the order holds), then
    /// <see cref="OperationCanceledException"/> is thrown. <paramref name="prepare"/> is
    /// expected to report its own failures in its result; an exception from it is
    /// rethrown after every started item has finished, the ones before it committed.
    /// </remarks>
    public static async Task RunAsync<TItem, TResult>(
        IReadOnlyList<TItem> items,
        int maxParallel,
        Func<TItem, CancellationToken, Task<TResult>> prepare,
        Action<TItem, TResult> commit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallel, 1);

        var running = new Task<TResult>[items.Count];
        using var slots = new SemaphoreSlim(maxParallel, maxParallel);
        var started = 0;
        var committed = 0;
        Exception? failure = null;

        for (var index = 0; index < items.Count; index++)
        {
            try
            {
                await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            if (failure is not null)
            {
                slots.Release();
                break;
            }

            var item = items[index];
            running[index] = Task.Run(async () =>
            {
                try { return await prepare(item, cancellationToken).ConfigureAwait(false); }
                finally { slots.Release(); }
            }, CancellationToken.None);
            started++;

            // Whatever finished in order so far goes in now, not at the end.
            failure ??= CommitReady(waitForAll: false);
        }

        // The rest of what was started, in order.
        for (; committed < started; committed++)
        {
            TResult result;
            try
            {
                result = await running[committed].ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ex;
                continue;
            }
            if (failure is null) commit(items[committed], result);
        }

        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (started < items.Count) cancellationToken.ThrowIfCancellationRequested();

        Exception? CommitReady(bool waitForAll)
        {
            while (committed < started && (waitForAll || running[committed].IsCompleted))
            {
                var task = running[committed];
                if (!task.IsCompletedSuccessfully)
                    return task.Exception?.GetBaseException() ?? new OperationCanceledException();
                commit(items[committed], task.Result);
                committed++;
            }
            return null;
        }
    }
}
