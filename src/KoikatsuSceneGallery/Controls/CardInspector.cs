using KoikatsuSceneGallery.Converters;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// The pane beside a grid of cards that says what is selected and offers what
/// can be done with it, so a click selects instead of leaving the page.
/// </summary>
/// <remarks>
/// <para>
/// Three states: nothing selected (a hint), one card (its picture, title and
/// author, flags, rating, file actions and facts), several cards (a count and
/// the actions that apply to all of them).
/// </para>
/// <para>
/// It replaces the info column the three detail pages each built for
/// themselves, which had drifted apart (rating only on scenes, the metadata
/// panel only on characters). What it shows comes from the card model and the
/// shared helpers (<see cref="CardStateActions"/>, <see cref="CardRatingActions"/>,
/// <see cref="CardFileActions"/>, <see cref="CardMenu"/>), the same ones the
/// right-click menu uses, so a card offers the same things everywhere.
/// </para>
/// </remarks>
internal sealed class CardInspector : UserControl
{
    private const double PreviewHeight = UiMetrics.InspectorPreviewHeight;

    private readonly CardStateService _states = App.Services.GetRequiredService<CardStateService>();
    private readonly HomeViewModel? _home = App.Services.GetService<HomeViewModel>();
    private readonly SettingsViewModel _settings = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly IAppLogger _logger = App.Services.GetRequiredService<IAppLogger>();

    private readonly StackPanel _body = new() { Spacing = UiMetrics.InspectorSectionSpacing, Padding = new Thickness(UiMetrics.InspectorPadding) };
    private readonly TextBlock _empty = Secondary(UiText.Get("Inspector_Empty"));

    // One card.
    private readonly StackPanel _single = new() { Spacing = UiMetrics.InspectorSectionSpacing };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = PreviewHeight };
    private readonly ProgressivePreview _previewLoader;
    private readonly Border _previewFrame = new();
    private readonly TextBlock _title = new()
    {
        FontSize = 15,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        LineHeight = 20,
        MaxLines = 2,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };
    private readonly HyperlinkButton _author = new()
    {
        Padding = new Thickness(0),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left,
    };
    private readonly TextBlock _tags = new()
    {
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        MaxLines = 2,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private readonly ToggleButton _queue = FlagToggle(CardFlag.Queued);
    private readonly ToggleButton _like = FlagToggle(CardFlag.Liked);
    private readonly ToggleButton _hide = FlagToggle(CardFlag.Hidden);
    private readonly StackPanel _ratingSection = new() { Spacing = 4 };
    private readonly UserRatingPicker _rating = new(large: false);
    private readonly HyperlinkButton _ratingClear = new()
    {
        Padding = new Thickness(0),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Content = UiText.Get("Detail_ClearUserRating.Content"),
    };
    private readonly TextBlock _ratingStatus = new()
    {
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private readonly CardActionBar _actions = new();
    private readonly StackPanel _kind = new() { Spacing = 6 };
    private readonly CharacterVersionsPanel _character = new();
    private readonly StackPanel _facts = new() { Spacing = 6 };
    private readonly MetadataPanel _metadata = new();
    private readonly MissingModsPanel _missingMods = new();
    private readonly Button _open = new()
    {
        Content = UiText.Get("Inspector_Open"),
        Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        Padding = new Thickness(10, 4, 10, 4),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Top,
    };

    // Several cards.
    private readonly StackPanel _many = new() { Spacing = 12 };
    private readonly Grid _stack = new() { Height = PreviewHeight, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _manyTitle = new() { Style = (Style)Application.Current.Resources["SectionTitleTextBlockStyle"] };
    private readonly StackPanel _manyActions = new() { Spacing = 8 };

    private IReadOnlyList<CardBase> _cards = [];
    private string? _ratingHash;
    private int _ratingVersion;
    private bool _subscribed;

    /// <summary>The frame "go to author" navigates; set by the host page.</summary>
    public Func<Frame?>? Frame { get; set; }

    /// <summary>The user asked to open the one selected card (the host decides how).</summary>
    public event Action<CardBase>? OpenRequested;

    /// <summary>
    /// The pane asks the host to show another card in its place: a character's
    /// other version, chosen from the version list or left after a delete.
    /// </summary>
    public event Action<CardBase>? CardRequested;

    /// <summary>The card shown was deleted and nothing is left to show in its place.</summary>
    public event Action? CardGone;

    private bool _showPreview = true;

    /// <summary>
    /// Whether the one-card view shows the picture. Off while the card is open
    /// large beside the pane (the loupe), where it would only repeat it.
    /// </summary>
    public bool ShowPreview
    {
        get => _showPreview;
        set
        {
            _showPreview = value;
            _previewFrame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            // Open, beside a card that is already open large, would do nothing.
            _open.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>What is shown now.</summary>
    public IReadOnlyList<CardBase> Cards => _cards;

    public CardInspector()
    {
        _previewLoader = new ProgressivePreview(_preview);
        AutomationProperties.SetAutomationId(this, "CardInspector");
        AutomationProperties.SetName(this, UiText.Get("Inspector_Name"));

        var surface = new Border
        {
            CornerRadius = (CornerRadius)Application.Current.Resources["OverlayCornerRadius"],
            Background = ThemeBrushes.Resolve(this, "CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrushes.Resolve(this, "CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        _surface = surface;
        Content = surface;

        BuildSingle();
        BuildMany();
        _body.Children.Add(_empty);
        _body.Children.Add(_single);
        _body.Children.Add(_many);

        Loaded += (_, _) =>
        {
            ApplyThemeBrushes();
            Subscribe();
        };
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
        Unloaded += (_, _) =>
        {
            if (VisualTreeHelper.GetParent(this) is not null) return;
            Unsubscribe();
        };
        Show([]);
    }

    private readonly Border _surface;

    private void ApplyThemeBrushes()
    {
        _surface.Background = ThemeBrushes.Resolve(this, "CardBackgroundFillColorDefaultBrush", _surface.Background);
        _surface.BorderBrush = ThemeBrushes.Resolve(this, "CardStrokeColorDefaultBrush", _surface.BorderBrush);
        _previewFrame.Background = ThemeBrushes.Resolve(this, "SubtleFillColorSecondaryBrush", _previewFrame.Background);
        _empty.Foreground = ThemeBrushes.Resolve(this, "TextFillColorTertiaryBrush", _empty.Foreground);
        _tags.Foreground = ThemeBrushes.Resolve(this, "TextFillColorTertiaryBrush", _tags.Foreground);
        _ratingStatus.Foreground = ThemeBrushes.Resolve(this, "TextFillColorSecondaryBrush", _ratingStatus.Foreground);
    }

    /// <summary>Shows the selection: none, one card or several.</summary>
    public void Show(IReadOnlyList<CardBase> cards)
    {
        _cards = cards;
        _empty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _single.Visibility = cards.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        _many.Visibility = cards.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ++_ratingVersion; // a rating still loading belongs to the old selection
        if (cards.Count == 1) ShowOne(cards[0]);
        else if (cards.Count > 1) ShowMany(cards);
        else
        {
            _metadata.FilePath = null;
            _missingMods.Show(null);
        }
    }

    // ------------------------------------------------------------ one card

    private void BuildSingle()
    {
        var frame = _previewFrame;
        frame.CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        frame.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        frame.Height = PreviewHeight;
        frame.Child = _preview;
        AutomationProperties.SetAutomationId(_preview, "CardInspector_Preview");
        // A double click on the picture opens the card, like one on the tile.
        frame.DoubleTapped += (_, _) => RequestOpen();
        _single.Children.Add(frame);

        var header = new StackPanel { Spacing = 4 };
        var titleRow = new Grid { ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetAutomationId(_title, "CardInspector_Title");
        titleRow.Children.Add(_title);
        AutomationProperties.SetAutomationId(_open, "CardInspector_Open");
        _open.Click += (_, _) => RequestOpen();
        Grid.SetColumn(_open, 1);
        titleRow.Children.Add(_open);
        header.Children.Add(titleRow);

        var authorRow = new Grid { ColumnSpacing = 8 };
        authorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        authorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetAutomationId(_author, "CardInspector_Author");
        _author.Click += (_, _) => GoToAuthor();
        authorRow.Children.Add(_author);
        var flags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var toggle in new[] { _queue, _like, _hide })
        {
            var flag = (CardFlag)toggle.Tag;
            toggle.Click += (_, _) => Toggle(flag);
            flags.Children.Add(toggle);
        }
        Grid.SetColumn(flags, 1);
        authorRow.Children.Add(flags);
        header.Children.Add(authorRow);
        header.Children.Add(_tags);
        _single.Children.Add(header);

        var controls = new StackPanel { Spacing = 6 };
        var ratingRow = new Grid { ColumnSpacing = 8 };
        ratingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ratingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ratingLabel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ratingLabel.Children.Add(Secondary(UiText.Get("Detail_UserRating.Text")));
        AutomationProperties.SetAutomationId(_ratingClear, "CardInspector_ClearRating");
        _ratingClear.Click += (_, _) => UiEventGuard.Run(_logger, "Inspector.ClearRating", () => SaveRatingAsync(null));
        ratingLabel.Children.Add(_ratingClear);
        ratingRow.Children.Add(ratingLabel);
        Grid.SetColumn(_rating, 1);
        ratingRow.Children.Add(_rating);
        _ratingSection.Children.Add(ratingRow);
        _ratingSection.Children.Add(_ratingStatus);
        _rating.RatingChosen += value => UiEventGuard.Run(_logger, "Inspector.SetRating", () => SaveRatingAsync(value));
        controls.Children.Add(_ratingSection);

        AutomationProperties.SetAutomationId(_actions, "CardInspector_Actions");
        controls.Children.Add(_actions);
        _single.Children.Add(controls);

        _single.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
        });

        _single.Children.Add(_kind);
        _character.VersionChosen += version => CardRequested?.Invoke(version);
        _character.CharacterGone += () => CardGone?.Invoke();
        _single.Children.Add(_character);
        _single.Children.Add(_missingMods);

        var fileInfoSection = new StackPanel { Spacing = 6 };
        fileInfoSection.Children.Add(SectionCaption("Detail_FileInfo.Text"));
        fileInfoSection.Children.Add(_facts);
        _single.Children.Add(fileInfoSection);
        _single.Children.Add(_metadata);
    }

    private void ShowOne(CardBase card)
    {
        if (_showPreview) _previewLoader.Show(card, 640);

        var info = _home?.Describe(card);
        _title.Text = card switch
        {
            CharacterCard { CharacterName.Length: > 0 } chara => chara.CharacterName,
            CoordinateCard { CoordinateName.Length: > 0 } coord => coord.CoordinateName,
            _ => info?.Title ?? card.FileName,
        };
        ToolTipService.SetToolTip(_title, _title.Text);
        var author = (card as IAuthorOwner)?.Author;
        _author.Content = author?.Name ?? UiText.Get("SceneGallery_UnknownAuthor");
        _author.IsEnabled = author is not null && CardMenu.FindAuthor(author) is not null;

        if (info is { Tags.Count: > 0 })
        {
            _tags.Text = string.Join(" · ", info.Tags);
            ToolTipService.SetToolTip(_tags, _tags.Text);
            _tags.Visibility = Visibility.Visible;
        }
        else
        {
            _tags.Text = string.Empty;
            ToolTipService.SetToolTip(_tags, null);
            _tags.Visibility = Visibility.Collapsed;
        }

        UpdateFlags();

        var links = CardOrigin.LinksFor(card);
        _actions.FilePath = card.FilePath;
        _actions.PixivUrl = links.PixivUrl;
        _actions.BepisDbUrl = links.BepisDbUrl;

        // The kind's own facts: an outfit's name here; a character's (parsed,
        // with its versions and their annotation) in CharacterVersionsPanel.
        _kind.Children.Clear();
        if (card is CoordinateCard outfit)
        {
            _kind.Children.Add(SectionCaption("Detail_CoordInfo.Text"));
            _kind.Children.Add(CompactFact("Detail_CoordName.Text", outfit.CoordinateName));
        }
        _kind.Visibility = _kind.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (card is CharacterCard character)
        {
            _character.Visibility = Visibility.Visible;
            _character.Show(character);
        }
        else
        {
            _character.Visibility = Visibility.Collapsed;
        }

        _facts.Children.Clear();
        var metrics = new List<(string LabelKey, string Value)>(5)
        {
            ("Detail_FileSize.Text", FileSizeConverter.Format(card.FileSize)),
        };
        if (card.Width > 0 && card.Height > 0)
            metrics.Add(("Detail_Resolution.Text", $"{card.Width} × {card.Height}"));
        metrics.Add(("Detail_DateModified.Text", card.DateModified.ToString("g")));
        if (links.PixivArtworkId is { } pixiv) metrics.Add(("Detail_PixivArtworkId.Text", pixiv));
        if (links.BepisDbId is { } bepis) metrics.Add(("Detail_BepisDbId.Text", bepis));

        var metricsGrid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowCount = (metrics.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
            metricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < metrics.Count; i++)
        {
            var cell = CompactFact(metrics[i].LabelKey, metrics[i].Value);
            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            metricsGrid.Children.Add(cell);
        }
        _facts.Children.Add(metricsGrid);
        _facts.Children.Add(CompactFact("Detail_FileName.Text", card.FileName));
        _facts.Children.Add(CompactPathFact(card.FilePath));

        // The card's embedded data: characters and outfits carry it, scenes do not.
        var hasMetadata = card is CharacterCard or CoordinateCard;
        _metadata.Visibility = hasMetadata ? Visibility.Visible : Visibility.Collapsed;
        _metadata.FilePath = hasMetadata ? card.FilePath : null;
        // The zipmods the card needs, for all three kinds (a scene has no metadata panel).
        _missingMods.Show(card.FilePath);

        if (card is SceneCard scene)
        {
            _ratingSection.Visibility = Visibility.Visible;
            UiEventGuard.Run(_logger, "Inspector.LoadRating", () => LoadRatingAsync(scene));
        }
        else
        {
            _ratingSection.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadRatingAsync(SceneCard card)
    {
        var version = _ratingVersion;
        _ratingHash = null;
        _rating.SetEnabled(false);
        ShowRating(null);
        var (hash, rating) = await CardRatingActions.LoadAsync(card);
        if (version != _ratingVersion) return;
        if (hash is null)
        {
            _ratingStatus.Text = UiText.Get("Detail_UserRatingUnavailable");
            _ratingStatus.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(_ratingSection, null);
            return;
        }
        _ratingHash = hash;
        _rating.SetEnabled(true);
        ShowRating(rating);
    }

    private async Task SaveRatingAsync(int? rating)
    {
        if (_cards is not [SceneCard card] || _ratingHash is not { } hash) return;
        var version = _ratingVersion;
        var stored = await CardRatingActions.SaveAsync(card, hash, rating);
        if (version != _ratingVersion) return;
        ShowRating(stored);
    }

    private void ShowRating(int? rating)
    {
        _rating.Rating = rating;
        _ratingClear.Visibility = rating is null ? Visibility.Collapsed : Visibility.Visible;
        _ratingStatus.Text = string.Empty;
        _ratingStatus.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(
            _ratingSection,
            rating is null && _ratingHash is not null ? UiText.Get("Detail_UserRatingNone") : null);
    }

    /// <summary>Sets a rating from a digit key (CardKeys), as a click on the picker would.</summary>
    public void RateFromKey(int rating)
    {
        if (_cards.Count == 1) UiEventGuard.Run(_logger, "Inspector.SetRating", () => SaveRatingAsync(rating));
        else if (_cards.Count > 1) RateMany(rating);
    }

    private void GoToAuthor()
    {
        if (_cards is not [var card] || (card as IAuthorOwner)?.Author is not { } author) return;
        if (_settings.IsSimpleModeHidden("authors"))
        {
            var kind = card switch
            {
                CharacterCard => LibraryKind.Characters,
                CoordinateCard => LibraryKind.Coordinates,
                _ => LibraryKind.Scenes,
            };
            MainWindow.Instance?.ShowLibraryFacet(LibraryFacetKind.Author, author.Key, author.Name, kind);
            return;
        }
        if (CardMenu.FindAuthor(author) is { } summary)
            Frame?.Invoke()?.Navigate(typeof(AuthorDetailPage), new AuthorDetailNavigationParameter(summary));
    }

    private void RequestOpen()
    {
        if (_cards is [var card]) OpenRequested?.Invoke(card);
    }

    // ------------------------------------------------------------ several cards

    private void BuildMany()
    {
        AutomationProperties.SetAutomationId(_stack, "CardInspector_Stack");
        AutomationProperties.SetAccessibilityView(_stack, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _many.Children.Add(_stack);
        AutomationProperties.SetAutomationId(_manyTitle, "CardInspector_Count");
        _many.Children.Add(_manyTitle);
        _many.Children.Add(_manyActions);
    }

    private void ShowMany(IReadOnlyList<CardBase> cards)
    {
        _metadata.FilePath = null;
        _manyTitle.Text = UiText.Format("Inspector_SelectedMany", cards.Count);
        ShowStack(cards);
        _manyActions.Children.Clear();
        var paths = cards.Select(card => card.FilePath).ToArray();
        foreach (var flag in new[] { CardFlag.Queued, CardFlag.Liked, CardFlag.Hidden })
        {
            var button = WideButton(
                $"{CardStateActions.Label(paths[0], flag)} ({CardKeys.Letter(flag)})",
                $"CardInspector_Many{flag}");
            button.Click += (_, _) => Toggle(flag);
            _manyActions.Children.Add(button);
        }

        var scenes = cards.OfType<SceneCard>().ToArray();
        if (scenes.Length > 0)
        {
            var rate = new DropDownButton
            {
                Content = UiText.Format("CardMenu_RateMany", scenes.Length),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(rate, "CardInspector_ManyRate");
            var menu = new MenuFlyout();
            for (var i = 0; i < CardRatingActions.Labels.Length; i++)
            {
                var value = i;
                var item = new MenuFlyoutItem { Text = $"{CardRatingActions.Labels[i]} ({i + 1})" };
                item.Click += (_, _) => RateMany(value);
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            var clear = new MenuFlyoutItem { Text = UiText.Get("CardMenu_RateClear") };
            clear.Click += (_, _) => RateMany(null);
            menu.Items.Add(clear);
            rate.Flyout = menu;
            _manyActions.Children.Add(rate);
        }

        var copy = WideButton(UiText.Format("CardMenu_CopyFiles", cards.Count), "CardInspector_ManyCopy");
        copy.Click += (_, _) => UiEventGuard.Run(_logger, "Inspector.CopyFiles",
            () => CardFileActions.CopyFilesAsync(paths, "Inspector.CopyFiles"));
        _manyActions.Children.Add(copy);
    }

    /// <summary>
    /// The selection drawn as a fanned stack of its first few cards with the
    /// count on top, so what is selected and how much shows at a glance.
    /// </summary>
    private void ShowStack(IReadOnlyList<CardBase> cards)
    {
        const int Shown = UiMetrics.StackShown;
        const double CardHeight = PreviewHeight - 44;
        _stack.Children.Clear();
        var layers = cards.Take(Shown).ToArray();
        // Back to front, so the first selected card is on top.
        for (var i = layers.Length - 1; i >= 0; i--)
        {
            var card = layers[i];
            var width = card.Width > 0 && card.Height > 0
                ? Math.Clamp(CardHeight * card.Width / card.Height, CardHeight * 0.6, CardHeight * 1.8)
                : CardHeight * 16 / 9;
            var image = new Image { Stretch = Stretch.UniformToFill };
            if (card.ThumbnailUri is { } uri)
                image.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = (int)(CardHeight * 2), UriSource = uri };
            var layer = new Border
            {
                Width = width,
                Height = CardHeight,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"],
                Child = image,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                // Each card behind the top one turned and shifted a little more.
                RenderTransform = new CompositeTransform
                {
                    // Small enough that the back cards stay inside the pane (live check, wave 16).
                    Rotation = i * UiMetrics.StackTurnStep,
                    TranslateX = i * UiMetrics.StackShiftXStep,
                    TranslateY = i * UiMetrics.StackShiftYStep,
                },
                Opacity = 1 - i * UiMetrics.StackFadeStep,
            };
            _stack.Children.Add(layer);
        }
        var count = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(14),
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
            Child = new TextBlock
            {
                Text = cards.Count.ToString(),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"],
            },
        };
        _stack.Children.Add(count);
    }

    private void RateMany(int? rating)
    {
        var scenes = _cards.OfType<SceneCard>().ToArray();
        if (scenes.Length == 0) return;
        UiEventGuard.Run(_logger, "Inspector.RateMany", () => CardRatingActions.RateManyAsync(scenes, rating));
    }

    // ------------------------------------------------------------ flags

    /// <summary>Toggles a flag on everything shown, as the buttons and the Q / F / X keys do.</summary>
    public void Toggle(CardFlag flag)
    {
        if (_cards.Count == 0) return;
        string[] paths = [.. _cards.Select(card => card.FilePath)];
        UiEventGuard.Run(_logger, "Inspector.Toggle", () => CardStateActions.ToggleAsync(paths, flag));
    }

    private void UpdateFlags()
    {
        if (_cards is not [var card]) return;
        foreach (var toggle in new[] { _queue, _like, _hide })
        {
            var flag = (CardFlag)toggle.Tag;
            var on = _states.Has(card.FilePath, flag);
            toggle.IsChecked = on;
            var label = $"{CardStateActions.Label(card.FilePath, flag)} ({CardKeys.Letter(flag)})";
            ToolTipService.SetToolTip(toggle, label);
            AutomationProperties.SetName(toggle, label);
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _states.StateChanged += State_Changed;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _states.StateChanged -= State_Changed;
    }

    // Raised on whatever thread wrote the file.
    private void State_Changed(string path) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_cards.Any(card => string.Equals(card.FilePath, path, StringComparison.OrdinalIgnoreCase))) return;
        if (_cards.Count == 1) UpdateFlags();
        else ShowMany(_cards); // the labels say set or clear, after the first card
    });

    // ------------------------------------------------------------ pieces

    private static ToggleButton FlagToggle(CardFlag flag)
    {
        var glyph = flag switch
        {
            CardFlag.Queued => Glyphs.Queue, // Pin
            CardFlag.Liked => Glyphs.Like,  // Heart
            _ => Glyphs.Hide,               // Clear
        };
        var toggle = new ToggleButton
        {
            Tag = flag,
            Content = new FontIcon { Glyph = glyph, FontSize = 13 },
            Padding = new Thickness(6, 4, 6, 4),
        };
        AutomationProperties.SetAutomationId(toggle, $"CardInspector_{flag}");
        AutomationProperties.SetAcceleratorKey(toggle, CardKeys.Letter(flag));
        return toggle;
    }

    private static Button WideButton(string text, string automationId)
    {
        var button = new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static TextBlock SectionCaption(string titleKey) => new()
    {
        Text = UiText.Get(titleKey),
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };

    private static StackPanel CompactFact(string labelKey, string value)
    {
        var panel = new StackPanel { Spacing = 1 };
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Get(labelKey),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var text = new TextBlock
        {
            Text = value,
            FontSize = 12,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        };
        ToolTipService.SetToolTip(text, value);
        panel.Children.Add(text);
        return panel;
    }

    private static StackPanel CompactPathFact(string filePath)
    {
        var panel = new StackPanel { Spacing = 1 };
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Get("Detail_FilePath.Text"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.NoWrap,
        });

        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var pathText = new TextBlock
        {
            Text = filePath,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true,
        };
        ToolTipService.SetToolTip(pathText, filePath);
        row.Children.Add(pathText);

        var copyLabel = UiText.Get("CardAction_CopyPath");
        var copy = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(6, 2, 6, 2),
            Content = new FontIcon { Glyph = Glyphs.CopyLink, FontSize = 12 },
        };
        AutomationProperties.SetName(copy, copyLabel);
        ToolTipService.SetToolTip(copy, copyLabel);
        copy.Click += (_, _) => CardFileActions.CopyPath(filePath, "Detail.CopyFilePath");
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);

        panel.Children.Add(row);
        return panel;
    }

    private static TextBlock Secondary(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextWrapping = TextWrapping.Wrap,
    };
}
