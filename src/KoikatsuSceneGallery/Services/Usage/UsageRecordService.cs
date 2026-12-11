using System.Collections.Concurrent;
using System.Text;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Records every card that left the app — dragged out, or copied — together
/// with the page it came from when known.
/// </summary>
/// <remarks>
/// Recording happens on the UI thread inside a drag, so nothing here touches
/// the disk synchronously: entries queue in memory and a single background
/// writer appends them.
/// </remarks>
public sealed class UsageRecordService : IDisposable
{
    private const string LogFileName = AppFiles.UsageLog;

    private readonly string _logPath;
    private readonly Func<DateTimeOffset?> _getClearedAt;
    private readonly Action<DateTimeOffset?> _setClearedAt;
    private readonly Func<DateTimeOffset> _now;
    private readonly IAppLogger _logger;
    private readonly ConcurrentQueue<UsageRecord> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly AsyncOperationDrain _operations = new();
    private int _disposed;

    public UsageRecordService(SettingsViewModel settings, IAppLogger logger)
        : this(
            logger,
            Path.Combine(AppPaths.LocalFolder, LogFileName),
            () => settings.UsageHistoryClearedAt,
            settings.SetUsageHistoryClearedAt,
            () => DateTimeOffset.Now)
    {
    }

    internal UsageRecordService(
        IAppLogger logger,
        string logPath,
        Func<DateTimeOffset?>? getClearedAt = null,
        Action<DateTimeOffset?>? setClearedAt = null,
        Func<DateTimeOffset>? now = null)
    {
        _logger = logger;
        _logPath = logPath;
        _getClearedAt = getClearedAt ?? (() => null);
        _setClearedAt = setClearedAt ?? (_ => { });
        _now = now ?? (() => DateTimeOffset.Now);
    }

    /// <summary>When the user last cleared the history, or null if never cleared.</summary>
    public DateTimeOffset? ClearedAt => _getClearedAt();

    /// <summary>Raised after entries reach the log or history is cleared, so open pages can refresh.</summary>
    public event Action? Recorded;

    /// <summary>
    /// Records the given files unconditionally. Returns immediately; the
    /// append runs in the background. When <paramref name="at"/> is provided
    /// (e.g. an offline CharaStudio event), that timestamp is preserved.
    /// </summary>
    public void Record(IEnumerable<string> filePaths, string operation, DateTimeOffset? at = null)
    {
        var lease = _operations.TryEnter();
        if (lease is null) return;

        try
        {
            var timestamp = at ?? _now();
            var queued = 0;
            foreach (var path in filePaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;

                var links = FilenameLinkParser.Parse(path);
                _pending.Enqueue(new(timestamp, operation, path, links.PixivUrl ?? links.BepisDbUrl));
                queued++;
            }

            if (queued > 0)
            {
                var transfer = lease;
                lease = null;
                FlushWithLeaseAsync(transfer).Observe(_logger, "UsageRecord.Flush");
            }
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <summary>Waits for queued entries to reach disk.</summary>
    public async Task DrainAsync()
    {
        using var lease = _operations.TryEnter();
        if (lease is null)
        {
            await _operations.StopAsync().ConfigureAwait(false);
            return;
        }
        await FlushCoreAsync().ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        await _operations.StopAsync().ConfigureAwait(false);
        await FlushCoreAsync().ConfigureAwait(false);
    }

    /// <summary>Everything recorded so far, newest first.</summary>
    public async Task<IReadOnlyList<UsageRecord>> ReadAsync()
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return [];

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(_logPath)) return [];
            var lines = await File.ReadAllLinesAsync(_logPath, Encoding.UTF8).ConfigureAwait(false);
            var records = UsageLogFormat.Parse(lines);
            records.Reverse();
            return [.. records.OrderByDescending(record => record.At)];
        }
        catch (Exception ex)
        {
            _logger.LogError("UsageRecord.Read", ex, _logPath);
            return [];
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ClearAsync()
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return;

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            while (_pending.TryDequeue(out _)) { }
            if (File.Exists(_logPath)) File.Delete(_logPath);
            _setClearedAt(_now());
        }
        catch (Exception ex)
        {
            _logger.LogError("UsageRecord.Clear", ex, _logPath);
        }
        finally
        {
            _writeLock.Release();
        }
        if (!_operations.IsStopping)
            Recorded?.Invoke();
    }

    private async Task FlushWithLeaseAsync(IDisposable lease)
    {
        using (lease)
            await FlushCoreAsync().ConfigureAwait(false);
    }

    private async Task FlushCoreAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var flushed = false;
        try
        {
            var batch = new List<string>();
            while (_pending.TryDequeue(out var record)) batch.Add(UsageLogFormat.Serialize(record));
            if (batch.Count == 0) return;

            await File.AppendAllLinesAsync(_logPath, batch, Encoding.UTF8).ConfigureAwait(false);
            await TrimIfOversizedAsync().ConfigureAwait(false);
            flushed = true;
        }
        catch (Exception ex)
        {
            _logger.LogError("UsageRecord.Append", ex, _logPath);
        }
        finally
        {
            _writeLock.Release();
        }
        if (flushed && !_operations.IsStopping)
            Recorded?.Invoke();
    }

    /// <summary>
    /// Rewrites the log once it outgrows the cap. Checked by line count rather
    /// than on every append so the common path stays a pure append.
    /// </summary>
    private async Task TrimIfOversizedAsync()
    {
        var lines = await File.ReadAllLinesAsync(_logPath, Encoding.UTF8).ConfigureAwait(false);
        if (lines.Length <= UsageLogFormat.MaxEntries) return;

        var kept = UsageLogFormat.Trim(UsageLogFormat.Parse(lines));
        await AtomicFileReplace.WriteLinesAsync(
            _logPath,
            kept.Select(UsageLogFormat.Serialize),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CancellationToken.None).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _writeLock.Dispose();
    }
}
