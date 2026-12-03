namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Which platforms' tags the tag cloud page works with. Provider ids are
/// compared ignoring case everywhere, as the page always has.
/// </summary>
public static class TagCloudProviderScope
{
    /// <summary>
    /// The groups the title bar's platform choice allows: all of them for
    /// <see cref="CardOriginSelection.All"/>, otherwise only the chosen
    /// platform's. "No source" names no platform, so it keeps none.
    /// </summary>
    public static IReadOnlyList<TagCloudProviderGroup> Scope(
        IReadOnlyList<TagCloudProviderGroup> groups, CardOriginSelection origin)
        => origin.IsAll
            ? groups
            : [.. groups.Where(group => SameProvider(group.ProviderId, origin.ProviderId))];

    /// <summary>The group for <paramref name="providerId"/>, or null when there is none.</summary>
    public static TagCloudProviderGroup? Find(IEnumerable<TagCloudProviderGroup> groups, string? providerId)
        => groups.FirstOrDefault(group => SameProvider(group.ProviderId, providerId));

    /// <summary>
    /// The index to select when the platform bar is rebuilt: the platform the
    /// cloud already shows, so a rebuild does not jump to another one, else
    /// the first.
    /// </summary>
    public static int IndexToKeep(IReadOnlyList<TagCloudProviderGroup> groups, string? renderedProviderId)
    {
        for (var i = 0; i < groups.Count; i++)
        {
            if (SameProvider(groups[i].ProviderId, renderedProviderId)) return i;
        }
        return 0;
    }

    /// <summary>Whether two provider ids name the same platform.</summary>
    public static bool SameProvider(string? a, string? b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
