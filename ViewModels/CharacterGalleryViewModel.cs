using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.ViewModels;

public enum CardSourceFilterOption
{
    All,
    KoikatsuSunshine,
    KoikatsuHF,
    Madevil,
    Unknown
}

public partial class CharacterGalleryViewModel : GalleryViewModelBase, IDisposable
{
    private readonly CharacterCardService _cardService;
    private readonly SettingsService _settingsService;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly CharacterMetadataService _metadataService;
    private readonly CharacterCardCacheService _cardCacheService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly IAppLogger _logger;
    private readonly CharacterAnnotationStore? _annotationStore;

    private const string TimingLibrary = "characters";

    public ObservableCollection<CharacterCard> Cards { get; }
    public MetadataFilterState MetadataFilters { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsParsingMetadata))]
    public partial int PendingMetadataCount { get; set; }

    public bool IsParsingMetadata => PendingMetadataCount > 0;

    [ObservableProperty]
    public partial CardSourceFilterOption SourceFilter { get; set; } = CardSourceFilterOption.All;

    private bool HasSourceFilter => SourceFilter != CardSourceFilterOption.All;


    private readonly Dictionary<string, CharacterCard> _cardIndex = new(StringComparer.OrdinalIgnoreCase);
    // Case-insensitive to match _cardIndex above; safe only because removal
    // now reads CharacterCard.IndexedVersionKey rather than re-deriving the key.
    private readonly Dictionary<string, List<CharacterCard>> _versionIndex =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly GalleryMetadataSession<CharacterCard, CharacterMetadata> _metadata;

    public event Action<string>? VersionIndexChanged;

    public CharacterGalleryViewModel(CharacterCardService cardService, SettingsService settingsService, ThumbnailCacheService thumbnailCacheService, CharacterMetadataService metadataService, CharacterCardCacheService cardCacheService, SettingsViewModel settingsViewModel, ThumbnailPriorityScheduler thumbnailScheduler, IAppLogger logger, ThumbnailPriorityScheduler? cacheProbeScheduler = null)
        : this(cardService, settingsService, thumbnailCacheService, metadataService, cardCacheService, settingsViewModel, thumbnailScheduler, logger, cacheProbeScheduler, annotationStore: null)
    {
    }

    internal CharacterGalleryViewModel(CharacterCardService cardService, SettingsService settingsService, ThumbnailCacheService thumbnailCacheService, CharacterMetadataService metadataService, CharacterCardCacheService cardCacheService, SettingsViewModel settingsViewModel, ThumbnailPriorityScheduler thumbnailScheduler, IAppLogger logger, ThumbnailPriorityScheduler? cacheProbeScheduler, CharacterAnnotationStore? annotationStore)
        : base(new ObservableCollection<CharacterCard>(), thumbnailScheduler, cacheProbeScheduler)
    {
        Cards = (ObservableCollection<CharacterCard>)_cardsSource;
        _cardService = cardService;
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _metadataService = metadataService;
        _cardCacheService = cardCacheService;
        _settingsViewModel = settingsViewModel;
        _logger = logger;
        _annotationStore = annotationStore;
        _metadata = new(
            new MetadataScanCoordinator<CharacterCard, CharacterMetadata>(
                card => card.MetadataLoaded,
                _metadataService.TryGetCached,
                _metadataService.ParseAndCache,
                (card, meta) => { ApplyMetadata(card, meta); UpdateVersionIndex(card); },
                action => _dispatcherQueue.TryEnqueue(() => action()),
                (card, error) => _logger.LogError(
                    error is OperationCanceledException ? "CharacterGallery.ParseMetadataCanceled" : "CharacterGallery.ParseMetadata",
                    error, card.FilePath)),
            new GalleryMetadataRefresh(_dispatcherQueue, RefreshMetadataFilter),
            _logger,
            "CharacterGallery",
            () => _metadataService.IsLoaded,
            _metadataService.PreloadAsync);
        _metadata.PendingCountChanged += count => PendingMetadataCount = count;
        MetadataFilters.PropertyChanged += (_, _) =>
        {
            if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
            ApplyFilter();
        };

        _thumbnailCacheService.CacheInvalidated += OnThumbnailCacheInvalidated;
        _thumbnailCacheService.ThumbnailFileFailed += OnThumbnailFileFailed;
        _cardService.CardAdded += OnCardAdded;
        _cardService.CardRemoved += OnCardRemoved;

        _settingsViewModel.ShowFileNamesChanged += OnShowFileNamesSettingChanged;
        _settingsViewModel.CharacterResolutionFilterChanged += OnResolutionFilterChanged;
    }

    protected override bool CardPassesFilter(object card) =>
        card is CharacterCard cc && BaseFilterPasses(cc);

    partial void OnSourceFilterChanged(CardSourceFilterOption value)
    {
        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    protected override async Task<int?> CountCardFilesOnDiskAsync()
        => await _cardService.CountCardFilesAsync((await _settingsService.LoadConfigAsync()).CharacterFolderPaths);

    protected override int UnreadableCardFileCount => _cardService.LastScanUnreadableCount;

    protected override Task ReloadCardsAsync() => LoadCardsCommand.ExecuteAsync(null);

    private CharacterCard FromCache(CachedCardEntry entry, HashSet<string> staleThumbnails)
    {
        var card = new CharacterCard
        {
            FilePath = entry.FilePath,
            FileSize = entry.FileSize,
            DateModified = new DateTime(entry.DateModifiedTicks),
            DateCreated = new DateTime(entry.DateCreatedTicks),
            Width = entry.Width,
            Height = entry.Height,
        };
        if (entry.ThumbnailPath is not null && !staleThumbnails.Contains(entry.FilePath))
            card.ThumbnailPath = entry.ThumbnailPath;
        _cardService.ApplyAnnotations(card);
        return card;
    }

    [RelayCommand]
    private Task LoadCardsAsync()
        => RunLoadAsync(async cancellationToken =>
        {
            var timing = StartupTimingRecorder.IsFirstLoad(TimingLibrary) ? new List<StartupPhase>() : null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long Lap()
            {
                var ms = clock.ElapsedMilliseconds;
                clock.Restart();
                return ms;
            }

            var config = await _settingsService.LoadConfigAsync();
            cancellationToken.ThrowIfCancellationRequested();
            ShowFileNames = config.ShowFileNames;
            _resolutionFilterEnabled = config.CharacterResolutionFilterEnabled;
            _allowedResolutions = [.. config.CharacterAllowedResolutions];
            _metadataService.PreloadAsync(cancellationToken).Observe(_logger, "CharacterGallery.PreloadMetadata");

            var paths = config.CharacterFolderPaths;
            // A reload is the moment an edit made outside the app should show up.
            _annotationStore?.ClearCache();
            using (BeginBulkCardMutation())
            using (CardsView.DeferRefresh())
            {
                Cards.Clear();
                _cardIndex.Clear();
                _versionIndex.Clear();
            }

            Lap();
            var cached = await Task.Run(() => _cardCacheService.LoadAll(), cancellationToken);
            var relevantCached = CardCacheSnapshot.FilterByRoots(cached, paths);
            timing?.Add(new(TimingLibrary, "cache.read", Lap(), [("cached", cached.Count), ("relevant", relevantCached.Count)]));

            var staleThumbnails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (relevantCached.Count > 0)
            {
                var presence = await Task.Run(() => ThumbnailPresence.Find(
                    relevantCached.Select(kv => (kv.Key, kv.Value.ThumbnailPath))), cancellationToken);
                staleThumbnails.UnionWith(presence.Missing);
                timing?.Add(new(TimingLibrary, "thumbs.check", Lap(), [("folders", presence.FoldersListed), ("missing", presence.Missing.Count)]));

                var made = await Task.Run(() => relevantCached
                    .Select(kv => (kv.Key, Card: FromCache(kv.Value, staleThumbnails)))
                    .ToArray(), cancellationToken);
                const int FirstScreen = AppLimits.FirstScreenCards;
                const int ChunkSize = AppLimits.BulkCardUiChunkSize;
                void AddRange((string Key, CharacterCard Card)[] items, int start, int count)
                {
                    var end = start + count;
                    for (var i = start; i < end; i++)
                    {
                        var (filePath, card) = items[i];
                        if (card.ThumbnailPath is not null)
                            _thumbnailPathCache[filePath] = card.ThumbnailPath;
                        if (_cardIndex.TryAdd(card.FilePath, card))
                            Cards.Add(card);
                    }
                }
                var firstCount = Math.Min(FirstScreen, made.Length);
                using (BeginBulkCardMutation())
                using (CardsView.DeferRefresh())
                    AddRange(made, 0, firstCount);
                ApplyFilter();
                await YieldToUiAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (made.Length > firstCount)
                {
                    using (BeginBulkCardMutation())
                    using (CardsView.DeferRefresh())
                    {
                        for (var offset = firstCount; offset < made.Length; offset += ChunkSize)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var count = Math.Min(ChunkSize, made.Length - offset);
                            AddRange(made, offset, count);
                            if (offset + count < made.Length)
                                await YieldToUiAsync(cancellationToken);
                        }
                    }
                    ApplyFilter();
                }
                RaiseViewRefreshed();
                timing?.Add(new(TimingLibrary, "cache.shown", Lap(), [("cards", Cards.Count)]));
            }

            var seen = new CardScanTracker(relevantCached);
            var addedOrChanged = 0;
            await _cardService.ScanFoldersAsync(paths, batch =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var card in batch)
                    seen.MarkRead(card.FilePath, card.DateCreated);

                PublishScannedBatch(() =>
                {
                    foreach (var fresh in batch)
                    {
                        if (_cardIndex.TryGetValue(fresh.FilePath, out var existing))
                        {
                            if (existing.DateModified.Ticks == fresh.DateModified.Ticks && existing.FileSize == fresh.FileSize)
                                continue;

                            _cardIndex.Remove(fresh.FilePath);
                            RemoveFromVersionIndex(existing);
                            Cards.Remove(existing);
                        }

                        if (_cardIndex.TryAdd(fresh.FilePath, fresh))
                        {
                            Cards.Add(fresh);
                            addedOrChanged++;
                        }
                    }
                }, cancellationToken);
            }, cancellationToken, skip: file =>
                seen.SkipUnchanged(file.FullName, file.Length, file.LastWriteTime, file.CreationTime));
            var scan = _cardService.LastScanCounts;
            timing?.Add(new(TimingLibrary, "scan", Lap(), [("listed", scan.Listed), ("opened", scan.Opened), ("reused", scan.Reused),
                ("unreadable", _cardService.LastScanUnreadableCount), ("addedOrChanged", addedOrChanged)]));

            var toRemove = seen.Missing(_cardIndex.Keys).ToList();
            if (toRemove.Count > 0)
            {
                using (BeginBulkCardMutation())
                using (CardsView.DeferRefresh())
                {
                    foreach (var path in toRemove)
                    {
                        if (_cardIndex.Remove(path, out var old))
                        {
                            RemoveFromVersionIndex(old);
                            Cards.Remove(old);
                        }
                    }
                }
            }

            var newCache = CardCacheSnapshot.BuildEntries(
                _cardIndex.Values,
                card => card.FilePath,
                card => card.FileSize,
                card => card.DateModified,
                card => card.Width,
                card => card.Height,
                card => card.ThumbnailPath,
                card => card.DateCreated,
                seen,
                cancellationToken);
            var cacheChanged = !CardCacheReuse.SameEntries(cached, newCache);
            if (cacheChanged)
                await Task.Run(() => _cardCacheService.UpdateAll(newCache), cancellationToken);
            timing?.Add(new(TimingLibrary, "cache.write", Lap(), [("written", cacheChanged ? 1 : 0), ("removed", toRemove.Count)]));

            if (timing is not null)
            {
                timing.Add(new(TimingLibrary, "load.finished", StartupTimingRecorder.SinceProcessStart, [("cards", Cards.Count)]));
                StartupTimingRecorder.Write(TimingLibrary, timing);
            }

            ApplyFilter();
            _cardService.StartWatching(paths);
            var liveCards = Cards.ToArray();
            Task.Run(() => _metadataService.Prune(liveCards)).Observe(_logger, "CharacterGallery.PruneMetadata");
            StartMetadataScan();
        }, _logger, "CharacterGallery.LoadCanceled", _metadata.CancelScan);

    internal Task StopMetadataAsync() => _metadata.StopAsync();

    private void StartMetadataScan() => _metadata.Start(Cards, ApplyFilter);

    private static void ApplyMetadata(CharacterCard card, CharacterMetadata meta)
    {
        card.MetadataSummary = meta.Details;
        card.CharacterName = meta.FullName;
        card.Game = meta.Game;
        card.IsMadevil = meta.IsMadevil;
        card.Source = meta.Source;
        card.MetadataLoaded = true;
    }

    /// <summary>
    /// The character a card is filed under: its own name, unless the user
    /// attached it to another character.
    /// </summary>
    private static string? EffectiveVersionKey(CharacterCard card)
        => card.CharacterGroupKey is { Length: > 0 } group
            ? group
            : (string.IsNullOrWhiteSpace(card.CharacterName) ? null : card.CharacterName);

    private void UpdateVersionIndex(CharacterCard card)
    {
        var key = EffectiveVersionKey(card);
        if (key is null) return;

        // The key can change under a card: metadata may re-parse, or the user
        // may attach it to a different character. Leave the old group first.
        if (card.IndexedVersionKey is { } previous
            && !string.Equals(previous, key, StringComparison.OrdinalIgnoreCase))
        {
            RemoveFromVersionIndex(card);
        }

        if (!_versionIndex.TryGetValue(key, out var group))
        {
            group = [];
            _versionIndex[key] = group;
        }
        if (!group.Contains(card))
            group.Add(card);

        // Store the key as looked up rather than hunting for the dictionary's
        // own spelling: the index compares case-insensitively, so this finds
        // the same group, and searching the key set would be O(characters) on
        // every card of every scan.
        card.IndexedVersionKey = key;

        RankGroup(group);

        VersionIndexChanged?.Invoke(card.IndexedVersionKey);
    }

    /// <summary>
    /// Reorders one character's cards, marks the one that represents it, and
    /// tells every card how many live what-if versions the character has.
    /// </summary>
    private static void RankGroup(List<CharacterCard> group)
    {
        var primary = CharacterVersionRanker.SortAndFindPrimary(
            group,
            card => card.FileTimestamp,
            card => card.VersionKind,
            card => card.IsSuperseded);

        var alternates = group.Count(card =>
            CharacterVersionRanker.CountsAsLiveAlternate(card.VersionKind, card.IsSuperseded));

        for (var i = 0; i < group.Count; i++)
        {
            group[i].VersionCount = group.Count;
            group[i].IsLatestVersion = i == primary;
            group[i].AlternateVersionCount = alternates;
        }
    }

    private void RemoveFromVersionIndex(CharacterCard card)
    {
        if (card.IndexedVersionKey is not { } key) return;
        if (!_versionIndex.TryGetValue(key, out var group)) return;

        group.Remove(card);
        card.IndexedVersionKey = null;

        if (group.Count == 0)
        {
            _versionIndex.Remove(key);
            VersionIndexChanged?.Invoke(key);
            return;
        }

        RankGroup(group);

        VersionIndexChanged?.Invoke(key);
    }

    /// <summary>
    /// The cards filed under one character, or null when there is only one.
    /// A copy: the index's own list is reordered as cards arrive.
    /// </summary>
    public List<CharacterCard>? GetVersions(string characterName)
    {
        if (string.IsNullOrWhiteSpace(characterName)) return null;
        return _versionIndex.TryGetValue(characterName, out var group) && group.Count > 1
            ? [.. group]
            : null;
    }

    /// <summary>
    /// Records the user's annotation for one card and re-files it.
    /// </summary>
    /// <remarks>
    /// One card in, one card out: the index is adjusted in place rather than
    /// rebuilt, so annotating a card never rescans the library.
    /// </remarks>
    public async Task ApplyAnnotationAsync(
        CharacterCard card,
        CharacterVersionKind kind,
        bool superseded,
        string? note,
        string? groupKey)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (_annotationStore is not null)
            await _annotationStore.UpdateAsync(card.FilePath, kind, superseded, note, groupKey).ConfigureAwait(true);

        RemoveFromVersionIndex(card);
        card.VersionKind = kind;
        card.IsSuperseded = superseded;
        card.VersionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        card.CharacterGroupKey = string.IsNullOrWhiteSpace(groupKey) ? null : groupKey.Trim();
        UpdateVersionIndex(card);

        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    /// <summary>The key a card is filed under, for callers that follow the index.</summary>
    public string? GetVersionKey(CharacterCard card) => card.IndexedVersionKey;

    /// <summary>
    /// Every character in the index with its card count, each flagged with
    /// whether it belongs to <paramref name="author"/>.
    /// </summary>
    /// <remarks>
    /// The flag rather than a filter: versions of a character come from the
    /// same author, so the picker leads with those, but a card can legitimately
    /// be a variant of someone else's character, so the rest stay reachable.
    /// </remarks>
    public List<(string Key, int Count, bool SameAuthor)> GetVersionGroupKeys(AuthorDisplay? author = null)
        => [.. _versionIndex
            .Select(pair => (
                pair.Key,
                pair.Value.Count,
                SameAuthor: author is not null
                            && pair.Value.Any(card => card.Author?.Key == author.Key)))
            .OrderBy(entry => entry.Key, StringComparer.CurrentCulture)];

    public bool TryApplyCachedThumbnail(CharacterCard card)
        => TryResolveMemoryCachedThumbnailCore(
            card,
            item => _thumbnailCacheService.TryGetVerifiedCachedPath(item.FilePath, item.DateModified),
            _thumbnailCacheService.CacheGeneration);

    public void RequestThumbnail(
        CharacterCard card,
        ThumbnailWorkPriority priority = ThumbnailWorkPriority.Prefetch)
        => RequestThumbnailCore(
            card, priority,
            item => _thumbnailCacheService.TryGetVerifiedCachedPath(item.FilePath, item.DateModified),
            (item, token) => _thumbnailCacheService.EnsureThumbnailAsync(item.FilePath, item.DateModified, token),
            _logger, "CharacterGallery",
            (item, path) => _cardCacheService.SetThumbnailPath(item.FilePath, path),
            _thumbnailCacheService.CacheGeneration,
            (item, token) => _thumbnailCacheService.ProbeCachedPathAsync(item.FilePath, item.DateModified, token));

    public void ReleaseThumbnail(CharacterCard card)
    {
        ReleaseThumbnailRequest(card.FilePath);
    }


    public CharacterCard? GetRandomCard() => GetRandomVisibleCard<CharacterCard>();

    public override bool MatchesBrowseCard(CardBase card, IReadOnlyList<string> keywords)
        => card is CharacterCard character && BaseFilterPasses(character, keywords, includeFacet: false);

    private bool BaseFilterPasses(CharacterCard card, IReadOnlyList<string>? keywords = null, bool includeFacet = true)
    {
        var terms = keywords ?? _searchKeywords;

        // One character, one tile: only the card that represents it appears.
        // Marking a card is information, not a way to add tiles — a character
        // whose versions were each given a tile ended up scattered across the
        // gallery by filename order, which is worse than not marking at all.
        // The one exception is a search: a note written on a hidden version is
        // useful only if searching for it can surface that version.
        if (!(card.IsLatestVersion
              || CardMetadataQuery.NoteMatches(card.VersionNote, terms))
            || !OriginPasses(card))
        {
            return false;
        }

        if (!CardMetadataQuery.MatchesText(card.MetadataSummary, card.FilePath, card.Author?.Name,
            card.MetadataLoaded ? card.CharacterName : null, terms, card.VersionNote)
            || !MetadataFilters.Matches(card.MetadataLoaded ? card.MetadataSummary : null)) return false;

        if (includeFacet && !FacetPasses(card))
            return false;

        if (HasResolutionFilter && !_allowedResolutions.Contains(card.Resolution))
            return false;

        if (SourceFilter != CardSourceFilterOption.All)
        {
            if (!card.MetadataLoaded) return false;
            var target = SourceFilter switch
            {
                CardSourceFilterOption.KoikatsuSunshine => CardSource.KoikatsuSunshine,
                CardSourceFilterOption.KoikatsuHF => CardSource.KoikatsuHF,
                CardSourceFilterOption.Madevil => CardSource.Madevil,
                _ => CardSource.Unknown
            };
            if (card.Source != target) return false;
        }

        return true;
    }

    protected override void ApplyFilter()
    {
        if (TryApplyShuffleFilter()) return;

        var hasSearch = _searchKeywords.Length > 0;
        var filterRes = HasResolutionFilter;
        var hasSourceFilter = SourceFilter != CardSourceFilterOption.All;

        if (!hasSearch && !filterRes && !hasSourceFilter && !HasOriginFilter && !HasHiddenFilter && !HasFacetFilter
            && MetadataFilters.ActiveCount == 0)
        {
            CardsView.Filter = item =>
            {
                if (item is not CharacterCard card) return false;
                return card.IsLatestVersion;
            };
        }
        else
        {
            CardsView.Filter = item =>
            {
                if (item is not CharacterCard card) return false;
                return BaseFilterPasses(card);
            };
        }
        RefreshFilterAndNotify();
    }

    private void OnCardAdded(CharacterCard card)
    {
        _cardCacheService.Add(new CachedCardEntry(
            card.FilePath, card.FileSize, card.DateModified.Ticks,
            card.Width, card.Height, null, card.DateCreated.Ticks));
        _dispatcherQueue.TryEnqueue(() =>
        {
            if (!_cardIndex.TryAdd(card.FilePath, card)) return;
            Cards.Add(card);
            RequestThumbnail(card);
            QueueMetadata(card);
        });
    }

    private void QueueMetadata(CharacterCard card) => _metadata.Queue(card, RefreshMetadataFilter);

    private void RefreshMetadataFilter()
    {
        CardsView.RefreshFilter();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnCardRemoved(string path)
    {
        _cardCacheService.Remove(path);
        _dispatcherQueue.TryEnqueue(() =>
        {
            if (_cardIndex.Remove(path, out var existing))
            {
                RemoveFromVersionIndex(existing);
                Cards.Remove(existing);
            }
        });
    }

    public void Dispose()
    {
        DisposeWorkCancellationSources();
        _metadata.Dispose();
        _thumbnailCacheService.CacheInvalidated -= OnThumbnailCacheInvalidated;
        _thumbnailCacheService.ThumbnailFileFailed -= OnThumbnailFileFailed;
        _cardService.CardAdded -= OnCardAdded;
        _cardService.CardRemoved -= OnCardRemoved;
        _settingsViewModel.ShowFileNamesChanged -= OnShowFileNamesSettingChanged;
        _settingsViewModel.CharacterResolutionFilterChanged -= OnResolutionFilterChanged;
        GC.SuppressFinalize(this);
    }

    public override void Activate()
    {
        base.Activate();
        if (Cards.Count > 0)
            StartMetadataScan();
    }

    public override void CancelPendingWork()
    {
        base.CancelPendingWork();
        _metadata.Suspend();
    }
}
