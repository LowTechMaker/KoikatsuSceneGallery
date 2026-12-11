using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Helpers;

internal sealed class GalleryLayoutEngine
{
    // The tile's margin (half the gap between two pictures) and the inset of the
    // picture inside it. Pictures sit edge to edge with a thin gap, like Google
    // Photos (user request); the tiles used to be cards, 4 px apart, framed.
    // The tile's margin (half the gap between two tiles) and the inset of the
    // picture inside it. Photo mode (file names off): edge to edge, a thin gap,
    // like Google Photos. Card mode (file names on): framed cards with their
    // caption and badges under the picture. Set by the host (SetChrome).
    private double _cardMargin = 1;
    private double _cardInset = 0;
    private double CellOverheadW => _cardMargin * 2;
    private double ContentInsetW => (_cardMargin + _cardInset) * 2;

    /// <summary>Photo mode or card mode: the tile margin and the picture's inset in it.</summary>
    public void SetChrome(double margin, double inset)
    {
        if (_cardMargin == margin && _cardInset == inset) return;
        _cardMargin = margin;
        _cardInset = inset;
        InvalidateAndRefit();
    }
    private const double FilenameReserve = 30;
    private double _baseItemWidth = 240;

    private readonly double _imageRatio;
    private readonly GridView _grid;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Action<int> _setShuffleDisplayCount;
    private readonly SettingsViewModel _settingsViewModel;
    private double? _metadataReserve;

    private int _appliedColumns = -1;
    private double _appliedAvailable = -1;
    private ScrollViewer? _scrollViewer;
    private Action? _onScrollStop;
    private bool _sizeChangedHooked;
    private ItemsWrapGrid? _hookedPanel;
    private ItemsWrapGrid? _appliedPanel;

    public GalleryLayoutEngine(
        double imageRatio,
        GridView grid,
        DispatcherQueue dispatcherQueue,
        Action<int> setShuffleDisplayCount,
        SettingsViewModel settingsViewModel,
        double? metadataReserve = null)
    {
        _imageRatio = imageRatio;
        _grid = grid;
        _dispatcherQueue = dispatcherQueue;
        _setShuffleDisplayCount = setShuffleDisplayCount;
        _settingsViewModel = settingsViewModel;
        _metadataReserve = metadataReserve;
    }

    public void OnLoaded(Action? onScrollStop = null)
    {
        _onScrollStop = onScrollStop;
        if (!_sizeChangedHooked)
        {
            _grid.SizeChanged += (_, _) => ApplyLayout();
            _sizeChangedHooked = true;
        }

        if (_scrollViewer is null && _onScrollStop is not null)
        {
            _scrollViewer = VisualTreeSearch.FindDescendant<ScrollViewer>(_grid);
            if (_scrollViewer is not null)
                _scrollViewer.ViewChanged += (_, ev) =>
                {
                    if (!ev.IsIntermediate)
                        _onScrollStop?.Invoke();
                };
        }

        _dispatcherQueue.TryEnqueue(() =>
        {
            ApplyCacheLength();
            ApplyLayout();
        });
    }

    public double BaseItemWidth
    {
        get => _baseItemWidth;
        set
        {
            if (Math.Abs(_baseItemWidth - value) < 0.01)
                return;

            _baseItemWidth = value;
            InvalidateAndRefit();
        }
    }

    public void ApplyCacheLength()
    {
        if (_grid.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            var target = Math.Clamp(_settingsViewModel.CacheLength, 0.5, 40.0);
            if (Math.Abs(panel.CacheLength - target) > 0.001)
                panel.CacheLength = target;
        }
    }

    public void SetMetadataReserve(double height)
    {
        if (_metadataReserve == height) return;
        _metadataReserve = height;
        InvalidateAndRefit();
    }

    /// <remarks>
    /// The items panel can be asked before it has been measured (a library tab
    /// opened for the first time, its cards still arriving). That used to give
    /// up and wait for the grid itself to change size, and meanwhile every tile
    /// took the size of its loading placeholder: a field of tiny icons for a
    /// few seconds (user report). Now the grid's width stands in for the
    /// panel's, a default size is set when neither is known, and the panel's
    /// own first size change applies the real layout.
    /// </remarks>
    public void ApplyLayout()
    {
        if (_grid.ItemsPanelRoot is not ItemsWrapGrid panel)
            return;
        HookPanel(panel);

        double available = panel.ActualWidth > 0 ? panel.ActualWidth : _grid.ActualWidth;
        // A width this small is a transient measure while the page is still
        // being laid out, not a real grid: laid out from it, every tile was
        // ~38 px for seconds (user report, three times). Default-sized tiles
        // until a real width comes (the size-changed hooks call back here).
        if (available < MinRealWidth)
        {
            // Keep an already-applied layout on this same panel during transient zero/narrow
            // measures (e.g. switching back to a cached tab) so ItemsWrapGrid does not re-virtualize
            // a mid-scrolled viewport at provisional sizes.
            if (ReferenceEquals(panel, _appliedPanel)
                && _appliedColumns > 0
                && !double.IsNaN(panel.ItemWidth)
                && !double.IsNaN(panel.ItemHeight))
            {
                return;
            }

            ApplyProvisional(panel, force: true);
            _appliedColumns = -1;
            return;
        }
        int columns = Math.Max(1, (int)Math.Floor(available / (_baseItemWidth + CellOverheadW)));

        // Skipped only when this very panel already has the size: the grid can
        // replace its items panel (a reload), and the new one starts without a
        // size, every tile as small as its placeholder (user report, twice).
        if (columns == _appliedColumns && available == _appliedAvailable
            && ReferenceEquals(panel, _appliedPanel) && !double.IsNaN(panel.ItemWidth))
            return;
        _appliedPanel = panel;
        _appliedColumns = columns;
        _appliedAvailable = available;
        _setShuffleDisplayCount(columns * 2);

        double cellW = Math.Max(1, (available / columns) - 0.5);
        panel.ItemWidth = cellW;
        panel.ItemHeight = Math.Max(1, CellHeight(cellW));
    }

    private double CellHeight(double cellW)
    {
        double imageH = Math.Max(0, cellW - ContentInsetW) * _imageRatio;
        double metadata = _metadataReserve ?? (_settingsViewModel.ShowFileNames ? FilenameReserve : 0);
        return imageH + metadata + (_cardMargin + _cardInset) * 2;
    }

    /// <summary>Narrower than this the panel has not been laid out for real yet.</summary>
    private const double MinRealWidth = 200;

    // Before anything has been measured: tiles of the chosen size, not of their placeholders.
    private void ApplyProvisional(ItemsWrapGrid panel, bool force = false)
    {
        if (!force && !double.IsNaN(panel.ItemWidth)) return;
        double cellW = Math.Max(1, _baseItemWidth + CellOverheadW);
        panel.ItemWidth = cellW;
        panel.ItemHeight = Math.Max(1, CellHeight(cellW));
    }

    private void HookPanel(ItemsWrapGrid panel)
    {
        if (ReferenceEquals(_hookedPanel, panel)) return;
        _hookedPanel = panel;
        panel.SizeChanged += (_, _) => ApplyLayout();
    }

    public void InvalidateAndRefit()
    {
        _appliedColumns = -1;
        ApplyLayout();
    }

    internal double EstimatedTileWidth =>
        _appliedPanel is { ItemWidth: > 0 } p && !double.IsNaN(p.ItemWidth)
            ? p.ItemWidth
            : Math.Max(1, _baseItemWidth + CellOverheadW);

    internal double EstimatedTileHeight =>
        _appliedPanel is { ItemHeight: > 0 } p && !double.IsNaN(p.ItemHeight)
            ? p.ItemHeight
            : Math.Max(1, CellHeight(EstimatedTileWidth));

    public void EnsureLayoutOnFirstContent()
    {
        // Also when the grid has put in a new items panel since the last layout.
        var unsized = _grid.ItemsPanelRoot is ItemsWrapGrid panel
            && (!ReferenceEquals(panel, _appliedPanel) || double.IsNaN(panel.ItemWidth));
        if (_appliedColumns < 0 || unsized)
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                ApplyCacheLength();
                ApplyLayout();
            });
        }
    }

}
