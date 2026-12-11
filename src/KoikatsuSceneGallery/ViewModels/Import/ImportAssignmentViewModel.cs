using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginSdk;
using CommunityToolkit.Mvvm.Input;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// Manual identification of the cards the automatic pass could not place: the author list,
/// assignment to the unknown / fetch-failed groups, the undo history and reverse image search.
/// </summary>
internal sealed partial class ImportAssignmentViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly ImportArtworkAssignment _artworkAssignment;
    private readonly ImportBoard _board;
    private readonly ObservableCollection<ImportItem> _items;
    private readonly ImportReviewViewModel _review;
    private readonly DispatcherQueue _dispatcher;
    private readonly IAppLogger _logger;
    private readonly Func<bool> _isReviewWorkspaceEnabled;
    private readonly Action<ImportItem> _placeItemInTree;
    private readonly Action<ImportItem> _removeItemFromManualContainers;
    private readonly Func<Task> _reResolveDestinations;
    private readonly Action _updateCounts;

    /// <summary>Authors available for manual assignment, split for grouped display.</summary>
    public ObservableCollection<SelectableAuthor> BatchAuthors { get; } = [];
    public ObservableCollection<SelectableAuthor> LibraryAuthors { get; } = [];
    private bool _authorsLoaded;

    private readonly ImportManualAssignmentHistory _manualHistory = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedUnknownItems))]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchAuthorIdToUnknownCommand))]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchArtworkIdToUnknownCommand))]
    public partial int SelectedUnknownCount { get; set; }

    public bool HasSelectedUnknownItems => SelectedUnknownCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFetchFailedGroups))]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchAuthorIdToFetchFailedCommand))]
    public partial int SelectedFetchFailedCount { get; set; }

    public bool HasSelectedFetchFailedGroups => SelectedFetchFailedCount > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchAuthorIdToUnknownCommand))]
    public partial string? BatchManualAuthorId { get; set; }

    public string? BatchManualAuthorProviderId { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchArtworkIdToUnknownCommand))]
    public partial string? BatchManualArtworkId { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AssignBatchAuthorIdToFetchFailedCommand))]
    public partial string? BatchFetchFailedAuthorId { get; set; }

    public string? BatchFetchFailedAuthorProviderId { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoManualAssignmentCommand))]
    public partial bool CanUndoManualAssignment { get; set; }

    internal ImportAssignmentViewModel(
        ImportService importService,
        ImportArtworkAssignment artworkAssignment,
        ImportBoard board,
        ObservableCollection<ImportItem> items,
        ImportReviewViewModel review,
        DispatcherQueue dispatcher,
        IAppLogger logger,
        Func<bool> isReviewWorkspaceEnabled,
        Action<ImportItem> placeItemInTree,
        Action<ImportItem> removeItemFromManualContainers,
        Func<Task> reResolveDestinations,
        Action updateCounts)
    {
        _importService = importService;
        _artworkAssignment = artworkAssignment;
        _board = board;
        _items = items;
        _review = review;
        _dispatcher = dispatcher;
        _logger = logger;
        _isReviewWorkspaceEnabled = isReviewWorkspaceEnabled;
        _placeItemInTree = placeItemInTree;
        _removeItemFromManualContainers = removeItemFromManualContainers;
        _reResolveDestinations = reResolveDestinations;
        _updateCounts = updateCounts;
    }

    /// <summary>Clears the authors, the selection, the batch inputs and the undo history.</summary>
    internal void Reset()
    {
        BatchAuthors.Clear();
        LibraryAuthors.Clear();
        SelectedUnknownCount = 0;
        SelectedFetchFailedCount = 0;
        BatchManualAuthorId = null;
        BatchManualArtworkId = null;
        BatchFetchFailedAuthorId = null;
        BatchManualAuthorProviderId = null;
        BatchFetchFailedAuthorProviderId = null;
        _manualHistory.Clear();
        CanUndoManualAssignment = false;
        _authorsLoaded = false;
    }

    internal void RememberBaseline(ImportItem item) => _manualHistory.RememberBaseline(item);

    internal void ClearHistory()
    {
        _manualHistory.Clear();
        CanUndoManualAssignment = false;
    }

    internal void RetainUndo(IEnumerable<ImportItem> remainingItems) =>
        CanUndoManualAssignment = _manualHistory.RetainOnly(remainingItems);

    internal void Capture(ManualAssignmentSource source, IReadOnlyList<ImportItem> items)
    {
        _manualHistory.Capture(source, items);
        CanUndoManualAssignment = true;
    }

    internal void UpdateSelectionCounts()
    {
        SelectedFetchFailedCount = _board.FetchFailedGroups.Count(g => g.IsSelected);
        SelectedUnknownCount = _board.UnknownGroups.Count(g => g.IsSelected);
    }

    internal void EnsureAuthorsLoaded()
    {
        if (_authorsLoaded) return;
        _authorsLoaded = true;
        LoadAvailableAuthorsAsync().Observe(_logger, "Import.LoadAvailableAuthors");
    }

    internal string? ResolveAuthorName(string authorId) => ResolveAuthor(authorId).Name;

    internal (string Name, string? ProviderId) ResolveAuthor(string authorId, string? preferredProviderId = null)
    {
        var id = authorId.Trim();
        var matches = BatchAuthors
            .Concat(LibraryAuthors)
            .Where(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (!string.IsNullOrWhiteSpace(preferredProviderId))
        {
            var preferred = matches.FirstOrDefault(a =>
                string.Equals(a.ProviderId, preferredProviderId, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return (preferred.Name, preferred.ProviderId);
        }

        if (matches.Count == 1)
            return (matches[0].Name, matches[0].ProviderId);

        return (matches.FirstOrDefault()?.Name ?? id, null);
    }

    private static string AuthorKey(string? providerId, string authorId)
        => $"{providerId ?? ""}\u001F{authorId}";

    internal async Task<ReverseImageSearchResult?> SearchSauceNaoForFetchFailedGroupAsync(
        ImportArtworkGroup group,
        CancellationToken ct) =>
        await SearchSauceNaoForFilesAsync(group.Files, ct);

    internal async Task<ReverseImageSearchResult?> SearchSauceNaoForUnknownGroupAsync(
        ImportUnknownGroup group,
        CancellationToken ct) =>
        await SearchSauceNaoForFilesAsync(group.Files, ct);

    internal async Task<ReverseImageSearchResult?> SearchSauceNaoForFilesAsync(
        IReadOnlyList<ImportItem> files,
        CancellationToken ct)
    {
        if (files.Count == 0)
            return null;

        // Reverse image search uploads the file, so it must never run on a
        // locally collected card. Nothing in this workspace sets a local
        // provider id any more — local import lives on its own page, which
        // offers no reverse search at all — so this is defence in depth
        // against a future path that does.
        if (files.All(f => LocalSourceIdentity.IsLocal(f.AuthorProviderId)))
            return null;

        // The key is the plugin's own setting now; the host only needs to
        // know whether the service can run at all.
        if (_importService.ReverseImageSearch is not { IsConfigured: true })
            throw new InvalidOperationException("The reverse image search service is not configured.");

        var result = await _importService.SearchReverseImageAsync(
            files[0].SourceFilePath,
            ct);

        return result is null
            ? null
            : await PreferCurrentProviderAuthorAsync(result, ct);
    }

    private async Task<ReverseImageSearchResult> PreferCurrentProviderAuthorAsync(
        ReverseImageSearchResult result,
        CancellationToken ct)
    {
        if (result.ArtworkId is null)
            return result;

        var authorInfo = await _importService.FetchAuthorInfoAsync(
            new AuthorKey(result.ArtworkId.ProviderId, result.AuthorId),
            forceRefresh: true,
            ct);

        return authorInfo is null
            ? result
            : result with
            {
                AuthorName = authorInfo.Name,
                AuthorId = authorInfo.Key.Id,
            };
    }

    internal async Task ApplySauceNaoResultToFetchFailedGroupAsync(
        ImportArtworkGroup group,
        ReverseImageSearchResult result,
        ContentRating rating)
    {
        var files = group.Files.ToList();
        if (files.Count == 0)
            return;

        Capture(ManualAssignmentSource.FetchFailed, files);

        foreach (var item in files)
            ImportSearchResultAssignment.Apply(item, result, rating, ImportSearchResultAssignmentMode.FetchFailed);

        _board.FetchFailedGroups.Remove(group);

        foreach (var item in files)
            _placeItemInTree(item);

        AddBatchAuthorIfLoaded(result.AuthorName, result.AuthorId, result.ArtworkId?.ProviderId);

        await _reResolveDestinations();
        _updateCounts();
    }

    internal async Task ApplySauceNaoResultToUnknownGroupAsync(
        ImportUnknownGroup group,
        ReverseImageSearchResult result,
        ContentRating rating)
    {
        var files = group.Files.ToList();
        if (files.Count == 0)
            return;

        Capture(ManualAssignmentSource.Unknown, files);

        foreach (var item in files)
            ImportSearchResultAssignment.Apply(item, result, rating, ImportSearchResultAssignmentMode.Unknown);

        _board.UnknownGroups.Remove(group);

        foreach (var item in files)
            _placeItemInTree(item);

        AddBatchAuthorIfLoaded(result.AuthorName, result.AuthorId, result.ArtworkId?.ProviderId);

        await _reResolveDestinations();
        _updateCounts();
    }

    internal void AddBatchAuthorIfLoaded(string authorName, string authorId, string? providerId)
    {
        if (!_authorsLoaded) return;
        var key = AuthorKey(providerId, authorId);
        if (BatchAuthors.Any(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) return;
        var libraryMatch = LibraryAuthors.FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (libraryMatch is not null)
            LibraryAuthors.Remove(libraryMatch);
        BatchAuthors.Add(new SelectableAuthor(authorName, authorId, providerId));
    }

    [RelayCommand]
    public void ToggleAllUnknownSelection()
    {
        bool shouldSelect = SelectedUnknownCount < _board.UnknownGroups.Count;
        foreach (var group in _board.UnknownGroups)
            group.IsSelected = shouldSelect;

        UpdateSelectedUnknownCount();
    }

    [RelayCommand]
    public void ToggleAllFetchFailedSelection()
    {
        bool shouldSelect = SelectedFetchFailedCount < _board.FetchFailedGroups.Count;
        foreach (var group in _board.FetchFailedGroups)
            group.IsSelected = shouldSelect;

        UpdateSelectedFetchFailedCount();
    }

    [RelayCommand]
    public void SetBatchRatingForFetchFailed(ContentRating rating)
    {
        foreach (var group in _board.FetchFailedGroups.Where(g => g.IsSelected))
            foreach (var item in group.Files)
                item.Rating = rating;

        _updateCounts();
    }

    [RelayCommand]
    public void SetBatchRatingForUnknown(ContentRating rating)
    {
        foreach (var group in _board.UnknownGroups.Where(g => g.IsSelected))
            foreach (var item in group.Files)
                item.Rating = rating;

        _updateCounts();
    }

    [RelayCommand]
    public async Task AssignAuthorToUnknownGroupAsync(ImportUnknownGroup group)
    {
        if (!group.CanAssignAuthor) return;

        var files = group.Files.ToList();
        Capture(ManualAssignmentSource.Unknown, files);

        var id = group.ManualAuthorId.Trim();
        var author = ResolveAuthor(id, group.ManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, id, author.Name, author.ProviderId, ImportAuthorAssignmentMode.Unknown);

        _board.UnknownGroups.Remove(group);
        foreach (var item in files)
            _placeItemInTree(item);

        await _reResolveDestinations();
        _updateCounts();
    }

    [RelayCommand]
    public async Task AssignArtworkIdToUnknownGroupAsync(ImportUnknownGroup group)
    {
        if (!group.CanAssignArtworkId) return;

        var files = group.Files.ToList();
        Capture(ManualAssignmentSource.Unknown, files);

        _board.UnknownGroups.Remove(group);

        var artworkId = _importService.CreateManualArtworkId(group.ManualArtworkId);

        await _artworkAssignment.ApplyAsync(files, artworkId, _board.AnalyzingItems.Add, CancellationToken.None);

        await _reResolveDestinations();
        _updateCounts();
    }

    internal bool CanAssignBatchAuthorIdToUnknown() =>
        SelectedUnknownCount > 0 && !string.IsNullOrWhiteSpace(BatchManualAuthorId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchAuthorIdToUnknown))]
    public async Task AssignBatchAuthorIdToUnknownAsync()
    {
        var groups = _board.UnknownGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchManualAuthorId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        Capture(ManualAssignmentSource.Unknown, files);

        var id = BatchManualAuthorId.Trim();
        var author = ResolveAuthor(id, BatchManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, id, author.Name, author.ProviderId, ImportAuthorAssignmentMode.Unknown);

        foreach (var group in groups)
            _board.UnknownGroups.Remove(group);

        foreach (var item in files)
            _placeItemInTree(item);

        BatchManualAuthorId = null;
        BatchManualAuthorProviderId = null;

        await _reResolveDestinations();
        _updateCounts();
    }

    internal bool CanAssignBatchArtworkIdToUnknown() =>
        SelectedUnknownCount > 0 && !string.IsNullOrWhiteSpace(BatchManualArtworkId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchArtworkIdToUnknown))]
    public async Task AssignBatchArtworkIdToUnknownAsync()
    {
        var groups = _board.UnknownGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchManualArtworkId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        Capture(ManualAssignmentSource.Unknown, files);

        var artworkId = _importService.CreateManualArtworkId(BatchManualArtworkId);

        foreach (var group in groups)
            _board.UnknownGroups.Remove(group);

        await _artworkAssignment.ApplyAsync(files, artworkId, _board.AnalyzingItems.Add, CancellationToken.None);

        BatchManualArtworkId = null;

        await _reResolveDestinations();
        _updateCounts();
    }

    [RelayCommand]
    public void RemoveUnknownGroup(ImportUnknownGroup group)
    {
        var files = group.Files.ToList();
        _board.UnknownGroups.Remove(group);
        foreach (var item in files)
            _items.Remove(item);
        _updateCounts();
    }

    [RelayCommand]
    public void RemoveUnknownItem(ImportItem item)
    {
        foreach (var group in _board.UnknownGroups.ToList())
        {
            if (!group.Files.Remove(item)) continue;
            if (group.Files.Count == 0)
                _board.UnknownGroups.Remove(group);
            break;
        }
        _items.Remove(item);
        _updateCounts();
    }

    [RelayCommand]
    public async Task AssignAuthorAsync(ImportArtworkGroup group)
    {
        if (!group.CanAssignAuthor) return;

        var files = group.Files.ToList();
        Capture(ManualAssignmentSource.FetchFailed, files);

        var authorId = group.ManualAuthorId.Trim();
        var author = ResolveAuthor(authorId, group.ManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, authorId, author.Name, author.ProviderId, ImportAuthorAssignmentMode.FetchFailedSingle);

        _board.FetchFailedGroups.Remove(group);

        foreach (var item in files)
            _placeItemInTree(item);

        await _reResolveDestinations();
        _updateCounts();
    }

    internal bool CanAssignBatchAuthorIdToFetchFailed() =>
        SelectedFetchFailedCount > 0 && !string.IsNullOrWhiteSpace(BatchFetchFailedAuthorId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchAuthorIdToFetchFailed))]
    public async Task AssignBatchAuthorIdToFetchFailedAsync()
    {
        var groups = _board.FetchFailedGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchFetchFailedAuthorId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        if (files.Count == 0)
            return;

        Capture(ManualAssignmentSource.FetchFailed, files);

        var authorId = BatchFetchFailedAuthorId.Trim();
        var author = ResolveAuthor(authorId, BatchFetchFailedAuthorProviderId);

        ImportAuthorAssignment.Apply(files, authorId, author.Name, author.ProviderId, ImportAuthorAssignmentMode.FetchFailedBatch);

        foreach (var group in groups)
            _board.FetchFailedGroups.Remove(group);

        foreach (var item in files)
            _placeItemInTree(item);

        BatchFetchFailedAuthorId = null;
        BatchFetchFailedAuthorProviderId = null;
        UpdateSelectedFetchFailedCount();

        await _reResolveDestinations();
        _updateCounts();
    }

    [RelayCommand(CanExecute = nameof(CanUndoManualAssignment))]
    public async Task UndoManualAssignmentAsync()
    {
        var undo = _manualHistory.TakeUndo();
        if (undo is null) return;
        CanUndoManualAssignment = false;

        var unknownItems = new List<ImportItem>();
        foreach (var state in undo.Items)
        {
            _removeItemFromManualContainers(state.Item);
            ImportManualAssignmentHistory.Restore(state);

            if (undo.Source == ManualAssignmentSource.FlatReview)
            {
                _removeItemFromManualContainers(state.Item);
                if (!string.IsNullOrWhiteSpace(state.Item.AuthorId)) _placeItemInTree(state.Item);
                else if (state.Item.ArtworkId is not null) _board.MoveFetchFailed(state.Item);
                else unknownItems.Add(state.Item);
            }
            else if (undo.Source == ManualAssignmentSource.Unknown)
                unknownItems.Add(state.Item);
            else if (undo.Source == ManualAssignmentSource.FetchFailed)
                _board.MoveFetchFailed(state.Item);
        }

        if (unknownItems.Count > 0)
        {
            _board.AddUnknownGroups(_board.GroupUnknownItems(unknownItems));

            if (!_authorsLoaded && _board.UnknownGroups.Count > 0)
            {
                _authorsLoaded = true;
                LoadAvailableAuthorsAsync().Observe(_logger, "Import.RefreshAvailableAuthors");
            }
        }

        await _reResolveDestinations();
        _updateCounts();
        _review.ReviewBatchStatusText = GetLocalizedString("Import_Review_Undone");
    }

    internal void UpdateSelectedUnknownCount() =>
        SelectedUnknownCount = _board.UnknownGroups.Count(g => g.IsSelected);

    internal void UpdateSelectedFetchFailedCount() =>
        SelectedFetchFailedCount = _board.FetchFailedGroups.Count(g => g.IsSelected);

    private async Task LoadAvailableAuthorsAsync()
    {
        try
        {
            var known = await _importService.GetKnownAuthorsAsync(CancellationToken.None);
            _dispatcher.TryEnqueue(() =>
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Batch authors first (from current import)
                foreach (var ratingGroup in _board.MatchedGroups)
                    foreach (var authorGroup in ratingGroup.Authors)
                        if (seen.Add(AuthorKey(authorGroup.ProviderId, authorGroup.AuthorId)))
                            BatchAuthors.Add(new SelectableAuthor(authorGroup.AuthorName, authorGroup.AuthorId, authorGroup.ProviderId));

                // Library authors
                foreach (var (name, id, providerId) in known)
                {
                    if (seen.Add(AuthorKey(providerId, id)))
                        LibraryAuthors.Add(new SelectableAuthor(name, id, providerId));
                }
            });
        }
        catch (Exception ex) { _logger.LogError("Import.LoadAvailableAuthors", ex); }
    }

    private static string GetLocalizedString(string key) => UiText.Get(key);
}
