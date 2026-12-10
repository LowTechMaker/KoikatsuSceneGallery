using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The gallery's half of the Studio companion (SceneGallery-InGamePicker,
/// <c>docs/contract.md</c> v1): keeps <c>UserData\SceneGallery\index.json</c> in
/// every game install the launcher knows up to date, and applies the events the
/// CharaStudio plugin leaves in the install's <c>inbox</c>.
/// </summary>
/// <remarks>
/// <para>
/// The plugin never writes the gallery's own state files: the stores read each
/// root once per session and rewrite it whole from memory, so an outside edit
/// would be lost or set aside. Everything the plugin says goes through
/// <see cref="CardStateService"/> and <see cref="UserCardRatingStore"/> here,
/// with the same rules as a click in the app.
/// </para>
/// <para>
/// Exports are debounced (library reloads, state and rating changes, launcher
/// edits all come in bursts) and read card files only for card versions the
/// <see cref="CardFactsCache"/> has not seen.
/// </para>
/// </remarks>
internal sealed class StudioCompanionService : IDisposable
{
    private static readonly TimeSpan ExportDebounce = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan InboxDebounce = TimeSpan.FromMilliseconds(500);
    private const string ActivityId = "studio-companion";

    private readonly GalleryViewModel _scenes;
    private readonly CharacterGalleryViewModel _characters;
    private readonly CoordinateGalleryViewModel _coordinates;
    private readonly CardStateService _states;
    private readonly UserCardRatingStore _ratings;
    private readonly LauncherService _launcher;
    private readonly SettingsViewModel _settings;
    private readonly ThumbnailCacheService _thumbnails;
    private readonly UsageRecordService _usage;
    private readonly PostSidecarCache? _sidecarCache;
    private readonly CapabilityRegistry? _capabilities;
    private readonly IBackgroundActivityCenter _activities;
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly CardFactsCache _facts;
    private readonly StudioInboxProcessor _inbox;
    private readonly AsyncDebouncedSaver _exportSaver;
    private readonly AsyncDebouncedSaver _inboxSaver;
    private readonly AsyncOperationDrain _operations = new();
    private readonly CancellationTokenSource _stopCts = new();
    private readonly Lock _gate = new();
    private readonly List<FileSystemWatcher> _watchers = [];

    // From the last export: how the inbox finds a card by path or by hash, whether
    // every library had loaded by then, and the scene roots (read on the UI thread).
    private Dictionary<string, (string Kind, string? Hash)> _cardsByPath = new(PathComparison.Comparer);
    private Dictionary<string, string> _pathByHash = new(StringComparer.Ordinal);
    private bool _cardsComplete;
    private string[] _sceneRoots = [];
    private bool _started;
    private int _disposed;

    // Which libraries have finished a load this session. The scenes warm up first and
    // the others seconds later (or only when their page opens), so an export before
    // that holds part of the cards: an event for a missing card is then kept, not
    // dropped, and the facts of unlisted cards are not forgotten.
    private const int ScenesLoaded = 1, CharactersLoaded = 2, CoordinatesLoaded = 4, AllLoaded = 7;
    private int _loadedLibraries;

    public StudioCompanionService(
        GalleryViewModel scenes,
        CharacterGalleryViewModel characters,
        CoordinateGalleryViewModel coordinates,
        CardStateService states,
        UserCardRatingStore ratings,
        LauncherService launcher,
        SettingsViewModel settings,
        ThumbnailCacheService thumbnails,
        UsageRecordService usage,
        IBackgroundActivityCenter activities,
        DispatcherQueue dispatcher,
        IAppLogger logger,
        PostSidecarCache? sidecarCache = null,
        CapabilityRegistry? capabilities = null)
    {
        _scenes = scenes;
        _characters = characters;
        _coordinates = coordinates;
        _states = states;
        _ratings = ratings;
        _launcher = launcher;
        _settings = settings;
        _thumbnails = thumbnails;
        _usage = usage;
        _sidecarCache = sidecarCache;
        _capabilities = capabilities;
        _activities = activities;
        _dispatcher = dispatcher;
        _logger = logger;
        _facts = new CardFactsCache(Path.Combine(AppPaths.LocalFolder, AppFiles.StudioCardFacts));
        _inbox = new StudioInboxProcessor(ApplyAsync, (message, ex) =>
            _logger.LogError("StudioCompanion.Inbox", ex ?? new InvalidDataException(message)));
        _exportSaver = new AsyncDebouncedSaver(ExportAsync, ExportDebounce,
            ex => _logger.LogError("StudioCompanion.Export", ex));
        _inboxSaver = new AsyncDebouncedSaver(ProcessInboxesAsync, InboxDebounce,
            ex => _logger.LogError("StudioCompanion.Inbox", ex));
    }

    private bool Enabled => _settings.StudioCompanionEnabled;

    /// <summary>Subscribes to what changes the index and schedules the first export. Call once, on the UI thread.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        // A library that already finished loading before Start counts as loaded.
        if (!_scenes.IsLoading && _scenes.Cards.Count > 0) MarkLoaded(ScenesLoaded);
        if (!_characters.IsLoading && _characters.Cards.Count > 0) MarkLoaded(CharactersLoaded);
        if (!_coordinates.IsLoading && _coordinates.Cards.Count > 0) MarkLoaded(CoordinatesLoaded);
        _scenes.CardsReloaded += OnScenesReloaded;
        _characters.CardsReloaded += OnCharactersReloaded;
        _coordinates.CardsReloaded += OnCoordinatesReloaded;
        _scenes.RatingResolver.PostsReloaded += ScheduleExport;
        _states.StateChanged += OnCardChanged;
        _ratings.RatingChanged += OnCardChanged;
        _launcher.Changed += OnLauncherChanged;
        _settings.ModAnalysisEnabledChanged += OnSettingChanged;
        _settings.StudioCompanionEnabledChanged += OnSettingChanged;
        ResetWatchers();
        ScheduleExport();
    }

    private void OnScenesReloaded() => OnLibraryReloaded(ScenesLoaded);
    private void OnCharactersReloaded() => OnLibraryReloaded(CharactersLoaded);
    private void OnCoordinatesReloaded() => OnLibraryReloaded(CoordinatesLoaded);

    private void OnLibraryReloaded(int library)
    {
        MarkLoaded(library);
        ScheduleExport();
    }

    private void MarkLoaded(int library)
    {
        int current;
        do current = Volatile.Read(ref _loadedLibraries);
        while ((current & library) == 0
            && Interlocked.CompareExchange(ref _loadedLibraries, current | library, current) != current);
    }

    private bool AllLibrariesLoaded => (Volatile.Read(ref _loadedLibraries) & AllLoaded) == AllLoaded;

    private void OnCardChanged(string _) => ScheduleExport();

    private void OnSettingChanged(bool _)
    {
        ResetWatchers();
        ScheduleExport();
    }

    private void OnLauncherChanged()
    {
        ResetWatchers();
        ScheduleExport();
    }

    private void ScheduleExport()
    {
        if (Enabled && !_operations.IsStopping) _exportSaver.Schedule();
    }

    // ------------------------------------------------------------------ export

    private sealed record Snapshot(
        IReadOnlyList<(StudioCardInput Card, DateTime Modified)> Cards, string[] SceneRoots, bool ModAnalysis, bool Complete);

    private async Task ExportAsync(CancellationToken _)
    {
        using var lease = _operations.TryEnter();
        if (lease is null || !Enabled) return;

        // Its own source, so cancelling from the activity list stops this export
        // only; the next change exports again (and reads on from the cache).
        using var exportCts = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token);
        try
        {
            await ExportCoreAsync(exportCts).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (exportCts.IsCancellationRequested)
        {
            // Stopped or cancelled by the user: what was read is kept for the next run.
            try { await _facts.SaveAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogError("StudioCompanion.SaveFacts", ex); }
        }
    }

    private async Task ExportCoreAsync(CancellationTokenSource exportCts)
    {
        var token = exportCts.Token;
        var installs = Installs();
        if (installs.Count == 0) return;

        var snapshot = await OnUiThreadAsync(Collect).ConfigureAwait(false);
        if (snapshot is null || token.IsCancellationRequested) return;

        await _states.EnsureLoadedAsync().ConfigureAwait(false);
        await Task.Run(() =>
        {
            _ratings.EnsureLoaded(snapshot.SceneRoots);

            IBackgroundActivityScope? activity = null;
            try
            {
                _facts.Refresh(
                    [.. snapshot.Cards.Select(entry => new CardFactsRequest(
                        entry.Card.Path, entry.Modified, entry.Card.Kind == StudioCardKind.Character))],
                    snapshot.ModAnalysis,
                    (done, total) =>
                    {
                        // Only a first export (or a big import) reads enough cards to be worth showing.
                        activity ??= _activities.Begin(ActivityId, UiText.Get("Activity_StudioCompanion"), exportCts.Cancel);
                        activity.Report($"{done} / {total}", (double)done / total);
                    },
                    token,
                    forgetUnlisted: snapshot.Complete);
            }
            finally
            {
                activity?.Dispose();
            }
        }, token).ConfigureAwait(false);

        var cards = snapshot.Cards
            .Select(entry => entry.Card with { Thumb = _thumbnails.TryGetVerifiedCachedPath(entry.Card.Path, entry.Modified) })
            .ToList();
        // Not ToDictionary: the same file can be listed by two libraries (overlapping
        // folders), and it is the same version either way.
        var modifiedByPath = new Dictionary<string, DateTime>(snapshot.Cards.Count, PathComparison.Comparer);
        foreach (var entry in snapshot.Cards) modifiedByPath[entry.Card.Path] = entry.Modified;
        CardFacts? FactsOf(StudioCardInput card) => _facts.TryGet(card.Path, modifiedByPath[card.Path]);

        var now = DateTimeOffset.Now;
        foreach (var install in installs)
        {
            token.ThrowIfCancellationRequested();
            var document = StudioIndexBuilder.Build(install.Game, now, snapshot.ModAnalysis, cards, FactsOf,
                path => _states.Get(path), path => _ratings.TryGetByPath(path));
            try
            {
                Directory.CreateDirectory(StudioCompanionPaths.Inbox(install.Folder));
                await AtomicJsonFile.WriteAsync(StudioCompanionPaths.Index(install.Folder), document,
                    StudioCompanionJson.Options, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One install on a disconnected drive must not stop the others.
                _logger.LogError("StudioCompanion.WriteIndex", ex, install.Folder);
            }
        }

        RememberCards(cards, FactsOf, snapshot);
        await _facts.SaveAsync(token).ConfigureAwait(false);

        // Events written while the gallery was closed (or before this first export) are
        // only applied now, when every card can be found by path or hash.
        _inboxSaver.Schedule();
    }

    /// <summary>The cards of the three libraries, read on the UI thread where the collections live.</summary>
    private Snapshot Collect()
    {
        var resolver = _scenes.RatingResolver;
        var sidecars = _sidecarCache?.SnapshotByPostKey();
        var cards = new List<(StudioCardInput, DateTime)>(_scenes.Cards.Count + _characters.Cards.Count + _coordinates.Cards.Count);

        IReadOnlyList<string> TagsFor(CardBase card)
        {
            if (sidecars is null || sidecars.Count == 0 || _capabilities is null)
                return [];
            var key = CardGroupKey.For(card, _capabilities, _logger);
            return sidecars.TryGetValue(key, out var summary)
                ? HomeCardText.Tags(summary.Tags, int.MaxValue)
                : [];
        }

        foreach (var card in _scenes.Cards)
        {
            var postKey = resolver.PostKeyOf(card);
            var post = postKey is null ? null : resolver.PostInfo(postKey);
            var title = HomeCardText.Title(post?.Title, card.FileName,
                Path.GetFileName(Path.GetDirectoryName(card.FilePath)), resolver.FolderArtworkId(card), card.Author?.Key.Id);
            cards.Add((new StudioCardInput(card.FilePath, StudioCardKind.Scene, card.Game, title, card.Author?.Name,
                HomeCardText.Tags(post?.Tags ?? [], int.MaxValue), card.Rating, card.Width, card.Height, card.DateModified, null),
                card.DateModified));
        }

        foreach (var card in _characters.Cards)
        {
            cards.Add((new StudioCardInput(card.FilePath, StudioCardKind.Character, card.Game, card.CharacterName,
                card.Author?.Name, TagsFor(card), null, card.Width, card.Height, card.DateModified, null), card.DateModified));
        }

        foreach (var card in _coordinates.Cards)
        {
            cards.Add((new StudioCardInput(card.FilePath, StudioCardKind.Coordinate, GameVersion.Unknown, card.CoordinateName,
                card.Author?.Name, TagsFor(card), null, card.Width, card.Height, card.DateModified, null), card.DateModified));
        }

        return new Snapshot(cards, [.. _settings.FolderPaths], _settings.ModAnalysisEnabled, AllLibrariesLoaded);
    }

    private void RememberCards(IReadOnlyList<StudioCardInput> cards, Func<StudioCardInput, CardFacts?> factsOf, Snapshot snapshot)
    {
        var byPath = new Dictionary<string, (string, string?)>(PathComparison.Comparer);
        var byHash = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            var hash = factsOf(card)?.Hash;
            byPath[card.Path] = (card.Kind, hash);
            if (hash is not null) byHash.TryAdd(hash, card.Path);
        }

        lock (_gate)
        {
            _cardsByPath = byPath;
            _pathByHash = byHash;
            _cardsComplete = snapshot.Complete;
            _sceneRoots = snapshot.SceneRoots;
        }
    }

    // ------------------------------------------------------------------ inbox

    private async Task ProcessInboxesAsync(CancellationToken _)
    {
        using var lease = _operations.TryEnter();
        if (lease is null || !Enabled) return;
        lock (_gate)
        {
            // Nothing exported yet: no card could be found, so wait for the first export.
            if (_cardsByPath.Count == 0) return;
        }

        try
        {
            foreach (var install in Installs())
            {
                var result = await _inbox.ProcessAsync(StudioCompanionPaths.Inbox(install.Folder), _stopCts.Token).ConfigureAwait(false);
                // The plugin drops its local overlay only once an index newer than the
                // event is out. A state change re-exports by itself, but an event that
                // changed nothing (or was dropped) would leave the overlay waiting.
                if (result.Applied > 0 || result.Dropped > 0) ScheduleExport();
            }
        }
        catch (OperationCanceledException) when (_stopCts.IsCancellationRequested)
        {
            // Closing: the files stay and are applied on the next start.
        }
    }

    private async Task<StudioInboxApplyResult> ApplyAsync(StudioInboxEvent e, CancellationToken token)
    {
        string path;
        string kind;
        string? hash;
        string[] sceneRoots;
        lock (_gate)
        {
            sceneRoots = _sceneRoots;
            if (_cardsByPath.TryGetValue(e.Path, out var known))
            {
                path = e.Path;
                (kind, hash) = known;
            }
            else if (e.Hash is not null && _pathByHash.TryGetValue(e.Hash, out var moved))
            {
                path = moved;
                (kind, hash) = _cardsByPath[moved];
            }
            else
            {
                // A library still loading may hold the card: keep the event until
                // an export has seen every library.
                return _cardsComplete ? StudioInboxApplyResult.CardNotFound : StudioInboxApplyResult.Retry;
            }
        }

        switch (e.Action)
        {
            case StudioInboxAction.Used:
                if (token.IsCancellationRequested || _operations.IsStopping)
                    return StudioInboxApplyResult.Retry;
                _states.MarkUsed([path], e.At);
                _usage.Record([path], UsageOperations.StudioUsed, e.At);
                return StudioInboxApplyResult.Applied;

            case StudioInboxAction.Queued or StudioInboxAction.Liked or StudioInboxAction.Hidden:
                var flag = e.Action switch
                {
                    StudioInboxAction.Queued => CardFlag.Queued,
                    StudioInboxAction.Liked => CardFlag.Liked,
                    _ => CardFlag.Hidden,
                };
                return await _states.SetAsync([path], flag, e.Flag).ConfigureAwait(false) == 0
                    ? StudioInboxApplyResult.Applied
                    : StudioInboxApplyResult.Retry;

            case StudioInboxAction.Rating:
                // The user's own rating exists for scenes only (CardRatingActions).
                if (kind != StudioCardKind.Scene) return StudioInboxApplyResult.Ignored;
                hash ??= await Task.Run(() => CardPayloadHash.TryCompute(path, token), token).ConfigureAwait(false);
                if (hash is null) return StudioInboxApplyResult.CardNotFound;
                // The roots of the last export, read on the UI thread: FolderPaths is
                // an ObservableCollection and must not be enumerated from here.
                _ratings.EnsureLoaded(sceneRoots);
                if (e.Rating is { } rating)
                {
                    return await _ratings.SetAsync(path, hash, rating, token).ConfigureAwait(false)
                        ? StudioInboxApplyResult.Applied
                        : StudioInboxApplyResult.Retry;
                }
                // Nothing to clear is what was asked; a rating that is there but could
                // not be removed (a read-only root, say) is tried again.
                if (_ratings.TryGetByPath(path) is null) return StudioInboxApplyResult.Applied;
                return await _ratings.ClearAsync(path, hash, token).ConfigureAwait(false)
                    ? StudioInboxApplyResult.Applied
                    : StudioInboxApplyResult.Retry;

            default:
                return StudioInboxApplyResult.Ignored;
        }
    }

    // ------------------------------------------------------------------ installs and watchers

    private IReadOnlyList<GameInstallation> Installs() =>
        [.. _launcher.State.Installs
            .Where(install => !string.IsNullOrWhiteSpace(install.Folder) && Directory.Exists(install.Folder))
            .DistinctBy(install => Path.GetFullPath(install.Folder), PathComparison.Comparer)];

    /// <summary>
    /// One watcher per install's inbox; rebuilt when the installs or the switch
    /// change. Off the calling thread: it touches each game folder on disk.
    /// </summary>
    private void ResetWatchers() =>
        Task.Run(ResetWatchersCore).Observe(_logger, "StudioCompanion.Watchers");

    private void ResetWatchersCore()
    {
        lock (_gate)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            if (!Enabled || _operations.IsStopping || Volatile.Read(ref _disposed) != 0) return;

            foreach (var install in Installs())
            {
                try
                {
                    var inbox = StudioCompanionPaths.Inbox(install.Folder);
                    Directory.CreateDirectory(inbox);
                    var watcher = new FileSystemWatcher(inbox, "*.json")
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        IncludeSubdirectories = false,
                    };
                    watcher.Created += OnInboxChanged;
                    watcher.Renamed += OnInboxChanged;
                    watcher.Changed += OnInboxChanged;
                    watcher.Error += (_, args) =>
                    {
                        // A buffer overflow loses events, not files: a full pass picks them up.
                        _logger.LogError("StudioCompanion.Watcher", args.GetException(), inbox);
                        _inboxSaver.Schedule();
                    };
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _logger.LogError("StudioCompanion.Watcher", ex, install.Folder);
                }
            }
        }
    }

    private void OnInboxChanged(object sender, FileSystemEventArgs e)
    {
        if (!_operations.IsStopping) _inboxSaver.Schedule();
    }

    private Task<T?> OnUiThreadAsync<T>(Func<T> read) where T : class
    {
        var done = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _dispatcher.TryEnqueue(() =>
        {
            try
            {
                done.TrySetResult(Volatile.Read(ref _disposed) != 0 ? null : read());
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        if (!queued) done.TrySetResult(null);
        return done.Task;
    }

    // ------------------------------------------------------------------ lifetime

    public Task StopAsync()
    {
        // A first export can read every card in the library; closing must not wait for it.
        try { _stopCts.Cancel(); }
        catch (ObjectDisposedException) { }

        var drained = _operations.StopAsync();
        lock (_gate)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
        }
        return drained;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_started)
        {
            _scenes.CardsReloaded -= OnScenesReloaded;
            _characters.CardsReloaded -= OnCharactersReloaded;
            _coordinates.CardsReloaded -= OnCoordinatesReloaded;
            _scenes.RatingResolver.PostsReloaded -= ScheduleExport;
            _states.StateChanged -= OnCardChanged;
            _ratings.RatingChanged -= OnCardChanged;
            _launcher.Changed -= OnLauncherChanged;
            _settings.ModAnalysisEnabledChanged -= OnSettingChanged;
            _settings.StudioCompanionEnabledChanged -= OnSettingChanged;
        }

        lock (_gate)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
        }
        _exportSaver.Dispose();
        _inboxSaver.Dispose();
        _stopCts.Dispose();
    }
}
