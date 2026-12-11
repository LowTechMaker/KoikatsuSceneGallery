using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Which zipmods are installed in the configured games' mods folders, for telling a card's
/// missing mods. Reads each folder once per run (opening only the archives that changed
/// since the index saved by the last run) and answers from memory after that.
/// </summary>
/// <remarks>
/// Nothing is said about a card until the first read of this run is done: the saved index
/// can be stale (mods added or removed outside the app), and a stale "missing" is worse
/// than no answer. A rescan is cheap (file names, sizes and write times), so installing
/// mods from the import page rescans.
/// </remarks>
internal sealed class InstalledModService
{
    private readonly Func<Task<SettingsService.ConfigData>> _loadConfig;
    private readonly IAppLogger _logger;
    private readonly Func<bool> _isEnabled;
    private readonly string _indexPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<InstalledModsGame>? _saved;
    private volatile IReadOnlyList<InstalledModSnapshot> _snapshots = [];
    private volatile ModAvailabilityState _state = ModAvailabilityState.Scanning;

    /// <param name="isEnabled">
    /// The live Settings switch. Asked directly rather than read from config.json, because
    /// the file is saved asynchronously: a card shown right after turning the switch on
    /// would otherwise still read "off" and stay unanswered.
    /// </param>
    public InstalledModService(Func<Task<SettingsService.ConfigData>> loadConfig, IAppLogger logger, Func<bool>? isEnabled = null, string? indexPath = null)
    {
        _loadConfig = loadConfig;
        _logger = logger;
        _isEnabled = isEnabled ?? (() => true);
        _indexPath = indexPath ?? Path.Combine(AppPaths.LocalFolder, AppFiles.InstalledModsIndex);
    }

    /// <summary>Raised (on a background thread) after a scan replaced what is known.</summary>
    public event Action? Changed;

    /// <summary>The Settings switch for the missing-mod check.</summary>
    public bool IsEnabled => _isEnabled();

    /// <summary>Reads the mods folders if that has not been done this run (or found no folder to read).</summary>
    public Task EnsureScannedAsync(CancellationToken ct = default)
        => _state == ModAvailabilityState.Ready ? Task.CompletedTask : ScanAsync(force: false, respectSwitch: true, ct);

    /// <summary>Reads the mods folders again, e.g. after mods were installed.</summary>
    public Task RescanAsync(CancellationToken ct = default) => ScanAsync(force: true, respectSwitch: true, ct);

    /// <summary>
    /// The mods folders as they are now, for planning an install from the import page. Reads them
    /// even with the check turned off: the user asked to install, and the plan needs to know what
    /// is already there. Shares the saved index, so only archives that changed are opened.
    /// </summary>
    public async Task<IReadOnlyList<InstalledModSnapshot>> ReadForInstallAsync(CancellationToken ct)
    {
        await ScanAsync(force: true, respectSwitch: false, ct).ConfigureAwait(false);
        return _snapshots;
    }

    /// <summary>
    /// Which of <paramref name="required"/> are not installed. Only a <see cref="ModAvailabilityState.Ready"/>
    /// answer lists missing mods; before the first scan has finished it says so instead of guessing.
    /// </summary>
    public ModAvailability Check(IEnumerable<string> required)
        => _state == ModAvailabilityState.Ready
            ? ModAvailabilityChecker.Check(required, _snapshots)
            : ModAvailability.Of(_state);

    public ModAvailability Check(IEnumerable<CardModRequirement> required)
        => _state == ModAvailabilityState.Ready
            ? ModAvailabilityChecker.Check(required, _snapshots)
            : ModAvailability.Of(_state);

    private async Task ScanAsync(bool force, bool respectSwitch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A caller that waited behind another scan finds the work done.
            if (!force && _state == ModAvailabilityState.Ready) return;

            // Turned off in Settings: leave the folders alone. Nothing asks while it is off,
            // and turning it back on scans on the next card shown.
            if (respectSwitch && !_isEnabled()) return;
            var config = await _loadConfig().ConfigureAwait(false);
            var targets = ModInstallService.TargetsFrom(config).Where(target => Directory.Exists(target.ModsDirectory)).ToList();
            if (targets.Count == 0)
            {
                // Told only when it changes: a pane that asks again on every "changed" would
                // otherwise go round in circles while no game folder is set.
                bool changed = _state != ModAvailabilityState.NotConfigured || _snapshots.Count > 0;
                _snapshots = [];
                _state = ModAvailabilityState.NotConfigured;
                if (changed) Changed?.Invoke();
                return;
            }

            _saved ??= InstalledModsFile.Load(_indexPath);
            var saved = _saved;
            var scanned = await Task.Run(() => targets.Select(target =>
            {
                var previous = saved.FirstOrDefault(game => game.Game == target.Game.ToString()
                    && string.Equals(game.ModsDirectory, target.ModsDirectory, StringComparison.OrdinalIgnoreCase))?.Files ?? [];
                var files = InstalledModCatalog.Scan(target.ModsDirectory, previous, ZipmodManifestReader.TryReadWithSlots, ct);
                return new InstalledModSnapshot(target.Game, target.ModsDirectory, files);
            }).ToList(), ct).ConfigureAwait(false);

            _snapshots = scanned;
            _state = ModAvailabilityState.Ready;
            var games = scanned.Select(snapshot => new InstalledModsGame(snapshot.Game.ToString(), snapshot.ModsDirectory, snapshot.Files)).ToList();
            _saved = games;
            try { await InstalledModsFile.SaveAsync(_indexPath, games, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only the next start loses: it opens the archives again.
                _logger.LogError("Mods.IndexSave", ex, _indexPath);
            }
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Mods.IndexScan", ex);
            // Better no answer than a wrong one: whatever was known before stays, and a first scan stays unanswered.
            if (_state != ModAvailabilityState.Ready) _state = ModAvailabilityState.Scanning;
        }
        finally { _gate.Release(); }
    }
}
