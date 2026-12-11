using System.ComponentModel;
using System.Numerics;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace KoikatsuSceneGallery.Controls;

internal enum CardDealStyle
{
    Immediate,
    PlaceIntoRack,
    DealFromDeck,
}

/// <summary>
/// Random discovery's hand of cards standing on a multi-tier native Fluent rack,
/// paired with a physical 16:9 draw deck stack and action button below.
/// </summary>
internal sealed class CardHolder : UserControl
{
    private readonly Canvas _canvas = new();
    private readonly List<Border> _rails = [];
    private readonly Grid _deckStack;
    private readonly Border _deckBack2;
    private readonly Border _deckBack1;
    private readonly Border _deckTop;
    private readonly Border _deckInnerFrame;
    private readonly FontIcon _deckShuffleIcon;
    private readonly StackPanel _deckActions;
    private readonly Button _nextHandButton;
    private readonly TextBlock _deckRemainingText;
    private readonly List<Slot> _slots = [];
    private Brush _deckDefaultStroke;
    private Brush _deckHoverStroke;
    private bool _deckHovered;

    private IReadOnlyList<DiscoveryItem> _items = [];
    private CardRackLayoutResult _layout = CardRackLayoutResult.Empty;
    private CardDealStyle? _pendingDeal;
    private Slot? _drawnSlot;
    private int _animationVersion;

    /// <summary>A card was clicked, or Enter/Space pressed on it.</summary>
    public event Action<DiscoveryItem>? CardInvoked;

    /// <summary>The draw deck or Next Hand button was activated.</summary>
    public event Action? NextHandRequested;

    public CardHolder()
    {
        AutomationProperties.SetAutomationId(this, "DiscoveryHolder");
        Content = _canvas;

        _deckDefaultStroke = ResolveBrush("CardStrokeColorDefaultBrush", new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
        _deckHoverStroke = ResolveBrush("ControlStrongStrokeColorDefaultBrush", _deckDefaultStroke);

        _deckBack2 = CreateDeckLayer(new Thickness(5, 5, -5, -5), 0.72);
        _deckBack1 = CreateDeckLayer(new Thickness(2.5, 2.5, -2.5, -2.5), 0.88);
        _deckTop = CreateDeckLayer(new Thickness(0), 1.0);

        _deckShuffleIcon = new FontIcon
        {
            Glyph = Glyphs.Shuffle,
            FontSize = 14,
            Foreground = ResolveBrush("TextFillColorSecondaryBrush", new SolidColorBrush(Colors.Gray)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _deckInnerFrame = new Border
        {
            Margin = new Thickness(5),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1),
            BorderBrush = ResolveBrush("SubtleFillColorTertiaryBrush", _deckDefaultStroke),
            Child = _deckShuffleIcon,
        };
        _deckTop.Child = _deckInnerFrame;

        _deckStack = new Grid
        {
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Background = new SolidColorBrush(Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(_deckStack, "DiscoveryDrawDeck");
        _deckStack.Children.Add(_deckBack2);
        _deckStack.Children.Add(_deckBack1);
        _deckStack.Children.Add(_deckTop);

        _deckStack.PointerEntered += (_, _) => SetDeckHover(true);
        _deckStack.PointerExited += (_, _) => SetDeckHover(false);
        _deckStack.Tapped += (_, e) => { e.Handled = true; NextHandRequested?.Invoke(); };
        _deckStack.KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Enter or VirtualKey.Space)
            {
                e.Handled = true;
                NextHandRequested?.Invoke();
            }
        };

        _nextHandButton = new Button
        {
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Content = UiText.Get("Discovery_DealNextHand"),
            MinHeight = 32,
            Padding = new Thickness(16, 5, 16, 5),
        };
        AutomationProperties.SetAutomationId(_nextHandButton, "DiscoveryNextHandButton");
        _nextHandButton.Click += (_, _) => NextHandRequested?.Invoke();

        _deckRemainingText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = ResolveBrush("TextFillColorSecondaryBrush", new SolidColorBrush(Colors.Gray)),
        };

        _deckActions = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _deckActions.Children.Add(_nextHandButton);
        _deckActions.Children.Add(_deckRemainingText);

        _canvas.Children.Add(_deckStack);
        _canvas.Children.Add(_deckActions);
        Canvas.SetZIndex(_deckStack, CardRackLayout.DeckZ);
        Canvas.SetZIndex(_deckActions, CardRackLayout.DeckZ);

        Loaded += (_, _) => ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
        SizeChanged += (_, _) => Arrange();
        Unloaded += (_, _) => { foreach (var slot in _slots) slot.Detach(); };
    }

    private Brush ResolveBrush(string key, Brush fallback)
        => ThemeBrushes.Resolve(this, key, fallback);

    private void ApplyThemeBrushes()
    {
        _deckDefaultStroke = ResolveBrush("CardStrokeColorDefaultBrush", new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
        _deckHoverStroke = ResolveBrush("ControlStrongStrokeColorDefaultBrush", _deckDefaultStroke);
        var deckBack = ResolveBrush("CardDeckBackBrush", new SolidColorBrush(Color.FromArgb(255, 46, 46, 46)));
        var secondaryText = ResolveBrush("TextFillColorSecondaryBrush", new SolidColorBrush(Colors.Gray));

        _deckBack2.Background = deckBack;
        _deckBack2.BorderBrush = _deckDefaultStroke;
        _deckBack1.Background = deckBack;
        _deckBack1.BorderBrush = _deckDefaultStroke;
        _deckTop.Background = deckBack;
        _deckTop.BorderBrush = _deckHovered ? _deckHoverStroke : _deckDefaultStroke;
        _deckInnerFrame.BorderBrush = ResolveBrush("SubtleFillColorTertiaryBrush", _deckDefaultStroke);
        _deckShuffleIcon.Foreground = secondaryText;
        _deckRemainingText.Foreground = secondaryText;

        var railBack = ResolveBrush("CardRackRailBrush", new SolidColorBrush(Color.FromArgb(255, 44, 44, 44)));
        var grooveBack = ResolveBrush("CardRackGrooveBrush", new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)));
        foreach (var rail in _rails)
        {
            rail.Background = railBack;
            rail.BorderBrush = _deckDefaultStroke;
            if (rail.Child is Border groove)
                groove.Background = grooveBack;
        }
    }

    private Border CreateDeckLayer(Thickness margin, double opacity) => new()
    {
        Margin = margin,
        Opacity = opacity,
        CornerRadius = new CornerRadius(UiMetrics.HolderDeckCorner),
        Background = ResolveBrush("CardDeckBackBrush", new SolidColorBrush(Color.FromArgb(255, 46, 46, 46))),
        BorderBrush = _deckDefaultStroke,
        BorderThickness = new Thickness(1),
    };

    private void SetDeckHover(bool hovered)
    {
        _deckHovered = hovered;
        _deckTop.BorderBrush = hovered ? _deckHoverStroke : _deckDefaultStroke;
        CardMotion.Lift(_deckTop, hovered, 4f);
    }

    public void UpdateDeckInfo(int remaining, int total)
    {
        var hasCards = total > 0;
        _nextHandButton.Content = remaining > 0 || !hasCards
            ? UiText.Get("Discovery_DealNextHand")
            : UiText.Get("Discovery_Continue.Content");
        _deckRemainingText.Text = remaining > 0 || !hasCards
            ? UiText.Format("Discovery_DeckRemainingLabel", remaining)
            : UiText.Get("Discovery_DeckNewRound");

        _deckBack2.Visibility = remaining >= 20 ? Visibility.Visible : Visibility.Collapsed;
        _deckBack1.Visibility = remaining >= 5 ? Visibility.Visible : Visibility.Collapsed;

        var tip = remaining > 0
            ? UiText.Format("Discovery_DeckTooltip", remaining)
            : UiText.Get("Discovery_DeckNewRound");
        ToolTipService.SetToolTip(_deckStack, tip);
        AutomationProperties.SetName(_deckStack, tip);
    }

    /// <summary>
    /// Shows a hand on the rack. Identical cards in the same order rebind in place;
    /// otherwise new slots are placed using the requested deal animation.
    /// </summary>
    public void Show(IReadOnlyList<DiscoveryItem> items, CardDealStyle dealStyle = CardDealStyle.PlaceIntoRack)
    {
        var same = items.Count == _items.Count
            && items.Select(item => item.Card.FilePath)
                .SequenceEqual(_items.Select(item => item.Card.FilePath), StringComparer.OrdinalIgnoreCase);
        _items = items;
        if (same)
        {
            for (var i = 0; i < items.Count; i++)
                _slots[i].Bind(items[i]);
            return;
        }

        _animationVersion++;
        _drawnSlot = null;

        foreach (var slot in _slots)
        {
            slot.Detach();
            _canvas.Children.Remove(slot.Root);
        }
        _slots.Clear();

        foreach (var item in items)
        {
            var slot = new Slot(this);
            slot.Bind(item);
            _slots.Add(slot);
            _canvas.Children.Add(slot.Root);
        }

        _pendingDeal = dealStyle;
        Arrange();
    }

    /// <summary>
    /// Collects all cards currently on the rack down into the physical draw deck, riffs the deck,
    /// and invokes <paramref name="onReadyToDeal"/> so the page can deal a freshly shuffled hand.
    /// </summary>
    public void PlayReshuffleOut(Action onReadyToDeal)
    {
        var version = ++_animationVersion;
        if (_slots.Count == 0 || !CardMotion.AnimationsEnabled || _layout.DeckBounds.Width <= 0)
        {
            onReadyToDeal();
            return;
        }

        var deck = _layout.DeckBounds;
        var items = new List<(UIElement Visual, Vector3 DeckDelta, float EndScale)>(_slots.Count);
        for (var i = _slots.Count - 1; i >= 0; i--)
        {
            var slot = _slots[i];
            slot.PrepareForTransition();
            Canvas.SetZIndex(slot.Root, CardRackLayout.SettlingZ - i);
            var delta = new Vector3(
                (float)(deck.CenterX - slot.Layout.CenterX),
                (float)(deck.CenterY - slot.Layout.CenterY),
                0f);
            var scale = (float)Math.Clamp(deck.Width / Math.Max(1.0, slot.Layout.Width), 0.30, 0.85);
            items.Add((slot.VisualCard, delta, scale));
        }

        CardMotion.CollectToDeck(items, () =>
        {
            if (version != _animationVersion) return;
            CardMotion.PulseDeck(_deckTop, _deckBack1, shuffleRiffle: true, () =>
            {
                if (version != _animationVersion) return;
                onReadyToDeal();
            });
        });
    }

    /// <summary>
    /// Sweeps the current hand downward off the rack so the next hand can be dealt from the deck.
    /// </summary>
    public void PlayNextHandOut(Action onReadyToDeal)
    {
        var version = ++_animationVersion;
        if (_slots.Count == 0 || !CardMotion.AnimationsEnabled)
        {
            onReadyToDeal();
            return;
        }

        var visuals = new List<UIElement>(_slots.Count);
        foreach (var slot in _slots)
        {
            slot.PrepareForTransition();
            visuals.Add(slot.VisualCard);
        }

        CardMotion.SweepOffRack(visuals, (float)(_layout.CardHeight * 0.8), () =>
        {
            if (version != _animationVersion) return;
            onReadyToDeal();
        });
    }

    /// <summary>
    /// Plays the tactile draw-out animation on the clicked card before zooming into details.
    /// </summary>
    public void DrawOutCard(DiscoveryItem item, Action onReady)
    {
        var slot = _slots.FirstOrDefault(s =>
            s.Item is not null && string.Equals(s.Item.Card.FilePath, item.Card.FilePath, StringComparison.OrdinalIgnoreCase));
        if (slot is null)
        {
            onReady();
            return;
        }

        var version = ++_animationVersion;
        _drawnSlot = slot;
        foreach (var s in _slots)
        {
            if (!ReferenceEquals(s, slot))
                s.SetDimmed(true);
        }

        slot.DrawOut(() =>
        {
            if (version != _animationVersion) return;
            onReady();
        });
    }

    /// <summary>Restores all cards cleanly to their resting rack slots (e.g. when returning from details).</summary>
    public void RestoreDrawnCard()
    {
        _drawnSlot = null;
        foreach (var slot in _slots)
            slot.RestoreRestPose();
    }

    /// <summary>Returns the card's window-space rectangle for the detail loupe zoom flight.</summary>
    public Rect? GetCardBounds(CardBase card)
    {
        var slot = _slots.FirstOrDefault(s =>
            s.Item is not null && string.Equals(s.Item.Card.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase));
        if (slot is null || slot.Root.ActualWidth <= 0 || slot.Root.ActualHeight <= 0 || XamlRoot is null)
            return null;

        var origin = slot.Root.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var w = slot.Root.ActualWidth;
        var h = slot.Root.ActualHeight;

        if (ReferenceEquals(slot, _drawnSlot))
        {
            var scale = UiMetrics.HolderDrawOutScale;
            var rise = h * UiMetrics.HolderDrawOutLift;
            var cx = w / 2.0;
            var cy = h * 0.72;
            var dx = cx * (1.0 - scale);
            var dy = cy * (1.0 - scale) - rise;
            return new Rect(origin.X + dx, origin.Y + dy, w * scale, h * scale);
        }

        return new Rect(origin.X, origin.Y, w, h);
    }

    /// <summary>Moves keyboard focus to the first card (after a new hand).</summary>
    public void FocusFirst()
    {
        if (_slots.Count > 0) _slots[0].Root.Focus(FocusState.Programmatic);
    }

    public void FocusCard(CardBase? card)
    {
        if (card is null) return;
        var slot = _slots.FirstOrDefault(s =>
            s.Item is not null && string.Equals(s.Item.Card.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase));
        slot?.Root.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------ layout & choreography

    private void EnsureRailCount(int needed)
    {
        while (_rails.Count < needed)
        {
            var groove = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(1),
                Background = ResolveBrush("CardRackGrooveBrush", new SolidColorBrush(Color.FromArgb(90, 0, 0, 0))),
            };
            var rail = new Border
            {
                CornerRadius = new CornerRadius(UiMetrics.HolderRailCorner),
                Background = ResolveBrush("CardRackRailBrush", new SolidColorBrush(Color.FromArgb(255, 44, 44, 44))),
                BorderBrush = _deckDefaultStroke,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = groove,
            };
            _rails.Add(rail);
            _canvas.Children.Add(rail);
        }

        for (var i = 0; i < _rails.Count; i++)
            _rails[i].Visibility = i < needed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Arrange()
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0 || _slots.Count == 0)
        {
            _deckStack.Visibility = Visibility.Collapsed;
            _deckActions.Visibility = Visibility.Collapsed;
            EnsureRailCount(0);
            return;
        }

        _layout = CardRackLayout.Compute(
            _slots.Count,
            width,
            height,
            UiMetrics.HolderCardAspect,
            UiMetrics.HolderMaxCardWidth);

        if (_layout.Slots.Count != _slots.Count) return;

        EnsureRailCount(_layout.Rails.Count);
        for (var i = 0; i < _layout.Rails.Count; i++)
        {
            var r = _layout.Rails[i];
            var rail = _rails[i];
            rail.Width = r.Bounds.Width;
            rail.Height = r.Bounds.Height;
            Canvas.SetLeft(rail, r.Bounds.X);
            Canvas.SetTop(rail, r.Bounds.Y);
            Canvas.SetZIndex(rail, r.ZIndex);
        }

        _deckStack.Visibility = Visibility.Visible;
        _deckStack.Width = _layout.DeckBounds.Width;
        _deckStack.Height = _layout.DeckBounds.Height;
        Canvas.SetLeft(_deckStack, _layout.DeckBounds.X);
        Canvas.SetTop(_deckStack, _layout.DeckBounds.Y);
        Canvas.SetZIndex(_deckStack, CardRackLayout.DeckZ);

        _deckActions.Visibility = Visibility.Visible;
        _deckActions.Measure(new Size(Math.Max(120, width - _layout.DeckBounds.Right - 24), _layout.DeckBounds.Height + 24));
        var actionsW = _deckActions.DesiredSize.Width;
        var actionsH = _deckActions.DesiredSize.Height;
        var actionsX = Math.Min(Math.Max(8.0, width - actionsW - 8.0), _layout.DeckBounds.Right + 16.0);
        var actionsY = _layout.DeckBounds.Y + Math.Max(0, (_layout.DeckBounds.Height - actionsH) / 2.0);
        Canvas.SetLeft(_deckActions, actionsX);
        Canvas.SetTop(_deckActions, actionsY);
        Canvas.SetZIndex(_deckActions, CardRackLayout.DeckZ);

        for (var i = 0; i < _slots.Count; i++)
            _slots[i].Place(_layout.Slots[i]);

        if (_pendingDeal is { } dealStyle)
        {
            _pendingDeal = null;
            PlayDealAnimation(dealStyle);
        }
    }

    private void PlayDealAnimation(CardDealStyle dealStyle)
    {
        if (dealStyle == CardDealStyle.Immediate || !CardMotion.AnimationsEnabled)
        {
            foreach (var slot in _slots)
                slot.RestoreRestPose();
            return;
        }

        var step = Helpers.CollapseFlightGeometry.StaggerFor(_slots.Count, CardMotion.DealStagger, CardMotion.DealStaggerBudget);

        if (dealStyle == CardDealStyle.DealFromDeck && _layout.DeckBounds.Width > 0)
        {
            CardMotion.PulseDeck(_deckTop, _deckBack1, shuffleRiffle: false);
            var deck = _layout.DeckBounds;
            for (var i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                var s = slot.Layout;
                var delta = new Vector3(
                    (float)(deck.CenterX - s.CenterX),
                    (float)(deck.CenterY - s.CenterY),
                    0f);
                var startScale = (float)Math.Clamp(deck.Width / Math.Max(1.0, s.Width), 0.30, 0.85);
                CardMotion.DealFromDeck(slot.VisualCard, delta, startScale, (float)s.AngleDegrees, step * i);
            }
            return;
        }

        var dropY = (float)(_layout.CardHeight * 0.55);
        for (var i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            CardMotion.DealIntoRack(slot.VisualCard, dropY, (float)slot.Layout.AngleDegrees, step * i);
        }
    }

    // ------------------------------------------------------------ one card slot

    private sealed class Slot
    {
        private readonly CardHolder _owner;
        private readonly Border _shadow;
        private readonly Border _face;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        private readonly Border _joker = new()
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
        };
        private readonly Border _captionOverlay;
        private readonly TextBlock _titleText;
        private readonly TextBlock _authorText;
        private readonly Brush _defaultBorderBrush;
        private readonly Brush _hoverBorderBrush;

        private bool _isHovered;
        private int _hoverVersion;

        public Grid Root { get; }
        public Grid VisualCard { get; }
        public DiscoveryItem? Item { get; private set; }
        public RackSlotLayout Layout { get; private set; }

        public Slot(CardHolder owner)
        {
            _owner = owner;
            _defaultBorderBrush = _owner.ResolveBrush("MediaCardStrokeBrush", new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
            _hoverBorderBrush = _owner.ResolveBrush("ControlStrongStrokeColorDefaultBrush", _defaultBorderBrush);

            _joker.Style = (Style)Application.Current.Resources["MediaOverlayBadgeStyle"];
            var overlayForeground = _owner.ResolveBrush("MediaOverlayForegroundBrush", new SolidColorBrush(Colors.White));
            var jokerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            jokerRow.Children.Add(new FontIcon { Glyph = Glyphs.Joker, FontSize = 12, Foreground = overlayForeground });
            jokerRow.Children.Add(new TextBlock
            {
                Text = UiText.Get("Discovery_Joker"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = overlayForeground,
            });
            _joker.Child = jokerRow;

            _titleText = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = overlayForeground,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            _authorText = new TextBlock
            {
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromArgb(204, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            var captionStack = new StackPanel { Spacing = 1 };
            captionStack.Children.Add(_titleText);
            captionStack.Children.Add(_authorText);

            _captionOverlay = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 12, 8, 6),
                Opacity = 0,
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(208, 0, 0, 0), Offset = 1 },
                    },
                },
                Child = captionStack,
            };

            var faceContent = new Grid();
            faceContent.Children.Add(_image);
            faceContent.Children.Add(_joker);
            faceContent.Children.Add(_captionOverlay);

            _shadow = new Border
            {
                Margin = new Thickness(0, 3, 0, -3),
                CornerRadius = new CornerRadius(UiMetrics.HolderCardCorner),
                Background = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0)),
                IsHitTestVisible = false,
            };

            _face = new Border
            {
                CornerRadius = new CornerRadius(UiMetrics.HolderCardCorner),
                Background = _owner.ResolveBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Color.FromArgb(255, 42, 42, 42))),
                BorderBrush = _defaultBorderBrush,
                BorderThickness = new Thickness(1),
                Child = faceContent,
            };

            VisualCard = new Grid { IsHitTestVisible = false };
            VisualCard.Children.Add(_shadow);
            VisualCard.Children.Add(_face);

            // Root stays stationary at the resting canvas rect to avoid pointer bounce flicker.
            Root = new Grid
            {
                IsTabStop = true,
                UseSystemFocusVisuals = true,
                Background = new SolidColorBrush(Colors.Transparent),
            };
            Root.Children.Add(VisualCard);

            Root.PointerEntered += (_, _) => SetHovered(true);
            Root.PointerExited += (_, _) => { if (Root.FocusState != FocusState.Keyboard) SetHovered(false); };
            Root.GotFocus += (_, _) => { if (Root.FocusState == FocusState.Keyboard) SetHovered(true); };
            Root.LostFocus += (_, _) => SetHovered(false);
            Root.Tapped += (_, e) => { e.Handled = true; Invoke(); };
            Root.KeyDown += (_, e) =>
            {
                if (e.Key is VirtualKey.Enter or VirtualKey.Space)
                {
                    e.Handled = true;
                    Invoke();
                }
            };
        }

        public void Bind(DiscoveryItem item)
        {
            if (Item?.Card is { } old && !ReferenceEquals(old, item.Card))
                old.PropertyChanged -= Card_Changed;
            if (!ReferenceEquals(Item?.Card, item.Card))
                item.Card.PropertyChanged += Card_Changed;

            Item = item;
            _image.Source = LibraryBrowser.Thumbnail(item.Card.ThumbnailUri);
            _joker.Visibility = item.IsJoker ? Visibility.Visible : Visibility.Collapsed;
            _titleText.Text = item.Card.FileName;
            _authorText.Text = item.Card.Author?.Name ?? "";
            _authorText.Visibility = string.IsNullOrWhiteSpace(_authorText.Text) ? Visibility.Collapsed : Visibility.Visible;

            AutomationProperties.SetName(Root, item.Card.FileName);
            ToolTipService.SetToolTip(Root, item.Card.FileName);
        }

        public void Detach()
        {
            if (Item?.Card is { } card)
                card.PropertyChanged -= Card_Changed;
        }

        private void Card_Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CardBase.ThumbnailUri) && Item is { } item)
                _image.Source = LibraryBrowser.Thumbnail(item.Card.ThumbnailUri);
            else if (e.PropertyName == nameof(SceneCard.Author) && Item is { } current)
            {
                _authorText.Text = current.Card.Author?.Name ?? "";
                _authorText.Visibility = string.IsNullOrWhiteSpace(_authorText.Text) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        public void Place(RackSlotLayout layout)
        {
            Layout = layout;
            Root.Width = layout.Width;
            Root.Height = layout.Height;
            VisualCard.Width = layout.Width;
            VisualCard.Height = layout.Height;
            Canvas.SetLeft(Root, layout.X);
            Canvas.SetTop(Root, layout.Y);

            var visual = ElementCompositionPreview.GetElementVisual(VisualCard);
            visual.CenterPoint = new Vector3((float)(layout.Width / 2.0), (float)(layout.Height * 0.72), 0f);
            if (!_isHovered && !ReferenceEquals(_owner._drawnSlot, this))
            {
                Canvas.SetZIndex(Root, layout.ZIndex);
                visual.RotationAngleInDegrees = (float)layout.AngleDegrees;
            }
        }

        public void PrepareForTransition()
        {
            _isHovered = false;
            _hoverVersion++;
            _face.BorderBrush = _defaultBorderBrush;
            _shadow.Background = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));
            _captionOverlay.Opacity = 0;
        }

        public void SetDimmed(bool dimmed)
        {
            ElementCompositionPreview.GetElementVisual(VisualCard).Opacity = dimmed ? 0.55f : 1f;
        }

        public void DrawOut(Action onReady)
        {
            _hoverVersion++;
            _isHovered = true;
            _face.BorderBrush = _hoverBorderBrush;
            _captionOverlay.Opacity = 0;
            Canvas.SetZIndex(Root, CardRackLayout.LiftedZ);
            var rise = (float)(Layout.Height * UiMetrics.HolderDrawOutLift);
            CardMotion.DrawOutCard(VisualCard, rise, UiMetrics.HolderDrawOutScale, onReady);
        }

        public void RestoreRestPose()
        {
            _hoverVersion++;
            _isHovered = false;
            _face.BorderBrush = _defaultBorderBrush;
            _shadow.Background = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));
            _captionOverlay.Opacity = 0;
            Canvas.SetZIndex(Root, Layout.ZIndex);
            CardMotion.ApplyRestPose(VisualCard, (float)Layout.AngleDegrees, opacity: 1f);
        }

        private void SetHovered(bool hovered)
        {
            if (ReferenceEquals(_owner._drawnSlot, this)) return;
            _isHovered = hovered;
            var version = ++_hoverVersion;

            _face.BorderBrush = hovered ? _hoverBorderBrush : _defaultBorderBrush;
            _shadow.Background = new SolidColorBrush(Color.FromArgb(hovered ? (byte)96 : (byte)48, 0, 0, 0));
            _captionOverlay.Opacity = hovered ? 1 : 0;

            var rise = (float)(Layout.Height * UiMetrics.HolderLift);
            if (hovered)
            {
                Canvas.SetZIndex(Root, CardRackLayout.LiftedZ);
                CardMotion.HoverCard(VisualCard, true, rise, UiMetrics.HolderHoverScale, (float)Layout.AngleDegrees);
            }
            else
            {
                Canvas.SetZIndex(Root, CardRackLayout.SettlingZ);
                CardMotion.HoverCard(
                    VisualCard,
                    false,
                    rise,
                    UiMetrics.HolderHoverScale,
                    (float)Layout.AngleDegrees,
                    () =>
                    {
                        if (version == _hoverVersion && !_isHovered && !ReferenceEquals(_owner._drawnSlot, this))
                            Canvas.SetZIndex(Root, Layout.ZIndex);
                    });
            }
        }

        private void Invoke()
        {
            if (Item is { } item)
                _owner.CardInvoked?.Invoke(item);
        }
    }
}
