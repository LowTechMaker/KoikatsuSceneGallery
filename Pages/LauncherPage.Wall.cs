using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Pages;

/// <summary>
/// The scene wall: the library's scene cards laid side by side behind the launcher,
/// tilted a little, in staggered rows, filling the window (user request: a wall of
/// scene cards with its own switch). Which cards, and in what order, is the view
/// model's (<see cref="ViewModels.LauncherViewModel.SceneWallPaths"/>); this lays
/// them out and re-flows them when the window changes size.
/// </summary>
public sealed partial class LauncherPage
{
    /// <summary>A scene card's own shape (Studio saves them 320 by 180).</summary>
    private const double WallTileWidth = 256, WallTileHeight = 144, WallGap = 10;

    /// <summary>The tilt, in degrees; the canvas is oversized so the corners stay covered.</summary>
    private const double WallTilt = -8;

    private readonly List<Image> _wallTiles = [];
    private IReadOnlyList<string> _wallPaths = [];
    private readonly Dictionary<string, BitmapImage> _wallPictures = new(StringComparer.OrdinalIgnoreCase);

    private void ApplySceneWall()
    {
        var paths = _viewModel.SceneWallPaths;
        if (paths.Count == 0)
        {
            SceneWallHost.Visibility = Visibility.Collapsed;
            if (_wallPaths.Count == 0) return;
            _wallPaths = [];
            _wallPictures.Clear();
            foreach (var tile in _wallTiles) tile.Source = null;
            return;
        }

        SceneWallHost.Visibility = Visibility.Visible;
        if (!ReferenceEquals(paths, _wallPaths))
        {
            _wallPaths = paths;
            _wallPictures.Clear();
        }
        LayoutSceneWall();
    }

    /// <summary>Places enough tiles to cover the window; fewer cards than tiles repeat in turn.</summary>
    private void LayoutSceneWall()
    {
        if (_wallPaths.Count == 0) return;
        var width = BackdropLayer.ActualWidth;
        var height = BackdropLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;

        // Tilted, the canvas must reach past every corner: its diagonal is enough.
        var side = Math.Sqrt(width * width + height * height) + WallTileWidth * 2;
        SceneWall.Width = side;
        SceneWall.Height = side;
        SceneWall.Margin = new Thickness((width - side) / 2, (height - side) / 2, 0, 0);
        SceneWall.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        SceneWall.RenderTransform = new RotateTransform { Angle = WallTilt };

        var stepX = WallTileWidth + WallGap;
        var stepY = WallTileHeight + WallGap;
        var columns = (int)Math.Ceiling(side / stepX) + 1;
        var rows = (int)Math.Ceiling(side / stepY);
        var needed = columns * rows;

        while (_wallTiles.Count < needed)
        {
            var tile = new Image
            {
                Width = WallTileWidth,
                Height = WallTileHeight,
                Stretch = Stretch.UniformToFill,
            };
            _wallTiles.Add(tile);
            SceneWall.Children.Add(tile);
        }

        var index = 0;
        for (var row = 0; row < rows; row++)
        {
            // Every other row half a tile along, like bricks.
            var shift = row % 2 == 0 ? 0 : -stepX / 2;
            for (var column = 0; column < columns; column++, index++)
            {
                var tile = _wallTiles[index];
                tile.Visibility = Visibility.Visible;
                Canvas.SetLeft(tile, column * stepX + shift);
                Canvas.SetTop(tile, row * stepY);
                tile.Source = Picture(_wallPaths[index % _wallPaths.Count]);
            }
        }
        for (; index < _wallTiles.Count; index++) _wallTiles[index].Visibility = Visibility.Collapsed;
    }

    /// <summary>One decode per card, at tile size: the same card repeated shares it.</summary>
    private BitmapImage Picture(string path)
    {
        if (_wallPictures.TryGetValue(path, out var picture)) return picture;
        picture = new BitmapImage { DecodePixelWidth = (int)WallTileWidth, DecodePixelType = DecodePixelType.Logical };
        try
        {
            picture.UriSource = new Uri(path);
        }
        catch (UriFormatException ex)
        {
            _logger.LogError("Launcher.SceneWall", ex, path);
        }
        _wallPictures[path] = picture;
        return picture;
    }
}
