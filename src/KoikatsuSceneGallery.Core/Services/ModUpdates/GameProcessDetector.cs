using System.ComponentModel;
using System.Diagnostics;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Detects running Koikatsu / Koikatsu Sunshine / CharaStudio game processes before mod updates.
/// Concurrent callers share a single in-flight probe (single-flight) so repeated button clicks
/// never pile up OS process scans or stall the system.
/// </summary>
public sealed class GameProcessDetector
{
    public static IReadOnlyList<string> KnownGameProcessNames { get; } =
    [
        "Koikatu",
        "Koikatsu Party",
        "KoikatuVR",
        "Koikatsu Party VR",
        "KoikatsuSunshine",
        "KoikatsuSunshine_VR",
        "CharaStudio",
    ];

    private readonly Func<IReadOnlyList<string>> _probe;
    private readonly Lock _gate = new();
    private Task<IReadOnlyList<string>>? _inFlight;

    public GameProcessDetector(Func<IReadOnlyList<string>>? probe = null)
    {
        _probe = probe ?? (() => FindRunning(KnownGameProcessNames));
    }

    /// <summary>
    /// Returns the names of any currently running game processes.
    /// If a detection is already in progress, joins that in-flight check instead of starting another.
    /// </summary>
    public Task<IReadOnlyList<string>> DetectRunningAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task<IReadOnlyList<string>> task;
        TaskCompletionSource<IReadOnlyList<string>>? owned = null;
        lock (_gate)
        {
            if (_inFlight is { } current)
            {
                task = current;
            }
            else
            {
                owned = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlight = owned.Task;
                task = owned.Task;
            }
        }
        if (owned is not null)
            ThreadPool.UnsafeQueueUserWorkItem(
                static state => state.Detector.RunProbe(state.Tcs),
                (Detector: this, Tcs: owned),
                preferLocal: false);

        return ct.CanBeCanceled ? task.WaitAsync(ct) : task;
    }

    private void RunProbe(TaskCompletionSource<IReadOnlyList<string>> tcs)
    {
        IReadOnlyList<string>? result = null;
        Exception? error = null;
        try
        {
            result = _probe();
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlight, tcs.Task)) _inFlight = null;
            }
        }

        if (error is not null) tcs.TrySetException(error);
        else tcs.TrySetResult(result ?? []);
    }

    /// <summary>Checks each distinct process name via <see cref="Process.GetProcessesByName(string)"/> and disposes every handle.</summary>
    public static IReadOnlyList<string> FindRunning(IEnumerable<string> processNames)
    {
        var running = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in processNames)
        {
            var name = raw?.Trim();
            if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
            {
                continue;
            }
            try
            {
                if (processes.Length > 0) running.Add(name);
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        return running;
    }
}
