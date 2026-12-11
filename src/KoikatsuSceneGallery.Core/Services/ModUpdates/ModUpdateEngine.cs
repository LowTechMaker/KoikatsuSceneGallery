using System.Collections.Concurrent;

namespace KoikatsuSceneGallery.Services.ModUpdates;

public sealed record ModUpdateEngineOptions(
    string StatePath,
    Func<string?> GitHubToken,
    string UserAgent,
    TimeSpan RequestTimeout,
    long MaxWholeDownloadBytes = 200L * 1024 * 1024);

public sealed record ModUpdateProgress(string SourceId, string Detail, double? Fraction);

public sealed record ModUpdateCheckResult(
    DateTimeOffset CheckedAt,
    IReadOnlyList<ModUpdateCandidate> Updates,
    IReadOnlyList<SourceScanResult> Sources);

/// <summary>
/// The entry point the host service calls: runs one update check across the configured sources,
/// installs a chosen update, and keeps the last result and caches in one state file. It owns no
/// timers or background work — the host owns lifetime and shutdown.
/// </summary>
public sealed class ModUpdateEngine : IDisposable
{
    private readonly ModUpdateEngineOptions _options;
    private readonly HttpClient _client;
    private readonly GitHubReleaseClient _gitHub;
    private readonly GitHubSourceReader _gitHubReader;
    private readonly HttpDirectorySourceReader _directoryReader;
    private readonly ModUpdateInstaller _installer;
    private int _disposed;

    public ModUpdateEngine(ModUpdateEngineOptions options)
        : this(options, CreateHandler())
    {
    }

    internal ModUpdateEngine(ModUpdateEngineOptions options, HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        _options = options;
        var transport = new HttpsOnlyRedirectHandler(handler);
        _client = new HttpClient(transport, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);

        _gitHub = new GitHubReleaseClient(
            new GitHubReleaseClientOptions(options.GitHubToken, options.UserAgent, options.RequestTimeout),
            handler: new NonDisposingHandler(transport));
        var inspector = new RemoteArchiveInspector(_client, options.MaxWholeDownloadBytes, options.RequestTimeout);
        var crawler = new HttpDirectoryCrawler(_client, options.RequestTimeout);
        _gitHubReader = new GitHubSourceReader(_gitHub, inspector);
        _directoryReader = new HttpDirectorySourceReader(crawler, inspector);
        _installer = new ModUpdateInstaller(_client, options.MaxWholeDownloadBytes, options.RequestTimeout);
    }

    private static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        AllowAutoRedirect = false,
    };

    /// <summary>Lets the engine dispose the shared handler once, rather than the GitHub client doing it too.</summary>
    private sealed class NonDisposingHandler : DelegatingHandler
    {
        public NonDisposingHandler(HttpMessageHandler inner) : base(inner) { }
        protected override void Dispose(bool disposing) => _ = disposing; // the engine owns the inner handler
    }

    public ModUpdateCheckResult? LoadLastResult()
    {
        var state = ModUpdateStateFile.Load(_options.StatePath);
        return state.LastCheckedAt is { } checkedAt
            ? new ModUpdateCheckResult(checkedAt, state.LastUpdates, state.LastSources)
            : null;
    }

    public async Task<ModUpdateCheckResult> CheckAsync(
        IReadOnlyList<ModUpdateSource> sources,
        InstalledInventory inventory,
        IProgress<ModUpdateProgress>? progress,
        CancellationToken ct)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(inventory);

        var state = ModUpdateStateFile.Load(_options.StatePath);
        var responses = new ConcurrentDictionary<string, GitHubCachedResponse>(state.GitHubResponses.ToDictionary(e => e.Url, e => e, StringComparer.Ordinal), StringComparer.Ordinal);
        var inspected = new ConcurrentDictionary<string, InspectedAsset>(state.InspectedAssets.ToDictionary(e => e.AssetUrl, e => e, StringComparer.Ordinal), StringComparer.Ordinal);
        var directories = new ConcurrentDictionary<string, DirectoryCacheEntry>(state.Directories.ToDictionary(e => e.Url, e => e, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var repoScans = new ConcurrentDictionary<string, GitHubRepoScan>(state.RepoScans.ToDictionary(e => e.Repository, e => e, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

        var enabled = sources.Where(source => source.Enabled).ToList();
        var tasks = enabled.Select(source => ScanSourceAsync(source, inventory, responses, inspected, directories, repoScans, progress, ct)).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var updates = ModUpdateComparer.Compare(inventory, results);
        var checkedAt = DateTimeOffset.UtcNow;

        var saved = new ModUpdateStateDocument(
            ModUpdateStateFile.CurrentSchemaVersion,
            checkedAt,
            updates,
            results,
            [.. responses.Values.OrderBy(e => e.Url, StringComparer.Ordinal)],
            [.. directories.Values.OrderBy(e => e.Url, StringComparer.OrdinalIgnoreCase)],
            [.. inspected.Values.OrderBy(e => e.AssetUrl, StringComparer.Ordinal)],
            [.. repoScans.Values.OrderBy(e => e.Repository, StringComparer.OrdinalIgnoreCase)]);
        await ModUpdateStateFile.SaveAsync(_options.StatePath, saved, ct).ConfigureAwait(false);

        return new ModUpdateCheckResult(checkedAt, updates, results);
    }

    private async Task<SourceScanResult> ScanSourceAsync(
        ModUpdateSource source,
        InstalledInventory inventory,
        ConcurrentDictionary<string, GitHubCachedResponse> responses,
        ConcurrentDictionary<string, InspectedAsset> inspected,
        ConcurrentDictionary<string, DirectoryCacheEntry> directories,
        ConcurrentDictionary<string, GitHubRepoScan> repoScans,
        IProgress<ModUpdateProgress>? progress,
        CancellationToken ct)
    {
        try
        {
            return source.Kind switch
            {
                ModUpdateSourceKind.GitHubOwner or ModUpdateSourceKind.GitHubRepo
                    => await _gitHubReader.ScanAsync(source, inventory, responses, inspected, repoScans, progress, ct).ConfigureAwait(false),
                ModUpdateSourceKind.HttpDirectory
                    => await _directoryReader.ScanAsync(source, inventory, directories, inspected, progress, ct).ConfigureAwait(false),
                _ => new SourceScanResult(source.Id, [], new SourceFailure(SourceFailureKind.SchemaError, $"Unknown source kind {source.Kind}.")),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SourceScanResult(source.Id, [], new SourceFailure(SourceFailureKind.TransientError, ex.Message));
        }
    }

    public Task<ModUpdateInstallOutcome> InstallAsync(
        ModUpdateCandidate candidate,
        string backupDirectory,
        string logPath,
        IProgress<double>? progress,
        CancellationToken ct)
        => _installer.InstallAsync(candidate, backupDirectory, logPath, progress, ct);

    public async Task<ModUpdateCheckResult?> RemoveFromLastResultAsync(
        IReadOnlyList<ModUpdateCandidate> installed, CancellationToken ct)
    {
        ThrowIfDisposed();
        var state = ModUpdateStateFile.Load(_options.StatePath);
        if (state.LastCheckedAt is not { } checkedAt) return null;

        var paths = installed.Select(candidate => candidate.Installed.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = state.LastUpdates.Where(candidate => !paths.Contains(candidate.Installed.Path)).ToList();
        var updated = state with { LastUpdates = remaining };
        await ModUpdateStateFile.SaveAsync(_options.StatePath, updated, ct).ConfigureAwait(false);
        return new ModUpdateCheckResult(checkedAt, remaining, state.LastSources);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _gitHub.Dispose();
        _client.Dispose();
    }
}
