using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace KoikatsuSceneGallery.Controls;

/// <summary>
/// The album-style loading indicator (user request 2026-12-03) for a page's first load,
/// in place of a <see cref="ProgressRing"/>: <see cref="Rows"/> by <see cref="Columns"/>
/// rounded tiles in the accent colour (which follows the theme and the system accent),
/// breathing in a wave along the diagonals (<see cref="AlbumLoadingMotion"/>).
/// </summary>
/// <remarks>
/// It moves only while it is loaded, active, visible and laid out at a real size: the
/// <see cref="CompositionTarget.Rendering"/> hook is added then and removed the moment
/// any of those stops being true (Unloaded, <see cref="IsActive"/> off, Visibility
/// collapsed, or its size going to 0 when a parent hides it). With the system's
/// animations off it shows the still pose instead. Same <c>IsActive</c> as
/// <see cref="ProgressRing"/>, so it drops into the same places.
/// </remarks>
public sealed partial class SwitchAlbumLoadingIndicator : UserControl
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(SwitchAlbumLoadingIndicator),
        new PropertyMetadata(true, (d, _) => ((SwitchAlbumLoadingIndicator)d).UpdateHook()));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(SwitchAlbumLoadingIndicator),
        new PropertyMetadata(3, (d, _) => ((SwitchAlbumLoadingIndicator)d).BuildTiles()));

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(SwitchAlbumLoadingIndicator),
        new PropertyMetadata(3, (d, _) => ((SwitchAlbumLoadingIndicator)d).BuildTiles()));

    private readonly List<(Rectangle Tile, ScaleTransform Scale, int Row, int Column)> _tiles = [];
    private bool _hooked;
    private TimeSpan? _start;

    public SwitchAlbumLoadingIndicator()
    {
        InitializeComponent();
        Width = 40;
        Height = 40;
        AutomationProperties.SetName(this, UiText.Get("Loading_IndicatorName"));
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        BuildTiles();
        Loaded += (_, _) => UpdateHook();
        Unloaded += (_, _) => Unhook();
        SizeChanged += (_, e) =>
        {
            // The gaps grow with the indicator: thin at a status line's 16 px, wider at 56 px.
            var gap = Math.Max(1, Math.Round(Math.Min(e.NewSize.Width, e.NewSize.Height) / 12));
            TileGrid.RowSpacing = gap;
            TileGrid.ColumnSpacing = gap;
            UpdateHook();
        };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateHook());
    }

    /// <summary>Whether it is loading (moving); off, it is not drawn at all.</summary>
    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    /// <summary>Tile rows; 2 or 3 reads best.</summary>
    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    /// <summary>Tile columns; 2 or 3 reads best.</summary>
    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private void BuildTiles()
    {
        if (TileGrid is null) return;
        var rows = Math.Clamp(Rows, 1, 6);
        var columns = Math.Clamp(Columns, 1, 6);
        TileGrid.Children.Clear();
        TileGrid.RowDefinitions.Clear();
        TileGrid.ColumnDefinitions.Clear();
        for (var row = 0; row < rows; row++) TileGrid.RowDefinitions.Add(new RowDefinition());
        for (var column = 0; column < columns; column++) TileGrid.ColumnDefinitions.Add(new ColumnDefinition());
        _tiles.Clear();
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var scale = new ScaleTransform();
                var tile = new Rectangle
                {
                    Style = (Style)Resources["AlbumTileStyle"],
                    RenderTransform = scale,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                };
                Grid.SetRow(tile, row);
                Grid.SetColumn(tile, column);
                TileGrid.Children.Add(tile);
                _tiles.Add((tile, scale, row, column));
            }
        }
        ApplyPoses(null);
        UpdateHook();
    }

    private bool ShouldMove =>
        IsLoaded && IsActive && Visibility == Visibility.Visible && ActualWidth > 0 && ActualHeight > 0
        && CardMotion.AnimationsEnabled;

    /// <summary>Hooks the frame only while it should move; otherwise unhooks and shows the still (or hidden) pose.</summary>
    private void UpdateHook()
    {
        TileGrid.Opacity = IsActive ? 1 : 0;
        if (ShouldMove)
        {
            if (_hooked) return;
            _hooked = true;
            _start = null;
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            Unhook();
            ApplyPoses(null);
        }
    }

    private void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        if (!ShouldMove)
        {
            Unhook();
            ApplyPoses(null);
            return;
        }
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        _start ??= now;
        ApplyPoses(now - _start.Value);
    }

    /// <summary>Each tile's pose at <paramref name="elapsed"/>, or the still pose when null.</summary>
    private void ApplyPoses(TimeSpan? elapsed)
    {
        var rows = TileGrid.RowDefinitions.Count;
        var columns = TileGrid.ColumnDefinitions.Count;
        foreach (var (tile, scale, row, column) in _tiles)
        {
            var pose = elapsed is { } time
                ? AlbumLoadingMotion.Sample(row, column, rows, columns, time)
                : AlbumLoadingMotion.Still(row, column, rows, columns);
            scale.ScaleX = pose.Scale;
            scale.ScaleY = pose.Scale;
            tile.Opacity = pose.Opacity;
        }
    }
}
