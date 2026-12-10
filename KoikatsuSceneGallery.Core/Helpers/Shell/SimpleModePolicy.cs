namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Which navigation sections simple mode hides, and which page the app opens on
/// when the launcher itself is hidden.
/// </summary>
/// <remarks>
/// The default hidden set matches the six sections simple mode originally hid
/// (<c>discovery</c>, <c>tags</c>, <c>rating</c>, <c>usage</c>, <c>analytics</c>,
/// <c>import</c>), so existing <c>SimpleModeEnabled</c> configs keep identical
/// behaviour when <c>SimpleModeHiddenItems</c> has not been saved yet (<c>null</c>).
/// </remarks>
public static class SimpleModePolicy
{
    /// <summary>All configurable section tags, in navigation-pane order.</summary>
    public static IReadOnlyList<string> AllItems { get; } =
    [
        "home",
        "recommended",
        "authors",
        "discovery",
        "tags",
        "rating",
        "usage",
        "analytics",
        "import",
        "modupdates",
    ];

    /// <summary>The explore-section entries whose visibility controls the explore header.</summary>
    public static IReadOnlyList<string> ExploreItems { get; } =
    [
        "discovery",
        "tags",
        "rating",
        "usage",
        "analytics",
    ];

    /// <summary>The six sections hidden by default when simple mode is enabled.</summary>
    public static IReadOnlyList<string> DefaultHidden { get; } =
    [
        "discovery",
        "tags",
        "rating",
        "usage",
        "analytics",
        "import",
    ];

    private static readonly HashSet<string> AllItemSet = new(AllItems, StringComparer.Ordinal);

    /// <summary>
    /// Normalizes a persisted hidden-item list: <c>null</c> yields <see cref="DefaultHidden"/>;
    /// otherwise unknown tags and duplicates are removed.
    /// </summary>
    public static HashSet<string> Normalize(IEnumerable<string>? items)
    {
        if (items is null)
            return new HashSet<string>(DefaultHidden, StringComparer.Ordinal);

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is not null && AllItemSet.Contains(item))
                result.Add(item);
        }
        return result;
    }

    /// <summary>Returns the hidden tags in canonical pane order for serialization.</summary>
    public static List<string> ToOrderedList(IReadOnlySet<string> hidden)
        => [.. AllItems.Where(hidden.Contains)];

    /// <summary>
    /// Whether <paramref name="tag"/> is hidden by simple mode.
    /// <c>localsources</c> follows <c>authors</c>.
    /// </summary>
    public static bool IsHidden(bool enabled, IReadOnlySet<string> hidden, string tag)
    {
        if (!enabled || string.IsNullOrEmpty(tag))
            return false;

        if (string.Equals(tag, "localsources", StringComparison.Ordinal))
            return hidden.Contains("authors");

        return hidden.Contains(tag);
    }

    /// <summary>
    /// Which section to open at startup (or when leaving a newly hidden launcher):
    /// <c>home</c> if visible, else <c>recommended</c> if visible, else <c>library</c>.
    /// </summary>
    public static string StartPage(bool enabled, IReadOnlySet<string> hidden)
    {
        if (!IsHidden(enabled, hidden, "home"))
            return "home";

        if (!IsHidden(enabled, hidden, "recommended"))
            return "recommended";

        return "library";
    }
}
