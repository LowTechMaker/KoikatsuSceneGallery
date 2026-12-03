using CommunityToolkit.WinUI.Controls;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace KoikatsuSceneGallery.Pages;

/// <summary>The platform bar, the cloud's words and their placement.</summary>
public sealed partial class TagCloudPage
{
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

        var groupsList = TagCloudProviderScope.Scope(_cloud, _settings.EffectiveBrowseOrigin);

        _syncing = true;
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

            keep = TagCloudProviderScope.IndexToKeep(groupsList, _renderedProviderId);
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

    private void ProviderBar_BuildPending(object sender, RoutedEventArgs e)
    {
        ProviderSwitcher.Loaded -= ProviderBar_BuildPending;
        if (_active) BuildProviderBar(_pendingBarPace);
    }

    private void Provider_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || _transitioning
            || (sender as Segmented)?.SelectedItem is not FrameworkElement { Tag: string providerId }) return;

        var generation = ++_transitionGeneration;
        _layoutGeneration++;

        var next = TagCloudProviderScope.Find(_cloud, providerId);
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

        _articles.LoadCached(group);
        group = _articles.Fold(group);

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

        var providerId = group.ProviderId;
        var pending = _articles.PendingFor(group);
        if (pending.Length == 0) return;

        var cts = new CancellationTokenSource();
        _warming = cts;

        UiEventGuard.Run(_logger, "TagCloud.WarmDictionary", async () =>
        {
            bool changed;
            try
            {
                changed = await _articles.WarmAsync(providerId, pending, cts.Token);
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

    /// <summary>What the word says; see <see cref="Services.TagArticleStore.Label"/>.</summary>
    private string LabelFor(TagCloudEntry tag)
        => LabelFor(_renderedProviderId ?? "", tag);

    private string LabelFor(string providerId, TagCloudEntry tag)
        => _articles.Label(providerId, tag);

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
}
