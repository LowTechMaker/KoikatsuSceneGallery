namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The author picker's list: batch authors first, then the library's, filtered by a
/// query on name or id. Kept away from the flyout so the filtering can be tested.
/// </summary>
internal sealed class ImportAuthorPickerModel(
    Func<IReadOnlyList<SelectableAuthor>> batch,
    Func<IReadOnlyList<SelectableAuthor>> library)
{
    public List<SelectableAuthor> Filter(string? query)
    {
        var result = new List<SelectableAuthor>();
        result.AddRange(batch().Where(author => Matches(author, query)));
        result.AddRange(library().Where(author => Matches(author, query)));
        return result;
    }

    /// <summary>How many of the filtered authors come from the batch; the separator sits after them.</summary>
    public int BatchVisibleCount(string? query) => batch().Count(author => Matches(author, query));

    private static bool Matches(SelectableAuthor author, string? query)
        => string.IsNullOrEmpty(query)
           || author.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
           || author.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
}
