using System.ComponentModel;
using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The scene wall: the library's scene cards laid side by side behind the launcher,
/// tilted, in staggered rows, on three depth layers (user request 2026-12-03: one-click
/// looks from a flat still wall to a PS2-style floating depth wall). Which cards, and
/// in what order, is the view model's (<see cref="ViewModels.LauncherViewModel.SceneWallPaths"/>);
/// its look is the install's <see cref="SceneWallTuning"/>; where each layer is on a frame
/// is <see cref="SceneWallMotion"/>'s. This puts them up and moves them.
/// </summary>
/// <remarks>
/// Built to stay off the first frame's back (performance phase 1):
/// <list type="bullet">
/// <item>Pictures come only from the gallery's thumbnail pipeline: a card's cached
/// thumbnail when it has one, else a low priority request on the shared scheduler,
/// shown when it lands. The original PNGs (each a full scene file) are never read.</item>
/// <item>Only the tiles that overlap the window once tilted (and, on a layer drawn
/// smaller, once scaled) are built, nearest the middle first.</item>
/// <item>One frame hook (<see cref="CompositionTarget.Rendering"/>, at the display's own
/// rate) does all the per-frame work: it puts waiting tiles up within a time budget,
/// plays the entrance, and moves the three layers (three transforms a frame, never
/// a tile each). It is hooked only while there is such work.</item>
/// <item>A resize lays the wall out once the size has settled.</item>
/// </list>
/// Everything stops in <see cref="StopSceneWall"/> (OnNavigatedFrom): the frame hook, the timer, the
/// tiles still waiting, and the cards it was watching for a thumbnail.
/// </remarks>
public sealed partial class LauncherPage
{
    private static readonly SceneWallGeometry WallGeometry = SceneWallGeometry.Launcher;

    /// <summary>
    /// Tiles put up per display frame: at most a handful, and no more once 2 ms of the
    /// frame are spent (a 144 Hz frame is 6.9 ms; layout and input need the rest).
    /// </summary>
    private static readonly FrameWorkBudget WallFrameBudget = new(MaxItems: 8, Budget: TimeSpan.FromMilliseconds(2));
    private static readonly TimeSpan WallResizeDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>How far past the window a layer's tiles reach, so its drift shows no edge (pixels).</summary>
    private const double WallDriftMargin = 80;

    private readonly RotateTransform _wallRotation = new() { Angle = WallGeometry.TiltDegrees };
    private readonly Canvas[] _wallLayers = new Canvas[SceneWallMotion.LayerCount];
    private readonly CompositeTransform[] _wallLayerTransforms = new CompositeTransform[SceneWallMotion.LayerCount];
    private readonly Dictionary<(int Row, int Column), WallTileView> _wallMounted = [];
    private readonly Stack<WallTileView> _wallSpare = new();
    private readonly Queue<(SceneWallTile Tile, int Layer)> _wallWaiting = new();
    private readonly HashSet<SceneCard> _wallWatched = [];
    private IReadOnlyList<string> _wallPaths = [];
    private SceneCard?[] _wallCards = [];
    private SceneWallTuning _wallTuning = new();
    private DispatcherQueueTimer? _wallResizeTimer;

    // Subscribed to CompositionTarget.Rendering only while there is per-frame work.
    private bool _wallFrameHooked;
    /// <summary>Set by a new visit, so the wall that shows next comes in with its entrance.</summary>
    private bool _wallEntrancePending;
    private bool _wallEntranceRunning;
    private TimeSpan? _wallEntranceStart;
    /// <summary>How far in the entrance is, 0 to 1; kept between frames.</summary>
    private double _wallEntranceProgress = 1;
    /// <summary>The float's clock: the first frame of this visit's wall.</summary>
    private TimeSpan? _wallClockStart;

    /// <summary>One tile on a layer: a dim frame (the placeholder) holding the picture.</summary>
    private sealed class WallTileView(Border frame, Image image)
    {
        public Border Frame { get; } = frame;
        public Image Image { get; } = image;
        public int CardIndex { get; set; } = -1;
        public int Layer { get; set; } = -1;
    }

    /// <summary>The layers' canvases, back to front, inside the tilted wall; made once.</summary>
    private void EnsureWallLayers()
    {
        if (_wallLayers[0] is not null) return;
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            // Scaled about the canvas's origin, which is the window's middle.
            var transform = new CompositeTransform();
            var canvas = new Canvas { RenderTransform = transform };
            _wallLayerTransforms[layer] = transform;
            _wallLayers[layer] = canvas;
            SceneWall.Children.Add(canvas);
        }
    }

    /// <summary>A new visit: the wall comes in with its entrance and the float starts over.</summary>
    private void PrepareSceneWallVisit()
    {
        _wallEntrancePending = true;
        _wallClockStart = null;
    }

    /// <summary>The view model's wall changed (or the page came back): puts it up, or takes it down.</summary>
    private void ApplySceneWall()
    {
        // During a launch the transition owns the wall, and while the game runs it is
        // down; RestoreFromGame puts the then-current wall up.
        if (_stage.Phase != LauncherStagePhase.Idle) return;
        var paths = _viewModel.SceneWallPaths;
        if (paths.Count == 0)
        {
            SceneWallHost.Visibility = Visibility.Collapsed;
            if (_wallPaths.Count > 0) ClearSceneWall();
            return;
        }

        EnsureWallLayers();
        SceneWallHost.Visibility = Visibility.Visible;
        var changed = !ReferenceEquals(paths, _wallPaths);
        if (changed)
        {
            ClearSceneWall();
            _wallPaths = paths;
            RebindSceneWallCards();
        }
        _wallTuning = _viewModel.WallTuning;
        SceneWallDim.Opacity = _wallTuning.Dim;
        if (changed || _wallEntrancePending) StartWallEntrance();
        LayoutSceneWall();
        ApplyWallPoses(null);
        UpdateWallFrameHook();
    }

    /// <summary>The install's wall look changed: the dim, which tiles each layer needs, and the motion.</summary>
    private void ApplySceneWallTuning()
    {
        _wallTuning = _viewModel.WallTuning;
        SceneWallDim.Opacity = _wallTuning.Dim;
        if (_wallPaths.Count == 0 || _stage.Phase != LauncherStagePhase.Idle) return;
        LayoutSceneWall();
        ApplyWallPoses(null);
        UpdateWallFrameHook();
    }

    /// <summary>
    /// Finds the gallery's card for each path. A library reload brings new card objects,
    /// so this runs again then; a path with no card (yet) keeps its placeholder.
    /// </summary>
    private void RebindSceneWallCards()
    {
        if (_wallPaths.Count == 0) return;
        UnwatchWallCards();
        var byPath = new Dictionary<string, SceneCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in _gallery.Cards.OfType<SceneCard>()) byPath.TryAdd(card.FilePath, card);
        _wallCards = [.. _wallPaths.Select(path => byPath.GetValueOrDefault(path))];
        foreach (var view in _wallMounted.Values) ShowWallPicture(view);
    }

    /// <summary>Lays the wall out once a resize has settled (a drag sends many sizes).</summary>
    private void ScheduleSceneWallLayout()
    {
        if (_wallPaths.Count == 0) return;
        if (_wallResizeTimer is null)
        {
            _wallResizeTimer = DispatcherQueue.CreateTimer();
            _wallResizeTimer.IsRepeating = false;
            _wallResizeTimer.Interval = WallResizeDelay;
            _wallResizeTimer.Tick += (_, _) => { if (_onPage) LayoutSceneWall(); };
        }
        _wallResizeTimer.Stop();
        _wallResizeTimer.Start();
    }

    /// <summary>
    /// Works out which tiles the window shows, layer by layer (a layer drawn smaller
    /// needs tiles farther out), takes away the ones it no longer shows, and queues
    /// the missing ones to go up a few at a time, nearest the middle first.
    /// </summary>
    private void LayoutSceneWall()
    {
        // Nothing is put up while the wall is down for a running game.
        if (_wallPaths.Count == 0 || _stage.Phase == LauncherStagePhase.GameRunningHidden) return;
        var width = BackdropLayer.ActualWidth;
        var height = BackdropLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;
        EnsureWallLayers();

        // The canvas's origin is the window's middle; the wall turns about it.
        SceneWall.Margin = new Thickness(width / 2, height / 2, 0, 0);
        if (!ReferenceEquals(SceneWall.RenderTransform, _wallRotation)) SceneWall.RenderTransform = _wallRotation;

        var visible = VisibleWallTiles(width, height, _wallTuning);
        var keep = new HashSet<(int, int)>(visible.Select(entry => (entry.Tile.Row, entry.Tile.Column)));
        foreach (var place in _wallMounted.Keys.Where(place => !keep.Contains(place)).ToList())
        {
            var view = _wallMounted[place];
            _wallMounted.Remove(place);
            view.Frame.Visibility = Visibility.Collapsed;
            view.Image.Source = null;
            view.CardIndex = -1;
            _wallSpare.Push(view);
        }

        _wallWaiting.Clear();
        foreach (var entry in visible)
        {
            if (_wallMounted.TryGetValue((entry.Tile.Row, entry.Tile.Column), out var mounted))
            {
                // Back from another page: a tile still waiting for its thumbnail asks again.
                if (mounted.Image.Source is null) ShowWallPicture(mounted);
                continue;
            }
            _wallWaiting.Enqueue(entry);
        }
        if (_wallWaiting.Count == 0) return;

        MountWaitingTiles();
        UpdateWallFrameHook();
    }

    /// <summary>Each layer's tiles for a view as large as the window seen at that layer's scale, nearest the middle first.</summary>
    private static List<(SceneWallTile Tile, int Layer)> VisibleWallTiles(double width, double height, SceneWallTuning tuning)
    {
        var tiles = new List<(SceneWallTile Tile, int Layer)>();
        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var coverage = SceneWallMotion.CoverageScale(layer, tuning);
            var reach = WallDriftMargin * coverage;
            foreach (var tile in SceneWallLayout.VisibleTiles(width * coverage + reach, height * coverage + reach, WallGeometry))
            {
                if (SceneWallMotion.Layer(tile.Row, tile.Column) == layer) tiles.Add((tile, layer));
            }
        }
        tiles.Sort((a, b) =>
        {
            var byDistance = CentreDistance(a.Tile).CompareTo(CentreDistance(b.Tile));
            if (byDistance != 0) return byDistance;
            var byRow = a.Tile.Row.CompareTo(b.Tile.Row);
            return byRow != 0 ? byRow : a.Tile.Column.CompareTo(b.Tile.Column);
        });
        return tiles;

        static double CentreDistance(SceneWallTile tile)
        {
            var x = tile.X + WallGeometry.TileWidth / 2;
            var y = tile.Y + WallGeometry.TileHeight / 2;
            return x * x + y * y;
        }
    }

    // ------------------------------------------------------------ the frame hook

    private bool WallAnimates => CardMotion.AnimationsEnabled;

    /// <summary>What the layers follow: still when the system turns animations off.</summary>
    private SceneWallTuning EffectiveWallTuning => WallAnimates ? _wallTuning : _wallTuning with { Motion = 0 };

    /// <summary>Only on the launcher at rest: the launch transition has its own frame hook, and a running game gets none.</summary>
    private bool WallNeedsFrames =>
        _onPage && _wallPaths.Count > 0 && _stage.Phase == LauncherStagePhase.Idle
        && (_wallWaiting.Count > 0 || _wallEntranceRunning || SceneWallMotion.Moves(EffectiveWallTuning));

    /// <summary>Hooks the frame while there is per-frame work, and unhooks it the moment there is none.</summary>
    private void UpdateWallFrameHook()
    {
        var needed = WallNeedsFrames;
        if (needed == _wallFrameHooked) return;
        _wallFrameHooked = needed;
        if (needed) CompositionTarget.Rendering += WallFrame;
        else CompositionTarget.Rendering -= WallFrame;
    }

    private void UnhookWallFrame()
    {
        if (!_wallFrameHooked) return;
        _wallFrameHooked = false;
        CompositionTarget.Rendering -= WallFrame;
    }

    private void WallFrame(object? sender, object e)
    {
        if (!_onPage || _wallPaths.Count == 0)
        {
            _wallWaiting.Clear();
            UnhookWallFrame();
            return;
        }
        var now = (e as RenderingEventArgs)?.RenderingTime;
        MountWaitingTiles();
        ApplyWallPoses(now);
        UpdateWallFrameHook();
    }

    private void StartWallEntrance()
    {
        _wallEntrancePending = false;
        _wallEntranceStart = null;
        _wallEntranceRunning = WallAnimates;
        _wallEntranceProgress = _wallEntranceRunning ? 0 : 1;
    }

    /// <summary>
    /// Places the three layers for this frame (<paramref name="now"/> is the frame's
    /// time; null applies the pose without moving any clock) and plays the entrance's
    /// spotlight, which opens from the middle as the layers converge.
    /// </summary>
    private void ApplyWallPoses(TimeSpan? now)
    {
        if (_wallLayers[0] is null) return;
        var tuning = EffectiveWallTuning;

        if (!_wallEntranceRunning)
        {
            _wallEntranceProgress = 1;
        }
        else if (now is { } frame)
        {
            _wallEntranceStart ??= frame;
            _wallEntranceProgress = SceneWallMotion.EntranceProgress(frame - _wallEntranceStart.Value);
            if (_wallEntranceProgress >= 1) _wallEntranceRunning = false;
        }
        var entrance = _wallEntranceProgress;

        var seconds = 0.0;
        if (now is { } time && SceneWallMotion.Moves(tuning))
        {
            _wallClockStart ??= time;
            seconds = (time - _wallClockStart.Value).TotalSeconds;
        }

        for (var layer = 0; layer < SceneWallMotion.LayerCount; layer++)
        {
            var pose = SceneWallMotion.Pose(layer, tuning, seconds, _depthNow.X, _depthNow.Y, entrance);
            // The launch transition flies the layers out past the viewer, the nearest fastest.
            var scale = pose.Scale * _launchFrame.LayerScale(layer);
            var transform = _wallLayerTransforms[layer];
            transform.ScaleX = scale;
            transform.ScaleY = scale;
            transform.TranslateX = pose.OffsetX;
            transform.TranslateY = pose.OffsetY;
            _wallLayers[layer].Opacity = pose.Opacity * _launchFrame.LayerOpacity(layer);
        }

        SceneWallSpotlight.Opacity = 1 - entrance;
        SceneWallSpotlightBrush.RadiusX = 0.3 + 0.9 * entrance;
        SceneWallSpotlightBrush.RadiusY = 0.3 + 0.9 * entrance;
    }

    private void MountWaitingTiles()
    {
        if (!_onPage || _wallPaths.Count == 0)
        {
            _wallWaiting.Clear();
            return;
        }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var i = 0;
             WallFrameBudget.ShouldContinue(i, System.Diagnostics.Stopwatch.GetElapsedTime(started))
                && _wallWaiting.TryDequeue(out var entry);
             i++)
        {
            var (tile, layer) = entry;
            var view = _wallSpare.Count > 0 ? _wallSpare.Pop() : NewWallTile();
            if (view.Layer != layer)
            {
                if (view.Layer >= 0) _wallLayers[view.Layer].Children.Remove(view.Frame);
                _wallLayers[layer].Children.Add(view.Frame);
                view.Layer = layer;
            }
            Canvas.SetLeft(view.Frame, tile.X);
            Canvas.SetTop(view.Frame, tile.Y);
            view.Frame.Visibility = Visibility.Visible;
            view.CardIndex = SceneWallLayout.CardIndex(tile.Row, tile.Column, _wallPaths.Count);
            _wallMounted[(tile.Row, tile.Column)] = view;
            ShowWallPicture(view);
        }
    }

    private static WallTileView NewWallTile()
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        var frame = new Border
        {
            Width = WallGeometry.TileWidth,
            Height = WallGeometry.TileHeight,
            CornerRadius = new CornerRadius(6),
            // The placeholder until the thumbnail is there.
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            Child = image,
        };
        return new WallTileView(frame, image);
    }

    /// <summary>
    /// The tile's card's thumbnail, decoded at tile size and shared by every tile with
    /// the same card. Without one yet, the card is asked for one at low priority and
    /// watched; the tile keeps its placeholder until it lands.
    /// </summary>
    private void ShowWallPicture(WallTileView view)
    {
        var card = view.CardIndex >= 0 && view.CardIndex < _wallCards.Length ? _wallCards[view.CardIndex] : null;
        if (card is null)
        {
            view.Image.Source = null;
            return;
        }
        if (card.ThumbnailPath is { } thumbnail)
        {
            view.Image.Source = WallPicture(thumbnail);
            return;
        }
        view.Image.Source = null;
        if (_wallWatched.Add(card)) card.PropertyChanged += OnWallCardChanged;
        _gallery.RequestThumbnail(card, ThumbnailWorkPriority.Prefetch);
    }

    private BitmapImage? WallPicture(string thumbnailPath) =>
        _bitmapCache.GetOrCreate(
            thumbnailPath,
            (int)WallGeometry.TileWidth,
            DecodePixelType.Logical,
            "Launcher.SceneWall");

    /// <summary>A watched card's thumbnail landed (the gallery sets it on the UI thread).</summary>
    private void OnWallCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CardBase.ThumbnailPath) || sender is not SceneCard card) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnWallCardChanged(sender, e));
            return;
        }
        if (!_onPage || card.ThumbnailPath is null || !_wallWatched.Remove(card)) return;
        card.PropertyChanged -= OnWallCardChanged;
        foreach (var view in _wallMounted.Values)
        {
            if (view.CardIndex >= 0 && view.CardIndex < _wallCards.Length && ReferenceEquals(_wallCards[view.CardIndex], card))
                view.Image.Source = WallPicture(card.ThumbnailPath);
        }
    }

    private void UnwatchWallCards()
    {
        foreach (var card in _wallWatched) card.PropertyChanged -= OnWallCardChanged;
        _wallWatched.Clear();
    }

    /// <summary>
    /// Leaving the page: no frame hook, timer, queued tile or watched card outlives it.
    /// The tiles stay for the next visit; an entrance cut short ends where it settles.
    /// </summary>
    private void StopSceneWall()
    {
        UnhookWallFrame();
        _wallResizeTimer?.Stop();
        _wallWaiting.Clear();
        UnwatchWallCards();
        if (_wallEntranceRunning)
        {
            _wallEntranceRunning = false;
            ApplyWallPoses(null);
        }
    }

    /// <summary>A different wall (or none): every tile back to the spares, every picture let go.</summary>
    private void ClearSceneWall()
    {
        StopSceneWall();
        foreach (var view in _wallMounted.Values)
        {
            view.Frame.Visibility = Visibility.Collapsed;
            view.Image.Source = null;
            view.CardIndex = -1;
            _wallSpare.Push(view);
        }
        _wallMounted.Clear();
        _wallPaths = [];
        _wallCards = [];
    }
}
