using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;
using Windows.Foundation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>A tag's cards and article, and the way back to the cloud.</summary>
public sealed partial class TagCloudPage
{
    private void Tag_Click(object sender, RoutedEventArgs e)
    {
        if (!_active || _transitioning || _showingResults
            || sender is not Button chosen || chosen.Tag is not TagCloudEntry tag) return;

        var generation = ++_transitionGeneration;
        _layoutGeneration++;
        SetTransitioning(true);

        _openedFromSearch = false;
        _chosenTag = chosen;
        _revealCenter = CenterIn(chosen, ResultsHost);
        var providerId = _renderedProviderId ?? "";
        _motion.Reveal(chosen, TagElements().Where(other => !ReferenceEquals(other, chosen)),
            () =>
            {
                if (_active && generation == _transitionGeneration)
                    ShowResults(providerId, tag, _revealCenter);
            });
    }

    private void ShowResults(string providerId, TagCloudEntry tag, Point center)
    {
        var matches = _tags.CardsFor(tag);
        var label = LabelFor(providerId, tag);
        _showingResults = true;
        UpdateStaleBar();
        SetTransitioning(false);
        ResultsHost.IsHitTestVisible = true;
        CloudHost.Visibility = Visibility.Collapsed;
        SearchResultsHost.Visibility = Visibility.Collapsed;
        ProviderSwitcher.Visibility = Visibility.Collapsed;
        TagSearchBox.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Visible;
        Heading.Text = label;
        ShowArticle(providerId, tag);

        if (matches.Count == 0)
        {
            ResultsContent.Content = null;
            // A tag with no cards is not the same as a library with no tags:
            // the sidecars cover every artwork fetched, not only the ones whose
            // files were actually imported. The article still belongs on screen
            // — being told what the tag means is most of why it was clicked.
            ResultsHost.Visibility = ArticleCard.Visibility;
            ShowEmpty("TagCloud_NoCardsTitle", "TagCloud_NoCardsDescription");
            EmptyPanel.Visibility = Visibility.Visible;
            return;
        }

        EmptyPanel.Visibility = Visibility.Collapsed;
        ResultsContent.Content = matches.Count == 1
            ? CreateBrowser(matches.First().Key, matches.First().Value, label)
            : CreateBrowserSelector(matches, label);
        ResultsHost.Visibility = Visibility.Visible;
        TagCloudMotion.PopIn(ResultsHost, center);
    }

    /// <summary>
    /// Shows what the platform says about the tag, fetching it when it was not
    /// already cached.
    /// </summary>
    /// <remarks>
    /// Starts collapsed and appears only once there is something to show, so a
    /// platform without a dictionary plugin — or a tag nobody has written about
    /// — leaves no empty frame behind.
    /// </remarks>
    private void ShowArticle(string providerId, TagCloudEntry tag)
    {
        ArticleCard.Visibility = Visibility.Collapsed;
        if (string.IsNullOrEmpty(providerId) || !_articles.IsAvailableFor(providerId)) return;

        if (_articles.TryGet(providerId, tag.Name, out var cached))
        {
            RenderArticle(tag, cached);
            return;
        }

        var generation = _transitionGeneration;
        UiEventGuard.Run(_logger, "TagCloud.FetchArticle", async () =>
        {
            var article = await _articles.FetchAsync(providerId, tag.Name, CancellationToken.None);
            if (article is null) return;
            // The user may have gone back, or clicked a different tag, while
            // this was in flight.
            if (_active && _showingResults && generation == _transitionGeneration)
                RenderArticle(tag, article);
        });
    }

    private void RenderArticle(TagCloudEntry tag, TagArticle article)
    {
        _ = tag;
        ArticleSummary.Text = article.Summary ?? string.Empty;
        ArticleSummary.Visibility = article.HasArticle ? Visibility.Visible : Visibility.Collapsed;

        // The innermost parent, shown last and made clickable. For an alias
        // ("「東方」のローマ字表記。") that is the entry actually worth reading,
        // and pixiv marks aliases no other way — so it is offered rather than
        // followed automatically.
        var parent = article.ParentTags.Count > 0 ? article.ParentTags[^1] : null;
        ArticleParentRow.Visibility = parent is null ? Visibility.Collapsed : Visibility.Visible;
        if (parent is not null)
        {
            ArticleParents.Text = UiText.Format(
                "TagCloud_ArticleParents", string.Join(" › ", article.ParentTags.SkipLast(1)));
            ArticleParents.Visibility = article.ParentTags.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
            ArticleParentLink.Content = parent;
            ArticleParentLink.NavigateUri = new Uri(_articles.ArticleUrlFor(parent));
        }

        var hasLink = !string.IsNullOrWhiteSpace(article.ArticleUrl);
        ArticleLink.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
        if (hasLink) ArticleLink.NavigateUri = new Uri(article.ArticleUrl!);

        ArticleCard.Visibility = article.HasArticle || parent is not null || hasLink
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (ArticleCard.Visibility == Visibility.Visible) ResultsHost.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// A fresh browser per tag rather than re-initializing one: in scoped mode
    /// Initialize returns before the event wiring, so reuse is not obviously
    /// safe, and replacing the control fires the old one's Unloaded for us.
    /// </summary>
    private LibraryBrowser CreateBrowser(
        LibraryKind kind, IReadOnlyList<CardBase> cards, string title, bool showKindHeading = true)
    {
        var browser = new LibraryBrowser { ShowKindHeading = showKindHeading };
        browser.Initialize(kind, cards, title);
        browser.Loaded += (_, _) =>
        {
            browser.Activate(Frame);
            DispatcherQueue.TryEnqueue(() => TagCloudMotion.PopInVisibleContainers(browser.CardGrid));
        };
        browser.Unloaded += (_, _) => browser.Deactivate();
        return browser;
    }

    private Grid CreateBrowserSelector(IReadOnlyDictionary<LibraryKind, IReadOnlyList<CardBase>> matches, string title)
    {
        var container = new Grid { RowSpacing = 8 };
        container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new SelectorBar { HorizontalAlignment = HorizontalAlignment.Left };
        var host = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetRow(host, 1);

        var browsers = new Dictionary<LibraryKind, LibraryBrowser>();
        foreach (var (kind, cards) in matches)
        {
            bar.Items.Add(new SelectorBarItem
            {
                Text = UiText.Get($"TagCloud_Kind_{kind}"),
                Tag = (kind, cards),
                FontSize = UiMetrics.SelectorTitleFontSize,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiLight,
            });
        }

        bar.SelectionChanged += (sender, _) =>
        {
            if (sender.SelectedItem is not SelectorBarItem { Tag: (LibraryKind kind, IReadOnlyList<CardBase> cards) })
                return;
            if (!browsers.TryGetValue(kind, out var browser))
            {
                // The tab header names the kind; the browser need not repeat it.
                browser = CreateBrowser(kind, cards, title, showKindHeading: false);
                browsers[kind] = browser;
            }
            host.Content = browser;
        };

        if (bar.Items.Count > 0)
        {
            void SelectInitial(object sender, RoutedEventArgs e)
            {
                bar.Loaded -= SelectInitial;
                if (bar.SelectedItem is null && bar.Items.Count > 0)
                    bar.SelectedItem = bar.Items[0];
            }
            bar.Loaded += SelectInitial;
        }

        container.Children.Add(bar);
        container.Children.Add(host);
        return container;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (!_active || _transitioning || !_showingResults) return;

        if (_openedFromSearch && IsSearching)
        {
            _showingResults = false;
            _openedFromSearch = false;
            UpdateStaleBar();
            ResultsHost.IsHitTestVisible = false;
            ResultsHost.Visibility = Visibility.Collapsed;
            ResultsContent.Content = null;
            BackButton.Visibility = Visibility.Collapsed;
            Heading.Text = UiText.Get("TagCloud_Title.Text");
            ApplySearch();
            return;
        }

        var generation = ++_transitionGeneration;
        _layoutGeneration++;
        SetTransitioning(true);
        _showingResults = false;
        _openedFromSearch = false;
        UpdateStaleBar();
        ResultsHost.IsHitTestVisible = false;
        // The words were never destroyed, only pushed away, so going back is
        // the reveal played backwards rather than a fresh build. Both halves
        // run at once: the results recede while the cloud comes forward, which
        // is what a camera pulling back looks like.
        BackButton.Visibility = Visibility.Collapsed;
        Heading.Text = UiText.Get("TagCloud_Title.Text");
        UpdateProviderBarVisibility();
        EmptyPanel.Visibility = Visibility.Collapsed;
        CloudHost.Visibility = Visibility.Visible;

        var words = TagElements().ToArray();
        if (words.Length == 0)
        {
            ResultsContent.Content = null;
            ResultsHost.Visibility = Visibility.Collapsed;
            SetTransitioning(false);
            ShowCloud();
            if (ProviderSwitcher.SelectedItem is FrameworkElement { Tag: string providerId })
                BuildCloud(TagCloudProviderScope.Find(_cloud, providerId),
                    TagCloudMotion.CloudEntryPace.Arrival);
            return;
        }

        // CloudHost has only just become visible, and if the page was navigated
        // away from while the results were up its words were dropped from the
        // visual tree and measure zero until layout runs again — animating them
        // then moves nothing, and the return is a hard cut.
        //
        // One dispatcher hop at normal priority was not enough; measured, the
        // words still reported 0x0. Low priority runs after layout and render
        // have happened, which is the wait this needs — and it asks the layout
        // engine for nothing, where forcing a synchronous pass from a callback
        // is a native re-entrancy hazard.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_active || generation != _transitionGeneration) return;

            TagCloudMotion.PopOut(ResultsHost, _revealCenter, () =>
            {
                ResultsContent.Content = null;
                ResultsHost.Visibility = Visibility.Collapsed;
            }, () => _active && generation == _transitionGeneration);
            _motion.ReturnToCloud(_chosenTag, words, () =>
            {
                if (!_active || generation != _transitionGeneration) return;
                _chosenTag = null;
                SetTransitioning(false);
                if (_layoutPending) LayoutCloud(entry: null);
                else _motion.StartIdle(words);
            });
        });
    }

    private void SetTransitioning(bool value)
    {
        _transitioning = value;
        CloudPanel.IsHitTestVisible = !value;
        ProviderSwitcher.IsEnabled = !value;
        TagSearchBox.IsEnabled = !value;
    }

    private void UpdateProviderBarVisibility()
    {
        var searching = IsSearching;
        var showSwitcher = ProviderSwitcher.Items.Count > 1
            && _settings.EffectiveBrowseOrigin.IsAll
            && !_showingResults
            && !searching;
        ProviderSwitcher.Visibility = showSwitcher ? Visibility.Visible : Visibility.Collapsed;
        TagSearchBox.Visibility = !_showingResults && _cloud.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowCloud()
    {
        _showingResults = false;
        _openedFromSearch = false;
        _chosenTag = null;
        BackButton.Visibility = Visibility.Collapsed;
        Heading.Text = UiText.Get("TagCloud_Title.Text");
        EmptyPanel.Visibility = Visibility.Collapsed;
        UpdateProviderBarVisibility();
        SearchResultsHost.Visibility = Visibility.Collapsed;
        CloudHost.Visibility = Visibility.Visible;
        ResultsHost.Visibility = Visibility.Collapsed;
        ResultsContent.Content = null;
    }
}
