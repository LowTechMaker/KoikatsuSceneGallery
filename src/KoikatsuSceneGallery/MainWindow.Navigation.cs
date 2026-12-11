using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public sealed partial class MainWindow
{
    private bool _suppressLibrarySelectionChanged;
    private NavEntryState _authorsEntry = NavEntryState.Hidden;
    private NavEntryState _tagsEntry = NavEntryState.Hidden;
    private NavEntryState _importEntry = NavEntryState.Hidden;

    private void ApplyNavVisibility()
    {
        var vm = _settings;
        SetNavItemVisibility("gallery", vm.ShowGalleryNav);
        SetNavItemVisibility("characters", vm.ShowCharactersNav);
        SetNavItemVisibility("coordinates", vm.ShowCoordinatesNav);

        // The two source-specific entries answer to the browse origin instead of
        // to HiddenNavItems, which only ever covers the four library entries —
        // so the two policies never contend for the same item.
        // Not AuthorInfoService.IsAvailable: the built-in local provider makes
        // that permanently true, and this page no longer shows local sources.
        // Both pages show one platform's data, so each is offered only while the
        // selected platform is one that has that data. Authors go by capability
        // — a plugin that resolves authors, whether or not any were found yet —
        // while tags exist only as sidecars on disk, so they go by what is
        // actually there.
        // Without the plugin at all, the entry stays and explains itself
        // instead (CardOriginNavPolicy.Authors).
        var capabilities = _pluginService.Capabilities;
        var authors = _authors.ProvidersWithAuthors;
        _authorsEntry = CardOriginNavPolicy.Authors(
            vm.EffectiveBrowseOrigin,
            PlatformAvailability.HasAny(capabilities.All<IAuthorSource>().Select(provider => provider.ProviderId)),
            authors);
        _tagsEntry = CardOriginNavPolicy.Tags(
            vm.EffectiveBrowseOrigin, _tagCloud.HasAnyPlatform, _tagCloud.PlatformsOfferingTags);
        _importEntry = CardOriginNavPolicy.Import(App.Services.GetService<ImportViewModel>() is not null);
        // Authors is always in the pane (local sources are authors too: without
        // a platform plugin the entry opens them). Tags sit in the explore
        // section when the platform has any (or a plugin would bring them).
        SetNavItemVisibility("authors", true);
        SetNavItemVisibility("tags", _tagsEntry != NavEntryState.Hidden);
        UpdateExploreHeaderVisibility();
    }

    /// <summary>
    /// Writes the pane's settings entry text from our own resources. NavigationView fills
    /// that entry from WinUI's .mui files, which follow the system display language and
    /// cannot be retargeted by an unpackaged app, so without this the entry stays in the
    /// system language while the rest of the app follows the language setting.
    /// </summary>
    private void ApplySettingsItemText()
    {
        if (NavView.SettingsItem is NavigationViewItem settingsItem)
            settingsItem.Content = UiText.Get("Nav_Settings.Content");
    }

    /// <summary>
    /// Hides the library's tab heading while a card is open large over the
    /// library (the loupe takes the whole content area); shown again after.
    /// </summary>
    internal void SetLibraryHeadingHidden(bool hidden)
    {
        if (!IsLibraryPage(NavFrame.CurrentSourcePageType)) return;
        LibrarySelectorBar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Whether the tag page has something to show (the "More" menu and the palette offer it then).</summary>
    internal bool TagsOffered => _tagsEntry != NavEntryState.Hidden;

    /// <summary>Applies simple mode to the pane and the explore header, and leaves any page it just hid.</summary>
    private void ApplySimpleMode(bool _)
    {
        ApplyNavVisibility();
        foreach (var tag in (string[])["home", "recommended", "discovery", "rating", "usage", "analytics", "import", "modupdates"])
            SetNavItemVisibility(tag, visible: true);
        UpdateExploreHeaderVisibility();
        LeaveHiddenPage();
    }

    private void UpdateExploreHeaderVisibility()
    {
        // NavigationViewItemHeader never collapses along with its children; set it directly.
        var anyExploreVisible =
            DiscoveryNavItem.Visibility == Visibility.Visible
            || TagsNavItem.Visibility == Visibility.Visible
            || RatingNavItem.Visibility == Visibility.Visible
            || UsageNavItem.Visibility == Visibility.Visible
            || AnalyticsNavItem.Visibility == Visibility.Visible;
        ExploreNavHeader.Visibility = anyExploreVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNavItemVisibilityChanged(string tag, bool visible)
    {
        DispatcherQueue.TryEnqueue(() => SetNavItemVisibility(tag, visible));
    }

    private void SetNavItemVisibility(string tag, bool visible)
    {
        // Simple mode is the single exit point for the policy-hidden entries:
        // re-checking here keeps ApplyNavVisibility's later calls from showing
        // tags or authors again.
        if (_settings.IsSimpleModeHidden(tag))
            visible = false;

        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        switch (tag)
        {
            case "home":
                HomeNavItem.Visibility = visibility;
                break;
            case "recommended":
                RecommendedNavItem.Visibility = visibility;
                break;
            case "gallery":
                ScenesSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "characters":
                CharactersSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "coordinates":
                CoordinatesSelectorItem.Visibility = visibility;
                UpdateLibraryNavVisibility();
                break;
            case "authors":
                AuthorsNavItem.Visibility = visibility;
                break;
            case "tags":
                TagsNavItem.Visibility = visibility;
                break;
            case "discovery":
                DiscoveryNavItem.Visibility = visibility;
                break;
            case "rating":
                RatingNavItem.Visibility = visibility;
                break;
            case "usage":
                UsageNavItem.Visibility = visibility;
                break;
            case "analytics":
                AnalyticsNavItem.Visibility = visibility;
                break;
            case "import":
                ImportNavItem.Visibility = visibility;
                break;
            case "modupdates":
                ModUpdatesNavItem.Visibility = visibility;
                break;
        }
    }

    /// <summary>
    /// Leaves a page the switch just hid, so the user is never stranded on a
    /// page with no matching entry in the pane.
    /// </summary>
    private void LeaveHiddenPage()
    {
        var current = NavFrame?.CurrentSourcePageType;
        if (current == typeof(LauncherPage) && HomeNavItem.Visibility != Visibility.Visible)
        {
            NavigateToStartPage();
            return;
        }

        var stranded =
            ((current == typeof(HomePage) || current == typeof(ShelfPage)) && RecommendedNavItem.Visibility != Visibility.Visible)
            || ((current == typeof(AuthorsPage) || current == typeof(AuthorDetailPage)) && AuthorsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(TagCloudPage) && TagsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(RandomDiscoveryPage) && DiscoveryNavItem.Visibility != Visibility.Visible)
            || (current == typeof(CardRatingPage) && RatingNavItem.Visibility != Visibility.Visible)
            || (current == typeof(UsageHistoryPage) && UsageNavItem.Visibility != Visibility.Visible)
            || (current == typeof(UsageAnalyticsPage) && AnalyticsNavItem.Visibility != Visibility.Visible)
            || (current == typeof(ImportPage) && ImportNavItem.Visibility != Visibility.Visible)
            || (current == typeof(ModUpdatesPage) && ModUpdatesNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "authors" } && AuthorsNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "tags" } && TagsNavItem.Visibility != Visibility.Visible)
            || (NavFrame?.Content is FeatureUnavailablePage { Feature: "import" } && ImportNavItem.Visibility != Visibility.Visible);
        if (stranded) NavigateToSelectedLibraryPage();
    }

    private void NavigateToStartPage()
    {
        switch (_settings.SimpleModeStartPage)
        {
            case "home":
                if (NavFrame.CurrentSourcePageType != typeof(LauncherPage))
                    NavFrame.Navigate(typeof(LauncherPage));
                break;
            case "recommended":
                if (NavFrame.CurrentSourcePageType != typeof(HomePage))
                    NavFrame.Navigate(typeof(HomePage));
                break;
            default:
                NavigateToSelectedLibraryPage();
                break;
        }
    }

    internal void ShowLibraryFacet(
        LibraryFacetKind kind,
        AuthorKey? authorKey,
        string label,
        LibraryKind? preferredLibrary = null,
        IReadOnlySet<string>? cardPaths = null)
    {
        var targetKind = preferredLibrary ?? (
            ScenesSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Scenes
            : CharactersSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Characters
            : CoordinatesSelectorItem.Visibility == Visibility.Visible ? LibraryKind.Coordinates
            : LibraryKind.Scenes);

        var pageType = targetKind switch
        {
            LibraryKind.Characters => typeof(CharacterGalleryPage),
            LibraryKind.Coordinates => typeof(CoordinateGalleryPage),
            _ => typeof(GalleryPage),
        };

        if (NavFrame.CurrentSourcePageType != pageType)
            NavFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo());

        var key = authorKey is { } a ? $"{a.ProviderId}\u001F{a.Id}" : label;
        var filter = new LibraryFacetFilter(kind, key, label, authorKey, cardPaths);

        var browser = NavFrame.Content switch
        {
            GalleryPage g => g.BrowserControl,
            CharacterGalleryPage c => c.BrowserControl,
            CoordinateGalleryPage o => o.BrowserControl,
            _ => null,
        };

        if (browser is not null)
            browser.ApplyLibraryFacet(filter);
        else
            _libraries.Get(targetKind).ViewModel.FacetFilter = filter;
    }

    private void UpdateLibraryNavVisibility()
    {
        var visibleItems = new[]
        {
            ScenesSelectorItem,
            CharactersSelectorItem,
            CoordinatesSelectorItem,
        }.Where(item => item.Visibility == Visibility.Visible).ToList();

        LibraryNavItem.Visibility = visibleItems.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (LibrarySelectorBar.SelectedItem is SelectorBarItem selected
            && selected.Visibility == Visibility.Visible)
        {
            return;
        }

        var next = visibleItems.FirstOrDefault() ?? ScenesSelectorItem;
        _suppressLibrarySelectionChanged = true;
        LibrarySelectorBar.SelectedItem = next;
        _suppressLibrarySelectionChanged = false;

        if (NavFrame is not null
            && ReferenceEquals(NavView.SelectedItem, LibraryNavItem)
            && IsLibraryPage(NavFrame.CurrentSourcePageType))
        {
            NavigateToSelectedLibraryPage(replaceCurrentLibraryPage: true);
        }
    }

    private void LibrarySelectorBar_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressLibrarySelectionChanged
            || NavFrame is null
            || !ReferenceEquals(NavView.SelectedItem, LibraryNavItem))
        {
            return;
        }

        NavigateToSelectedLibraryPage(replaceCurrentLibraryPage: true);
    }

    private void NavigateToSelectedLibraryPage(bool replaceCurrentLibraryPage = false)
    {
        var pageType = LibrarySelectorBar.SelectedItem switch
        {
            var item when item == CharactersSelectorItem => typeof(CharacterGalleryPage),
            var item when item == CoordinatesSelectorItem => typeof(CoordinateGalleryPage),
            _ => typeof(GalleryPage),
        };

        var previousPageType = NavFrame.CurrentSourcePageType;
        if (previousPageType == pageType)
            return;

        if (!NavFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo()))
            return;

        if (replaceCurrentLibraryPage
            && IsLibraryPage(previousPageType)
            && NavFrame.BackStack.Count > 0)
        {
            NavFrame.BackStack.RemoveAt(NavFrame.BackStack.Count - 1);
        }
    }

    /// <summary>
    /// True while the page being navigated to replaces another of the
    /// library's tabs (scenes, characters, coordinates): then only the grid
    /// moves, under a heading that stays put. Coming from anywhere else, the
    /// whole library arrives like any page. Read by LibraryBrowser.Activate.
    /// </summary>
    internal bool ArrivingFromLibraryTab { get; private set; }

    /// <summary>How many tabs along the library moved (negative to the left): which side the new tab comes in from.</summary>
    internal int LibraryTabStep { get; private set; }

    private void NavFrame_Navigating(object sender, NavigatingCancelEventArgs e)
    {
        ArrivingFromLibraryTab = IsLibraryPage(NavFrame.CurrentSourcePageType) && IsLibraryPage(e.SourcePageType);
        LibraryTabStep = ArrivingFromLibraryTab ? LibraryTabIndex(e.SourcePageType) - LibraryTabIndex(NavFrame.CurrentSourcePageType) : 0;
    }

    private static int LibraryTabIndex(Type? pageType)
        => pageType == typeof(CharacterGalleryPage) ? 1 : pageType == typeof(CoordinateGalleryPage) ? 2 : 0;

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        ShowLauncherChrome(e.Content as LauncherPage);

        // Every page arrives the same way (CardMotion.Entrance). The home page
        // arrives panel by panel itself (CardMotion.EnterStaggered); a library
        // tab replacing another moves only its grid (LibraryBrowser.Activate).
        // The launcher brings its parts in one by one itself (LauncherPage.PlayEntrance).
        if (e.SourcePageType != typeof(HomePage) && e.SourcePageType != typeof(LauncherPage)
            && !(IsLibraryPage(e.SourcePageType) && ArrivingFromLibraryTab)
            && e.Content is UIElement page)
        {
            CardMotion.Entrance(page);
            // The library's tab heading lives here, over the frame: it arrives with its page.
            if (IsLibraryPage(e.SourcePageType)) CardMotion.Entrance(LibrarySelectorBar);
        }

        if (e.SourcePageType == typeof(SettingsPage))
            NavView.SelectedItem = NavView.SettingsItem;
        else if (e.SourcePageType == typeof(LauncherPage))
            NavView.SelectedItem = HomeNavItem;
        // A recommended page panel's "see all" belongs to the recommended page.
        else if (e.SourcePageType == typeof(HomePage) || e.SourcePageType == typeof(ShelfPage))
            NavView.SelectedItem = RecommendedNavItem;
        else if (e.SourcePageType == typeof(FeatureUnavailablePage))
            NavView.SelectedItem = e.Parameter switch
            {
                "authors" => AuthorsNavItem,
                "tags" => TagsNavItem,
                _ => ImportNavItem,
            };
        else if (e.SourcePageType == typeof(AuthorsPage))
            NavView.SelectedItem = AuthorsNavItem;
        else if (e.SourcePageType == typeof(ImportPage))
            NavView.SelectedItem = ImportNavItem;
        // The explore section's pages select their own entry.
        else if (e.SourcePageType == typeof(RandomDiscoveryPage))
            NavView.SelectedItem = DiscoveryNavItem;
        // The tag cloud hosts a scoped browser that navigates on to a detail
        // page, so coming back has to reselect this entry.
        else if (e.SourcePageType == typeof(TagCloudPage))
            NavView.SelectedItem = TagsNavItem;
        else if (e.SourcePageType == typeof(UsageHistoryPage))
            NavView.SelectedItem = UsageNavItem;
        else if (e.SourcePageType == typeof(UsageAnalyticsPage))
            NavView.SelectedItem = AnalyticsNavItem;
        else if (e.SourcePageType == typeof(CardRatingPage))
            NavView.SelectedItem = RatingNavItem;
        else if (e.SourcePageType == typeof(ModUpdatesPage))
            NavView.SelectedItem = ModUpdatesNavItem;
        var isLibraryPage = IsLibraryPage(e.SourcePageType);
        LibrarySelectorBar.Visibility = isLibraryPage
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!isLibraryPage)
            return;

        var selectedItem = e.SourcePageType switch
        {
            var type when type == typeof(CharacterGalleryPage) => CharactersSelectorItem,
            var type when type == typeof(CoordinateGalleryPage) => CoordinatesSelectorItem,
            _ => ScenesSelectorItem,
        };

        if (LibrarySelectorBar.SelectedItem != selectedItem)
        {
            _suppressLibrarySelectionChanged = true;
            LibrarySelectorBar.SelectedItem = selectedItem;
            _suppressLibrarySelectionChanged = false;
        }

        NavView.SelectedItem = LibraryNavItem;
    }

    private static bool IsLibraryPage(Type? pageType) =>
        pageType == typeof(GalleryPage)
        || pageType == typeof(CharacterGalleryPage)
        || pageType == typeof(CoordinateGalleryPage);

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // Not unconditional: a page that navigates to settings itself (the
        // filter link, the plugin page's button) selects this entry afterwards,
        // and navigating again here would drop the parameter it was opened with.
        if (args.IsSettingsSelected)
        {
            if (NavFrame.CurrentSourcePageType != typeof(SettingsPage))
                NavFrame.Navigate(typeof(SettingsPage));
        }
        else if (args.SelectedItem is NavigationViewItem item)
            NavigateToNavItem(item);
    }

    /// <summary>
    /// Handles clicking the entry that is already selected.
    /// </summary>
    /// <remarks>
    /// <see cref="NavigationView.SelectionChanged"/> does not fire when the
    /// invoked entry is the selected one, and opening a card's details leaves
    /// the pane still highlighting the section it came from. Clicking that
    /// highlighted entry to get back therefore did nothing at all.
    ///
    /// Deliberately limited to that case: an ordinary click on another entry
    /// raises both events, and acting on both would navigate twice and leave a
    /// duplicate on the back stack.
    /// </remarks>
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            if (NavFrame.CurrentSourcePageType != typeof(SettingsPage))
                NavFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem item
            && ReferenceEquals(sender.SelectedItem, item))
        {
            NavigateToNavItem(item);
        }
    }

    private void ShowFeatureUnavailable(string feature)
    {
        if (NavFrame.Content is FeatureUnavailablePage { Feature: var shown } && shown == feature) return;
        NavFrame.Navigate(typeof(FeatureUnavailablePage), feature);
    }

    private void NavigateToNavItem(NavigationViewItem item) => NavigateToSection(item.Tag as string ?? "");

    /// <summary>
    /// Opens a section by its pane tag, whether or not it has a pane entry (the
    /// pages wave 16 took out of the pane are opened from menus and the palette).
    /// </summary>
    internal void NavigateToSection(string tag)
    {
        // Simple mode: the pages are hidden by policy, and every entry point
        // (the title bar's recording button, the home stats, the palette) funnels
        // through here, so one guard covers them all.
        if (_settings.IsSimpleModeHidden(tag))
            return;

        switch (tag)
        {
            case "home":
                if (NavFrame.CurrentSourcePageType != typeof(LauncherPage))
                    NavFrame.Navigate(typeof(LauncherPage));
                break;
            // The former home page: the launcher took its place (2026-12-01).
            case "recommended":
                if (NavFrame.CurrentSourcePageType != typeof(HomePage))
                    NavFrame.Navigate(typeof(HomePage));
                break;
            case "discovery":
                if (NavFrame.CurrentSourcePageType != typeof(RandomDiscoveryPage))
                    NavFrame.Navigate(typeof(RandomDiscoveryPage));
                break;
            case "rating":
                if (NavFrame.CurrentSourcePageType != typeof(CardRatingPage))
                    NavFrame.Navigate(typeof(CardRatingPage));
                break;
            case "library":
                NavigateToSelectedLibraryPage();
                break;
            case "authors":
                if (NavFrame.CurrentSourcePageType != typeof(AuthorsPage))
                    NavFrame.Navigate(typeof(AuthorsPage));
                break;
            case "tags" when _tagsEntry == NavEntryState.NeedsPlugin:
            case "import" when _importEntry == NavEntryState.NeedsPlugin:
                ShowFeatureUnavailable(tag);
                break;
            case "localsources":
                if (NavFrame.Content is AuthorsPage localPage)
                    localPage.SelectProvider(LocalSourceIdentity.ProviderId);
                else
                    NavFrame.Navigate(typeof(AuthorsPage), LocalSourceIdentity.ProviderId);
                break;
            case "usage":
                if (NavFrame.CurrentSourcePageType != typeof(UsageHistoryPage))
                    NavFrame.Navigate(typeof(UsageHistoryPage));
                break;
            case "analytics":
                if (NavFrame.CurrentSourcePageType != typeof(UsageAnalyticsPage))
                    NavFrame.Navigate(typeof(UsageAnalyticsPage));
                break;
            case "tags":
                if (NavFrame.CurrentSourcePageType != typeof(TagCloudPage))
                    NavFrame.Navigate(typeof(TagCloudPage));
                break;
            case "modupdates":
                if (NavFrame.CurrentSourcePageType != typeof(ModUpdatesPage))
                    NavFrame.Navigate(typeof(ModUpdatesPage));
                break;
            case "import" when App.Services.GetService<ImportViewModel>() is not null:
                if (NavFrame.CurrentSourcePageType != typeof(ImportPage))
                    NavFrame.Navigate(typeof(ImportPage));
                break;
        }
    }
}
