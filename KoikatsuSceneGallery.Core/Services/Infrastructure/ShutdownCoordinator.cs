namespace KoikatsuSceneGallery.Services;

/// <param name="Name">What the participant is, for the log when it misses the shutdown deadline.</param>
internal sealed record ShutdownParticipant(Func<Task> Stop, Action DisposeResources, string Name = "");

// Start/WaitAsync are called serially on the owner thread. Stop must synchronously
// reject new work before returning its drain task. Resource disposal runs off the UI
// thread only after that participant's drain succeeds, even if the waiter timed out.
internal sealed class ShutdownCoordinator(
    IReadOnlyList<ShutdownParticipant> participants, Action<Exception> reportError)
{
    private readonly Lock _sync = new();
    // By identity: records compare by value, and two participants may share delegates.
    private readonly HashSet<ShutdownParticipant> _pending = new(ReferenceEqualityComparer.Instance);
    private Task? _completion;

    internal Task Start()
    {
        if (_completion is not null) return _completion;
        lock (_sync)
        {
            foreach (var participant in participants) _pending.Add(participant);
        }
        return _completion = Task.WhenAll(participants.Select(StopAndDisposeAsync));
    }

    internal async Task<bool> WaitAsync(TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var completion = Start();
        try
        {
            await completion.WaitAsync(deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return false; }
    }

    /// <summary>
    /// The participants still stopping or disposing, by name (unnamed ones as their
    /// position), so a shutdown that times out says what it waited on.
    /// </summary>
    internal IReadOnlyList<string> PendingNames()
    {
        lock (_sync)
        {
            return [.. participants
                .Select((participant, index) => (participant, index))
                .Where(entry => _pending.Contains(entry.participant))
                .Select(entry => entry.participant.Name.Length > 0 ? entry.participant.Name : $"#{entry.index}")];
        }
    }

    private async Task StopAndDisposeAsync(ShutdownParticipant participant)
    {
        try
        {
            await participant.Stop().ConfigureAwait(false);
            await Task.Run(participant.DisposeResources).ConfigureAwait(false);
        }
        catch (Exception ex) { reportError(ex); }
        finally
        {
            lock (_sync)
            {
                _pending.Remove(participant);
            }
        }
    }
}
