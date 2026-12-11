using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The import workspace's shared state: the flat card list, the matched / fetch-failed /
/// unknown groups built from it, and the observers that keep those groups in step.
/// Placement only; counters, the review projection and import execution stay in the view
/// models that compose it.
/// </summary>
internal sealed class ImportBoard : IDisposable
{
    private readonly Func<bool> _useVisualSimilarity;
    private readonly Func<IReadOnlyList<ImportItem>, List<List<ImportItem>>> _groupByVisualSimilarity;
    private readonly Action<ImportItem> _rememberBaseline;
    private readonly Action<string, string, string?> _addBatchAuthorIfLoaded;
    private readonly Action _ensureAuthorsLoaded;

    private readonly CollectionItemObserver<ImportItem> _itemsObserver;
    private readonly CollectionItemObserver<ImportArtworkGroup> _fetchFailedObserver;
    private readonly CollectionItemObserver<ImportUnknownGroup> _unknownObserver;
    private readonly List<ImportItem> _pendingUnknownItems = [];
    private int _unknownGroupCounter;

    public ImportBoard(
        Func<bool> useVisualSimilarity,
        Func<IReadOnlyList<ImportItem>, List<List<ImportItem>>> groupByVisualSimilarity,
        Action<ImportItem> rememberBaseline,
        Action<string, string, string?> addBatchAuthorIfLoaded,
        Action ensureAuthorsLoaded)
    {
        _useVisualSimilarity = useVisualSimilarity;
        _groupByVisualSimilarity = groupByVisualSimilarity;
        _rememberBaseline = rememberBaseline;
        _addBatchAuthorIfLoaded = addBatchAuthorIfLoaded;
        _ensureAuthorsLoaded = ensureAuthorsLoaded;

        _itemsObserver = new(Items, OnItemChanged, OnItemsCollectionChanged);
        AnalyzingItems.CollectionChanged += OnAnalyzingItemsChanged;
        _fetchFailedObserver = new(FetchFailedGroups, (_, _) => FetchFailedChanged?.Invoke(), () => FetchFailedChanged?.Invoke());
        _unknownObserver = new(UnknownGroups, (_, _) => UnknownChanged?.Invoke(), () => UnknownChanged?.Invoke());
    }

    /// <summary>Flat collection used by <c>ImportService</c> (source of truth for all items).</summary>
    public ObservableCollection<ImportItem> Items { get; } = [];

    /// <summary>Cards whose artwork id was found but whose post data is still being fetched.</summary>
    public ObservableCollection<ImportItem> AnalyzingItems { get; } = [];

    /// <summary>Matched cards, grouped rating → author → artwork.</summary>
    public ObservableCollection<ImportRatingGroup> MatchedGroups { get; } = [];

    /// <summary>Cards whose artwork id was found but whose fetch returned null, grouped by artwork.</summary>
    public ObservableCollection<ImportArtworkGroup> FetchFailedGroups { get; } = [];

    /// <summary>Cards whose file name matched no provider pattern, grouped for manual assignment.</summary>
    public ObservableCollection<ImportUnknownGroup> UnknownGroups { get; } = [];

    /// <summary>The card list was reset; the owner resets its own counters and review state.</summary>
    public event Action? Reset;

    /// <summary>The card list changed (an item was added or removed).</summary>
    public event Action? ItemsChanged;

    public event Action<ImportItem, PropertyChangedEventArgs>? ItemChanged;
    public event Action? AnalyzingChanged;
    public event Action? FetchFailedChanged;
    public event Action? UnknownChanged;

    public void PlaceNewItem(ImportItem item)
    {
        if (item.ArtworkId is null)
        {
            _rememberBaseline(item);
            _pendingUnknownItems.Add(item);
            return;
        }
        AnalyzingItems.Add(item);
    }

    public void PlaceItemInTree(ImportItem item)
    {
        AnalyzingItems.Remove(item);

        // Find or create the rating group (G < R18 < R18G order)
        var ratingGroup = MatchedGroups.FirstOrDefault(g => g.Rating == item.Rating);
        if (ratingGroup is null)
        {
            ratingGroup = new ImportRatingGroup(item.Rating);
            var insertAt = MatchedGroups.Count(g => (int)g.Rating < (int)item.Rating);
            MatchedGroups.Insert(insertAt, ratingGroup);
        }

        // Find or create the author group
        var providerId = item.ArtworkId?.ProviderId ?? item.AuthorProviderId;
        var authorGroup = ratingGroup.Authors.FirstOrDefault(a =>
            a.AuthorId == item.AuthorId
            && string.Equals(a.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
        if (authorGroup is null)
        {
            authorGroup = new ImportAuthorGroup(item.AuthorName!, item.AuthorId!, providerId);
            ratingGroup.Authors.Add(authorGroup);
            _addBatchAuthorIfLoaded(authorGroup.AuthorName, authorGroup.AuthorId, authorGroup.ProviderId);
        }

        // Find or create the artwork group
        var artworkId = item.ArtworkId?.Id ?? item.FileName;
        var artworkGroup = authorGroup.Artworks.FirstOrDefault(a => a.ArtworkId == artworkId);
        if (artworkGroup is null)
        {
            artworkGroup = new ImportArtworkGroup(item.Title, artworkId);
            authorGroup.Artworks.Add(artworkGroup);
        }

        artworkGroup.Files.Add(item);
    }

    public void MoveFetchFailed(ImportItem item)
    {
        AnalyzingItems.Remove(item);
        _rememberBaseline(item);

        var artworkId = item.ArtworkId!.Id;
        var group = FetchFailedGroups.FirstOrDefault(g => g.ArtworkId == artworkId);
        if (group is null)
        {
            group = new ImportArtworkGroup(null, artworkId);
            var insertAt = FetchFailedGroups.Count(g =>
                string.Compare(g.ArtworkId, artworkId, StringComparison.Ordinal) < 0);
            FetchFailedGroups.Insert(insertAt, group);
        }
        group.Files.Add(item);
        _ensureAuthorsLoaded();
    }

    public void MoveToUnknown(ImportItem item)
    {
        _rememberBaseline(item);
        var group = new ImportUnknownGroup($"Group {++_unknownGroupCounter}", [item]);
        UnknownGroups.Add(group);
        _ensureAuthorsLoaded();
    }

    public void FlushPendingUnknowns()
    {
        if (_pendingUnknownItems.Count == 0) return;

        var items = _pendingUnknownItems.ToList();
        _pendingUnknownItems.Clear();

        // Include existing unknown items so new items can merge into existing groups
        var allUnknownItems = new List<ImportItem>();
        foreach (var existing in UnknownGroups)
            foreach (var file in existing.Files)
                allUnknownItems.Add(file);
        allUnknownItems.AddRange(items);

        // Remove old groups and rebuild from the combined set
        UnknownGroups.Clear();

        AddUnknownGroups(GroupUnknownItems(allUnknownItems));

        if (UnknownGroups.Count > 0)
            _ensureAuthorsLoaded();
    }

    public List<List<ImportItem>> GroupUnknownItems(IReadOnlyList<ImportItem> items) =>
        _useVisualSimilarity()
            ? _groupByVisualSimilarity(items)
            : items.Select(item => new List<ImportItem> { item }).ToList();

    public void AddUnknownGroups(IEnumerable<List<ImportItem>> groups)
    {
        foreach (var groupItems in groups)
        {
            var group = new ImportUnknownGroup($"Group {++_unknownGroupCounter}", groupItems);
            UnknownGroups.Add(group);
        }
    }

    public void RegroupUnknowns()
    {
        if (UnknownGroups.Count == 0) return;

        var allUnknownItems = UnknownGroups.SelectMany(group => group.Files).ToList();
        UnknownGroups.Clear();
        AddUnknownGroups(GroupUnknownItems(allUnknownItems));
    }

    public void RemoveItemFromManualContainers(ImportItem item)
    {
        AnalyzingItems.Remove(item);
        _pendingUnknownItems.Remove(item);
        RemoveItemFromUnknownGroups(item);
        RemoveItemFromFetchFailed(item);
        RemoveItemFromTree(item);
    }

    private void RemoveItemFromUnknownGroups(ImportItem item)
    {
        foreach (var group in UnknownGroups.ToList())
        {
            if (!group.Files.Remove(item)) continue;
            if (group.Files.Count == 0)
                UnknownGroups.Remove(group);
            return;
        }
    }

    private void RemoveItemFromFetchFailed(ImportItem item)
    {
        foreach (var group in FetchFailedGroups.ToList())
        {
            if (!group.Files.Remove(item)) continue;
            if (group.Files.Count == 0)
                FetchFailedGroups.Remove(group);
            return;
        }
    }

    private void RemoveItemFromTree(ImportItem item)
    {
        foreach (var ratingGroup in MatchedGroups.ToList())
        {
            foreach (var authorGroup in ratingGroup.Authors.ToList())
            {
                foreach (var artworkGroup in authorGroup.Artworks.ToList())
                {
                    if (!artworkGroup.Files.Remove(item)) continue;
                    if (artworkGroup.Files.Count == 0)
                        authorGroup.Artworks.Remove(artworkGroup);
                    if (authorGroup.Artworks.Count == 0)
                        ratingGroup.Authors.Remove(authorGroup);
                    if (ratingGroup.Authors.Count == 0)
                        MatchedGroups.Remove(ratingGroup);
                    return;
                }
            }
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ImportItem item) ItemChanged?.Invoke(item, e);
    }

    private void OnItemsCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            foreach (ImportItem item in e.NewItems)
                PlaceNewItem(item);
        }
        else if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            AnalyzingItems.Clear();
            FetchFailedGroups.Clear();
            UnknownGroups.Clear();
            MatchedGroups.Clear();
            _pendingUnknownItems.Clear();
            _unknownGroupCounter = 0;
            Reset?.Invoke();
        }
        ItemsChanged?.Invoke();
    }

    private void OnAnalyzingItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => AnalyzingChanged?.Invoke();

    public void Dispose()
    {
        _itemsObserver.Dispose();
        _fetchFailedObserver.Dispose();
        _unknownObserver.Dispose();
        AnalyzingItems.CollectionChanged -= OnAnalyzingItemsChanged;
    }
}
