using System.Diagnostics;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The pictures the launcher page shows for an install, with their sizes read from
/// the file headers (null when unknown) so the page can decode them no larger than
/// the screen. Screenshots are listed apart (<see cref="LauncherService.ListScreenshotsAsync"/>):
/// a big <c>UserData/cap</c> must not hold up the character or the menus.
/// </summary>
public sealed record LauncherVisualPaths(
    string? CharaImagePath,
    string? CustomBackgroundPath,
    ImagePixelSize? CharaSize = null,
    ImagePixelSize? CustomBackgroundSize = null);

public sealed record GameSettingsSnapshot(
    GameSetupRead SetupRead,
    bool? ConsoleEnabled,
    IReadOnlyList<PluginToggle> Plugins);

/// <summary>
/// The launcher's state for the whole app: which game installs there are, which one
/// is active, and the game it started, if still running. Pure .NET so unit tests
/// can exercise every state transition and async I/O path without WinUI.
/// </summary>
public sealed class LauncherService(
    LauncherStateStore store,
    IAppLogger logger,
    ICurrentUserRegistry? currentUserRegistry = null,
    Func<int, (int Width, int Height)?>? displaySize = null,
    Func<GameInstallInfo, bool>? isAnyGameRunning = null,
    Func<bool>? runsAtLowIntegrity = null,
    Func<ProcessStartInfo, Process?>? startProcess = null,
    Func<DateTimeOffset>? now = null,
    IBackgroundActivityCenter? activities = null,
    Func<string>? gameRunningTitle = null,
    Func<string, CancellationToken, IReadOnlyList<string>>? listScreenshots = null) : IDisposable
{
    private readonly Func<string, CancellationToken, IReadOnlyList<string>> _listScreenshots =
        listScreenshots ?? LauncherCustomization.ListScreenshots;
    private readonly ICurrentUserRegistry? _currentUserRegistry = currentUserRegistry;
    private readonly Func<int, (int Width, int Height)?>? _displaySize = displaySize;
    private readonly Func<GameInstallInfo, bool> _isAnyGameRunning = isAnyGameRunning ?? IsAnyGameRunning;
    private readonly Func<bool> _runsAtLowIntegrity = runsAtLowIntegrity ?? (() => false);
    private readonly Func<ProcessStartInfo, Process?> _startProcess = startProcess ?? (info => Process.Start(info));
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private readonly IBackgroundActivityCenter _activities = activities ?? NullBackgroundActivityCenter.Instance;
    private readonly Func<string> _gameRunningTitle = gameRunningTitle ?? (() => "Game running");

    private readonly Lock _sync = new();
    private readonly HashSet<Task> _inFlight = [];
    private Task _saveQueue = Task.CompletedTask;
    private Process? _running;
    private IBackgroundActivityScope? _gameActivity;
    private bool _stopping;
    private bool _disposed;

    public LauncherState State { get; private set; } = new();

    /// <summary>
    /// Whether <see cref="LoadAsync"/> has finished (or failed). Before that the state is
    /// empty only because it is not read yet, and the launcher page shows neither the
    /// installs nor "no install". The app starts the load early, beside the plugins.
    /// </summary>
    public bool IsLoaded { get; private set; }
    public GameInstallation? Active => State.Active;

    /// <summary>The active install's folder as it is on disk; re-read on every change.</summary>
    public GameInstallInfo? ActiveInfo { get; private set; }

    /// <summary>The install whose game this app started and that has not exited yet.</summary>
    public string? RunningInstallId { get; private set; }

    /// <summary>The last run that ended while the app was open; the launcher page shows it.</summary>
    public SessionReport? LastSession { get; private set; }

    public bool RunsAtLowIntegrity => _runsAtLowIntegrity();

    /// <summary>Raised on any change: installs, the active one, the VR switch or the running game. Any thread.</summary>
    public event Action? Changed;

    /// <summary>Raised when a game this app started is up (any thread).</summary>
    public event Action? GameStarted;

    /// <summary>Raised after a game this app started has exited and its run was looked at (any thread).</summary>
    public event Action<SessionReport>? SessionEnded;

    /// <summary>What the start button offers for the active install, VR filtered by the switch.</summary>
    public IReadOnlyList<LaunchOption> Options
    {
        get
        {
            var info = ActiveInfo;
            var hideVr = State.HideVr;
            return info is null ? [] : [.. info.Options.Where(option => !(hideVr && option.IsVr))];
        }
    }

    public (int Width, int Height)? GetDisplaySize(int index) => _displaySize?.Invoke(index);

    public async Task LoadAsync(string? koikatsuFolder, string? sunshineFolder, CancellationToken ct = default)
    {
        LauncherState loaded;
        GameInstallInfo? info;
        try
        {
            loaded = await store.LoadAsync(koikatsuFolder, sunshineFolder, ct).ConfigureAwait(false);
            var active = loaded.Active;
            info = active is not null
                ? await Task.Run(() => GameInstallProbe.Probe(active.Folder, active.Game), ct).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The page must not wait forever on a load that failed: it shows the
            // empty state (set up an install) instead. The caller logs the error.
            MarkLoaded();
            throw;
        }

        bool shouldSeedSave;
        lock (_sync)
        {
            if (_stopping || _disposed) return;
            State = loaded;
            ActiveInfo = info;
            IsLoaded = true;
            shouldSeedSave = !File.Exists(store.Path);
        }
        // The page can show the installs now; the first run's seed is written after.
        Changed?.Invoke();
        // The seed is saved at once, so later edits of the mod folders do not
        // reappear as installs on the next start.
        if (shouldSeedSave) await EnqueueSaveAsync().ConfigureAwait(false);
    }

    private void MarkLoaded()
    {
        lock (_sync)
        {
            if (_stopping || _disposed || IsLoaded) return;
            IsLoaded = true;
        }
        Changed?.Invoke();
    }

    public Task SetActiveAsync(string id) => MutateStateAsync(state => state with { ActiveId = id });

    public Task SetHideVrAsync(bool hide) => MutateStateAsync(state => state with { HideVr = hide });

    public Task SetMinimizeWhileRunningAsync(bool minimize) => MutateStateAsync(state => state with { MinimizeWhileRunning = minimize });

    public Task UpdateAsync(LauncherState state) => MutateStateAsync(_ => state);

    /// <summary>Re-reads the active folder asynchronously; for after the user changed files in it.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        GameInstallation? active;
        lock (_sync)
        {
            if (_stopping || _disposed) return;
            active = State.Active;
        }
        var info = active is not null
            ? await Task.Run(() => GameInstallProbe.Probe(active.Folder, active.Game), ct).ConfigureAwait(false)
            : null;
        lock (_sync)
        {
            if (_stopping || _disposed) return;
            if (State.Active?.Id == active?.Id
                && string.Equals(State.Active?.Folder, active?.Folder, StringComparison.OrdinalIgnoreCase))
            {
                ActiveInfo = info;
            }
        }
        Changed?.Invoke();
    }

    public async Task LaunchAsync(LaunchOption option, CancellationToken ct = default)
    {
        GameInstallation? install;
        lock (_sync)
        {
            if (_stopping || _disposed) return;
            install = Active;
        }
        if (install is null) return;

        if (install.MatchDisplayResolution)
            await Task.Run(() => MatchDisplayResolution(install), ct).ConfigureAwait(false);

        var start = new ProcessStartInfo(option.ExePath)
        {
            Arguments = option.Arguments,
            WorkingDirectory = install.Folder,
            UseShellExecute = false,
        };
        var started = _now();
        var process = _startProcess(start) ?? throw new InvalidOperationException($"'{option.ExePath}' did not start.");

        var exitHandled = 0;
        void HandleExited()
        {
            if (Interlocked.Exchange(ref exitHandled, 1) != 0) return;
            bool isCurrent;
            IBackgroundActivityScope? finishedActivity = null;
            lock (_sync)
            {
                isCurrent = ReferenceEquals(_running, process);
                if (isCurrent)
                {
                    _running = null;
                    RunningInstallId = null;
                    finishedActivity = _gameActivity;
                    _gameActivity = null;
                }
            }
            finishedActivity?.Dispose();
            if (!isCurrent)
            {
                process.Dispose();
                return;
            }
            Changed?.Invoke();
            _ = TrackAsync(EndSessionAsync(install, option, process, started));
        }

        var activity = _activities.Begin("launcher-game", _gameRunningTitle(), cancel: null, detail: install.Name);
        Process? previous;
        IBackgroundActivityScope? previousActivity;
        var rejected = false;
        lock (_sync)
        {
            if (_stopping || _disposed)
            {
                rejected = true;
                previous = null;
                previousActivity = null;
            }
            else
            {
                previous = _running;
                previousActivity = _gameActivity;
                _running = process;
                _gameActivity = activity;
                RunningInstallId = install.Id;
            }
        }
        if (rejected)
        {
            activity.Dispose();
            process.Dispose();
            return;
        }
        previousActivity?.Dispose();
        previous?.Dispose();

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => HandleExited();
        Changed?.Invoke();
        GameStarted?.Invoke();

        // Close the race window if the process exited before Exited was subscribed.
        try
        {
            if (process.HasExited) HandleExited();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    public void DismissLastSession()
    {
        lock (_sync)
        {
            LastSession = null;
        }
        Changed?.Invoke();
    }

    public Task<IReadOnlyList<GameFolder>> ListActiveFoldersAsync(CancellationToken ct = default)
    {
        GameInstallation? active;
        lock (_sync)
        {
            active = Active;
        }
        if (active is null) return Task.FromResult<IReadOnlyList<GameFolder>>([]);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return GameFolders.List(active.Folder, active.Game);
        }, ct);
    }

    public Task<LauncherVisualPaths> ResolveVisualPathsAsync(GameInstallation install, CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var chara = LauncherCustomization.ResolveCharaImage(install);
            // The wall never falls back to the picture, so it is not read for it.
            var background = LauncherCustomization.UsesSceneWall(install) ? null : LauncherCustomization.ResolveCustomBackgroundImage(install);
            return new LauncherVisualPaths(
                chara,
                background,
                chara is null ? null : LauncherImageSizing.ReadPixelSize(chara),
                background is null ? null : LauncherImageSizing.ReadPixelSize(background));
        }, ct);

    /// <summary>
    /// The install's screenshots (its chosen folder, else <c>UserData/cap</c>), listed
    /// off the UI thread. The list function is given the screenshot folder itself.
    /// </summary>
    public Task<IReadOnlyList<string>> ListScreenshotsAsync(GameInstallation install, CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return _listScreenshots(LauncherCustomization.ResolveScreenshotFolder(install), ct);
        }, ct);

    /// <summary>A picture's size from its header, read off the UI thread; null when unknown.</summary>
    public Task<ImagePixelSize?> ReadImageSizeAsync(string path, CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return LauncherImageSizing.ReadPixelSize(path);
        }, ct);

    /// <summary>Changes one install in place (the settings page's appearance cards).</summary>
    public Task UpdateInstallAsync(string id, Func<GameInstallation, GameInstallation> change)
        => MutateStateAsync(state => state with
        {
            Installs = [.. state.Installs.Select(install => install.Id == id ? change(install) : install)],
        });

    public Task<IReadOnlyList<HealthFinding>> RunQuickHealthCheckAsync(
        GameInstallation install,
        GameInstallInfo info,
        CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return HealthCheck.Run(install, info);
        }, ct);

    public Task<IReadOnlyList<HealthFinding>> RunFullHealthCheckAsync(
        GameInstallation install,
        GameInstallInfo info,
        CancellationToken ct = default)
        => Task.Run<IReadOnlyList<HealthFinding>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var plugins = info.HasBepInEx ? BepInExPluginCatalog.List(install.Folder, ct) : null;
            ct.ThrowIfCancellationRequested();
            var found = HealthCheck.Run(install, info, plugins).ToList();
            if (_isAnyGameRunning(info)) found.Insert(0, new HealthFinding(HealthIssue.AlreadyRunning, HealthSeverity.Warning));
            if (_runsAtLowIntegrity()) found.Add(new HealthFinding(HealthIssue.LowIntegrity, HealthSeverity.Warning));
            return found;
        }, ct);

    public Task<GameSettingsSnapshot> LoadGameSettingsAsync(GameInstallation install, CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var setupRead = GameSetupFile.Read(install.Folder);
            var console = BepInExToggles.ReadConsoleEnabled(install.Folder);
            var plugins = BepInExToggles.ListPlugins(install.Folder);
            return new GameSettingsSnapshot(setupRead, console, plugins);
        }, ct);

    public async Task<IReadOnlyList<string>> SaveGameSettingsAsync(
        GameInstallation install,
        GameSetup newSetup,
        bool? consoleState,
        bool consoleOn,
        IReadOnlyList<(PluginToggle Toggle, bool Enabled)> pluginChanges,
        bool matchDisplay,
        CancellationToken ct = default)
    {
        var failures = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var list = new List<string>();
            void Try(Action action, string what)
            {
                try { action(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    logger.LogError("GameSettings.Save", ex, what);
                    list.Add(what);
                }
            }

            Try(() => GameSetupFile.Write(install.Folder, newSetup), "setup.xml");
            if (_currentUserRegistry is not null)
                Try(() => GameRegistrySettings.Apply(_currentUserRegistry, install.Game, newSetup), "registry");
            if (consoleState is not null && consoleOn != consoleState)
                Try(() => BepInExToggles.WriteConsoleEnabled(install.Folder, consoleOn), "BepInEx.cfg");
            foreach (var (plugin, enabled) in pluginChanges)
            {
                if (enabled != plugin.Enabled)
                    Try(() => BepInExToggles.SetPlugin(plugin, enabled), plugin.Name);
            }
            return (IReadOnlyList<string>)list;
        }, ct).ConfigureAwait(false);

        if (matchDisplay != install.MatchDisplayResolution)
        {
            await MutateStateAsync(current => current with
            {
                Installs = current.Installs
                    .Select(other => other.Id == install.Id ? other with { MatchDisplayResolution = matchDisplay } : other)
                    .ToList(),
            }).ConfigureAwait(false);
        }

        return failures;
    }

    public Task<(ModGame? DetectedGame, GameInstallInfo Info)> ProbeFolderAsync(
        string folder,
        ModGame? game = null,
        CancellationToken ct = default)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var detected = string.IsNullOrWhiteSpace(folder) ? null : GameInstallProbe.DetectGame(folder);
            var info = GameInstallProbe.Probe(folder, game);
            return (detected, info);
        }, ct);

    /// <summary>Names of the game processes, for spotting one already running before a start.</summary>
    public static bool IsAnyGameRunning(GameInstallInfo info)
    {
        foreach (var name in info.Options.Select(option => Path.GetFileNameWithoutExtension(option.ExePath)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var processes = Process.GetProcessesByName(name);
            var running = processes.Length > 0;
            foreach (var process in processes) process.Dispose();
            if (running) return true;
        }
        return false;
    }

    public async Task StopAsync()
    {
        Task[] pending;
        lock (_sync)
        {
            _stopping = true;
            pending = [.. _inFlight];
        }
        if (pending.Length == 0) return;
        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError("Launcher.Stop", ex);
        }
    }

    public void Dispose()
    {
        Process? running;
        IBackgroundActivityScope? gameActivity;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;
            running = _running;
            _running = null;
            gameActivity = _gameActivity;
            _gameActivity = null;
            RunningInstallId = null;
        }
        gameActivity?.Dispose();
        running?.Dispose();
        store.Dispose();
    }

    private async Task MutateStateAsync(Func<LauncherState, LauncherState> transform)
    {
        LauncherState next;
        GameInstallation? active;
        lock (_sync)
        {
            if (_stopping || _disposed) return;
            next = transform(State);
            State = next;
            active = next.Active;
        }

        var info = active is not null
            ? await Task.Run(() => GameInstallProbe.Probe(active.Folder, active.Game)).ConfigureAwait(false)
            : null;

        lock (_sync)
        {
            if (_stopping || _disposed) return;
            if (ReferenceEquals(State, next)) ActiveInfo = info;
        }

        Changed?.Invoke();
        await EnqueueSaveAsync().ConfigureAwait(false);
    }

    private Task EnqueueSaveAsync()
    {
        lock (_sync)
        {
            if (_disposed) return Task.CompletedTask;
            _saveQueue = _saveQueue.ContinueWith(
                _ => SaveLatestSnapshotAsync(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
            return TrackAsync(_saveQueue);
        }
    }

    private async Task SaveLatestSnapshotAsync()
    {
        LauncherState snapshot;
        lock (_sync)
        {
            if (_disposed) return;
            snapshot = State;
        }
        try
        {
            await store.SaveAsync(snapshot).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Launcher.Save", ex);
        }
    }

    private Task TrackAsync(Task task)
    {
        lock (_sync)
        {
            _inFlight.Add(task);
        }
        _ = task.ContinueWith(completed =>
        {
            lock (_sync)
            {
                _inFlight.Remove(completed);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// After a run: counts the play time, what the run saved, and the errors in
    /// the BepInEx log (user request: modern launcher features).
    /// </summary>
    private async Task EndSessionAsync(GameInstallation install, LaunchOption option, Process process, DateTimeOffset started)
    {
        try
        {
            var ended = _now();
            int? exitCode = null;
            try { exitCode = process.ExitCode; } catch (InvalidOperationException) { }
            finally { process.Dispose(); }

            var report = await Task.Run(() =>
            {
                SessionOutput output;
                LogSummary? log = null;
                try { output = SessionOutput.Collect(install.Folder, started.UtcDateTime); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { output = new SessionOutput(0, 0, 0, 0, []); }
                try { log = LogSummary.Read(install.Folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogError("Launcher.ReadLog", ex, install.Folder); }
                return new SessionReport(install.Id, install.Name, option.Target, started, ended, exitCode, output, log);
            }).ConfigureAwait(false);

            lock (_sync)
            {
                if (_stopping || _disposed) return;
                LastSession = report;
            }

            await MutateStateAsync(current => current with
            {
                Installs = current.Installs
                    .Select(other => other.Id == install.Id ? other with { Stats = other.Stats.Add(started, ended) } : other)
                    .ToList(),
            }).ConfigureAwait(false);
            SessionEnded?.Invoke(report);
        }
        catch (Exception ex)
        {
            logger.LogError("Launcher.EndSession", ex);
        }
    }

    /// <summary>
    /// Before a start, sets the game to its monitor's resolution when the install
    /// follows the monitor. A failure is logged and the game starts as it was.
    /// </summary>
    private void MatchDisplayResolution(GameInstallation install)
    {
        if (_displaySize is null) return;
        try
        {
            var setup = GameSetupFile.Read(install.Folder).Setup;
            if (_displaySize(setup.Display) is not { } size) return;
            var (width, height) = size;
            if (setup.Width == width && setup.Height == height) return;
            var matched = setup with { Width = width, Height = height };
            GameSetupFile.Write(install.Folder, matched);
            if (_currentUserRegistry is not null)
                GameRegistrySettings.Apply(_currentUserRegistry, install.Game, matched);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            logger.LogError("Launcher.MatchDisplayResolution", ex, install.Folder);
        }
    }
}
