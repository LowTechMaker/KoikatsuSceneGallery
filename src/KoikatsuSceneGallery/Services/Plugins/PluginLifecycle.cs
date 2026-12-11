using SceneGallery.PluginCore;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>A plugin instance the host created and therefore must dispose.</summary>
internal sealed record PluginInstance(string Id, IPlugin Plugin, CancellationTokenSource Stopping);

/// <summary>
/// Deadlines around plugin code (ADR-002, carried into ADR-005): a bounded
/// initialization, and one shared budget for disposing every plugin in
/// parallel. Missing a deadline is recorded, never reported as success.
/// </summary>
internal static class PluginLifecycle
{
    public static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs <see cref="IPlugin.InitializeAsync"/> off the caller's thread, so a
    /// plugin that blocks cannot freeze the UI and the deadline still applies.
    /// Returns null on success, otherwise the reason for the plugin list. The
    /// context is sealed either way; a late registration from a plugin that
    /// timed out throws inside the plugin and is ignored.
    /// </summary>
    public static async Task<string?> InitializeAsync(
        IPlugin plugin, PluginContext context, TimeSpan timeout, Action<Exception> crashLog, TimeProvider? time = null)
    {
        // Not disposed on timeout: the plugin may still hold the token.
        var cts = new CancellationTokenSource();
        var init = Task.Run(() => plugin.InitializeAsync(context, cts.Token));
        try
        {
            await init.WaitAsync(timeout, time ?? TimeProvider.System).ConfigureAwait(false);
            cts.Dispose();
            return null;
        }
        catch (TimeoutException) when (!init.IsCompleted)
        {
            cts.Cancel();
            // Observe the eventual outcome so it does not surface as unobserved.
            _ = init.ContinueWith(t => { if (t.Exception is { } ex) crashLog(ex.GetBaseException()); },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return $"Did not finish initializing within {timeout.TotalSeconds:0} seconds.";
        }
        catch (Exception ex)
        {
            crashLog(ex);
            return $"Initialization failed: {ex.Message}";
        }
        finally
        {
            context.Seal();
        }
    }

    /// <summary>
    /// Cancels every plugin's <see cref="IPluginContext.Stopping"/>, then
    /// disposes all of them in parallel within one shared deadline. Returns the
    /// ids that had not finished by the deadline; their cleanup keeps running
    /// and is not waited for.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ShutdownAsync(
        IReadOnlyList<PluginInstance> instances, TimeSpan timeout, Action<string, Exception> crashLog, TimeProvider? time = null)
    {
        var deadline = new DisposalDeadline(timeout, time);

        foreach (var instance in instances)
        {
            try { instance.Stopping.Cancel(); }
            catch (AggregateException ex) { crashLog(instance.Id, ex); }
        }

        var disposals = instances
            .Select(instance => (instance.Id, Task: Task.Run(async () =>
            {
                try { await instance.Plugin.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex) { crashLog(instance.Id, ex); }
            })))
            .ToList();

        try
        {
            await Task.WhenAll(disposals.Select(d => d.Task)).WaitAsync(deadline.Remaining, time ?? TimeProvider.System).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Reported below by id.
        }

        return [.. disposals.Where(d => !d.Task.IsCompleted).Select(d => d.Id)];
    }
}
