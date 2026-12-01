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
    private readonly SettingsViewModel _settingsViewModel;
    private readonly IAppLogger _logger;

    public ObservableCollection<CoordinateCard> Cards { get; }
    public MetadataFilterState MetadataFilters { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsParsingMetadata))]
    public partial int PendingMetadataCount { get; set; }

    public bool IsParsingMetadata => PendingMetadataCount > 0;



    private readonly Dictionary<string, CoordinateCard> _cardIndex = new(StringComparer.OrdinalIgnoreCase);

    private readonly GalleryMetadataSession<CoordinateCard, CoordinateMetadata> _metadata;

    public CoordinateGalleryViewModel(CoordinateCardService cardService, SettingsService settingsService, ThumbnailCacheService thumbnailCacheService, CoordinateMetadataService metadataService, SettingsViewModel settingsViewModel, ThumbnailPriorityScheduler thumbnailScheduler, IAppLogger logger)
        : base(new ObservableCollection<CoordinateCard>(), thumbnailScheduler)
    {
        Cards = (ObservableCollection<CoordinateCard>)_cardsSource;
        _cardService = cardService;
        _settingsService = settingsService;
        _thumbnailCacheService = thumbnailCacheService;
        _metadataService = metadataService;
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
            "CoordinateGallery");
        _metadata.PendingCountChanged += count => PendingMetadataCount = count;
        MetadataFilters.PropertyChanged += (_, _) =>
        {
            if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
            ApplyFilter();
        };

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

    [RelayCommand]
    private Task LoadCardsAsync()
        => RunLoadAsync(async cancellationToken =>
        {
            var config = await _settingsService.LoadConfigAsync();
            cancellationToken.ThrowIfCancellationRequested();
            ShowFileNames = config.ShowFileNames;
            _resolutionFilterEnabled = config.CoordinateResolutionFilterEnabled;
            _allowedResolutions = [.. config.CoordinateAllowedResolutions];

            var paths = config.CoordinateFolderPaths;
            Cards.Clear();
            _cardIndex.Clear();

            // Timed on the run's first load only (startup_timing.log). This library
            // has no card cache: every file is opened on every start.
            var timed = StartupTimingRecorder.IsFirstLoad("coordinates");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await _cardService.ScanFoldersAsync(paths,
                batch => PublishScannedCards(batch, _cardIndex, cancellationToken), cancellationToken);
            if (timed)
            {
                var scan = _cardService.LastScanCounts;
                StartupTimingRecorder.Write("coordinates", [
                    new("coordinates", "scan", clock.ElapsedMilliseconds, [("listed", scan.Listed), ("opened", scan.Opened),
                        ("unreadable", _cardService.LastScanUnreadableCount)]),
                    new("coordinates", "load.finished", StartupTimingRecorder.SinceProcessStart, [("cards", Cards.Count)]),
                ]);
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

    public void RequestThumbnail(
        CoordinateCard card,
        ThumbnailWorkPriority priority = ThumbnailWorkPriority.Prefetch)
        => RequestThumbnailCore(
            card, priority,
            item => _thumbnailCacheService.TryGetCachedPath(item.FilePath, item.DateModified),
            (item, token) => _thumbnailCacheService.EnsureThumbnailAsync(item.FilePath, item.DateModified, token),
            _logger, "CoordinateGallery");

    public void ReleaseThumbnail(CoordinateCard card)
    {
        ReleaseThumbnailRequest(card.FilePath);
    }


    public CoordinateCard? GetRandomCard() => GetRandomVisibleCard<CoordinateCard>();

    public override bool MatchesBrowseCard(CardBase card, IReadOnlyList<string> keywords)
        => card is CoordinateCard coordinate && BaseFilterPasses(coordinate, keywords);

    private bool BaseFilterPasses(CoordinateCard card, IReadOnlyList<string>? keywords = null)
    {
        if (!OriginPasses(card)) return false;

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

        if (!hasSearch && !filterRes && !HasOriginFilter && !HasHiddenFilter && MetadataFilters.ActiveCount == 0)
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
