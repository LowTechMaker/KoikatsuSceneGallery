namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Estimates the visible item index range for a uniform grid viewport when WinUI
/// layout/virtualization has not yet realized indices after a tab restore.
/// </summary>
public static class ViewportRangeEstimator
{
    public static (int First, int Last) EstimateVisibleRange(
        double verticalOffset,
        double viewportHeight,
        double viewportWidth,
        double itemWidth,
        double itemHeight,
        int itemCount)
    {
        if (itemCount <= 0
            || !double.IsFinite(viewportHeight) || viewportHeight <= 0
            || !double.IsFinite(viewportWidth) || viewportWidth <= 0
            || !double.IsFinite(itemWidth) || itemWidth <= 0
            || !double.IsFinite(itemHeight) || itemHeight <= 0)
        {
            return (-1, -1);
        }

        var columns = Math.Max(1, (int)Math.Floor(viewportWidth / itemWidth));
        var offset = Math.Max(0, double.IsFinite(verticalOffset) ? verticalOffset : 0);
        var firstRow = (int)Math.Floor(offset / itemHeight);
        var lastRow = (int)Math.Floor((offset + viewportHeight) / itemHeight);

        var first = Math.Clamp(firstRow * columns, 0, itemCount - 1);
        var last = Math.Clamp(((lastRow + 1) * columns) - 1, first, itemCount - 1);
        return (first, last);
    }
}
