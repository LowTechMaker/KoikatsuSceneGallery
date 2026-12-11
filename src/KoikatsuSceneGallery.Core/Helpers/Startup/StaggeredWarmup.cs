namespace KoikatsuSceneGallery.Helpers;

/// <summary>One piece of start-up work: how long to wait after the one before it, then what to run.</summary>
public sealed record WarmupStep(string Name, TimeSpan DelayBefore, Func<CancellationToken, Task> RunAsync);

/// <summary>
/// Start-up work that is not needed for the first frame, run one step after another
/// with a pause before each, instead of everything at second 0 fighting over the disk
/// (startup performance phase 2: the scene cache first, for the launcher's wall and
/// the recommendations; the character and outfit scans, the thumbnail cache upkeep and
/// the mods scan after). Pure .NET for tests.
/// </summary>
/// <remarks>
/// A step's failure is reported and the next step still runs. Cancellation (the app
/// closing) ends the run quietly: nothing is reported, no exception escapes. A step
/// the user's own navigation already did (a page loading its library on demand) is
/// cheap to repeat, since the steps load only what is not loaded yet. No
/// <c>ConfigureAwait(false)</c>: the steps stay on the caller's context, the UI thread
/// for the app, because loading a library fills collections bound to the UI.
/// </remarks>
public static class StaggeredWarmup
{
    public static async Task RunAsync(
        IReadOnlyList<WarmupStep> steps,
        Action<string, Exception> reportFailure,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(reportFailure);
        delay ??= Task.Delay;

        foreach (var step in steps)
        {
            try
            {
                if (step.DelayBefore > TimeSpan.Zero)
                    await delay(step.DelayBefore, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await step.RunAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                reportFailure(step.Name, ex);
            }
        }
    }
}
