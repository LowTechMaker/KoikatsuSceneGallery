using System.Collections.Specialized;
using System.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using KoikatsuSceneGallery.Controls;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class RandomDiscoveryPage : Page
{
    private readonly GalleryViewModel _gallery = App.Services.GetRequiredService<GalleryViewModel>();
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly DiscoveryShuffle<string> _shuffle = new(Random.Shared, StringComparer.OrdinalIgnoreCase);
    private readonly DiscoveryCollection _items;
    private readonly GalleryLayoutEngine _layout;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refreshTimer;
    private Dictionary<string, SceneCard> _candidates = new(StringComparer.OrdinalIgnoreCase);
    private SceneDiscoveryFilter _filter = new([], RatingSet.All, GameFilterOption.All, false, []);
    private string[] _folders = [];
    private bool _initialized, _active, _syncing, _loading, _restorePosition, _reloadRequested, _transitioningHand;
    private string _appliedQuery = "";
    private double _offset;
    private int _returnIndex = -1;
    // Anti-clustering needs the real column count; 4 stands in until the layout has measured.
    private int _columns = 4;
    private int _handNumber = 1;
    private int _appliedHandSize;
    private CardDealStyle _pendingDealStyle = CardDealStyle.PlaceIntoRack;
    private CardLoupe? _loupe;
    private CardInspector? _inspector;

    private int CurrentHandSize => _settings.DiscoveryHandPreset.CardCount();

    public RandomDiscoveryPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        _items = new(DispatcherQueue, CanDrawMore, Append);
        DiscoveryGrid.ItemsSource = _items;
        // The rack shows the hand as a whole, so it follows the collection
        // after each burst of changes rather than item by item.
        _items.CollectionChanged += (_, _) => QueueHandShow();
        Holder.CardInvoked += OpenCard;
        Holder.NextHandRequested += DealNextHandFromDeck;
        PageRoot.PreviewKeyDown += PageRoot_PreviewKeyDown;
        AutomationProperties.SetName(DiscoveryGrid, UiText.Get("Discovery_Title.Text"));
        AutomationProperties.SetName(SearchBox, SearchBox.PlaceholderText);
        // The engine reports columns * 2; the discovery page only needs the column count itself.
        _layout = new(135.0 / 240, DiscoveryGrid, DispatcherQueue, count => _columns = Math.Max(1, count / 2), _settings,
            _settings.ShowFileNames ? GalleryEntry.SimpleCaptionHeight : 0);
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = AppTiming.SearchDebounce;
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => ApplyConditions();
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = AppTiming.DiscoveryRefresh;
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => RefreshCandidates();
        foreach (var name in new[] { UiText.Get("Gallery_FilterAll.Content"), "Koikatsu", "Koikatsu Sunshine", UiText.Get("Gallery_EnvUnknown.Content") })
            GameFilter.Items.Add(name);
        Loaded += (_, _) =>
        {
            _layout.OnLoaded(RequestVisible);
            DispatcherQueue.TryEnqueue(RestorePosition);
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _active = true;
        _gallery.Cards.CollectionChanged += Cards_Changed;
        _gallery.CardsReloaded += QueueRefresh;
        _gallery.ViewRefreshed += QueueRefresh;
        _gallery.PropertyChanged += Gallery_Changed;
        _settings.SceneFolderPathsChanged += Folders_Changed;
        _settings.BrowseOriginChanged += Origin_Changed;
        _settings.PokerHandEnabledChanged += PokerMode_Changed;
        _settings.DiscoveryHandPresetChanged += HandPreset_Changed;
        _settings.PropertyChanged += Settings_PropertyChanged;
        _layout.BaseItemWidth = _settings.ThumbnailSize.ToPixels();
        // The app-wide "show file names" switch may have changed since.
        _layout.SetMetadataReserve(_settings.ShowFileNames ? GalleryEntry.SimpleCaptionHeight : 0);
        _gallery.Activate();
        if (!_initialized)
        {
            _syncing = true;
            SearchBox.Text = _gallery.SearchText;
            GameFilter.SelectedIndex = (int)_gallery.GameFilter;
            ResolutionFilter.IsOn = _settings.ResolutionFilterEnabled;
            _syncing = false;
            _initialized = true;
            _appliedHandSize = CurrentHandSize;
            CaptureFilter();
            _shuffle.Reset([]);
        }
        bool reload = !_folders.SequenceEqual(_settings.FolderPaths, StringComparer.OrdinalIgnoreCase);
        bool handSizeChanged = _settings.PokerHandEnabled && _appliedHandSize != CurrentHandSize;
        _appliedHandSize = CurrentHandSize;
        _folders = _settings.FolderPaths.ToArray();
        UpdateStatus();
        if (reload || _reloadRequested || _gallery.Cards.Count == 0) Load();
        // The page is cached, so a switch flipped while it was away is only
        // visible in the captured filter.
        else if (handSizeChanged || SearchBox.Text != _appliedQuery || _filter.Origin != _settings.EffectiveBrowseOrigin
                 || _filter.Rating != _gallery.RatingFilter) ApplyConditions();
        else RefreshCandidates();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_loupe?.IsOpen == true)
        {
            _loupe.Close(animate: false);
            Holder.RestoreDrawnCard();
            SetLoupeLayout(open: false);
            DetailOverlay.Visibility = Visibility.Collapsed;
        }
        _transitioningHand = false;
        _offset = VisualTreeSearch.FindDescendant<ScrollViewer>(DiscoveryGrid)?.VerticalOffset ?? 0;
        _restorePosition = true;
        _reloadRequested |= _loading || _gallery.IsLoading;
        _active = false;
        BusyRing.IsActive = false;
        _items.Invalidate();
        _searchTimer.Stop();
        _refreshTimer.Stop();
        _gallery.Cards.CollectionChanged -= Cards_Changed;
        _gallery.CardsReloaded -= QueueRefresh;
        _gallery.ViewRefreshed -= QueueRefresh;
        _gallery.PropertyChanged -= Gallery_Changed;
        _settings.SceneFolderPathsChanged -= Folders_Changed;
        _settings.BrowseOriginChanged -= Origin_Changed;
        _settings.PokerHandEnabledChanged -= PokerMode_Changed;
        _settings.DiscoveryHandPresetChanged -= HandPreset_Changed;
        _settings.PropertyChanged -= Settings_PropertyChanged;
        _gallery.CancelPendingWork();
        base.OnNavigatedFrom(e);
    }

    private void Origin_Changed(CardOriginSelection origin) => DispatcherQueue.TryEnqueue(ApplyConditions);

    private void PokerMode_Changed() => DispatcherQueue.TryEnqueue(() => { Restart(); QueueHandShow(); });

    private void HandPreset_Changed() => DispatcherQueue.TryEnqueue(() =>
    {
        _appliedHandSize = CurrentHandSize;
        if (_settings.PokerHandEnabled) Restart();
    });

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.InspectorVisible) && _loupe?.IsOpen == true && _inspector is not null)
            DispatcherQueue.TryEnqueue(() => _inspector.Visibility = _settings.InspectorVisible ? Visibility.Visible : Visibility.Collapsed);
    }

    private void CaptureFilter()
    {
        _appliedQuery = SearchBox.Text;
        _filter = new(SearchBox.Text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray(),
            // The rating filter is the app-wide one (title bar), as the gallery has it.
            _gallery.RatingFilter, (GameFilterOption)Math.Max(0, GameFilter.SelectedIndex),
            ResolutionFilter.IsOn, new(_settings.AllowedResolutions), _settings.EffectiveBrowseOrigin);
    }

    private void ApplyConditions()
    {
        if (!_active || _syncing) return;
        _searchTimer.Stop();
        CaptureFilter();
        Restart();
    }

    private void Restart()
    {
        _transitioningHand = false;
        _handNumber = 1;
        _items.Invalidate();
        _items.Clear();
        _returnIndex = -1;
        _offset = 0;
        _restorePosition = false;
        _shuffle.Reset([]);
        RefreshCandidates();
        VisualTreeSearch.FindDescendant<ScrollViewer>(DiscoveryGrid)?.ChangeView(null, 0, null, true);
    }

    private void RefreshCandidates()
    {
        if (!_active || _transitioningHand) { UpdateStatus(); return; }
        // Draw from whatever has been scanned so far: waiting for the whole library
        // made the first card appear only after the full scan and cache write.
        _candidates = _gallery.Cards.Where(_filter.Matches)
            .DistinctBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.FilePath, StringComparer.OrdinalIgnoreCase);
        bool wasExhausted = _shuffle.Remaining == 0;
        _shuffle.Synchronize(_candidates.Keys);
        // A scan can replace card objects. Keep positions, but use their current metadata.
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!_candidates.TryGetValue(_items[i].Card.FilePath, out var current)) _items.RemoveAt(i);
            else if (!ReferenceEquals(_items[i].Card, current)) _items[i] = new(current, _items[i].Round, _items[i].IsJoker, _settings.ShowFileNames);
        }
        if (_items.Count == 0 || (wasExhausted && _shuffle.Remaining > 0))
            Append(_settings.PokerHandEnabled ? CurrentHandSize : 40);
        UpdateStatus();
        _layout.EnsureLayoutOnFirstContent();
        RequestVisible();
    }

    /// <summary>
    /// Poker mode stops at a full hand; the classic round runs until the shuffle
    /// is exhausted.
    /// </summary>
    private bool CanDrawMore() => _active && _shuffle.Remaining > 0
        && (!_settings.PokerHandEnabled || _items.Count < CurrentHandSize);

    private int Append(int count)
    {
        bool poker = _settings.PokerHandEnabled;
        // A viewport-driven request can be as small as one card, which leaves nothing to rearrange.
        // Drawing a few rows at a time costs nothing here and gives the spread pass real material.
        int draw = poker
            ? CurrentHandSize - _items.Count
            : _settings.DiscoverySpreadEnabled ? Math.Max(count, _columns * 3) : count;
        if (draw <= 0) { UpdateStatus(); return 0; }
        var cards = _shuffle.Take(draw).Select(path => _candidates[path]).ToList();
        if (_settings.DiscoverySpreadEnabled)
        {
            var tail = _items.Skip(Math.Max(0, _items.Count - _columns)).Select(item => item.Card).ToList();
            DiscoveryAntiClustering.Spread(
                cards, card => new(card.FileSize, Path.GetDirectoryName(card.FilePath) ?? ""), _columns, tail);
        }
        // After the spread, never before: the joker is by definition an outlier
        // in file size, so spreading it afterwards would move it back out.
        int jokerSlot = poker ? DealJoker(cards) : -1;
        for (int i = 0; i < cards.Count; i++) _items.Add(new(cards[i], _shuffle.Round, i == jokerSlot, _settings.ShowFileNames));
        UpdateStatus();
        return cards.Count;
    }

    /// <summary>
    /// Swaps one of the freshly drawn cards for a heavyweight, and reports which
    /// slot it landed in. Returns -1 when no joker was dealt.
    /// </summary>
    private int DealJoker(List<SceneCard> cards)
    {
        if (cards.Count == 0 || !PokerHand.ShouldDealJoker(Random.Shared)) return -1;
        var drawn = cards.Select(c => c.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var joker = PokerHand
            .JokerCandidates(_candidates.Values.ToArray(), c => c.FileSize)
            .FirstOrDefault(c => !drawn.Contains(c.FilePath));
        if (joker is null) return -1;
        int slot = PokerHand.JokerSlot(Random.Shared, cards.Count);
        cards[slot] = joker;
        return slot;
    }

    private void UpdateStatus()
    {
        bool busy = _loading || _gallery.IsLoading;
        bool analyzing = _gallery.IsParsingMetadata;
        BusyPanel.Visibility = busy || analyzing ? Visibility.Visible : Visibility.Collapsed;
        BusyRing.IsActive = _active && (busy || analyzing);
        BusyText.Text = UiText.Get(busy ? "Browser_Loading" : "Gallery_AnalyzingLabel.Text");
        bool poker = _settings.PokerHandEnabled;
        int handSize = CurrentHandSize;
        PageHeaderControl.Subtitle = UiText.Get(poker ? "Discovery_PokerSubtitle" : "Discovery_Header.Subtitle");
        ProgressText.Text = poker
            ? UiText.Format("Discovery_PokerProgressDeck", Math.Max(1, _handNumber), _items.Count, handSize, _shuffle.Remaining)
            : UiText.Format("Discovery_Progress", Math.Max(1, _shuffle.Round), _shuffle.Drawn, _shuffle.Total);
        ResetButton.IsEnabled = _candidates.Count > 0;
        if (poker)
            Holder.UpdateDeckInfo(_shuffle.Remaining, _shuffle.Total);

        bool complete = !busy && _shuffle.Total > 0 && !poker && _shuffle.Remaining == 0;
        RoundFooter.Visibility = complete ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryGrid.Visibility = poker ? Visibility.Collapsed : Visibility.Visible;
        HandArea.Visibility = poker && _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!poker)
        {
            var endText = UiText.Format("Discovery_RoundEnd", _shuffle.Round);
            if (RoundEndText.Text != endText)
            {
                RoundEndText.Text = endText;
                if (complete)
                    FrameworkElementAutomationPeer.FromElement(RoundEndText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
        EmptyPanel.Visibility = !busy && (ErrorBar is null || !ErrorBar.IsOpen) && _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool noLibrary = _gallery.Cards.Count == 0;
        EmptyTitle.Text = UiText.Get(noLibrary ? "SceneGallery_NoLibraryTitle" : "SceneGallery_NoResultsTitle");
        EmptyDescription.Text = UiText.Get(noLibrary ? "SceneGallery_NoLibraryDescription" : "SceneGallery_NoResultsDescription");
        ClearButton.Visibility = noLibrary ? Visibility.Collapsed : Visibility.Visible;
        GameFilter.Visibility = _gallery.ShowMetadataFilters ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Load()
    {
        if (!_active) return;
        if (_loading) { _reloadRequested = true; return; }
        _reloadRequested = false;
        UiEventGuard.Run(_logger, "Discovery.Load", async () =>
        {
            _loading = true;
            if (ErrorBar is not null) ErrorBar.IsOpen = false;
            UpdateStatus();
            try { await _gallery.LoadCardsCommand.ExecuteAsync(null); }
            catch (Exception ex)
            {
                _logger.LogError("Discovery.Load", ex);
                if (FindName(nameof(ErrorBar)) is InfoBar errorBar)
                    errorBar.IsOpen = true;
            }
            finally
            {
                _loading = false;
                if (_active)
                {
                    if (_reloadRequested) Load();
                    else if (SearchBox.Text != _appliedQuery) ApplyConditions();
                    else RefreshCandidates();
                }
            }
        });
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.PokerHandEnabled)
        {
            DealNextHandFromDeck();
            return;
        }
        int firstNew = _items.Count;
        _items.Invalidate();
        _shuffle.StartRound(_candidates.Keys);
        Append(40);
        // Preserve previous rounds; move keyboard focus to the first newly appended card.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active || firstNew >= _items.Count) return;
            DiscoveryGrid.ScrollIntoView(_items[firstNew]);
            if (DiscoveryGrid.ContainerFromIndex(firstNew) is GridViewItem item) item.Focus(FocusState.Programmatic);
        });
    }

    private void DealNextHandFromDeck()
    {
        if (!_active || _candidates.Count == 0 || _transitioningHand || _loupe?.IsOpen == true) return;
        _transitioningHand = true;
        Holder.PlayNextHandOut(() =>
        {
            _transitioningHand = false;
            if (!_active) return;
            _items.Invalidate();
            _items.Clear();
            if (_shuffle.Remaining == 0)
                _shuffle.StartRound(_candidates.Keys);
            _handNumber++;
            _pendingDealStyle = CardDealStyle.DealFromDeck;
            Append(CurrentHandSize);
            UpdateStatus();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_active && _items.Count > 0) Holder.FocusFirst();
            });
        });
    }

    private void Item_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DiscoveryItem entry) OpenCard(entry);
    }

    private void OpenCard(DiscoveryItem entry)
    {
        if (_transitioningHand || _loupe?.IsOpen == true) return;
        _returnIndex = _items.IndexOf(entry);
        if (_settings.PokerHandEnabled)
        {
            Holder.DrawOutCard(entry, () =>
            {
                if (_active) OpenInLoupe(entry.Card);
            });
            return;
        }
        OpenInLoupe(entry.Card);
    }

    private void EnsureDetailViewer()
    {
        if (_loupe is not null && _inspector is not null) return;

        _loupe = new CardLoupe();
        _inspector = new CardInspector
        {
            Width = UiMetrics.InspectorWidth,
            Margin = new Thickness(UiMetrics.PaneGap, 0, 0, 0),
            ShowPreview = false,
            Frame = () => Frame,
        };
        DetailOverlay.Children.Add(_loupe);
        Grid.SetColumn(_inspector, 1);
        DetailOverlay.Children.Add(_inspector);

        _loupe.SetCloseTooltip(UiText.Get("Loupe_Back"));
        _inspector.CardRequested += card => _loupe.Replace(card);
        _inspector.CardGone += () => _loupe.Close();
        _loupe.CurrentChanged += card => _inspector.Show([card]);
        _loupe.TileBounds = GetCardTileBounds;
        _loupe.Closing += () =>
        {
            if (_settings.PokerHandEnabled) Holder.RestoreDrawnCard();
            SetLoupeLayout(open: false);
        };
        _loupe.Closed += card =>
        {
            DetailOverlay.Visibility = Visibility.Collapsed;
            SetLoupeLayout(open: false);
            if (_settings.PokerHandEnabled) Holder.FocusCard(card);
            else if (_returnIndex >= 0 && _returnIndex < _items.Count
                     && DiscoveryGrid.ContainerFromIndex(_returnIndex) is GridViewItem item)
                item.Focus(FocusState.Programmatic);
        };
    }

    private void OpenInLoupe(CardBase card)
    {
        EnsureDetailViewer();
        var cards = _items.Select(i => (CardBase)i.Card).DistinctBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        var index = cards.FindIndex(c => string.Equals(c.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            cards = [card];
            index = 0;
        }
        DetailOverlay.Visibility = Visibility.Visible;
        _loupe!.Open(cards, index);
        SetLoupeLayout(open: true);
        if (_settings.InspectorVisible && _inspector is not null)
            CardMotion.Entrance(_inspector, rise: 10);
    }

    private void SetLoupeLayout(bool open)
    {
        PageHeaderControl.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;

        HandArea.Opacity = open ? 0 : 1;
        HandArea.IsHitTestVisible = !open;
        DiscoveryGrid.Opacity = open ? 0 : 1;
        DiscoveryGrid.IsHitTestVisible = !open;
        EmptyPanel.Opacity = open ? 0 : 1;

        if (_inspector is not null)
            _inspector.Visibility = open && _settings.InspectorVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private Windows.Foundation.Rect? GetCardTileBounds(CardBase card)
    {
        if (_settings.PokerHandEnabled)
            return Holder.GetCardBounds(card);

        var entry = _items.FirstOrDefault(i =>
            ReferenceEquals(i.Card, card) || string.Equals(i.Card.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase));
        if (entry is null || DiscoveryGrid.ContainerFromItem(entry) is not FrameworkElement container || container.ActualWidth <= 0)
            return null;

        return container.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
    }

    private void PageRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_loupe is null || !_loupe.IsOpen) return;
        if (e.OriginalSource is TextBox or AutoSuggestBox or PasswordBox) return;
        if (CardKeys.IsModifierDown()) return;
        if (_loupe.HandleKey(e.Key)) { e.Handled = true; return; }
        if (e.KeyStatus.WasKeyDown || _inspector is null) return;
        if (CardKeys.Flag(e.Key) is { } flag) { e.Handled = true; _inspector.Toggle(flag); }
        else if (CardKeys.Rating(e.Key) is { } rating) { e.Handled = true; _inspector.RateFromKey(rating); }
    }

    // ------------------------------------------------------------ the card rack (poker mode)

    private bool _handShowQueued;
    private readonly HashSet<SceneCard> _handCards = [];

    private void QueueHandShow()
    {
        if (_handShowQueued) return;
        _handShowQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _handShowQueued = false;
            ShowHand();
        });
    }

    private void ShowHand()
    {
        if (!_active || !_settings.PokerHandEnabled) return;
        var hand = _items.ToList();
        // The grid releases thumbnails as its containers recycle; the rack has
        // no containers, so it lets go of the last hand's itself.
        foreach (var gone in _handCards.Where(card => hand.All(item => !ReferenceEquals(item.Card, card))).ToList())
        {
            _gallery.ReleaseThumbnail(gone);
            _handCards.Remove(gone);
        }
        foreach (var item in hand)
        {
            if (_handCards.Add(item.Card)) _gallery.RequestThumbnail(item.Card, ThumbnailWorkPriority.Visible);
        }
        var dealStyle = _pendingDealStyle;
        _pendingDealStyle = CardDealStyle.PlaceIntoRack;
        Holder.UpdateDeckInfo(_shuffle.Remaining, _shuffle.Total);
        Holder.Show(hand, dealStyle);
    }

    private void RestorePosition()
    {
        if (!_active) return;
        if (_restorePosition)
        {
            _restorePosition = false;
            VisualTreeSearch.FindDescendant<ScrollViewer>(DiscoveryGrid)?.ChangeView(null, _offset, null, true);
            if (_returnIndex >= 0 && DiscoveryGrid.ContainerFromIndex(_returnIndex) is GridViewItem item)
                item.Focus(FocusState.Programmatic);
        }
        RequestVisible();
    }

    private void Container_Changing(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not DiscoveryItem entry) return;
        var card = entry.Card;
        if (args.InRecycleQueue) _gallery.ReleaseThumbnail(card);
        else if (_active)
        {
            AutomationProperties.SetName(args.ItemContainer, card.FileName);
            _gallery.RequestThumbnail(card);
        }
        _layout?.EnsureLayoutOnFirstContent();
    }

    private void RequestVisible()
    {
        if (!_active || DiscoveryGrid.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        for (int i = Math.Max(0, panel.FirstVisibleIndex); i <= panel.LastVisibleIndex && i < _items.Count; i++)
            _gallery.RequestThumbnail(_items[i].Card, ThumbnailWorkPriority.Visible);
    }

    private void Drag_Starting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "Discovery.Drag", e.Items.OfType<DiscoveryItem>().Select(item => item.Card.FilePath));

    private void QueueRefresh()
    {
        if (!_active || _refreshTimer.IsRunning) return;
        // Rebuilding the candidate pool is O(cards); back off while a scan floods the collection.
        _refreshTimer.Interval = _loading || _gallery.IsLoading ? AppTiming.DiscoveryRefreshWhileLoading : AppTiming.DiscoveryRefresh;
        _refreshTimer.Start();
    }
    private void Cards_Changed(object? sender, NotifyCollectionChangedEventArgs e) => QueueRefresh();
    private void Gallery_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GalleryViewModel.IsLoading) or nameof(GalleryViewModel.IsParsingMetadata)
            or nameof(GalleryViewModel.ShowMetadataFilters)) QueueRefresh();
        // The app-wide rating filter changed (title bar or settings switch).
        if (e.PropertyName is nameof(GalleryViewModel.RatingFilter)) ApplyConditions();
    }
    private void Folders_Changed() { _folders = _settings.FolderPaths.ToArray(); Load(); }
    private void Search_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (_syncing || !_active || e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _searchTimer.Stop(); _searchTimer.Start();
    }
    private void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e) => ApplyConditions();
    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyConditions();
    private void Game_Changed(object sender, SelectionChangedEventArgs e) => ApplyConditions();
    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.PokerHandEnabled)
        {
            if (!_active || _candidates.Count == 0 || _transitioningHand || _loupe?.IsOpen == true) return;
            _transitioningHand = true;
            Holder.PlayReshuffleOut(() =>
            {
                _transitioningHand = false;
                if (!_active) return;
                _pendingDealStyle = CardDealStyle.DealFromDeck;
                ApplyConditions();
            });
            return;
        }
        ApplyConditions();
    }
    private void Retry_Click(object sender, RoutedEventArgs e) => Load();
    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _syncing = true;
        SearchBox.Text = "";
        GameFilter.SelectedIndex = 0;
        ResolutionFilter.IsOn = false;
        _syncing = false;
        ApplyConditions();
    }
    private void Settings_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SettingsPage), "filters");
    private void Search_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    { SearchBox.Focus(FocusState.Keyboard); e.Handled = true; }
    private void Top_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    { VisualTreeSearch.FindDescendant<ScrollViewer>(DiscoveryGrid)?.ChangeView(null, 0, null, true); e.Handled = true; }
    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < UiMetrics.DiscoveryNarrowWidth;
        Grid.SetRow(Actions, narrow ? 1 : 0);
        Grid.SetColumn(Actions, narrow ? 0 : 1);
        Grid.SetColumnSpan(SearchBox, narrow ? 2 : 1);
        Grid.SetColumnSpan(Actions, narrow ? 2 : 1);
    }
}
