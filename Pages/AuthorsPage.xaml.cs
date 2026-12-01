using System.Collections.Specialized;
using System.ComponentModel;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class AuthorsPage : Page
{
    public AuthorsViewModel ViewModel { get; }
    public LocalImportViewModel LocalImport { get; } = App.Services.GetRequiredService<LocalImportViewModel>();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchTimer;
    private readonly StagedCardFlightAnimator _animator;
    private AuthorProviderTabViewModel? _currentTab;
    private bool _syncing;
    private bool _importDrawerPinned;
    private string? _dismissedStatus;
    private string? _requestedProviderId;
    private readonly List<AuthorProviderTabViewModel> _watched = [];

    public bool IsShowingLocalTab => _currentTab is not null && LocalSourceIdentity.IsLocal(_currentTab.ProviderId);
    public bool IsLocalImportTarget => IsShowingLocalTab;

    public AuthorsPage()
    {
        ViewModel = App.Services.GetRequiredService<AuthorsViewModel>();
        // Switching between two platforms that both have authors leaves this
        // page open, so the picker has to follow rather than wait for the next
        // navigation.
        App.Services.GetRequiredService<SettingsViewModel>().BrowseOriginChanged +=
            _ => DispatcherQueue.TryEnqueue(ApplySelectedPlatform);
        InitializeComponent();
        TitleText.Text = UiText.Get("Authors_Header.Title");
        NavigationCacheMode = NavigationCacheMode.Required;
        _animator = new StagedCardFlightAnimator(StagedStrip, DragFolder);
        LocalImport.DuplicatesKept += OnDuplicatesKept;
        LocalImport.PropertyChanged += LocalImport_PropertyChanged;
        // The tabs arrive once the providers are known, which is after this
        // page may already be on screen.
        ((INotifyCollectionChanged)ViewModel.ProviderTabs).CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(() => { RebuildPlatformBar(); ApplySelectedPlatform(); });
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = AppTiming.SearchDebounce; _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => ViewModel.SearchText = AuthorSearchBox.Text;
        var find = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, e) => { AuthorSearchBox.Focus(FocusState.Programmatic); e.Handled = true; };
        KeyboardAccelerators.Add(find);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string requestedProvider)
            _requestedProviderId = requestedProvider;
        _animator.Reset();
        LocalImport.RevalidateStaging();
        RebuildPlatformBar();
        ApplySelectedPlatform();
        SyncSortUi();
        UpdateLocalImportDrawerVisibility();
        // AuthorSourceCoordinator already attaches to the gallery collections at
        // startup, and folder-setting changes explicitly trigger a rebuild. Do not
        // rebuild every card here: it synchronously clears and reassigns authors
        // for the whole library and makes opening this page hitch.
        var coordinator = App.Services.GetRequiredService<AuthorSourceCoordinator>();
        var logger = App.Services.GetRequiredService<IAppLogger>();
        coordinator.EnsureLoadedAsync().Observe(logger, "Authors.EnsureLoaded");
        coordinator.ReloadChangedGalleriesAsync().Observe(logger, "Authors.FileCountCheck");
    }

    public void SelectProvider(string? providerId)
    {
        _requestedProviderId = providerId ?? "";
        RebuildPlatformBar();
        ApplySelectedPlatform();
    }

    private void AuthorSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _searchTimer?.Stop(); _searchTimer?.Start();
    }

    private void SortField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        ViewModel.SortMode = tag switch
        {
            "Name" => AuthorSortMode.Name,
            "LastUpdated" => AuthorSortMode.LastUpdated,
            _ => AuthorSortMode.Count,
        };
        SyncSortUi();
    }

    /// <summary>
    /// Puts the chosen field on the button's face and the tick beside it.
    /// </summary>
    private void SyncSortUi()
    {
        var chosen = ViewModel.SortMode switch
        {
            AuthorSortMode.Name => SortByName,
            AuthorSortMode.LastUpdated => SortByLastUpdated,
            _ => SortByCount,
        };
        SortByCount.IsChecked = ReferenceEquals(chosen, SortByCount);
        SortByLastUpdated.IsChecked = ReferenceEquals(chosen, SortByLastUpdated);
        SortByName.IsChecked = ReferenceEquals(chosen, SortByName);
        SortLabel.Text = chosen.Text;
    }

    /// <summary>
    /// Makes the picker hold one item per platform tab.
    /// </summary>
    /// <remarks>
    /// Runs on every visit, but the tabs are fixed once the providers are
    /// known, so almost always there is nothing to rebuild and only the labels
    /// are refreshed. Clearing and refilling on each visit is what crashed the
    /// app on a click of the sidebar: the items were replaced while the bar was
    /// off screen, its selection still named an item no longer in the list, and
    /// the next measure failed natively ("SelectedItem must be an element of
    /// Items") — a fail-fast no handler can catch, as in phase-88.
    ///
    /// When the tabs really did change and the bar is not on screen, the whole
    /// rebuild waits for it, and then clears the selection, replaces the items
    /// and selects again in one go, so no layout pass ever sees them disagree.
    /// </remarks>
    private void RebuildPlatformBar()
    {
        if (PlatformBar.Items.Select(item => item.Tag).SequenceEqual(ViewModel.ProviderTabs))
        {
            _platformBarRebuildPending = false;
            foreach (var item in PlatformBar.Items)
            {
                if (item.Tag is AuthorProviderTabViewModel tab)
                    item.Text = LabelFor(tab);
            }
            return;
        }

        if (!PlatformBar.IsLoaded)
        {
            _platformBarRebuildPending = true;
            PlatformBar.Loaded -= PlatformBar_ApplyPending;
            PlatformBar.Loaded += PlatformBar_ApplyPending;
            return;
        }

        _platformBarRebuildPending = false;
        _syncing = true;
        try
        {
            foreach (var tab in _watched) tab.PropertyChanged -= Tab_PropertyChanged;
            _watched.Clear();
            PlatformBar.SelectedItem = null;
            PlatformBar.Items.Clear();
            foreach (var tab in ViewModel.ProviderTabs)
            {
                PlatformBar.Items.Add(new SelectorBarItem
                {
                    Text = LabelFor(tab),
                    Tag = tab,
                    FontSize = UiMetrics.SelectorTitleFontSize,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiLight,
                });
                tab.PropertyChanged += Tab_PropertyChanged;
                _watched.Add(tab);
            }
            PlatformBar.SelectedItem = PlatformBar.Items
                .FirstOrDefault(item => ReferenceEquals(item.Tag, _currentTab))
                ?? PlatformBar.Items.FirstOrDefault();
        }
        finally
        {
            _syncing = false;
        }
    }

    private bool _platformBarRebuildPending;

    /// <summary>
    /// A platform's name and how many authors it holds, as the pivot headers
    /// used to read.
    /// </summary>
    /// <remarks>
    /// PlatformDisplayName, not the provider's own DisplayName: the title bar
    /// spells these from the same resource, and "Fanbox" beside "FANBOX" reads
    /// as two different things.
    /// </remarks>
    // The name only: the platform is the page's title here, as a card kind is
    // in the library, and the count sits beside the sort as it does there.
    private static string LabelFor(AuthorProviderTabViewModel tab) => PlatformDisplayName.For(tab.ProviderId);

    /// <summary>
    /// Follows the platform the title bar names.
    /// </summary>
    /// <remarks>
    /// While a platform is named there is no choice left for this page to offer,
    /// so the picker is not shown at all — it used to remain as a one-item tab
    /// strip, which announced a choice that did not exist and repeated the title
    /// bar's answer in larger type. Under "all" the title bar names nothing, so
    /// the picker comes back.
    /// </remarks>
    private void ApplySelectedPlatform()
    {
        var selected = App.Services.GetRequiredService<SettingsViewModel>().EffectiveBrowseOrigin;
        var named = !selected.IsAll;

        AuthorProviderTabViewModel? requested = null;
        if (_requestedProviderId is not null)
        {
            requested = _requestedProviderId.Length == 0
                ? ViewModel.ProviderTabs.FirstOrDefault(candidate => !LocalSourceIdentity.IsLocal(candidate.ProviderId))
                : ViewModel.ProviderTabs.FirstOrDefault(candidate =>
                    string.Equals(candidate.ProviderId, _requestedProviderId, StringComparison.OrdinalIgnoreCase));
            _requestedProviderId = null;
        }

        var tab = requested
            ?? (named
                ? ViewModel.ProviderTabs.FirstOrDefault(candidate =>
                    string.Equals(candidate.ProviderId, selected.ProviderId, StringComparison.OrdinalIgnoreCase))
                : FindExistingTab(_currentTab));

        var targetTab = tab ?? ViewModel.ProviderTabs.FirstOrDefault();

        // With a platform named in the title bar, the bar still offers the
        // local authors beside it: they belong to no platform, so naming one
        // must not hide them.
        var offered = 0;
        foreach (var item in PlatformBar.Items)
        {
            var shown = item.Tag is AuthorProviderTabViewModel candidate
                && (!named || LocalSourceIdentity.IsLocal(candidate.ProviderId) || ReferenceEquals(candidate, targetTab));
            item.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown) offered++;
        }
        PlatformBar.Visibility = offered > 1 ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Visibility = PlatformBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        ShowTab(targetTab);
        // ShowTab returns early when the platform has not changed, and the
        // picker's visibility decides where the count belongs.
        UpdateCount();
    }

    private AuthorProviderTabViewModel? FindExistingTab(AuthorProviderTabViewModel? current)
    {
        if (current is null) return null;
        return ViewModel.ProviderTabs.FirstOrDefault(candidate => ReferenceEquals(candidate, current))
            ?? ViewModel.ProviderTabs.FirstOrDefault(candidate =>
                string.Equals(candidate.ProviderId, current.ProviderId, StringComparison.OrdinalIgnoreCase));
    }

    private void ShowTab(AuthorProviderTabViewModel? tab)
    {
        if (ReferenceEquals(tab, _currentTab) && TabHost.Content is not null)
        {
            SyncPlatformSelection();
            return;
        }

        // A switch between platforms comes in from the side of the one picked.
        var step = _currentTab is { } from && tab is not null
            ? ViewModel.ProviderTabs.IndexOf(tab) - ViewModel.ProviderTabs.IndexOf(from)
            : 0;
        _currentTab = tab;
        TabHost.Content = tab;
        Controls.CardMotion.SwitchTab(TabHost, step);
        QuickJumpList.ItemsSource = tab?.QuickJumpItems;
        var local = tab is not null && LocalSourceIdentity.IsLocal(tab.ProviderId);
        ImportLocalButton.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        AddLocalButton.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        RefreshAllButton.Visibility = tab is not null && !local ? Visibility.Visible : Visibility.Collapsed;
        UpdateLocalImportDrawerVisibility();
        UpdateCount();
        SyncPlatformSelection();
    }

    /// <summary>
    /// Marks the current platform in the picker, once the picker can take it.
    /// </summary>
    /// <remarks>
    /// <see cref="OnNavigatedTo"/> runs before the page is attached, and this
    /// page has already been through one fail-fast caused by assigning a
    /// selection to a ListViewBase-derived control that had not applied its
    /// template yet: the native measure that followed returned E_FAIL, which
    /// XAML stows and turns into a crash no managed handler can catch. Waiting
    /// for Loaded costs nothing and closes the whole class (phase-88).
    /// </remarks>
    private void SyncPlatformSelection()
    {
        if (!PlatformBar.IsLoaded)
        {
            PlatformBar.Loaded -= PlatformBar_ApplyPending;
            PlatformBar.Loaded += PlatformBar_ApplyPending;
            return;
        }

        _syncing = true;
        PlatformBar.SelectedItem = PlatformBar.Items
            .FirstOrDefault(item => ReferenceEquals(item.Tag, _currentTab));
        _syncing = false;
    }

    private void PlatformBar_ApplyPending(object sender, RoutedEventArgs e)
    {
        PlatformBar.Loaded -= PlatformBar_ApplyPending;
        if (_platformBarRebuildPending)
        {
            _platformBarRebuildPending = false;
            RebuildPlatformBar();
        }
        ApplySelectedPlatform();
    }

    private void PlatformBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncing) return;
        if (sender.SelectedItem is { Tag: AuthorProviderTabViewModel tab })
            ShowTab(tab);
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(AuthorProviderTabViewModel.AuthorCount)) return;
        if (sender is AuthorProviderTabViewModel tab
            && PlatformBar.Items.FirstOrDefault(i => ReferenceEquals(i.Tag, tab)) is { } item)
        {
            item.Text = LabelFor(tab);
        }
        UpdateCount();
    }

    /// <summary>
    /// The count beside the sort control, unless the picker is already carrying
    /// it: each platform's tab states its own total, the way the pivot headers
    /// did, so repeating it here would say the same number twice on one screen.
    /// </summary>
    private void UpdateCount()
        => AuthorCount.Text = _currentTab is { AuthorCount: > 0 } tab
            ? UiText.Format("Authors_TotalCount", tab.AuthorCount)
            : string.Empty;

    private void JumpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AuthorGroupViewModel group })
            JumpToGroup(group);
    }

    // The grid lives in a data template, so it is reached through the sender
    // rather than by name.
    private void AuthorsGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is GridView grid)
            AuthorTileLayout.Apply(grid);
    }

    private void AuthorsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is GridView grid)
            AuthorTileLayout.Apply(grid);
    }

    // ------------------------------------------------------------ open

    /// <summary>A click opens the author's page; the details pane beside the grid is gone.</summary>
    private void AuthorsGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AuthorSummary summary)
            OpenAuthorDetail(summary);
    }

    private void AuthorsGrid_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || e.KeyStatus.WasKeyDown) return;
        if ((sender as GridView)?.SelectedItem is not AuthorSummary summary) return;
        e.Handled = true;
        OpenAuthorDetail(summary);
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Authors.OpenProfile", async () =>
        {
            // A local source has no profile, and the menu item is hidden for
            // one; guarded here as well so no path can launch an empty Uri.
            if (sender is FrameworkElement { Tag: AuthorSummary summary }
                && summary.Display.HasProfileUrl)
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri(summary.Display.ProfileUrl));
            }
        });

    private void OpenAuthorDetail(AuthorSummary summary)
        => Frame.Navigate(typeof(AuthorDetailPage), new AuthorDetailNavigationParameter(summary));

    private void AddLocalSource_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Authors.NewLocalSource", async () =>
        {
            var created = await LocalSourceImportUi.CreateSourceDialogAsync(XamlRoot, LocalImport);
            if (created is not null && LocalImport.CanAssign)
                await LocalImport.ImportStagedToAsync(created);
        });

    private void ToggleImportDrawer_Click(object sender, RoutedEventArgs e)
    {
        _importDrawerPinned = LocalImportDrawer.Visibility != Visibility.Visible;
        _dismissedStatus = LocalImport.StatusText;
        UpdateLocalImportDrawerVisibility();
    }

    private void CloseImportDrawer_Click(object sender, RoutedEventArgs e)
    {
        _importDrawerPinned = false;
        _dismissedStatus = LocalImport.StatusText;
        UpdateLocalImportDrawerVisibility();
    }

    private void LocalImport_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LocalImportViewModel.HasStagedCards)
            or nameof(LocalImportViewModel.StatusText)
            or nameof(LocalImportViewModel.PendingCount))
        {
            if (e.PropertyName == nameof(LocalImportViewModel.StatusText) && LocalImport.StatusText != _dismissedStatus)
                _dismissedStatus = null;
            DispatcherQueue.TryEnqueue(UpdateLocalImportDrawerVisibility);
        }
    }

    private void UpdateLocalImportDrawerVisibility()
    {
        if (LocalImportDrawer is null) return;
        var hasStatus = !string.IsNullOrWhiteSpace(LocalImport.StatusText);
        if (LocalImportStatusText is not null)
        {
            LocalImportStatusText.Visibility = hasStatus ? Visibility.Visible : Visibility.Collapsed;
        }

        var hasUnacknowledgedStatus = hasStatus
            && !string.Equals(LocalImport.StatusText, _dismissedStatus, StringComparison.Ordinal);
        var show = IsShowingLocalTab && (_importDrawerPinned || LocalImport.HasStagedCards || hasUnacknowledgedStatus);
        LocalImportDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PickFiles_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "LocalSources.PickFiles", async () =>
        {
            var paths = await LocalSourceImportUi.PickPngPathsAsync(XamlRoot);
            if (paths.Length > 0)
            {
                _importDrawerPinned = true;
                await LocalImport.StageAsync(paths);
            }
        });

    private void ClearStaging_Click(object sender, RoutedEventArgs e) => LocalImport.ClearStaging();

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat)
            || !e.DataView.Contains(StandardDataFormats.StorageItems)
            || InternalDrag.IsInternal(e.DataView))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = UiText.Get("LocalSources_DropZoneTitle/Text");
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e) => DropZone_DragOver(sender, e);

    private void DropZone_DragLeave(object sender, DragEventArgs e) { }

    private void DropZone_Drop(object sender, DragEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "LocalSources.Drop", async () =>
        {
            if (e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat)
                || !e.DataView.Contains(StandardDataFormats.StorageItems)
                || InternalDrag.IsInternal(e.DataView))
                return;

            e.Handled = true;
            var paths = await LocalSourceImportUi.CollectDroppedPngPathsAsync(await e.DataView.GetStorageItemsAsync());
            if (paths.Count > 0)
            {
                _importDrawerPinned = true;
                await LocalImport.StageAsync(paths);
            }
        });

    private void PageLocal_DragOver(object sender, DragEventArgs e)
    {
        if (!IsShowingLocalTab
            || e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat)
            || !e.DataView.Contains(StandardDataFormats.StorageItems)
            || InternalDrag.IsInternal(e.DataView))
        {
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = UiText.Get("LocalSources_DropZoneTitle/Text");
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private void PageLocal_Drop(object sender, DragEventArgs e)
    {
        if (!IsShowingLocalTab
            || e.Handled
            || e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat)
            || !e.DataView.Contains(StandardDataFormats.StorageItems)
            || InternalDrag.IsInternal(e.DataView))
            return;

        DropZone_Drop(sender, e);
    }

    private void DragFolder_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!LocalImport.CanAssign)
        {
            args.Cancel = true;
            return;
        }
        args.Data.SetData(LocalSourceImportUi.StagedBatchFormat, LocalImport.StagedBatchToken);
        args.Data.RequestedOperation = DataPackageOperation.Move;
        _animator.FlyIn(CollectStagedThumbnails());
    }

    private void DragFolder_DropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        if (args.DropResult == DataPackageOperation.Move) return;
        _animator.FlyBack();
    }

    private void DragFolder_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (!LocalImport.CanAssign) return;
        ImportToFlyout_Opening(ImportToFlyout, EventArgs.Empty);
        ImportToFlyout.ShowAt(DragFolder);
    }

    private List<FrameworkElement> CollectStagedThumbnails()
    {
        var thumbnails = new List<FrameworkElement>(LocalImportViewModel.MaxStripThumbnails);
        foreach (var card in LocalImport.VisibleStagedCards)
        {
            if (StagedStripItems.ContainerFromItem(card) is FrameworkElement container)
                thumbnails.Add(container);
        }
        return thumbnails;
    }

    private void ImportToFlyout_Opening(object? sender, object e)
    {
        ImportToFlyout.Items.Clear();
        foreach (var tile in LocalImport.Tiles)
        {
            var item = new MenuFlyoutItem
            {
                Text = tile is LocalSourceTile source
                    ? source.Summary.Display.Name
                    : UiText.Get("LocalSources_AddSource/Text"),
                Tag = tile,
                IsEnabled = LocalImport.CanAssign,
            };
            item.Click += ImportToMenuItem_Click;
            ImportToFlyout.Items.Add(item);
        }
    }

    private void ImportToMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: { } tile })
            AssignTile(tile);
    }

    private void AssignTile(object tile)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "LocalSources.Assign", async () =>
        {
            var target = tile switch
            {
                LocalSourceTile source => LocalSourceImportUi.ResolveEntry(source.Entry.Id) ?? source.Entry,
                AddLocalSourceTile => await LocalSourceImportUi.CreateSourceDialogAsync(XamlRoot, LocalImport),
                _ => null,
            };
            if (target is not null)
                await LocalImport.ImportStagedToAsync(target);
            if (LocalImport.HasStagedCards)
                _animator.Reset();
        });

    private static bool TryGetLocalTile(object sender, out AuthorSummary summary)
    {
        if (sender is FrameworkElement { Tag: AuthorSummary s } && s.Display.IsLocalSource)
        {
            summary = s;
            return true;
        }
        summary = null!;
        return false;
    }

    private void AuthorTile_DragOver(object sender, DragEventArgs e)
    {
        if (!TryGetLocalTile(sender, out var summary))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat))
        {
            e.AcceptedOperation = LocalImport.CanAssign ? DataPackageOperation.Move : DataPackageOperation.None;
        }
        else if (e.DataView.Contains(StandardDataFormats.StorageItems) && !InternalDrag.IsInternal(e.DataView))
        {
            e.AcceptedOperation = LocalImport.IsImporting ? DataPackageOperation.None : DataPackageOperation.Copy;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }

        if (e.AcceptedOperation != DataPackageOperation.None)
        {
            e.DragUIOverride.Caption = UiText.Format("LocalSources_DropCaption", summary.Display.Name);
            e.DragUIOverride.IsCaptionVisible = true;
            e.Handled = true;
        }
    }

    private void AuthorTile_DragEnter(object sender, DragEventArgs e)
    {
        AuthorTile_DragOver(sender, e);
        SetDropHighlight(sender, e.AcceptedOperation != DataPackageOperation.None);
    }

    private void AuthorTile_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(sender, false);

    private void AuthorTile_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(sender, false);
        if (!TryGetLocalTile(sender, out var summary)) return;
        var entry = LocalSourceImportUi.ResolveEntry(summary.Display.Key.Id);
        if (entry is null) return;

        if (e.DataView.Contains(LocalSourceImportUi.StagedBatchFormat))
        {
            if (!LocalImport.CanAssign) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.Handled = true;
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "LocalSources.DropStaged", async () =>
            {
                await LocalImport.ImportStagedToAsync(entry);
                if (LocalImport.HasStagedCards) _animator.Reset();
            });
            return;
        }

        if (e.DataView.Contains(StandardDataFormats.StorageItems) && !InternalDrag.IsInternal(e.DataView))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.Handled = true;
            UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "LocalSources.DropDirect", async () =>
            {
                var paths = await LocalSourceImportUi.CollectDroppedPngPathsAsync(await e.DataView.GetStorageItemsAsync());
                if (paths.Count > 0)
                    await LocalSourceImportUi.ImportFilesDirectlyToAsync(LocalImport, paths, entry);
            });
        }
    }

    private static void SetDropHighlight(object sender, bool visible)
    {
        if (sender is DependencyObject root
            && VisualTreeSearch.FindDescendantByName<Border>(root, "DropHighlight") is { } highlight)
        {
            highlight.Opacity = visible ? 1 : 0;
        }
    }

    private void OnDuplicatesKept(IReadOnlyList<string> paths)
    {
        if (!IsLoaded || XamlRoot is null) return;
        UiEventGuard.Run(
            App.Services.GetRequiredService<IAppLogger>(),
            "LocalSources.Duplicates",
            () => LocalSourceImportUi.ShowDuplicatesDialogAsync(XamlRoot, paths));
    }

    private void EditLocal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AuthorSummary summary })
            return;

        UiEventGuard.Run(
            App.Services.GetRequiredService<IAppLogger>(),
            "Authors.EditLocal",
            () => LocalSourceEditing.RunAsync(XamlRoot, summary.Display.Key.Id));
    }

    private void RefreshOne_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Authors.RefreshOne", async () =>
        {
            if (sender is FrameworkElement { Tag: AuthorSummary summary })
                await ViewModel.RefreshOneAsync(summary);
        });

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => AuthorSearchBox.Text = string.Empty;

    private void JumpToGroup(AuthorGroupViewModel group)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (VisualTreeSearch.FindDescendantByName<GridView>(TabHost, "AuthorsGrid") is { } listView
                && group.Authors.FirstOrDefault() is { } first)
            {
                listView.ScrollIntoView(first, ScrollIntoViewAlignment.Leading);
            }
        });
    }

}
