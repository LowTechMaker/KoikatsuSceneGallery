using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services.ModUpdates;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Checks the update sources for newer BepInEx plugins and zipmods than the ones in the
/// configured game folders, and installs them on request. Owns the lifetime around
/// <see cref="ModUpdateEngine"/> (which does the network and file work): one check at a
/// time, the daily check, the activity shown in the title bar, and shutdown.
/// </summary>
internal sealed class ModUpdateService : IDisposable
{
    private const string CheckActivityId = "mod-updates:check";
    private const string InstallActivityId = "mod-updates:install";
    private const string AppPluginActivityId = "mod-updates:app-plugins";
    /// <summary>The daily check waits this long after start so it does not compete with the library loading.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    private readonly SettingsViewModel _settings;
    private readonly InstalledModService _installedMods;
    private readonly IBackgroundActivityCenter _activities;
    private readonly IAppLogger _logger;
    private readonly ModUpdateEngine _engine;
    private readonly GameProcessDetector _gameDetector;
    private readonly AsyncOperationDrain _operations = new();
    private readonly CancellationTokenSource _stopCts = new();
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Lock _gate = new();
    private ModUpdateCheckResult? _lastResult;
    private IReadOnlyList<AppPluginUpdate> _appPluginUpdates = [];
    private Func<CancellationToken, Task<IReadOnlyList<AppPluginUpdate>>>? _appPluginCheck;
    private bool _isBusy;
    private Task _autoCheckLoop = Task.CompletedTask;
    private int _started;
    private int _disposed;

    public ModUpdateService(
        SettingsViewModel settings,
        InstalledModService installedMods,
        IBackgroundActivityCenter activities,
        IAppLogger logger,
        ModUpdateEngine? engine = null,
        Func<IReadOnlyList<(ModGame Game, string Folder)>, bool>? isGameRunning = null)
    {
        _settings = settings;
        _installedMods = installedMods;
        _activities = activities;
        _logger = logger;
        _engine = engine ?? new ModUpdateEngine(new ModUpdateEngineOptions(
            Path.Combine(AppPaths.LocalFolder, AppFiles.ModUpdateState),
            () => _settings.ModUpdateGitHubToken is { Length: > 0 } token ? token.Trim() : null,
            "SceneGallery-ModUpdates/1.0",
            AppTiming.ModUpdateRequestTimeout));
        _gameDetector = isGameRunning is not null
            ? new GameProcessDetector(() => isGameRunning(GameFolders()) ? ["Game"] : [])
            : new GameProcessDetector(() => FindRunningGames(GameFolders()));
        _settings.ModUpdateSettingsChanged += OnSettingsChanged;
    }

    /// <summary>Raised (on any thread, outside every lock) when the result or the busy state changed.</summary>
    public event Action? Changed;

    public ModUpdateCheckResult? LastResult
    {
        get { lock (_gate) return _lastResult; }
    }

    /// <summary>
    /// Raised (on any thread, outside every lock) when a check the user did not start (the daily
    /// one, or the app plugins' check at startup) found updates that were not known before it; the
    /// argument is how many are new. The window turns it into a notice.
    /// </summary>
    public event Action<int>? UpdatesFound;

    /// <summary>Newer versions of SceneGallery's own plugins, found by the app's plugin update check.</summary>
    public IReadOnlyList<AppPluginUpdate> AppPluginUpdates
    {
        get { lock (_gate) return _appPluginUpdates; }
    }

    public IReadOnlyList<ModUpdateCandidate> GetVisibleCandidates()
        => [.. (LastResult?.Updates ?? []).Where(candidate => !_settings.IsModUpdateIgnored(ModUpdateIgnoreKey.Of(candidate)))];

    public IReadOnlyList<AppPluginUpdate> GetVisibleAppPluginUpdates()
        => [.. AppPluginUpdates.Where(update => !_settings.IsModUpdateIgnored(ModUpdateIgnoreKey.OfAppPlugin(update.Id)))];

    /// <summary>The number of files and app plugins that have a newer version, for the navigation badge.</summary>
    public int UpdateCount => GetVisibleCandidates().Count + GetVisibleAppPluginUpdates().Count;

    /// <summary>
    /// Hands over the app's own plugin update check once the plugins are loaded, and runs it once
    /// unless the updates section is hidden by simple mode.
    /// From then on it runs with every check (the daily one and the page's button).
    /// </summary>
    public void AttachAppPluginCheck(Func<CancellationToken, Task<IReadOnlyList<AppPluginUpdate>>> check)
    {
        Volatile.Write(ref _appPluginCheck, check);
        if (_settings.IsSimpleModeHidden("modupdates")) return;
        RunAppPluginCheckAsync().Observe(_logger, "ModUpdates.AppPlugins");
    }

    private async Task RunAppPluginCheckAsync()
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token);
        int fresh;
        using (_activities.Begin(AppPluginActivityId, UiText.Get("Activity_AppPluginUpdateCheck"), linked.Cancel))
        {
            try { fresh = await CheckAppPluginsAsync(linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { return; }
        }
        RaiseChanged();
        if (fresh > 0) UpdatesFound?.Invoke(fresh);
    }

    /// <summary>Runs the app plugins' check (when attached); returns how many updates it found that were not known before.</summary>
    private async Task<int> CheckAppPluginsAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _appPluginCheck) is not { } check) return 0;
        IReadOnlyList<AppPluginUpdate> found;
        try
        {
            found = await check(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The plugins' own update URLs are not ours: a broken one must not fail the mod check.
            _logger.LogError("ModUpdates.AppPlugins", ex);
            return 0;
        }
        IReadOnlyList<AppPluginUpdate> before;
        lock (_gate)
        {
            before = _appPluginUpdates;
            _appPluginUpdates = found;
        }
        var known = before.Select(update => update.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.Count(update => !known.Contains(update.Key) && !_settings.IsModUpdateIgnored(ModUpdateIgnoreKey.OfAppPlugin(update.Id)));
    }

    private static string Key(ModUpdateCandidate candidate) => candidate.Installed.Path + "|" + candidate.Remote.Version;

    /// <summary>True while a check or an install runs.</summary>
    public bool IsBusy
    {
        get { lock (_gate) return _isBusy; }
    }

    /// <summary>Reads the last saved result and starts the daily check. Called once the window is up.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _autoCheckLoop = RunAutoCheckLoopAsync(_stopCts.Token);
        _autoCheckLoop.Observe(_logger, "ModUpdates.AutoCheck");
    }

    /// <summary>
    /// Checks every enabled source now. Returns null when the service is stopping or another
    /// check or install is already running (the page's button is disabled while <see cref="IsBusy"/>).
    /// </summary>
    public Task<ModUpdateCheckResult?> CheckNowAsync(CancellationToken ct = default) => CheckAsync(background: false, ct);

    private async Task<ModUpdateCheckResult?> CheckAsync(bool background, CancellationToken ct)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return null;
        if (!await _busy.WaitAsync(0, CancellationToken.None).ConfigureAwait(false)) return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopCts.Token);
        IBackgroundActivityScope? activity = null;
        ModUpdateCheckResult? result = null;
        var fresh = 0;
        try
        {
            SetBusy(true);
            activity = _activities.Begin(CheckActivityId, UiText.Get("Activity_ModUpdateCheck"), linked.Cancel);
            // SceneGallery's own plugins are checked alongside: one check, one activity, one page.
            var appPlugins = CheckAppPluginsAsync(linked.Token);
            // Observed in case the mod check below ends first (cancelled, a missing folder) and it is never awaited.
            appPlugins.Observe(_logger, "ModUpdates.AppPlugins");
            var games = GameFolders();
            var zipmods = await _installedMods.ReadForInstallAsync(linked.Token).ConfigureAwait(false);
            var inventory = await Task.Run(() => InstalledInventoryBuilder.Build(games, zipmods, linked.Token), linked.Token)
                .ConfigureAwait(false);
            var progress = new Progress<ModUpdateProgress>(step => activity?.Report(step.Detail, step.Fraction));
            result = await _engine.CheckAsync(_settings.GetModUpdateSources(), inventory, progress, linked.Token)
                .ConfigureAwait(false);
            HashSet<string> known;
            lock (_gate)
            {
                known = (_lastResult?.Updates ?? []).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _lastResult = result;
            }
            fresh = result.Updates.Count(candidate => !known.Contains(Key(candidate)) && !_settings.IsModUpdateIgnored(ModUpdateIgnoreKey.Of(candidate)))
                + await appPlugins.ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            activity?.Dispose();
            _busy.Release();
            // Published after the activity and the semaphore are released, so a listener that
            // starts the next operation straight away is not turned back.
            SetBusy(false);
            if (background && fresh > 0) UpdatesFound?.Invoke(fresh);
        }
    }

    /// <summary>
    /// Checks whether any Koikatsu / Sunshine / Studio game process is currently running.
    /// Concurrent callers share a single in-flight probe so repeated clicks never pile up scans.
    /// </summary>
    public async Task<IReadOnlyList<string>> DetectRunningGamesAsync(CancellationToken ct = default)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return [];
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopCts.Token);
        try
        {
            return await _gameDetector.DetectRunningAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>
    /// Downloads and installs <paramref name="candidates"/> one after another. The replaced files
    /// go to the mod backups folder. Refused while a game is running, while another check
    /// or install runs, or while the service is stopping.
    /// </summary>
    public async Task<ModUpdateInstallResult> InstallAsync(IReadOnlyList<ModUpdateCandidate> candidates, CancellationToken ct = default)
    {
        var targets = candidates.Where(candidate => !_settings.IsModUpdateIgnored(ModUpdateIgnoreKey.Of(candidate))).ToList();
        if (targets.Count == 0) return ModUpdateInstallResult.Nothing;
        using var lease = _operations.TryEnter();
        if (lease is null) return ModUpdateInstallResult.Refused(ModUpdateRefusal.Stopping);
        if (!await _busy.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return ModUpdateInstallResult.Refused(ModUpdateRefusal.Busy);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopCts.Token);
        IBackgroundActivityScope? activity = null;
        var outcomes = new List<ModUpdateInstallOutcome>();
        IReadOnlyList<string>? runningGames = null;
        var busySet = false;
        try
        {
            var running = await _gameDetector.DetectRunningAsync(linked.Token).ConfigureAwait(false);
            if (running.Count > 0)
                return ModUpdateInstallResult.Refused(ModUpdateRefusal.GameRunning, running);

            SetBusy(true);
            busySet = true;
            activity = _activities.Begin(InstallActivityId, UiText.Get("Activity_ModUpdateInstall"), linked.Cancel);
            var backup = Path.Combine(AppPaths.LocalFolder, AppFiles.ModBackupsFolder,
                "updates-" + DateTimeOffset.Now.ToString(AppFiles.BackupTimestampFormat));
            var log = Path.Combine(AppPaths.LocalFolder, AppFiles.ModUpdateLog);
            try
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    if (i > 0)
                    {
                        var runningNow = await _gameDetector.DetectRunningAsync(linked.Token).ConfigureAwait(false);
                        if (runningNow.Count > 0)
                        {
                            runningGames = runningNow;
                            break;
                        }
                    }
                    var candidate = targets[i];
                    var index = i;
                    activity.Report(candidate.Remote.Name ?? candidate.Remote.FileName, (double)index / targets.Count);
                    var progress = new Progress<double>(fraction =>
                        activity?.Report(null, (index + Math.Clamp(fraction, 0, 1)) / targets.Count));
                    var outcome = await _engine.InstallAsync(candidate, backup, log, progress, linked.Token).ConfigureAwait(false);
                    if (!outcome.Succeeded)
                        _logger.LogError("ModUpdates.Install", new IOException(outcome.Error), candidate.Installed.Path);
                    outcomes.Add(outcome);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                // What finished stays installed and logged; the engine removed the half-written file.
            }
            finally
            {
                activity?.Dispose();
            }

            try
            {
                var installed = outcomes.Where(outcome => outcome.Succeeded).Select(outcome => outcome.Candidate).ToList();
                if (installed.Count > 0)
                {
                    var remaining = await _engine.RemoveFromLastResultAsync(installed, CancellationToken.None).ConfigureAwait(false);
                    lock (_gate) _lastResult = remaining;
                    // The missing-mod check reads the mods folders from its own index.
                    if (installed.Any(candidate => candidate.Installed.Kind == ArtifactKind.Zipmod) && _installedMods.IsEnabled)
                        _installedMods.RescanAsync(_stopCts.Token).Observe(_logger, "ModUpdates.RescanMods");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError("ModUpdates.SaveResult", ex);
            }

            return runningGames is not null
                ? new ModUpdateInstallResult(outcomes, ModUpdateRefusal.GameRunning, runningGames)
                : new ModUpdateInstallResult(outcomes, null);
        }
        finally
        {
            _busy.Release();
            if (busySet) SetBusy(false);
        }
    }

    // ------------------------------------------------------------------ daily check

    private async Task RunAutoCheckLoopAsync(CancellationToken ct)
    {
        try
        {
            var last = await Task.Run(_engine.LoadLastResult, ct).ConfigureAwait(false);
            lock (_gate) _lastResult ??= last;
            RaiseChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("ModUpdates.LoadResult", ex);
        }

        var delay = StartupDelay;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            if (_settings.ModUpdateAutoCheck && !_settings.IsSimpleModeHidden("modupdates"))
            {
                var checkedAt = LastResult?.CheckedAt;
                if (checkedAt is null || DateTimeOffset.Now - checkedAt.Value >= AppTiming.ModUpdateAutoCheckInterval)
                {
                    // One failed check (a mods folder on a disconnected drive) must not end the daily check.
                    try { await CheckAsync(background: true, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError("ModUpdates.AutoCheck", ex);
                    }
                }
            }
            // Wakes up hourly; a check runs only once the interval since the last one has passed.
            delay = TimeSpan.FromHours(1);
        }
    }

    private void OnSettingsChanged()
    {
        // Sources or the switch changed: what was found may no longer apply; the next check says.
        RaiseChanged();
    }

    // ------------------------------------------------------------------ helpers

    private IReadOnlyList<(ModGame Game, string Folder)> GameFolders()
    {
        var games = new List<(ModGame, string)>();
        if (_settings.KoikatsuGameFolder is { Length: > 0 } kk) games.Add((ModGame.Koikatsu, kk));
        if (_settings.KoikatsuSunshineGameFolder is { Length: > 0 } kks) games.Add((ModGame.KoikatsuSunshine, kks));
        return games;
    }

    private static IReadOnlyList<string> FindRunningGames(IReadOnlyList<(ModGame Game, string Folder)> games)
    {
        var names = new List<string>(GameProcessDetector.KnownGameProcessNames);
        foreach (var game in games)
        {
            if (!Directory.Exists(game.Folder)) continue;
            var info = GameInstallProbe.Probe(game.Folder, game.Game);
            foreach (var option in info.Options)
                names.Add(Path.GetFileNameWithoutExtension(option.ExePath));
        }
        return GameProcessDetector.FindRunning(names);
    }

    private void SetBusy(bool busy)
    {
        lock (_gate) _isBusy = busy;
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ lifetime

    public async Task StopAsync()
    {
        try { _stopCts.Cancel(); }
        catch (ObjectDisposedException) { }
        var drained = _operations.StopAsync();
        try { await _autoCheckLoop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        await drained.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _settings.ModUpdateSettingsChanged -= OnSettingsChanged;
        try { _stopCts.Cancel(); }
        catch (ObjectDisposedException) { }
        _engine.Dispose();
        _busy.Dispose();
        _stopCts.Dispose();
    }
}

/// <summary>A newer version of one of SceneGallery's own plugins (Settings › Plugins), shown on the updates page too.</summary>
internal sealed record AppPluginUpdate(
    string Id,
    string Name,
    string CurrentVersion,
    string NewVersion,
    string? DownloadUrl,
    string? Changelog)
{
    /// <summary>Identifies this update across checks, so a notice is only raised for one not seen before.</summary>
    public string Key => Id + "|" + NewVersion;
}

/// <summary>Why an install did not start.</summary>
internal enum ModUpdateRefusal
{
    GameRunning,
    Busy,
    Stopping,
}

/// <summary>What an install request did: the outcome of each file, or why nothing was done.</summary>
internal sealed record ModUpdateInstallResult(
    IReadOnlyList<ModUpdateInstallOutcome> Outcomes,
    ModUpdateRefusal? Refusal,
    IReadOnlyList<string>? RunningProcesses = null)
{
    public static ModUpdateInstallResult Nothing { get; } = new([], null);

    public static ModUpdateInstallResult Refused(ModUpdateRefusal refusal, IReadOnlyList<string>? runningProcesses = null)
        => new([], refusal, runningProcesses);
}
