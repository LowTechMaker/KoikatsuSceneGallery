using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Pages;

/// <summary>The search box and the tag list it shows in place of the cloud.</summary>
public sealed partial class TagCloudPage
{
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
            BuildCloud(TagCloudProviderScope.Find(_cloud, providerId),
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
        var scoped = TagCloudProviderScope.Scope(sourceGroups, _settings.EffectiveBrowseOrigin);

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
        var look = SearchChipLook.FromResources();

        foreach (var group in matches)
        {
            var section = new StackPanel { Spacing = 10 };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new TextBlock
            {
                Text = ProviderName(group.ProviderId),
                Style = look.Subtitle,
            });
            header.Children.Add(new TextBlock
            {
                Text = UiText.Format("TagCloud_TagCount", group.Tags.Count),
                Style = look.Caption,
                Foreground = look.Secondary,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
            });
            section.Children.Add(header);

            var wrap = new KoikatsuSceneGallery.Controls.WrapPanel { Spacing = 8 };
            foreach (var entry in group.Tags)
                wrap.Children.Add(CreateSearchChip(group.ProviderId, entry, look));

            section.Children.Add(wrap);
            SearchResultsPanel.Children.Add(section);
        }

        SearchResultsHost.Visibility = Visibility.Visible;
        SearchResultsHost.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>One matching tag: its label, the raw tag when that differs, and its count.</summary>
    private Button CreateSearchChip(string providerId, TagCloudEntry tag, SearchChipLook look)
    {
        var label = LabelFor(providerId, tag);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.Equals(label, tag.Name, StringComparison.Ordinal))
        {
            row.Children.Add(new TextBlock
            {
                Text = tag.Name,
                Style = look.Caption,
                Foreground = look.Secondary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        row.Children.Add(new TextBlock
        {
            Text = tag.Count.ToString("N0"),
            Style = look.Caption,
            Foreground = look.Secondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = look.Corner,
            BorderBrush = look.Stroke,
            BorderThickness = new Thickness(1),
            Content = row,
        };
        AutomationProperties.SetName(button, UiText.Format("TagCloud_TagAccessibleName", label, tag.Count));
        ToolTipService.SetToolTip(button, TooltipFor(providerId, tag));
        button.Click += (_, _) =>
        {
            if (!_active || _transitioning || _showingResults) return;
            _openedFromSearch = true;
            _chosenTag = null;
            _revealCenter = CenterIn(button, ResultsHost);
            ShowResults(providerId, tag, _revealCenter);
        };
        return button;
    }

    /// <summary>The theme resources the search list uses, looked up once per search.</summary>
    private readonly record struct SearchChipLook(
        Style? Subtitle, Style? Caption, Brush? Secondary, Brush? Stroke, CornerRadius Corner)
    {
        public static SearchChipLook FromResources()
        {
            var resources = Application.Current.Resources;
            return new(
                resources["SubtitleTextBlockStyle"] as Style,
                resources["CaptionTextBlockStyle"] as Style,
                resources["TextFillColorSecondaryBrush"] as Brush,
                resources["CardStrokeColorDefaultBrush"] as Brush,
                (CornerRadius)resources["ControlCornerRadius"]);
        }
    }
}
