using CommunityToolkit.WinUI.Controls;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SceneGallery.PluginSdk;
using Windows.Foundation;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class TagCloudPage : Page
{
    private readonly TagCloudService _tags = App.Services.GetRequiredService<TagCloudService>();
    private readonly TagDictionaryService _dictionary = App.Services.GetRequiredService<TagDictionaryService>();
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();
    private readonly TagCloudMotion _motion = new();
    private readonly DispatcherQueueTimer _searchTimer;

    private IReadOnlyList<TagCloudProviderGroup> _cloud = [];
    private IReadOnlyList<TagCloudProviderGroup> _allTags = [];
    private bool _syncing;
    private bool _loaded;
    private bool _active;
    private bool _transitioning;
    private bool _showingResults;
    private bool _openedFromSearch;
    private bool _layoutPending;
    /// <summary>
    /// Something finished while the page was off screen and must be built when
    /// it comes back. Touching the cloud's elements while the page is out of
    /// the visual tree is what this exists to avoid.
    /// </summary>
    private bool _rebuildPending;
    /// <summary>
    /// The sidecars were read again (a re-fetch wrote more) since this page
    /// built its cloud. Applied at once when the page is next entered; while it
    /// is on screen it is only offered, because re-placing the cloud moves every
    /// word the reader was looking at.
    /// </summary>
    private bool _cloudStale;
    private int _layoutGeneration;
    private int _transitionGeneration;
    private Size _layoutSize;
    private string? _renderedProviderId;

    /// <summary>
    /// Platform dictionary answers, keyed by provider + raw tag. Only ever read
    /// from the plugin's own cache when the cloud is built, so a cold start renders
    /// at once; the background pass below fills it and re-places the cloud in one
    /// go rather than nudging words about as each answer lands.
    /// </summary>
    private readonly Dictionary<(string ProviderId, string TagName), TagArticle> _articles = [];
    private CancellationTokenSource? _warming;

    // Kept so going back can reverse the exact words that flew away, instead of
    // rebuilding the cloud and replaying its arrival.
    private Button? _chosenTag;
    private Point _revealCenter;

    public TagCloudPage()
    {
        InitializeComponent();
        // Cached so returning from a card's detail page does not rebuild the
        // cloud; the idle animation is stopped explicitly on the way out.
        NavigationCacheMode = NavigationCacheMode.Required;
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = AppTiming.SearchDebounce;
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => ApplySearch();
        AutomationProperties.SetName(TagSearchBox, TagSearchBox.PlaceholderText);
        _settings.BrowseOriginChanged += OnBrowseOriginChanged;
        _tags.CloudChanged += OnCloudChanged;
    }

    private bool IsSearching => !string.IsNullOrWhiteSpace(TagSearchBox.Text);

    private void OnCloudChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        // The first build raises this too, and this page asked for it.
        if (!_loaded || _tags.Cloud is null || ReferenceEquals(_tags.Cloud, _cloud)) return;
        if (_active && !_showingResults && !_transitioning && _cloud.Count == 0 && _tags.Cloud.Count > 0)
        {
            ApplyNewCloud(TagCloudMotion.CloudEntryPace.Arrival);
            return;
        }
        _cloudStale = true;
        UpdateStaleBar();
    });

    private void UpdateStaleBar()
    {
        bool open = _cloudStale && _active && !_showingResults && _cloud.Count > 0;
        if (open)
        {
            FindName(nameof(CloudStaleBar));
            CloudStaleBar.IsOpen = true;
        }
        else if (CloudStaleBar is not null)
        {
            CloudStaleBar.IsOpen = false;
        }
    }

    private void StaleRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!_active || _transitioning || _showingResults) return;
        ApplyNewCloud(TagCloudMotion.CloudEntryPace.Swap);
    }

    private void ApplyNewCloud(TagCloudMotion.CloudEntryPace pace)
    {
        _cloudStale = false;
        _cloud = _tags.Cloud ?? _cloud;
        _allTags = _tags.AllTags ?? _cloud;
        UpdateStaleBar();
        _transitionGeneration++;
        _layoutGeneration++;
        _motion.StopIdle();
        ShowCloud();
        BuildProviderBar(pace);
        if (IsSearching) ApplySearch();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _active = true;
        if (!_loaded)
        {
            _loaded = true;
            Load();
        }
        else if (_cloudStale && !_showingResults)
        {
            // Nobody was looking at the old cloud, so there is nothing to
            // disturb: the new one simply arrives.
            _rebuildPending = false;
            ApplyNewCloud(TagCloudMotion.CloudEntryPace.Arrival);
        }
        else if (_rebuildPending)
        {
            // Something finished while the page was away and could not be shown
            // then. Now it can.
            _rebuildPending = false;
            ShowCloud();
            BuildProviderBar(TagCloudMotion.CloudEntryPace.Arrival);
            if (IsSearching) ApplySearch();
        }
        else if (!_showingResults && _cloud.Count > 0)
        {
            if (IsSearching)
            {
                ApplySearch();
                return;
            }
            ShowCloud();
            if (ProviderSwitcher.SelectedItem is FrameworkElement { Tag: string providerId }
                && !string.Equals(providerId, _renderedProviderId, StringComparison.OrdinalIgnoreCase))
            {
                BuildCloud(_cloud.FirstOrDefault(group =>
                        string.Equals(group.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)),
                    TagCloudMotion.CloudEntryPace.Swap);
            }
            else LayoutCloud(entry: null);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _active = false;
        _searchTimer.Stop();
        _layoutGeneration++;
        _transitionGeneration++;
        SetTransitioning(false);
        // Keep the revealed endpoints when returning from a card's details.
        // An interrupted cloud transition instead resumes as a settled cloud.
        _motion.StopIdle(resetVisuals: !_showingResults);
        // The lookups are paced seconds apart; letting a pass run on for a page
        // nobody is looking at would keep pixiv busy for nothing.
        _warming?.Cancel();
        base.OnNavigatedFrom(e);
    }

    private void Load() => UiEventGuard.Run(_logger, "TagCloud.Load", async () =>
    {
        BusyPanel.Visibility = Visibility.Visible;
        BusyRing.IsActive = true;
        CloudHost.Visibility = Visibility.Collapsed;
        SearchResultsHost.Visibility = Visibility.Collapsed;
        try
        {
            _cloud = _tags.Cloud ?? await _tags.BuildAsync();
            _allTags = _tags.AllTags ?? _cloud;
        }
        finally
        {
            BusyRing.IsActive = false;
            BusyPanel.Visibility = Visibility.Collapsed;
        }

        // The scan reads every sidecar on disk, so this await lasts seconds and
        // the page can be left during it. Building then puts sixty buttons into
        // a panel that is no longer in the visual tree and starts composition
        // animations and a scoped batch against their visuals — which is a
        // native fault, not an exception anything here could catch.
        if (!_active) { _rebuildPending = true; return; }
        BuildProviderBar(TagCloudMotion.CloudEntryPace.Arrival);
        if (IsSearching) ApplySearch();
    });

    /// <summary>
    /// One entry per platform that actually has tags. The aggregator emits no
    /// group for a platform with none, so "hide the tag UI for platforms
    /// without tags" needs no extra check here.
    /// </summary>
    private void BuildProviderBar(TagCloudMotion.CloudEntryPace pace)
    {
        if (!ProviderSwitcher.IsLoaded)
        {
            _pendingBarPace = pace;
            ProviderSwitcher.Loaded -= ProviderBar_BuildPending;
            ProviderSwitcher.Loaded += ProviderBar_BuildPending;
            return;
        }

        var selected = _settings.EffectiveBrowseOrigin;
        var groups = selected.IsAll
            ? _cloud
            : [.. _cloud.Where(group =>
                string.Equals(group.ProviderId, selected.ProviderId, StringComparison.OrdinalIgnoreCase))];

        _syncing = true;
        var groupsList = groups as IList<TagCloudProviderGroup> ?? groups.ToList();
        var empty = groupsList.Count == 0;
        var keep = 0;
        try
        {
            ProviderSwitcher.SelectedIndex = -1;
            ProviderSwitcher.Items.Clear();
            foreach (var group in groupsList)
            {
                var item = new SegmentedItem
                {
                    Content = ProviderName(group.ProviderId),
                    Tag = group.ProviderId,
                };
                AutomationProperties.SetAutomationId(item, $"TagProvider_{group.ProviderId}");
                ProviderSwitcher.Items.Add(item);
            }

            if (empty) ShowEmpty("TagCloud_EmptyTitle.Text", "TagCloud_EmptyDescription.Text");
            EmptyPanel.Visibility = empty && !IsSearching ? Visibility.Visible : Visibility.Collapsed;
            UpdateProviderBarVisibility();
            CloudHost.Visibility = empty || IsSearching ? Visibility.Collapsed : Visibility.Visible;

            for (var i = 0; i < groupsList.Count; i++)
            {
                if (string.Equals(groupsList[i].ProviderId, _renderedProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    keep = i;
                    break;
                }
            }
            if (!empty) ProviderSwitcher.SelectedIndex = keep;
        }
        finally
        {
            _syncing = false;
        }

        if (empty)
        {
            _renderedProviderId = null;
            CloudPanel.Children.Clear();
            return;
        }
        BuildCloud(groupsList[keep], pace);
    }

    private TagCloudMotion.CloudEntryPace _pendingBarPace;

    private void ProviderBar_BuildPending(object sender, RoutedEventArgs e)
    {
        ProviderSwitcher.Loaded -= ProviderBar_BuildPending;
        if (_active) BuildProviderBar(_pendingBarPace);
    }

    /// <summary>
    /// Rebuilds for the platform the title bar now names.
    /// </summary>
    private void OnBrowseOriginChanged(CardOriginSelection origin)
    {
        _ = origin;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_loaded) return;
            if (!_active) { _rebuildPending = true; return; }
            // A platform switch is a different question, not a step back inside
            // the current one, so any open result set is abandoned.
            _transitionGeneration++;
            _layoutGeneration++;
            _openedFromSearch = false;
            SetTransitioning(false);
            _motion.StopIdle();
            ShowCloud();
            BuildProviderBar(TagCloudMotion.CloudEntryPace.Swap);
            if (IsSearching) ApplySearch();
        });
    }

    private static string ProviderName(string providerId) => PlatformDisplayName.For(providerId);

    private void Provider_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || _transitioning
            || (sender as Segmented)?.SelectedItem is not FrameworkElement { Tag: string providerId }) return;

        var generation = ++_transitionGeneration;
        _layoutGeneration++;

        var next = _cloud.FirstOrDefault(group =>
            string.Equals(group.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
        var current = TagElements().ToArray();
        ShowCloud();

        // First arrival earns the unhurried sequence. Switching platforms does
        // not: replaying it there is just a wait, and cutting the old cloud
        // dead before it makes the switch feel broken as well as slow.
        if (current.Length == 0)
        {
            BuildCloud(next, TagCloudMotion.CloudEntryPace.Arrival);
            return;
        }

        SetTransitioning(true);
        _motion.SwapOut(current, () =>
        {
            if (!_active || generation != _transitionGeneration) return;
            SetTransitioning(false);
            BuildCloud(next, TagCloudMotion.CloudEntryPace.Swap);
        });
    }

    private void BuildCloud(TagCloudProviderGroup? group, TagCloudMotion.CloudEntryPace pace)
    {
        _motion.StopIdle();
        _renderedProviderId = group?.ProviderId;
        CloudPanel.Children.Clear();
        if (group is null || group.Tags.Count == 0) return;

        LoadCachedArticles(group);
        group = FoldAliases(group);

        var min = group.Tags.Min(tag => tag.Count);
        var max = group.Tags.Max(tag => tag.Count);

        // Largest first, which is the order the spiral placement wants: the big
        // words take the middle and the small ones fill the gaps around them.
        foreach (var tag in group.Tags)
        {
            var size = TagCloudAggregator.FontSize(tag.Count, min, max);
            var button = new Button
            {
                Style = Application.Current.Resources["SubtleButtonStyle"] as Style,
                Background = null,
                // Tight and ragged: the row height follows the tallest tag on
                // it, and WrapPanel centres the shorter ones against it.
                Padding = new Thickness(6, 2, 6, 2),
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = tag,
                // On the button, not just the text: the drift reads FontSize off
                // the element it animates, and the text inherits it anyway.
                FontSize = size,
                FontWeight = size >= (TagCloudAggregator.MinFontSize + TagCloudAggregator.MaxFontSize) / 2
                    ? Microsoft.UI.Text.FontWeights.SemiBold
                    : Microsoft.UI.Text.FontWeights.Normal,
                Content = new TextBlock { Text = LabelFor(tag) },
            };
            AutomationProperties.SetName(button, UiText.Format("TagCloud_TagAccessibleName", LabelFor(tag), tag.Count));
            ToolTipService.SetToolTip(button, TooltipFor(tag));
            button.Click += Tag_Click;
            CloudPanel.Children.Add(button);
        }

        // Layout has to settle before the words can be measured and placed.
        var generation = ++_layoutGeneration;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_active && generation == _layoutGeneration && !_transitioning)
                LayoutCloud(pace);
        });

        StartWarming(group);
    }

    /// <summary>
    /// Merges the platform's alias tags into the tags they name.
    /// </summary>
    /// <remarks>
    /// Only the provider decides what is an alias; nothing here inspects a tag.
    /// Before the dictionary has been warmed there are no answers yet, so the
    /// first view shows the spellings separately and the fold arrives with the
    /// same pass that brings the translations.
    /// </remarks>
    private TagCloudProviderGroup FoldAliases(TagCloudProviderGroup group)
    {
        if (!_dictionary.IsAvailableFor(group.ProviderId)) return group;
        return TagAliasFold.Fold([group], name =>
            _articles.TryGetValue((group.ProviderId, name), out var article) ? article.AliasOf : null)[0];
    }

    /// <summary>
    /// Fills <see cref="_articles"/> from whatever the plugin already holds.
    /// Cache-only and synchronous by design: the cloud must appear now.
    /// </summary>
    private void LoadCachedArticles(TagCloudProviderGroup group)
    {
        if (!_dictionary.IsAvailableFor(group.ProviderId)) return;
        foreach (var tag in group.Tags)
        {
            var key = (group.ProviderId, tag.Name);
            if (_articles.ContainsKey(key)) continue;
            if (_dictionary.Cached(group.ProviderId, tag.Name) is { } article)
                _articles[key] = article;
        }
    }

    /// <summary>
    /// Looks up whatever was not cached, then re-places the cloud once if the
    /// labels changed.
    /// </summary>
    /// <remarks>
    /// Deliberately one re-place at the end rather than relabelling each word
    /// as its answer lands. A word's box is sized by its text, and the spiral
    /// packs those boxes against each other — so changing one word's text in
    /// place makes it overlap its neighbours. Re-running the placement is the
    /// only honest way to keep the shape, and doing it per word would have the
    /// whole cloud rearranging itself for a minute.
    ///
    /// The rebuild calls back into here, but by then every tag is in
    /// <see cref="_articles"/>, so the second pass reports nothing new and it
    /// stops.
    /// </remarks>
    private void StartWarming(TagCloudProviderGroup group)
    {
        _warming?.Cancel();
        _warming?.Dispose();
        _warming = null;
        if (!_dictionary.IsAvailableFor(group.ProviderId)) return;

        var providerId = group.ProviderId;
        var pending = group.Tags
            .Select(tag => tag.Name)
            .Where(name => !_articles.ContainsKey((providerId, name)))
            .ToArray();
        if (pending.Length == 0) return;

        var cts = new CancellationTokenSource();
        _warming = cts;

        UiEventGuard.Run(_logger, "TagCloud.WarmDictionary", async () =>
        {
            var changed = false;
            try
            {
                await _dictionary.WarmAsync(providerId, pending, (name, article) =>
                {
                    _articles[(providerId, name)] = article;
                    // An alias changes the cloud as much as a label does: most
                    // of them (koikatsu, koikatsu!) carry no translation at all,
                    // so testing the label alone left their fold unapplied.
                    if (!string.IsNullOrWhiteSpace(article.Translation)
                        || !string.IsNullOrWhiteSpace(article.AliasOf)) changed = true;
                }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!changed || cts.IsCancellationRequested) return;
            // Only worth disturbing the page while its own cloud is the thing
            // on screen.
            if (!_active || _showingResults || _transitioning || IsSearching || _renderedProviderId != providerId) return;

            BuildCloud(_cloud.FirstOrDefault(candidate => candidate.ProviderId == providerId),
                TagCloudMotion.CloudEntryPace.Swap);
        });
    }

    /// <summary>
    /// Measures every word and drops it into the cloud. Words that find no room
    /// are hidden rather than left stacked at the origin.
    /// </summary>
    private void LayoutCloud(TagCloudMotion.CloudEntryPace? entry)
    {
        if (!_active || _transitioning) return;
        var width = CloudHost.ActualWidth;
        var height = CloudHost.ActualHeight;
        var words = CloudPanel.Children.OfType<Control>().ToArray();
        if (width <= 0 || height <= 0 || words.Length == 0) return;

        _layoutPending = false;
        _layoutSize = new Size(width, height);
        var generation = ++_layoutGeneration;

        CloudPanel.Width = width;
        CloudPanel.Height = height;

        var sizes = new (double Width, double Height)[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            words[i].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            sizes[i] = (words[i].DesiredSize.Width, words[i].DesiredSize.Height);
        }

        var places = WordCloudLayout.Place(sizes, width, height);
        var shown = new List<Control>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            if (places[i] is not { } rect)
            {
                words[i].Visibility = Visibility.Collapsed;
                continue;
            }
            words[i].Visibility = Visibility.Visible;
            Canvas.SetLeft(words[i], rect.X);
            Canvas.SetTop(words[i], rect.Y);
            shown.Add(words[i]);
        }

        _motion.StopIdle();
        // One more hop: the words were measured above but the Canvas arranges
        // them on the next pass, and an animation started before that has no
        // real size to centre itself on.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active || _transitioning || generation != _layoutGeneration
                || CloudHost.Visibility != Visibility.Visible) return;
            if (entry is { } pace) _motion.EnterFromDepth(shown, () => _motion.StartIdle(shown), pace);
            else _motion.StartIdle(shown);
        });
    }

    /// <summary>
    /// Re-places the cloud when the window changes shape. Cheap enough to do
    /// inline, and without it the blob keeps the old window's proportions.
    /// </summary>
    private void Cloud_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_active || CloudHost.Visibility != Visibility.Visible || e.NewSize == _layoutSize) return;

        // Showing the cloud during Back schedules a layout pass. It must not
        // replace the return animation with idle loops halfway through it.
        _layoutPending = true;
        if (_transitioning) return;

        // SizeChanged is raised by the layout manager while the pass that
        // produced the new size is still running, and LayoutCloud measures the
        // words directly and writes CloudPanel's own Width and Height. Doing
        // that from here asks the layout engine to answer a question it is in
        // the middle of answering; the native side returns E_FAIL, which XAML
        // stows and later turns into a fail-fast that no managed handler can
        // catch — marking Application.UnhandledException handled does not stop
        // it. Low priority runs after layout and render have both finished, so
        // the same work happens outside the pass.
        var generation = _layoutGeneration;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_active || _transitioning || !_layoutPending) return;
            if (generation != _layoutGeneration) return;
            if (CloudHost.Visibility != Visibility.Visible) return;
            LayoutCloud(entry: null);
        });
    }

    private IEnumerable<Control> TagElements() =>
        CloudPanel.Children.OfType<Control>().Where(w => w.Visibility == Visibility.Visible);

    /// <summary>
    /// What the word says. The platform dictionary is asked first, because it
    /// answers in the language being read now, while a sidecar's translation
    /// was fixed at import in whatever language the plugin asked for then.
    /// Either only counts when it is really in the reader's language — see
    /// <see cref="TagTranslationPolicy"/>; otherwise the tag itself is shown.
    /// </summary>
    private string LabelFor(TagCloudEntry tag)
        => LabelFor(_renderedProviderId ?? "", tag);

    private string LabelFor(string providerId, TagCloudEntry tag)
    {
        string? dictTranslation = null;
        if (!string.IsNullOrEmpty(providerId))
        {
            if (_articles.TryGetValue((providerId, tag.Name), out var article))
                dictTranslation = article.Translation;
            else if (_dictionary.IsAvailableFor(providerId) && _dictionary.Cached(providerId, tag.Name) is { } cached)
            {
                _articles[(providerId, tag.Name)] = cached;
                dictTranslation = cached.Translation;
            }
        }
        return TagTranslationPolicy.Label(_dictionary.Language, tag.Name, dictTranslation, tag.TranslatedName);
    }

    /// <summary>
    /// The count, plus the original tag whenever the word on screen is not it.
    /// A translated cloud is unsearchable otherwise: the user sees "Genshin
    /// Impact" and has no way to learn that the tag is 原神.
    /// </summary>
    private object TooltipFor(TagCloudEntry tag)
        => TooltipFor(_renderedProviderId ?? "", tag);

    private object TooltipFor(string providerId, TagCloudEntry tag)
    {
        var count = UiText.Format("TagCloud_TagCount", tag.Count);
        var label = LabelFor(providerId, tag);
        if (string.Equals(label, tag.Name, StringComparison.Ordinal) && tag.MergedFrom.Count == 0)
            return count;

        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = tag.Name, TextWrapping = TextWrapping.Wrap });
        // A count that grew by merging has to say so, otherwise the number
        // silently disagrees with what the platform itself reports.
        if (tag.MergedFrom.Count > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Format("TagCloud_TagMergedFrom", string.Join("、", tag.MergedFrom)),
                Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
            });
        }
        panel.Children.Add(new TextBlock
        {
            Text = count,
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Opacity = 0.8,
        });
        return panel;
    }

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
        if (string.IsNullOrEmpty(providerId) || !_dictionary.IsAvailableFor(providerId)) return;

        if (_articles.TryGetValue((providerId, tag.Name), out var cached))
        {
            RenderArticle(tag, cached);
            return;
        }

        var generation = _transitionGeneration;
        UiEventGuard.Run(_logger, "TagCloud.FetchArticle", async () =>
        {
            var article = await _dictionary.FetchAsync(providerId, tag.Name, CancellationToken.None);
            if (article is null) return;
            _articles[(providerId, tag.Name)] = article;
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
            ArticleParentLink.NavigateUri = new Uri(PixivArticleUrl(parent));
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
    /// The parent's own article address, derived from the one the provider gave
    /// for this tag so the app does not hard-code a platform's URL shape.
    /// </summary>
    private string PixivArticleUrl(string tag)
    {
        var template = _articles.Values.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.ArticleUrl))?.ArticleUrl;
        if (template is null) return "https://dic.pixiv.net/a/" + Uri.EscapeDataString(tag);
        var cut = template.LastIndexOf('/');
        return cut < 0 ? template : template[..(cut + 1)] + Uri.EscapeDataString(tag);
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
                BuildCloud(_cloud.FirstOrDefault(group =>
                        string.Equals(group.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)),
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

    private void Search_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (TagSearchBox.Visibility != Visibility.Visible) return;
        TagSearchBox.Focus(FocusState.Keyboard);
        e.Handled = true;
    }

    private void Search_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (!_active) return;
        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(sender.Text))
        {
            LeaveSearchView();
            return;
        }
        if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            _searchTimer.Start();
        else
            ApplySearch();
    }

    private void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(sender.Text))
            LeaveSearchView();
        else
            ApplySearch();
    }

    private void LeaveSearchView()
    {
        if (_showingResults) return;
        SearchResultsPanel.Children.Clear();
        SearchResultsHost.Visibility = Visibility.Collapsed;
        if (_cloud.Count == 0)
        {
            ShowEmpty("TagCloud_EmptyTitle.Text", "TagCloud_EmptyDescription.Text");
            EmptyPanel.Visibility = Visibility.Visible;
            CloudHost.Visibility = Visibility.Collapsed;
            UpdateProviderBarVisibility();
            return;
        }
        EmptyPanel.Visibility = Visibility.Collapsed;
        CloudHost.Visibility = Visibility.Visible;
        UpdateProviderBarVisibility();
        if (CloudPanel.Children.Count == 0
            && ProviderSwitcher.SelectedItem is FrameworkElement { Tag: string providerId })
        {
            BuildCloud(_cloud.FirstOrDefault(g =>
                string.Equals(g.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)),
                TagCloudMotion.CloudEntryPace.Swap);
        }
        else
        {
            LayoutCloud(entry: null);
        }
    }

    private void ApplySearch()
    {
        if (!_active || _showingResults) return;
        var query = TagSearchBox.Text?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            LeaveSearchView();
            return;
        }

        _motion.StopIdle();
        CloudHost.Visibility = Visibility.Collapsed;
        UpdateProviderBarVisibility();

        var sourceGroups = _allTags.Count > 0 ? _allTags : _cloud;
        var origin = _settings.EffectiveBrowseOrigin;
        var scoped = origin.IsAll
            ? sourceGroups
            : [.. sourceGroups.Where(g => string.Equals(g.ProviderId, origin.ProviderId, StringComparison.OrdinalIgnoreCase))];

        var matches = TagCloudSearch.Search(scoped, query, LabelFor);
        SearchResultsPanel.Children.Clear();

        if (matches.Count == 0)
        {
            SearchResultsHost.Visibility = Visibility.Collapsed;
            ShowEmpty("TagCloud_NoMatchesTitle", "TagCloud_NoMatchesDescription");
            EmptyPanel.Visibility = Visibility.Visible;
            return;
        }

        EmptyPanel.Visibility = Visibility.Collapsed;
        var subtitleStyle = Application.Current.Resources["SubtitleTextBlockStyle"] as Style;
        var captionStyle = Application.Current.Resources["CaptionTextBlockStyle"] as Style;
        var secondaryBrush = Application.Current.Resources["TextFillColorSecondaryBrush"] as Microsoft.UI.Xaml.Media.Brush;
        var strokeBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Microsoft.UI.Xaml.Media.Brush;
        var chipCorner = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];

        foreach (var group in matches)
        {
            var section = new StackPanel { Spacing = 10 };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new TextBlock
            {
                Text = ProviderName(group.ProviderId),
                Style = subtitleStyle,
            });
            header.Children.Add(new TextBlock
            {
                Text = UiText.Format("TagCloud_TagCount", group.Tags.Count),
                Style = captionStyle,
                Foreground = secondaryBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
            });
            section.Children.Add(header);

            var wrap = new KoikatsuSceneGallery.Controls.WrapPanel { Spacing = 8 };
            foreach (var entry in group.Tags)
            {
                var label = LabelFor(group.ProviderId, entry);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                row.Children.Add(new TextBlock
                {
                    Text = label,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                if (!string.Equals(label, entry.Name, StringComparison.Ordinal))
                {
                    row.Children.Add(new TextBlock
                    {
                        Text = entry.Name,
                        Style = captionStyle,
                        Foreground = secondaryBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                row.Children.Add(new TextBlock
                {
                    Text = entry.Count.ToString("N0"),
                    Style = captionStyle,
                    Foreground = secondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var button = new Button
                {
                    Padding = new Thickness(10, 5, 10, 5),
                    CornerRadius = chipCorner,
                    BorderBrush = strokeBrush,
                    BorderThickness = new Thickness(1),
                    Content = row,
                };
                AutomationProperties.SetName(button, UiText.Format("TagCloud_TagAccessibleName", label, entry.Count));
                ToolTipService.SetToolTip(button, TooltipFor(group.ProviderId, entry));
                var providerId = group.ProviderId;
                var tag = entry;
                button.Click += (_, _) =>
                {
                    if (!_active || _transitioning || _showingResults) return;
                    _openedFromSearch = true;
                    _chosenTag = null;
                    _revealCenter = CenterIn(button, ResultsHost);
                    ShowResults(providerId, tag, _revealCenter);
                };
                wrap.Children.Add(button);
            }

            section.Children.Add(wrap);
            SearchResultsPanel.Children.Add(section);
        }

        SearchResultsHost.Visibility = Visibility.Visible;
        SearchResultsHost.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void HeaderBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < UiMetrics.DiscoveryNarrowWidth;
        Grid.SetRow(HeaderActions, narrow ? 1 : 0);
        Grid.SetColumn(HeaderActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(HeaderActions, narrow ? 2 : 1);
        TagSearchBox.Width = narrow ? Math.Max(160, Math.Min(320, e.NewSize.Width - 24)) : 240;
    }

    private void ShowEmpty(string titleKey, string descriptionKey)
    {
        EmptyTitle.Text = UiText.Get(titleKey);
        EmptyDescription.Text = UiText.Get(descriptionKey);
    }

    private static Point CenterIn(FrameworkElement element, UIElement target)
    {
        try
        {
            return element.TransformToVisual(target)
                .TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        }
        catch (ArgumentException)
        {
            return new(0, 0);
        }
    }
}
