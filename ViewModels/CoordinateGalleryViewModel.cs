using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.ViewModels;

public partial class CoordinateGalleryViewModel : GalleryViewModelBase, IDisposable
{
    private readonly CoordinateCardService _cardService;
    private readonly SettingsService _settingsService;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly CoordinateMetadataService _metadataService;
    private readonly CoordinateCardCacheService _cardCacheService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly IAppLogger _logger;

    private const string TimingLibrary = "coordinates";

    public ObservableCollection<CoordinateCard> Cards { get; }
    public MetadataFilterState MetadataFilters { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsParsingMetadata))]
    public partial int PendingMetadataCount { get; set; }

    public bool IsParsingMetadata => PendingMetadataCount > 0;



    private readonly Dictionary<string, CoordinateCard> _cardIndex = new(StringComparer.OrdinalIgnoreCase);

    private readonly GalleryMetadataSession<CoordinateCard, CoordinateMetadata> _metadata;

    public CoordinateGalleryViewModel(CoordinateCardService cardService, SettingsService settingsService, ThumbnailCacheService thumbnailCacheService, CoordinateMetadataService metadataService, CoordinateCardCacheService cardCacheService, SettingsViewModel settingsViewModel, ThumbnailPriorityScheduler thumbnailScheduler, IAppLogger logger, ThumbnailPriorityScheduler? cacheProbeScheduler = null)
        : base(new ObservableCollection<CoordinateCard>(), thumbnailScheduler, cacheProbeScheduler)
    {
        Cards = (ObservableCollection<CoordinateCard>)_cardsSource;
        _cardService = cardService;
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _metadataService = metadataService;
        _cardCacheService = cardCacheService;
        _settingsViewModel = settingsViewModel;
        _logger = logger;
        _metadata = new(
            new MetadataScanCoordinator<CoordinateCard, CoordinateMetadata>(
                card => card.MetadataLoaded,
                _metadataService.TryGetCached,
                _metadataService.ParseAndCache,
                ApplyMetadata,
                action => _dispatcherQueue.TryEnqueue(() => action()),
                (card, error) => _logger.LogError(
                    error is OperationCanceledException ? "CoordinateGallery.ParseMetadataCanceled" : "CoordinateGallery.ParseMetadata",
                    error, card.FilePath)),
            new GalleryMetadataRefresh(_dispatcherQueue, RefreshMetadataFilter),
            _logger,
            "CoordinateGallery",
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
        _settingsViewModel.CoordinateResolutionFilterChanged += OnResolutionFilterChanged;
    }

    protected override bool CardPassesFilter(object card) =>
        card is CoordinateCard cc && BaseFilterPasses(cc);

    protected override async Task<int?> CountCardFilesOnDiskAsync()
        => await _cardService.CountCardFilesAsync((await _settingsService.LoadConfigAsync()).CoordinateFolderPaths);

    protected override int UnreadableCardFileCount => _cardService.LastScanUnreadableCount;

    protected override Task ReloadCardsAsync() => LoadCardsCommand.ExecuteAsync(null);

    private static CoordinateCard FromCache(CachedCardEntry entry, HashSet<string> staleThumbnails)
    {
        var card = new CoordinateCard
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
            _resolutionFilterEnabled = config.CoordinateResolutionFilterEnabled;
            _allowedResolutions = [.. config.CoordinateAllowedResolutions];
            _metadataService.PreloadAsync(cancellationToken).Observe(_logger, "CoordinateGallery.PreloadMetadata");

            var paths = config.CoordinateFolderPaths;
            using (BeginBulkCardMutation())
            using (CardsView.DeferRefresh())
            {
                Cards.Clear();
                _cardIndex.Clear();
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
                void AddRange((string Key, CoordinateCard Card)[] items, int start, int count)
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
                            Cards.Remove(old);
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
            Task.Run(() => _metadataService.Prune(liveCards)).Observe(_logger, "CoordinateGallery.PruneMetadata");
            StartMetadataScan();
        }, _logger, "CoordinateGallery.LoadCanceled", _metadata.CancelScan);

    internal Task StopMetadataAsync() => _metadata.StopAsync();

    private void StartMetadataScan() => _metadata.Start(Cards, ApplyFilter);

    private static void ApplyMetadata(CoordinateCard card, CoordinateMetadata meta)
    {
        card.MetadataSummary = meta.Details;
        card.CoordinateName = meta.CoordinateName ?? string.Empty;
        card.MetadataLoaded = true;
    }

    public bool TryApplyCachedThumbnail(CoordinateCard card)
        => TryResolveMemoryCachedThumbnailCore(
            card,
            item => _thumbnailCacheService.TryGetVerifiedCachedPath(item.FilePath, item.DateModified),
            _thumbnailCacheService.CacheGeneration);

    public void RequestThumbnail(
        CoordinateCard card,
        ThumbnailWorkPriority priority = ThumbnailWorkPriority.Prefetch)
        => RequestThumbnailCore(
            card, priority,
            item => _thumbnailCacheService.TryGetVerifiedCachedPath(item.FilePath, item.DateModified),
            (item, token) => _thumbnailCacheService.EnsureThumbnailAsync(item.FilePath, item.DateModified, token),
            _logger, "CoordinateGallery",
            (item, path) => _cardCacheService.SetThumbnailPath(item.FilePath, path),
            _thumbnailCacheService.CacheGeneration,
            (item, token) => _thumbnailCacheService.ProbeCachedPathAsync(item.FilePath, item.DateModified, token));

    public void ReleaseThumbnail(CoordinateCard card)
    {
        ReleaseThumbnailRequest(card.FilePath);
    }


    public CoordinateCard? GetRandomCard() => GetRandomVisibleCard<CoordinateCard>();

    public override bool MatchesBrowseCard(CardBase card, IReadOnlyList<string> keywords)
        => card is CoordinateCard coordinate && BaseFilterPasses(coordinate, keywords, includeFacet: false);

    private bool BaseFilterPasses(CoordinateCard card, IReadOnlyList<string>? keywords = null, bool includeFacet = true)
    {
        if (!OriginPasses(card) || (includeFacet && !FacetPasses(card))) return false;

        if (!CardMetadataQuery.MatchesText(card.MetadataSummary, card.FilePath, card.Author?.Name,
            card.MetadataLoaded ? card.CoordinateName : null, keywords ?? _searchKeywords)
            || !MetadataFilters.Matches(card.MetadataLoaded ? card.MetadataSummary : null)) return false;

        if (HasResolutionFilter && !_allowedResolutions.Contains(card.Resolution))
            return false;

        return true;
    }

    protected override void ApplyFilter()
    {
        if (TryApplyShuffleFilter()) return;

        var hasSearch = _searchKeywords.Length > 0;
        var filterRes = HasResolutionFilter;

        if (!hasSearch && !filterRes && !HasOriginFilter && !HasHiddenFilter && !HasFacetFilter && MetadataFilters.ActiveCount == 0)
        {
            CardsView.Filter = null!;
        }
        else
        {
            CardsView.Filter = item =>
            {
                if (item is not CoordinateCard card) return false;
                return BaseFilterPasses(card);
            };
        }
        RefreshFilterAndNotify();
    }

    private void OnCardAdded(CoordinateCard card)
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

    private void QueueMetadata(CoordinateCard card) => _metadata.Queue(card, RefreshMetadataFilter);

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
                Cards.Remove(existing);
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
        _settingsViewModel.CoordinateResolutionFilterChanged -= OnResolutionFilterChanged;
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
