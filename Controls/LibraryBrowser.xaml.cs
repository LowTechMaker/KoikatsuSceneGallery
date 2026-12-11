using System.Collections.ObjectModel;
using CommunityToolkit.WinUI.Collections;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.System;

namespace KoikatsuSceneGallery.Controls;

public sealed partial class LibraryBrowser : UserControl
{
    private ILibrary? _adapter;
    /// <summary>
    /// Whether a scoped browser prints the kind it is showing.
    /// </summary>
    /// <remarks>
    /// Hosts that present several kinds as tabs have already named this one in
    /// the tab header, and repeating it as a heading directly underneath is the
    /// same duplication the library page had. Left on by default, because a
    /// host showing a single kind has nothing else that says what these are.
    /// </remarks>
    public bool ShowKindHeading { get; set; } = true;

    /// <summary>
    /// Height of the library selector the window draws over this control's top
    /// edge: its 16px margin, its 58px selected item, and 8px of air. Only used
    /// to step out from under it — measured, because a selector sized from the
    /// title font is taller than anything this control puts on that line.
    /// </summary>
    private const double SelectorLineHeight = 82;

    private IReadOnlyList<CardBase>? _scope;
    private string? _scopeTitle;
    private string _localQuery = "";
    private SortOption _localSort = SortOption.DateModified;
    private bool _localAscending;
    private IReadOnlyDictionary<string, DateTimeOffset>? _lastUsedByPath;
    private readonly Dictionary<CardBase, int> _shuffleOrder = [];
    public GridView ItemsGrid => GalleryGrid;
    public event Action? OpeningDetail;
    private string MainQuery => _scope is null ? VM.SearchText : _localQuery;
    private GalleryViewModelBase VM => _adapter!.ViewModel;
    private readonly ObservableCollection<GalleryEntry> _items = [];
    private readonly AdvancedCollectionView _view;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refresh;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _search;
    private readonly Dictionary<(CardBase, string?, string?), string> _keys = [];
    private GalleryLayoutEngine? _layout;
    // Where the open group's tile was, in the grid's coordinates: opening grows
    // the group's cards out of it, closing shrinks them back into it (CardMotion).
    private System.Numerics.Vector2 _drillOrigin;
    private bool _leavingGroup;
    private Frame? _frame;
    private bool _reload, _syncing;
    private readonly BrowserActivationState _activation = new();
    private bool _active => _activation.IsActive;
    private string? _groupKey, _groupTitle, _returnPath;
    private double _returnOffset;
    private int _returnIndex;
    private string _groupSearch = "";
    private BrowseContext? _detailContext;
    private bool _itemsDirty = true;
    private bool _hasBuiltItems;
    private int _lastVisibleCount;
    private int _lastGroupTotal;
    private long _lastAuthorsVersion = -1;
    private bool _lastShowFileNames;
    private IReadOnlyList<CardBase>? _lastScopeRef;
    private object? _lastScopedFilterStamp;
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly LibraryRegistry _libraries = App.Services.GetRequiredService<LibraryRegistry>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly KoikatsuSceneGallery.Services.Plugins.CapabilityRegistry _capabilities = App.Services.GetRequiredService<PluginService>().Capabilities;
    private readonly ThumbnailBitmapCache? _bitmapCache = App.Services.GetService<ThumbnailBitmapCache>();
    private readonly TagCloudService? _tagCloud = App.Services.GetService<TagCloudService>();
    private readonly AuthorInfoService? _authorInfo = App.Services.GetService<AuthorInfoService>();
    public LibraryBrowser()
    {
        InitializeComponent();
        _view = new AdvancedCollectionView(_items, false);
        GalleryGrid.ItemsSource = _view;
        _refresh = DispatcherQueue.CreateTimer(); _refresh.Interval = AppTiming.ViewRefreshDebounce; _refresh.IsRepeating = false;
        _refresh.Tick += (_, _) => Refresh();
        _search = DispatcherQueue.CreateTimer(); _search.Interval = AppTiming.SearchDebounce; _search.IsRepeating = false;
        _search.Tick += (_, _) => ApplySearch();
        InitInspectorHost();
        InitScrollTracking();
        Loaded += (_, _) =>
        {
            AttachScrollViewer();
            _layout?.OnLoaded();
        };
        Unloaded += (_, _) => ResetScrollTracking(detach: true);
    }
    /// <summary>The card grid, for hosts that animate its containers on entry.</summary>
    internal GridView CardGrid => GalleryGrid;

    public static BitmapImage? Thumbnail(Uri? uri) =>
        uri is null
            ? null
            : App.Services.GetService<ThumbnailBitmapCache>()?.GetOrCreate(uri, UiMetrics.ThumbnailDecodeWidth)
              ?? new BitmapImage { DecodePixelWidth = UiMetrics.ThumbnailDecodeWidth, UriSource = uri };

    // Only a few pixels of a stack layer show, so a small decode is plenty.
    public static BitmapImage? StackThumbnail(Uri? uri) =>
        uri is null
            ? null
            : App.Services.GetService<ThumbnailBitmapCache>()?.GetOrCreate(uri, UiMetrics.StackThumbnailDecodeWidth)
              ?? new BitmapImage { DecodePixelWidth = UiMetrics.StackThumbnailDecodeWidth, UriSource = uri };
    public void Initialize(LibraryKind kind, IReadOnlyList<CardBase>? scope = null, string? title = null)
    {
        _scope = scope; _scopeTitle = title;
        _adapter = _libraries.Get(kind);
        _layout = new(_adapter.ImageRatio, GalleryGrid, DispatcherQueue, count => { if (_scope is null) VM.SetShuffleDisplayCount(count); }, _settings, _settings.ShowFileNames ? GalleryEntry.CaptionHeight + GalleryEntry.StackRoom : 0);
        if (_scope is not null)
        {
            RootLayout.Padding = new Thickness(0,12,0,0);
            if (VM is CharacterGalleryViewModel or CoordinateGalleryViewModel)
            {
                BuildFilters();
            }
            else FilterButton.Visibility = Visibility.Collapsed;
            return;
        }
        VM.CardsView.VectorChanged += (_, _) => { MarkItemsDirty(); QueueRefresh(); };
        VM.ViewRefreshed += () => { MarkItemsDirty(); QueueRefresh(); };
        VM.CardsReloaded += () => { MarkItemsDirty(clearKeys: true); QueueRefresh(); };
        VM.PropertyChanged += (_, e) => OnViewModelPropertyChanged(e.PropertyName);
        _adapter.WatchFolders(() => { _reload = true; if (_active) Load(); });
        _settings.ThumbnailSizeChanged += preference => { if (_active) UpdateSize(preference); };
        BuildFilters();
    }

    private void MarkItemsDirty(bool clearKeys = false)
    {
        _itemsDirty = true;
        if (clearKeys)
            _keys.Clear();
    }

    private void OnViewModelPropertyChanged(string? propertyName)
    {
        if (propertyName is nameof(GalleryViewModelBase.PendingThumbnailCount) or "PendingMetadataCount")
            return;

        if (propertyName is nameof(GalleryViewModelBase.IsLoading)
            or nameof(GalleryViewModelBase.IsGeneratingThumbnails)
            or nameof(GalleryViewModelBase.IsEmpty)
            or "IsParsingMetadata")
        {
            if (_active)
                UpdateBusyAndEmptyChrome();
            return;
        }

        MarkItemsDirty();
        QueueRefresh();
    }

    public void Activate(Frame frame)
    {
        _frame = frame;
        // A new scope was set while hidden (a cached shelf page showing another shelf):
        // the grid still sits where the previous scope was left.
        var resetToTop = _activation.Activate();
        AttachScrollViewer();
        var pendingOffset = _detailContext?.ReturnPath is null ? _savedScrollOffset : null;
        BeginProgrammaticScroll(resetToTop ? 0 : pendingOffset ?? _scrollViewer?.VerticalOffset);
        UpdateInspectorVisibility();
        SetScopedMetadataSubscriptions(true);
        SetScopedRatingSubscriptions(true);
        SetThumbnailInvalidationSubscription(true);
        if (_scope is null || VM is CharacterGalleryViewModel or CoordinateGalleryViewModel) VM.Activate();
        _syncing = true; SelectSortItem(_scope is null ? VM.SelectedSort : _localSort); _syncing = false;
        UpdateSize(_settings.ThumbnailSize);
        SetSearchText(_groupKey is null ? MainQuery : _groupSearch);
        Refresh();
        if (resetToTop) _scrollViewer?.ChangeView(null, 0, null, disableAnimation: true);
        var restoreOffset = _detailContext?.ReturnPath is null ? _savedScrollOffset : null;
        _savedScrollOffset = null;
        if (_scope is null && (_adapter!.Cards.Count == 0 || _reload)) Load();
        else if (_detailContext?.ReturnPath is { } path) RestoreItem(path);
        else if (restoreOffset is { } saved && saved > 0)
        {
            PrewarmVisibleThumbnails(targetOffset: saved);
            DispatcherQueue.TryEnqueue(() => RestoreSavedScrollOffset(saved));
        }
        if (_scope is null) ReloadIfFileCountChanged();
        // Switching between the library's tabs, only the grid comes in (CardMotion),
        // under a heading that stays put. Arriving from another page, the whole
        // page comes in instead (MainWindow.NavFrame_Navigated), and a browser
        // inside another page (author, shelf) arrives with that page.
        // From the side of the tab it went to (user request: a left/right switch should move).
        if (_scope is null && MainWindow.Instance is { ArrivingFromLibraryTab: true } window)
        {
            CardMotion.SwitchTab(SearchArea, window.LibraryTabStep);
            CardMotion.SwitchTab(GalleryGrid, window.LibraryTabStep);
        }
    }

    private void RestoreSavedScrollOffset(double saved)
    {
        if (!_active)
            return;

        AttachScrollViewer();
        if (_scrollViewer is not null && Math.Abs(_scrollViewer.VerticalOffset - saved) > 1.0)
        {
            BeginProgrammaticScroll(saved);
            _scrollViewer.ChangeView(null, saved, null, true);
        }
        else
        {
            _scrollGate.Reset(_scrollViewer?.VerticalOffset ?? saved);
        }

        RequestVisible(targetOffset: saved);
    }

    // A load cancelled by leaving the page leaves the gallery holding part of the folder.
    private void ReloadIfFileCountChanged() =>
        UiEventGuard.Run(_logger, "Browser.FileCountCheck", async () =>
        { if (await VM.ReloadIfFileCountChangedAsync()) { MarkItemsDirty(); QueueRefresh(); } });
    public void Deactivate()
    {
        // Idempotent: a host may deactivate on navigation and again on Unloaded
        // (AuthorDetailPage). The second call would find the scroll viewer already
        // detached and overwrite the saved offset with null.
        if (!_activation.TryDeactivate()) return;
        if (_search.IsRunning)
            ApplySearch(refresh: false);
        else
            _search.Stop();
        _savedScrollOffset = _scrollViewer?.VerticalOffset;
        _refresh.Stop(); _metadataOptionsTimer?.Stop();
        ResetScrollTracking(detach: true);
        // The control is reused across navigations, so half-finished state must not survive.
        _leavingGroup = false;
        CardMotion.Reset(GalleryGrid);
        _loupe?.Close();
        SetScopedMetadataSubscriptions(false);
        SetScopedRatingSubscriptions(false);
        SetThumbnailInvalidationSubscription(false);
        if (_scope is null || VM is CharacterGalleryViewModel or CoordinateGalleryViewModel) VM.CancelPendingWork();
        if (_adapter is not null && VM.PendingThumbnailCount > 0)
        {
            foreach (var item in _items) ReleaseEntryThumbnails(item);
        }
    }
    private void Load()
    {
        _reload = false;
        UiEventGuard.Run(_logger, "Browser.Load", async () =>
        { await _adapter!.LoadAsync(); MarkItemsDirty(); QueueRefresh(); });
    }
    private void QueueRefresh() { if (_active && !_refresh.IsRunning) _refresh.Start(); }

    // A scoped scene browse (author, tag, post page) asks the gallery whether a
    // card passes the rating filter, but does not listen to the gallery the way
    // the library browser does; it follows the filter and the ratings only while
    // shown, so a page left behind is not kept alive by the gallery.
    private bool _ratingSubscribed;
    private void SetScopedRatingSubscriptions(bool on)
    {
        if (_scope is null || VM is not GalleryViewModel scene || on == _ratingSubscribed) return;
        _ratingSubscribed = on;
        if (on) { scene.PropertyChanged += Scene_RatingFilterChanged; scene.RatingsChanged += OnScopedRatingsChanged; }
        else { scene.PropertyChanged -= Scene_RatingFilterChanged; scene.RatingsChanged -= OnScopedRatingsChanged; }
    }
    private void OnScopedRatingsChanged() { MarkItemsDirty(); QueueRefresh(); }

    // Thumbnails lost their files (cleared cache, trimmed cache, a file that would
    // not decode): the tiles on screen fell back to placeholders, so ask for them
    // again. Only while shown, so a hidden browser is not kept alive by the gallery.
    private GalleryViewModelBase? _thumbnailInvalidationSource;
    private void SetThumbnailInvalidationSubscription(bool on)
    {
        if (_thumbnailInvalidationSource is { } subscribed)
        {
            subscribed.ThumbnailsInvalidated -= OnThumbnailsInvalidated;
            _thumbnailInvalidationSource = null;
        }
        if (on && _adapter is not null)
        {
            _thumbnailInvalidationSource = VM;
            VM.ThumbnailsInvalidated += OnThumbnailsInvalidated;
        }
    }
    private void OnThumbnailsInvalidated() { if (_active) RequestVisible(); }
    private void Scene_RatingFilterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(GalleryViewModel.RatingFilter)) { MarkItemsDirty(); QueueRefresh(); } }
    private string Key(CardBase card)
    {
        var author = (card as IAuthorOwner)?.Author;
        var cacheKey = (card, author?.Key.ProviderId, author?.Key.Id);
        if (_keys.TryGetValue(cacheKey, out var key)) return key;
        // Shared with the tag page through CardGroupKey; only the cache is local.
        key = CardGroupKey.For(card, _capabilities, _logger);
        return _keys[cacheKey] = key;
    }
    private object? CurrentScopedFilterStamp()
    {
        var metadata = GetMetadataFilters();
        return (
            VM.OriginFilter,
            VM.ShowHiddenCards,
            (VM as GalleryViewModel)?.RatingFilter,
            (VM as GalleryViewModel)?.GameFilter,
            (VM as CharacterGalleryViewModel)?.SourceFilter,
            metadata?.Sex,
            metadata?.Personality,
            metadata?.PluginGuid);
    }

    private void Refresh()
    {
        _refresh.Stop(); if (!_active || _adapter is null) return;

        var authorsVersion = _authorInfo?.AuthorsVersion ?? 0;
        var scopedFilterStamp = _scope is null ? null : CurrentScopedFilterStamp();
        var needsItemsRebuild = _itemsDirty
            || !_hasBuiltItems
            || _lastShowFileNames != VM.ShowFileNames
            || _lastAuthorsVersion != authorsVersion
            || !ReferenceEquals(_lastScopeRef, _scope)
            || (_scope is not null && !Equals(_lastScopedFilterStamp, scopedFilterStamp));

        int visibleCount;
        int groupTotal;
        if (needsItemsRebuild)
        {
            var cards = _scope is null ? VM.CardsView.OfType<CardBase>().ToArray() : ScopedCards();
            var visible = _groupKey is null ? cards : cards.Where(c => string.Equals(Key(c), _groupKey, StringComparison.OrdinalIgnoreCase)).ToArray();
            groupTotal = visible.Length;
            if (_groupKey is not null)
            {
                var keywords = _groupSearch.Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToArray();
                visible = visible.Where(c => VM.MatchesBrowseCard(c, keywords)).ToArray();
            }
            var groups = _groupKey is null && _adapter.GroupingEnabled ? GalleryGrouping.Create(visible, Key)
                : visible.Select(c => new GalleryGroup<CardBase>(Key(c), [c])).ToArray();
            bool changed = groups.Count != _items.Count || groups.Where((g, i) =>
                g.Key != _items[i].Key || !_items[i].Members.SequenceEqual(g.Members) || _items[i].ShowTitle != VM.ShowFileNames).Any();
            if (changed)
            {
                _savedScrollOffset = null;
                // The tiles are rebuilt, which drops the selection; the cards that
                // are still shown are selected again (LibraryBrowser.Selection.cs).
                var selected = RememberSelection();
                using (_view.DeferRefresh())
                {
                    foreach (var item in _items) item.Dispose();
                    _items.Clear();
                    foreach (var group in groups) _items.Add(new(group.Key, group.Members, VM.ShowFileNames));
                }
                RestoreSelection(selected);
                _loupe?.UpdateCards(VisibleCards());
            }

            visibleCount = visible.Length;
            _itemsDirty = false;
            _hasBuiltItems = true;
            _lastVisibleCount = visibleCount;
            _lastGroupTotal = groupTotal;
            _lastAuthorsVersion = authorsVersion;
            _lastShowFileNames = VM.ShowFileNames;
            _lastScopeRef = _scope;
            _lastScopedFilterStamp = scopedFilterStamp;
        }
        else
        {
            visibleCount = _lastVisibleCount;
            groupTotal = _lastGroupTotal;
        }

        Heading.Text = _groupKey is null ? _adapter.Title : _groupTitle;
        // Three cases, and only the middle one is the host's business:
        //   group drill-down — the heading is the group's name, always shown;
        //   scoped view      — the heading names the kind, which a host with its
        //                      own tabs has already said (ShowKindHeading);
        //   top-level page   — the library selector above is the title.
        Heading.Visibility = _groupKey is not null || (_scope is not null && ShowKindHeading)
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateHeaderLayout(RootLayout.ActualWidth);
        BackButton.Visibility = _groupKey is null ? Visibility.Collapsed : Visibility.Visible;
        // Out of what this view holds: a scoped browse (author, tag, post page)
        // counts against its own cards, not the whole library ("4 / 10", not "4 / 22").
        var total = _groupKey is null ? (_scope?.Count ?? _adapter.Cards.Count) : groupTotal;
        ResultCount.Text = UiText.Format(visibleCount == total
            ? "SceneGallery_TotalCount" : "SceneGallery_FilteredCount", visibleCount, total);
        SearchBox.PlaceholderText = UiText.Get(_groupKey is null ? "SceneGallery_Search.PlaceholderText" : "Browser_GroupSearch");
        if (VM is CharacterGalleryViewModel or CoordinateGalleryViewModel) SearchBox.PlaceholderText = UiText.Get("Metadata_SearchHint");
        AutomationProperties.SetName(SearchBox, SearchBox.PlaceholderText);
        _syncing = true;
        NoSourceToggle.IsOn = VM.OriginFilter.IsNoSource;
        ShowHiddenToggle.IsOn = VM.ShowHiddenCards;
        _syncing = false;
        int filterCount = VM switch { GalleryViewModel vm => vm.GameFilter == GameFilterOption.All ? 0 : 1, CharacterGalleryViewModel vm => vm.SourceFilter == CardSourceFilterOption.All ? 0 : 1, _ => 0 }
            + (VM.OriginFilter.IsAll ? 0 : 1);
        var (resolutionEnabled, resolutionCount) = VM switch
        {
            GalleryViewModel => (_settings.ResolutionFilterEnabled, _settings.AllowedResolutions.Count),
            CharacterGalleryViewModel => (_settings.CharacterResolutionFilterEnabled, _settings.CharacterAllowedResolutions.Count),
            CoordinateGalleryViewModel => (_settings.CoordinateResolutionFilterEnabled, _settings.CoordinateAllowedResolutions.Count),
            _ => (false, 0),
        };
        var hasResolutionFilter = resolutionEnabled && resolutionCount > 0;
        if (hasResolutionFilter) filterCount++;
        if (_sourceFilterCombo is not null && VM is CharacterGalleryViewModel characterFilters)
            _sourceFilterCombo.SelectedIndex = (int)characterFilters.SourceFilter;
        var metadataFilters = GetMetadataFilters();
        if (metadataFilters is not null)
            filterCount += metadataFilters.ActiveCount;
        SetFilterCount(filterCount);
        UpdateFilterChips();
        RandomButton.IsEnabled = visibleCount > 0;
        UpdateSortButton();
        UpdateBusyAndEmptyChrome(visibleCount);
        // With file names off the tile is the picture and its badge only (GalleryEntry.MetadataHeight).
        _layout?.SetMetadataReserve(VM.ShowFileNames ? GalleryEntry.CaptionHeight + GalleryEntry.StackRoom : 0);
        // Card mode with file names on, photo mode without (GalleryEntry.TileMargin).
        _layout?.SetChrome(
            VM.ShowFileNames ? GalleryEntry.CardModeMargin : GalleryEntry.PhotoMargin,
            VM.ShowFileNames ? GalleryEntry.CardModeInset : 0);
        if (_savedScrollOffset is null or <= 0 || _detailContext?.ReturnPath is not null)
            DispatcherQueue.TryEnqueue(() => RequestVisible());
    }

    private void UpdateBusyAndEmptyChrome(int? visibleCountOverride = null)
    {
        if (_adapter is null)
            return;

        var visibleCount = visibleCountOverride ?? _lastVisibleCount;
        bool busy = VM.IsLoading || VM.IsGeneratingThumbnails || _adapter.IsParsing;
        BusyStatus.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyRing.IsActive = busy;
        BusyText.Text = UiText.Get(VM.IsLoading ? "Browser_Loading" : _adapter.IsParsing ? "Gallery_AnalyzingLabel.Text" : "Gallery_GeneratingLabel.Text");
        EmptyPanel.Visibility = visibleCount == 0 && !VM.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        // The first load: nothing to show yet, so the album loader fills the empty grid.
        var firstLoad = VM.IsLoading && visibleCount == 0;
        FirstLoadIndicator.Visibility = firstLoad ? Visibility.Visible : Visibility.Collapsed;
        FirstLoadIndicator.IsActive = firstLoad;
        EmptyTitle.Text = UiText.Get(_adapter.Cards.Count == 0 ? "SceneGallery_NoLibraryTitle" : "SceneGallery_NoResultsTitle");
        EmptyDescription.Text = UiText.Get(_groupKey is not null ? "SceneGallery_GroupEmpty.Text" : _adapter.Cards.Count == 0 ? "SceneGallery_NoLibraryDescription" : "SceneGallery_NoResultsDescription");
        ClearButton.Content = UiText.Get(_groupKey is null ? "SceneGallery_ResetSearch.Content" : "Browser_ClearGroupSearch");
        ClearButton.Visibility = _adapter.Cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private CardBase[] ScopedCards()
    {
        var keywords = _localQuery.Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToArray();
        var cards = _scope!.Where(c => VM.MatchesBrowseCard(c, keywords));
        foreach (var card in _scope!) if (!_shuffleOrder.ContainsKey(card)) _shuffleOrder[card] = Random.Shared.Next();
        if (_localSort == SortOption.LastUsed)
        {
            return (_localAscending
                ? cards.OrderBy(c => _lastUsedByPath?.GetValueOrDefault(c.FilePath) ?? DateTimeOffset.MinValue)
                : cards.OrderByDescending(c => _lastUsedByPath?.GetValueOrDefault(c.FilePath) ?? DateTimeOffset.MinValue))
                .ToArray();
        }
        IEnumerable<CardBase> ordered = _localSort switch
        {
            SortOption.DateModified => cards.OrderBy(c => c.DateModified),
            SortOption.DateAdded => cards.OrderBy(c => c.DateCreated),
            SortOption.FileSize => cards.OrderBy(c => c.FileSize),
            SortOption.Shuffle => cards.OrderBy(c => _shuffleOrder[c]),
            _ => cards.OrderBy(c => c.FileName, StringComparer.CurrentCultureIgnoreCase)
        };
        return (_localAscending || _localSort == SortOption.Shuffle ? ordered : ordered.Reverse()).ToArray();
    }

    public void SetLastUsedOrder(IReadOnlyDictionary<string, DateTimeOffset> lastUsedByPath, bool selectAsDefault = true)
    {
        _lastUsedByPath = lastUsedByPath;
        SortByLastUsed.Visibility = Visibility.Visible;
        if (selectAsDefault)
        {
            _localSort = SortOption.LastUsed;
            _localAscending = false;
            _syncing = true;
            SelectSortItem(_localSort);
            _syncing = false;
        }
    }

    public void UpdateScope(IReadOnlyList<CardBase> scope, IReadOnlyDictionary<string, DateTimeOffset>? lastUsedByPath = null)
    {
        _scope = scope;
        if (lastUsedByPath is not null) SetLastUsedOrder(lastUsedByPath, selectAsDefault: false);
        MarkItemsDirty();
        if (_active) Refresh();
    }

    public void ResetScope(IReadOnlyList<CardBase> scope, string? title = null)
    {
        _scope = scope;
        _scopeTitle = title;
        _localQuery = "";
        _groupKey = null;
        _groupTitle = null;
        _groupSearch = "";
        _returnPath = null;
        _returnIndex = 0;
        _returnOffset = 0;
        _savedScrollOffset = null;
        _detailContext = null;
        _shuffleOrder.Clear();
        MarkItemsDirty(clearKeys: true);
        GalleryGrid.SelectedItems.Clear();
        _inspector?.Show([]);
        SetSearchText("");
        if (_activation.ScopeReset())
        {
            Refresh();
            ScrollFirst();
        }
    }
    public BrowserState SaveState() => new(_localQuery, _groupKey, _groupTitle, _groupSearch, _returnPath, _returnIndex, _returnOffset, _localSort, _localAscending, _detailContext);
    public void RestoreState(BrowserState state)
    {
        _localQuery = state.Query; _groupKey = state.GroupKey; _groupTitle = state.GroupTitle;
        _groupSearch = state.GroupSearch; _returnPath = state.ReturnPath; _returnIndex = state.ReturnIndex;
        _returnOffset = state.ReturnOffset; _localSort = state.Sort; _localAscending = state.Ascending;
        _detailContext = state.Context; _savedScrollOffset = null; MarkItemsDirty();
        _syncing = true; SelectSortItem(_localSort); _syncing = false;
    }
    private void BuildFilters()
    {
        if (VM is GalleryViewModel scene)
        {
            // No rating box: the rating filter is app-wide, in the title bar.
            var game = new ComboBox { Header = UiText.Get("SceneGallery_Environment.Header"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { UiText.Get("Gallery_FilterAll.Content"), "Koikatsu", "Koikatsu Sunshine", UiText.Get("Gallery_EnvUnknown.Content") }) game.Items.Add(s);
            game.SelectedIndex = (int)scene.GameFilter; game.Visibility = scene.ShowMetadataFilters ? Visibility.Visible : Visibility.Collapsed;
            game.SelectionChanged += (_, _) => { if (game.SelectedIndex >= 0) scene.GameFilter = (GameFilterOption)game.SelectedIndex; };
            scene.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(scene.ShowMetadataFilters)) game.Visibility = scene.ShowMetadataFilters ? Visibility.Visible : Visibility.Collapsed; if (e.PropertyName == nameof(scene.GameFilter)) game.SelectedIndex = (int)scene.GameFilter; };
            SpecificFilters.Children.Add(game);
        }
        if (VM is CharacterGalleryViewModel character)
        {
            var source = new ComboBox { Header = UiText.Get("Browser_Source"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { UiText.Get("Gallery_FilterAll.Content"), "Koikatsu Sunshine", "Koikatsu HF", "Madevil", UiText.Get("Gallery_EnvUnknown.Content") }) source.Items.Add(s);
            source.SelectedIndex = (int)character.SourceFilter;
            source.SelectionChanged += (_, _) => { if (source.SelectedIndex >= 0) character.SourceFilter = (CardSourceFilterOption)source.SelectedIndex; };
            _sourceFilterCombo = source;
            SpecificFilters.Children.Add(source);
        }
        BuildMetadataFilters();
    }
    private void SetSearchText(string text) { _syncing = true; SearchBox.Text = text; _syncing = false; }
    private void Search_Changed(AutoSuggestBox s, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (_syncing || e.Reason == AutoSuggestionBoxTextChangeReason.SuggestionChosen) return;
        if (HandleSearchMenuTextChanged(s.Text)) return;
        _search.Stop();
        _search.Start();
    }
    private void ApplySearch(bool refresh = true)
    {
        _search.Stop();
        if (_adapter is null) return;
        var text = SearchBox.Text;
        bool changed;
        if (_groupKey is not null)
        {
            changed = !string.Equals(_groupSearch, text, StringComparison.Ordinal);
            if (changed) _groupSearch = text;
        }
        else if (_scope is null)
        {
            changed = !string.Equals(VM.SearchText, text, StringComparison.Ordinal);
            if (changed) VM.SearchText = text;
        }
        else
        {
            changed = !string.Equals(_localQuery, text, StringComparison.Ordinal);
            if (changed) _localQuery = text;
        }

        if (changed)
            MarkItemsDirty();

        if (refresh && _active && changed)
            Refresh();
    }
    private void Search_Submitted(AutoSuggestBox s, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        if (e.ChosenSuggestion is LibrarySearchMenuItem) return;
        ApplySearch();
        ScrollFirst();
    }
    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        SetSearchText("");
        if (_groupKey is null && GetMetadataFilters() is { } metadata)
        {
            metadata.Sex = null; metadata.Personality = null; metadata.PluginGuid = null;
        }
        // OriginFilter is deliberately left alone: it now mirrors the global
        // title-bar switch, and clearing the browser's own filters must not
        // quietly put the whole app back into "all sources".
        if (_scope is null && _groupKey is null)
        {
            VM.FacetFilter = null;
            if (VM is GalleryViewModel s) s.GameFilter = GameFilterOption.All;
            if (VM is CharacterGalleryViewModel c) c.SourceFilter = CardSourceFilterOption.All;
        }
        MarkItemsDirty();
        ApplySearch(); SearchBox.Focus(FocusState.Keyboard);
    }
    /// <summary>Opens a tile: a group drills down, a single card opens its details.</summary>
    private void OpenEntry(GalleryEntry entry)
    {
        if (entry.IsGroup)
        {
            // Where the group's tile is, for the cards to grow out of it.
            var origin = GalleryGrid.ContainerFromItem(entry) is FrameworkElement tile
                ? tile.TransformToVisual(GalleryGrid).TransformPoint(new Windows.Foundation.Point(tile.ActualWidth / 2, tile.ActualHeight / 2))
                : new Windows.Foundation.Point(GalleryGrid.ActualWidth / 2, 0);
            // Inside the group nothing is selected yet: carried over, the
            // group's selection would select every card in it.
            GalleryGrid.SelectedItems.Clear();
            ApplySearch(); _returnPath = entry.Card.FilePath; _returnIndex = _items.IndexOf(entry);
            _returnOffset = VisualTreeSearch.FindDescendant<ScrollViewer>(GalleryGrid)?.VerticalOffset ?? 0;
            _groupKey = entry.Key; _groupTitle = entry.Title; _groupSearch = ""; SetSearchText(""); MarkItemsDirty(); Refresh(); ScrollFirst();
            _drillOrigin = new System.Numerics.Vector2((float)origin.X, (float)origin.Y);
            if (_settings.GroupCollapseAnimationEnabled) CardMotion.DrillIn(GalleryGrid, _drillOrigin);
            BackButton.Focus(FocusState.Keyboard);
        }
        else OpenInLoupe(entry.Card);
    }
    private void OpenDetail(CardBase card)
    {
        _detailContext = new(_scopeTitle is null ? Heading.Text : $"{_scopeTitle} › {Heading.Text}", _items.SelectMany(i => i.Members), _groupKey is not null)
        {
            Outer = _groupKey is not null && _adapter!.GroupingEnabled ? OuterContext() : null,
        };
        OpeningDetail?.Invoke();
        _detailContext.Open(_frame!, card);
    }
    /// <summary>
    /// The list the gallery shows outside the open folder, in the same order as
    /// its tiles, each group's cards together. Built the way Refresh builds the
    /// top level.
    /// </summary>
    private BrowseContext OuterContext()
    {
        var cards = _scope is null ? VM.CardsView.OfType<CardBase>().ToArray() : ScopedCards();
        return new(_scopeTitle ?? _adapter!.Title, GalleryGrouping.Create(cards, Key).SelectMany(g => g.Members));
    }
    /// <summary>
    /// Closes the open group, the way opening it in reverse (CardMotion): its
    /// cards shrink back into where the group's tile was and fade, then the
    /// library comes back around that tile as if the camera pulled back. It
    /// replaces the flight of each card's snapshot into the stacked tile.
    /// </summary>
    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_leavingGroup) return;
        if (!_settings.GroupCollapseAnimationEnabled)
        {
            LeaveGroup();
            return;
        }
        _leavingGroup = true;
        CardMotion.DrillOut(GalleryGrid, _drillOrigin, () =>
        {
            if (!_leavingGroup) return; // left the page meanwhile
            _leavingGroup = false;
            LeaveGroup();
            // After RestoreItem's own callback, so the scroll is back where the tile was.
            DispatcherQueue.TryEnqueue(() => CardMotion.PullBack(GalleryGrid, _drillOrigin));
        });
    }

    private void LeaveGroup()
    {
        _groupKey = null; _groupSearch = ""; SetSearchText(MainQuery); MarkItemsDirty(); Refresh();
        RestoreItem(_returnPath, _returnIndex, _returnOffset);
    }
    private void RestoreItem(string? path, int fallback = 0, double? offset = null)
    {
        var item = _items.FirstOrDefault(i => i.Members.Any(c => c.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
            ?? (_items.Count > 0 ? _items[Math.Clamp(fallback, 0, _items.Count - 1)] : null);
        if (item is null) return;
        // Back from a card or a group: that tile is selected, so the pane shows it.
        SelectOnly(item);
        BeginProgrammaticScroll(offset);
        GalleryGrid.ScrollIntoView(item);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active) return;
            GalleryGrid.UpdateLayout();
            if (offset is not null)
            {
                BeginProgrammaticScroll(offset);
                VisualTreeSearch.FindDescendant<ScrollViewer>(GalleryGrid)?.ChangeView(null, offset, null, true);
            }
            RequestVisible(targetOffset: offset);
            (GalleryGrid.ContainerFromItem(item) as Control)?.Focus(FocusState.Keyboard);
        });
    }
    // A random tile is selected and scrolled to, not opened: the pane shows it,
    // and a double click opens it as any other.
    private void Random_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) return;
        var entry = _items[Random.Shared.Next(_items.Count)];
        SelectOnly(entry);
        BeginProgrammaticScroll();
        GalleryGrid.ScrollIntoView(entry);
        DispatcherQueue.TryEnqueue(() => (GalleryGrid.ContainerFromItem(entry) as Control)?.Focus(FocusState.Keyboard));
    }
    /// <summary>
    /// The label stays put; the badge carries how many filters are on.
    /// </summary>
    private void SetFilterCount(int count)
    {
        FilterLabel.Text = UiText.Get("SceneGallery_Filters");
        FilterBadge.Value = count;
        FilterBadge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(FilterButton, count == 0
            ? UiText.Get("SceneGallery_Filters")
            : UiText.Format("SceneGallery_ActiveFilters", count));
    }

    private RadioMenuFlyoutItem[] SortFieldItems =>
        [SortByLastUsed, SortByName, SortByDateModified, SortByDateAdded, SortByFileSize, SortByShuffle];

    private void SortField_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || _adapter is null) return;
        if ((sender as FrameworkElement)?.Tag is not string tag
            || !Enum.TryParse<SortOption>(tag, out var sort)) return;

        if (_scope is null) VM.SelectedSort = sort;
        else { _localSort = sort; _shuffleOrder.Clear(); }
        MarkItemsDirty();
        Refresh();
        if (_settings.ScrollToTopOnSort) ScrollFirst();
    }

    private void SortDirection_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || _adapter is null) return;
        var ascending = (sender as FrameworkElement)?.Tag as string == "Ascending";
        if (_scope is null) VM.SortAscending = ascending;
        else _localAscending = ascending;
        MarkItemsDirty();
        Refresh();
        if (_settings.ScrollToTopOnSort) ScrollFirst();
    }

    private void SelectSortItem(SortOption sort)
    {
        foreach (var item in SortFieldItems)
            item.IsChecked = item.Tag as string == sort.ToString();
    }

    /// <summary>
    /// Puts the whole ordering on one button: which field, and which way.
    /// </summary>
    private void UpdateSortButton()
    {
        var sort = _scope is null ? VM.SelectedSort : _localSort;
        var ascending = _scope is null ? VM.SortAscending : _localAscending;
        var ordered = sort != SortOption.Shuffle;

        SortLabel.Text = SortFieldItems.FirstOrDefault(item => item.Tag as string == sort.ToString())?.Text
            ?? sort.ToString();
        // Shuffle has no direction, so an arrow there would claim an order the
        // cards do not have.
        DirectionIcon.Visibility = ordered ? Visibility.Visible : Visibility.Collapsed;
        DirectionIcon.Glyph = ascending ? Glyphs.SortAscending : Glyphs.SortDescending;
        SortAscendingItem.IsEnabled = ordered;
        SortDescendingItem.IsEnabled = ordered;
        SortAscendingItem.IsChecked = ordered && ascending;
        SortDescendingItem.IsChecked = ordered && !ascending;
    }

    private void UpdateSize(ThumbnailSizePreference preference) { if (_layout is not null) _layout.BaseItemWidth = preference.ToPixels(); }
    private void ScrollFirst() { if (_items.Count > 0) { BeginProgrammaticScroll(0); GalleryGrid.ScrollIntoView(_items[0]); } }
    private void Search_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { SearchBox.Focus(FocusState.Keyboard); e.Handled = true; }
    private void First_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { ScrollFirst(); e.Handled = true; }
    private void Last_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { if (_items.Count > 0) { BeginProgrammaticScroll(); GalleryGrid.ScrollIntoView(_items[^1]); } e.Handled = true; }
    private void Browser_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateHeaderLayout(e.NewSize.Width);
    }
    private void UpdateHeaderLayout(double width)
    {
        bool narrow = width < UiMetrics.WideLayoutWidth;
        Grid.SetRow(SortControls, narrow ? 1 : 0); Grid.SetColumn(SortControls, narrow ? 0 : 1); Grid.SetColumnSpan(SortControls, narrow ? 2 : 1);
        Grid.SetRow(SearchActions, narrow ? 1 : 0); Grid.SetColumn(SearchActions, narrow ? 0 : 1); Grid.SetColumnSpan(SearchActions, narrow ? 2 : 1);
        // The window draws the library selector over this control. Once the
        // sort controls move to their own row, reserve the selector's full
        // height; otherwise the two rows still occupy the same screen space.
        var underSelector = _scope is null;
        var needsLeftColumn = Heading.Visibility == Visibility.Visible;
        var sharesTheSelectorLine = underSelector && !needsLeftColumn && !narrow;
        RootLayout.Padding = new Thickness(
            24, underSelector && !sharesTheSelectorLine && !_loupeLayout ? SelectorLineHeight : 16, 24, 0);
        // The short sort controls need a title-height row only when they share
        // the selector's line. The search row then starts below both controls.
        Header.MinHeight = sharesTheSelectorLine ? SelectorLineHeight - 24 : 0;
    }
    private void Container_Changing(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not GalleryEntry entry) return;
        if (args.InRecycleQueue)
        {
            ReleaseEntryThumbnails(entry);
            // A recycled container is not unloaded: let go of its picture's handlers on
            // the shared bitmap and of its fade now, not when it is reused.
            ThumbnailReveal.ReleaseInContainer(args.ItemContainer);
            return;
        }

        if (args.Phase == 0)
        {
            _layout?.EnsureLayoutOnFirstContent();
            TryApplyCachedEntryThumbnails(entry);
            args.RegisterUpdateCallback(1, Container_ChangingPhase1);
        }
    }

    private void Container_ChangingPhase1(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not GalleryEntry item) return;
        if (TryApplyCachedEntryThumbnails(item)) return;

        // While the viewport is moving, only an existing cache JPG may be read (a
        // bounded probe a recycle cancels). Reading source PNGs stays behind the
        // settle debounce, where RequestVisible dispatches them in path order.
        // Viewport first: the grid also realizes rows above and below the screen, and
        // the visible lane runs in path order, so those ask as prefetch and never get
        // ahead of a tile on screen.
        var (first, last) = _scrollGate.IsScrolling ? (-1, -1) : ResolveVisibleRange();
        var lane = ViewportThumbnailPolicy.Lane(args.ItemIndex, first, last, _scrollGate.IsScrolling);
        RequestEntryThumbnails(item, lane switch
        {
            ViewportThumbnailLane.CachedOnly => ThumbnailWorkPriority.CachedOnly,
            ViewportThumbnailLane.Prefetch => ThumbnailWorkPriority.Prefetch,
            _ => ThumbnailWorkPriority.Visible,
        });
    }
    private void Settings_Click(object sender, RoutedEventArgs e) => _frame?.Navigate(typeof(SettingsPage), "filters");
    private void Drag_Starting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "Browser.Drag",
            e.Items.OfType<GalleryEntry>().SelectMany(entry => entry.Members).Select(c => c.FilePath));
}
