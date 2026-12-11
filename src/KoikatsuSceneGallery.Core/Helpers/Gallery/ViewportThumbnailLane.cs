namespace KoikatsuSceneGallery.Helpers;

/// <summary>Which kind of thumbnail request a realized tile makes.</summary>
public enum ViewportThumbnailLane
{
    /// <summary>Only an existing cache file may be read (the viewport is moving).</summary>
    CachedOnly,
    /// <summary>On screen: made or decoded before anything else.</summary>
    Visible,
    /// <summary>Realized but off screen (the grid's cache rows): after everything on screen.</summary>
    Prefetch,
}

/// <summary>
/// Viewport first (user request 2026-12-03): the grid realizes about one and a half
/// screens above and below what shows, and the visible lane runs its work in file
/// path order, so a tile just off screen asking as "visible" could be made before one
/// on screen. Only tiles inside the visible index range ask as visible; the rest
/// prefetch, and while the viewport moves every tile only probes the cache.
/// </summary>
public static class ViewportThumbnailPolicy
{
    /// <summary>
    /// The lane for the tile at <paramref name="index"/>, with the viewport showing
    /// <paramref name="firstVisible"/> to <paramref name="lastVisible"/> (inclusive; a
    /// negative or empty range means it is not known yet, and the tile counts as visible,
    /// as before, rather than wait behind the prefetch).
    /// </summary>
    public static ViewportThumbnailLane Lane(int index, int firstVisible, int lastVisible, bool isScrolling)
    {
        if (isScrolling) return ViewportThumbnailLane.CachedOnly;
        if (firstVisible < 0 || lastVisible < firstVisible) return ViewportThumbnailLane.Visible;
        return index >= firstVisible && index <= lastVisible
            ? ViewportThumbnailLane.Visible
            : ViewportThumbnailLane.Prefetch;
    }
}
