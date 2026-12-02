using System.ComponentModel;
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
/// tilted, in staggered rows (user request: a wall of scene cards with its own switch).
/// Which cards, and in what order, is the view model's
/// (<see cref="ViewModels.LauncherViewModel.SceneWallPaths"/>); this puts them up.
/// </summary>
/// <remarks>
/// Built to stay off the first frame's back (performance phase 1):
/// <list type="bullet">
/// <item>Pictures come only from the gallery's thumbnail pipeline: a card's cached
/// thumbnail when it has one, else a low priority request on the shared scheduler,
/// shown when it lands. The original PNGs (each a full scene file) are never read.</item>
/// <item>Only the tiles that overlap the window once tilted are built
/// (<see cref="SceneWallLayout.VisibleTiles"/>), nearest the middle first.</item>
/// <item>They go up a few per display frame (<see cref="CompositionTarget.Rendering"/>,
/// so at the display's own rate, 60 Hz or 144 Hz), within a time budget, not all in
/// one layout pass.</item>
/// <item>A resize lays the wall out once the size has settled; the one rotation is shared.</item>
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

    private readonly RotateTransform _wallRotation = new() { Angle = WallGeometry.TiltDegrees };
    private readonly Dictionary<(int Row, int Column), WallTileView> _wallMounted = [];
    private readonly Stack<WallTileView> _wallSpare = new();
    private readonly Queue<SceneWallTile> _wallWaiting = new();
    private readonly HashSet<SceneCard> _wallWatched = [];
    private IReadOnlyList<string> _wallPaths = [];
    private SceneCard?[] _wallCards = [];
    // Subscribed to CompositionTarget.Rendering only while tiles are waiting.
    private bool _wallMounting;
    private DispatcherQueueTimer? _wallResizeTimer;

    /// <summary>One tile on the canvas: a dim frame (the placeholder) holding the picture.</summary>
    private sealed class WallTileView(Border frame, Image image)
    {
        public Border Frame { get; } = frame;
        public Image Image { get; } = image;
        public int CardIndex { get; set; } = -1;
    }

    /// <summary>The view model's wall changed (or the page came back): puts it up, or takes it down.</summary>
    private void ApplySceneWall()
    {
        var paths = _viewModel.SceneWallPaths;
        if (paths.Count == 0)
        {
            SceneWallHost.Visibility = Visibility.Collapsed;
            if (_wallPaths.Count > 0) ClearSceneWall();
            return;
        }

        SceneWallHost.Visibility = Visibility.Visible;
        if (!ReferenceEquals(paths, _wallPaths))
        {
            ClearSceneWall();
            _wallPaths = paths;
            RebindSceneWallCards();
        }
        LayoutSceneWall();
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
    /// Works out which tiles the window shows, takes away the ones it no longer shows,
    /// and queues the missing ones to go up a few at a time.
    /// </summary>
    private void LayoutSceneWall()
    {
        if (_wallPaths.Count == 0) return;
        var width = BackdropLayer.ActualWidth;
        var height = BackdropLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;

        // The canvas's origin is the window's middle; the wall turns about it.
        SceneWall.Margin = new Thickness(width / 2, height / 2, 0, 0);
        if (!ReferenceEquals(SceneWall.RenderTransform, _wallRotation)) SceneWall.RenderTransform = _wallRotation;

        var visible = SceneWallLayout.VisibleTiles(width, height, WallGeometry);
        var keep = new HashSet<(int, int)>(visible.Select(tile => (tile.Row, tile.Column)));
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
        foreach (var tile in visible)
        {
            if (_wallMounted.TryGetValue((tile.Row, tile.Column), out var mounted))
            {
                // Back from another page: a tile still waiting for its thumbnail asks again.
                if (mounted.Image.Source is null) ShowWallPicture(mounted);
                continue;
            }
            _wallWaiting.Enqueue(tile);
        }
        if (_wallWaiting.Count == 0) return;

        MountWaitingTiles();
        if (_wallWaiting.Count > 0) StartWallMounting();
    }

    private void StartWallMounting()
    {
        if (_wallMounting) return;
        _wallMounting = true;
        CompositionTarget.Rendering += WallMountFrame;
    }

    private void StopWallMounting()
    {
        if (!_wallMounting) return;
        _wallMounting = false;
        CompositionTarget.Rendering -= WallMountFrame;
    }

    private void WallMountFrame(object? sender, object e) => MountWaitingTiles();

    private void MountWaitingTiles()
    {
        if (!_onPage || _wallPaths.Count == 0)
        {
            _wallWaiting.Clear();
            StopWallMounting();
            return;
        }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var i = 0;
             WallFrameBudget.ShouldContinue(i, System.Diagnostics.Stopwatch.GetElapsedTime(started))
                && _wallWaiting.TryDequeue(out var tile);
             i++)
        {
            var view = _wallSpare.Count > 0 ? _wallSpare.Pop() : NewWallTile();
            Canvas.SetLeft(view.Frame, tile.X);
            Canvas.SetTop(view.Frame, tile.Y);
            view.Frame.Visibility = Visibility.Visible;
            view.CardIndex = SceneWallLayout.CardIndex(tile.Row, tile.Column, _wallPaths.Count);
            _wallMounted[(tile.Row, tile.Column)] = view;
            ShowWallPicture(view);
        }
        if (_wallWaiting.Count == 0) StopWallMounting();
    }

    private WallTileView NewWallTile()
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
        SceneWall.Children.Add(frame);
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

    /// <summary>Leaving the page: no timer, no queued tile, no watched card outlives it. The tiles stay for the next visit.</summary>
    private void StopSceneWall()
    {
        StopWallMounting();
        _wallResizeTimer?.Stop();
        _wallWaiting.Clear();
        UnwatchWallCards();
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
