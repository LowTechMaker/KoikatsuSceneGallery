namespace KoikatsuSceneGallery.Services;

/// <summary>The scene wall's tile size, gap and tilt.</summary>
public sealed record SceneWallGeometry(double TileWidth, double TileHeight, double Gap, double TiltDegrees)
{
    /// <summary>The launcher's wall: scene cards are 16:9 (Studio saves them 320 by 180).</summary>
    public static SceneWallGeometry Launcher { get; } = new(256, 144, 10, -8);

    public double StepX => TileWidth + Gap;
    public double StepY => TileHeight + Gap;
}

/// <summary>
/// One tile of the wall. <see cref="X"/> and <see cref="Y"/> are its top-left corner
/// in wall space: origin at the centre of the view, before the tilt is applied
/// (the page rotates the whole wall about that origin).
/// </summary>
public readonly record struct SceneWallTile(int Row, int Column, double X, double Y);

/// <summary>
/// Which tiles of the endless, tilted brick wall a view shows. Only those are built:
/// the earlier wall filled a square as large as the view's diagonal, roughly twice
/// the tiles on screen, and created them all in one frame. Pure .NET for tests.
/// </summary>
public static class SceneWallLayout
{
    /// <summary>
    /// The tiles that overlap a <paramref name="viewWidth"/> by <paramref name="viewHeight"/>
    /// view once the wall is tilted, nearest the centre first (so a wall that is put up a
    /// few tiles at a time grows outward from the middle). Exact: the view, a rotated
    /// rectangle in wall space, is tested against each tile on the separating axes.
    /// </summary>
    public static IReadOnlyList<SceneWallTile> VisibleTiles(double viewWidth, double viewHeight, SceneWallGeometry geometry)
    {
        if (viewWidth <= 0 || viewHeight <= 0 || geometry.TileWidth <= 0 || geometry.TileHeight <= 0) return [];

        var angle = geometry.TiltDegrees * Math.PI / 180;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        // The view's corners, taken back into wall space (the inverse rotation).
        var halfW = viewWidth / 2;
        var halfH = viewHeight / 2;
        Span<(double X, double Y)> view =
        [
            ToWall(-halfW, -halfH), ToWall(halfW, -halfH), ToWall(halfW, halfH), ToWall(-halfW, halfH),
        ];
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var (x, y) in view)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }

        var stepX = geometry.StepX;
        var stepY = geometry.StepY;
        var firstRow = (int)Math.Floor((minY + geometry.TileHeight / 2) / stepY) - 1;
        var lastRow = (int)Math.Ceiling((maxY + geometry.TileHeight / 2) / stepY) + 1;
        var firstColumn = (int)Math.Floor((minX + geometry.TileWidth / 2) / stepX) - 1;
        var lastColumn = (int)Math.Ceiling((maxX + geometry.TileWidth / 2) / stepX) + 1;

        // The view's own axes in wall space, the other two separating axes.
        (double X, double Y) axisU = (cos, -sin);
        (double X, double Y) axisV = (sin, cos);
        var (viewMinU, viewMaxU) = Project(view, axisU);
        var (viewMinV, viewMaxV) = Project(view, axisV);

        var tiles = new List<SceneWallTile>();
        Span<(double X, double Y)> corners = stackalloc (double, double)[4];
        for (var row = firstRow; row <= lastRow; row++)
        {
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                var tile = Tile(row, column, geometry);
                var right = tile.X + geometry.TileWidth;
                var bottom = tile.Y + geometry.TileHeight;
                // The wall's axes: the view's bounding box.
                if (right <= minX || tile.X >= maxX || bottom <= minY || tile.Y >= maxY) continue;
                corners[0] = (tile.X, tile.Y);
                corners[1] = (right, tile.Y);
                corners[2] = (right, bottom);
                corners[3] = (tile.X, bottom);
                var (tileMinU, tileMaxU) = Project(corners, axisU);
                if (tileMaxU <= viewMinU || tileMinU >= viewMaxU) continue;
                var (tileMinV, tileMaxV) = Project(corners, axisV);
                if (tileMaxV <= viewMinV || tileMinV >= viewMaxV) continue;
                tiles.Add(tile);
            }
        }

        tiles.Sort((a, b) =>
        {
            var byDistance = CentreDistance(a, geometry).CompareTo(CentreDistance(b, geometry));
            if (byDistance != 0) return byDistance;
            var byRow = a.Row.CompareTo(b.Row);
            return byRow != 0 ? byRow : a.Column.CompareTo(b.Column);
        });
        return tiles;

        (double X, double Y) ToWall(double x, double y) => (x * cos + y * sin, -x * sin + y * cos);
    }

    /// <summary>The tile at <paramref name="row"/>, <paramref name="column"/>: every other row half a tile along, like bricks.</summary>
    public static SceneWallTile Tile(int row, int column, SceneWallGeometry geometry)
    {
        var shift = (row & 1) == 0 ? 0 : geometry.StepX / 2;
        return new SceneWallTile(
            row,
            column,
            column * geometry.StepX + shift - geometry.TileWidth / 2,
            row * geometry.StepY - geometry.TileHeight / 2);
    }

    /// <summary>
    /// Which of <paramref name="count"/> cards a tile shows. Fixed by the tile's place,
    /// so a resize that brings tiles in or out never reshuffles the ones that stay; the
    /// row stride keeps a card from lining up with itself in the next row.
    /// </summary>
    public static int CardIndex(int row, int column, int count)
    {
        if (count <= 0) return -1;
        var index = ((long)row * 7 + column) % count;
        return (int)(index < 0 ? index + count : index);
    }

    private static double CentreDistance(SceneWallTile tile, SceneWallGeometry geometry)
    {
        var x = tile.X + geometry.TileWidth / 2;
        var y = tile.Y + geometry.TileHeight / 2;
        return x * x + y * y;
    }

    private static (double Min, double Max) Project(ReadOnlySpan<(double X, double Y)> points, (double X, double Y) axis)
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var (x, y) in points)
        {
            var value = x * axis.X + y * axis.Y;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        return (min, max);
    }
}
