namespace KoikatsuSceneGallery.Helpers;

/// <summary>One tile of the album loader on a frame: its scale about its centre and its opacity.</summary>
public readonly record struct AlbumTilePose(double Scale, double Opacity);

/// <summary>
/// The album-style loading indicator's motion (user request 2026-12-03): a small grid of
/// rounded tiles that breathe in a wave along the diagonals, each tile growing from
/// 0.65x to full size and from 0.35 to full opacity, once every 0.85 s. Tiles on the
/// same diagonal move together; the wave runs from the top-left corner to the bottom
/// right. Pure .NET for tests; <c>Controls/SwitchAlbumLoadingIndicator</c> draws it.
/// </summary>
public static class AlbumLoadingMotion
{
    /// <summary>One full breath of every tile.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromMilliseconds(850);

    public const double MinScale = 0.65;
    public const double MaxScale = 1.0;
    public const double MinOpacity = 0.35;
    public const double MaxOpacity = 1.0;

    /// <summary>
    /// How far behind the first diagonal the last one breathes, as a share of the period:
    /// enough to read as a wave, less than a whole cycle so the corners never line up.
    /// </summary>
    public const double WaveSpread = 0.5;

    /// <summary>
    /// The tile's place in the wave, 0 for the top-left corner up to <see cref="WaveSpread"/>
    /// for the bottom-right one; tiles on one diagonal (row + column) share it.
    /// </summary>
    public static double Phase(int row, int column, int rows, int columns)
    {
        var diagonals = Math.Max(1, rows + columns - 2);
        var diagonal = Math.Clamp(row, 0, Math.Max(0, rows - 1)) + Math.Clamp(column, 0, Math.Max(0, columns - 1));
        return WaveSpread * diagonal / diagonals;
    }

    /// <summary>The tile at <paramref name="elapsed"/> into the animation.</summary>
    public static AlbumTilePose Sample(int row, int column, int rows, int columns, TimeSpan elapsed)
    {
        var cycle = elapsed.TotalMilliseconds / Period.TotalMilliseconds - Phase(row, column, rows, columns);
        var u = cycle - Math.Floor(cycle);
        // 0 at the start of the tile's own cycle, 1 halfway, back to 0: a smooth breath.
        var breath = 0.5 - 0.5 * Math.Cos(2 * Math.PI * u);
        return Pose(breath);
    }

    /// <summary>
    /// With the system's animations off: still, full size, with the wave frozen as a
    /// gentle brightness gradient along the diagonals so it still reads as the loader.
    /// </summary>
    public static AlbumTilePose Still(int row, int column, int rows, int columns)
    {
        var lead = 1 - Phase(row, column, rows, columns) / WaveSpread;
        return new AlbumTilePose(MaxScale, MinOpacity + (MaxOpacity - MinOpacity) * (0.4 + 0.6 * lead));
    }

    private static AlbumTilePose Pose(double breath)
        => new(MinScale + (MaxScale - MinScale) * breath, MinOpacity + (MaxOpacity - MinOpacity) * breath);
}
