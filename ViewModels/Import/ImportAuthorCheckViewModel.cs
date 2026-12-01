using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Xaml;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// Checking an author's posts against the cards in the list: parse the address,
/// walk the author's posts and apply the ones that list a dropped card.
/// </summary>
internal sealed partial class ImportAuthorCheckViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly CapabilityRegistry _capabilities;
    private readonly ImportLinkMatchViewModel _linkMatch;
    private readonly ImportReviewEditService _reviewEditService;
    private readonly ImportReviewViewModel _review;
    private readonly ObservableCollection<ImportItem> _items;
    private readonly IAppLogger _logger;
    private readonly Func<bool> _isReviewWorkspaceEnabled;
    private readonly Action<bool> _setResolvingReview;
    private readonly Action<ManualAssignmentSource, IReadOnlyList<ImportItem>> _captureUndo;
    private readonly Action<ImportItem> _removeItemFromManualContainers;
    private readonly Action<ImportItem> _placeItemInTree;
    private readonly Func<Task> _reResolveDestinations;
    private readonly Action _updateCounts;
    private readonly Action _reconcileReview;

    internal ImportAuthorCheckViewModel(
        ImportService importService,
        CapabilityRegistry capabilities,
        ImportLinkMatchViewModel linkMatch,
        ImportReviewEditService reviewEditService,
        ImportReviewViewModel review,
        ObservableCollection<ImportItem> items,
        IAppLogger logger,
        Func<bool> isReviewWorkspaceEnabled,
        Action<bool> setResolvingReview,
        Action<ManualAssignmentSource, IReadOnlyList<ImportItem>> captureUndo,
        Action<ImportItem> removeItemFromManualContainers,
        Action<ImportItem> placeItemInTree,
        Func<Task> reResolveDestinations,
        Action updateCounts,
        Action reconcileReview)
    {
        _importService = importService;
        _capabilities = capabilities;
        _linkMatch = linkMatch;
        _reviewEditService = reviewEditService;
        _review = review;
        _items = items;
        _logger = logger;
        _isReviewWorkspaceEnabled = isReviewWorkspaceEnabled;
        _setResolvingReview = setResolvingReview;
        _captureUndo = captureUndo;
        _removeItemFromManualContainers = removeItemFromManualContainers;
        _placeItemInTree = placeItemInTree;
        _reResolveDestinations = reResolveDestinations;
        _updateCounts = updateCounts;
        _reconcileReview = reconcileReview;
    }

    /// <summary>Whether an author check can work: something lists an author's posts and something reads their links.</summary>
    public bool CanCheckAuthors => _capabilities.All<IAuthorPostSource>().Count > 0 && _linkMatch.HasInspectors;
    public Visibility AuthorCheckVisibility => CanCheckAuthors ? Visibility.Visible : Visibility.Collapsed;

    public bool HasReviewCards => _items.Count > 0;

    /// <summary>File names of every card in the list, for the author check.</summary>
    public IReadOnlyList<string> ReviewCardNames => _items.Select(item => item.FileName).ToList();

    /// <summary>The author an address points at, or null when it is not an author page of any installed platform.</summary>
    public AuthorKey? TryParseAuthorUrl(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var lister in _capabilities.All<IAuthorPostSource>())
        {
            try { if (lister.TryParseAuthorUrl(value) is { } key) return key; }
            catch (Exception ex) { _logger.LogError("Import.AuthorUrl", ex); }
        }
        return null;
    }

    internal async Task<AuthorCheckResult> CheckAuthorPostsAsync(
        AuthorKey author, IProgress<AuthorCheckProgress> progress, CancellationToken ct)
    {
        var cards = ReviewCardNames; // taken before the first await, while still on the UI thread
        var lister = _capabilities.ForProvider<IAuthorPostSource>(author.ProviderId);
        if (lister is null)
            return new AuthorCheckResult(AuthorCheckStatus.ListFailed, 0, 0, 0, 0, [], cards);

        var libraryHas = await _linkMatch.GetLibraryLookupAsync(ct);
        var checker = new AuthorPostChecker(
            lister.ListPostsAsync,
            (id, token) => _importService.FetchArtworkInfoAsync(id, token),
            (description, token) => _linkMatch.InspectPostLinksAsync(description, token));
        return await checker.CheckAsync(author, cards, libraryHas, progress, ct);
    }

    /// <summary>
    /// Fetches each post an author check found and applies it to the dropped cards that post
    /// lists: the same thing the post-address box does for the selected cards, for every post
    /// of the check at once. Returns how many cards and how many posts were applied.
    /// </summary>
    internal async Task<(int Cards, int Posts)> ApplyAuthorCheckAsync(IReadOnlyList<AuthorPostCheckEntry> entries)
    {
        if (!_isReviewWorkspaceEnabled() || entries.Count == 0) return (0, 0);

        _setResolvingReview(true);
        _review.ReviewBatchStatusText = GetLocalizedString("Import_Review_Working");
        int cards = 0, posts = 0;
        try
        {
            foreach (var entry in entries)
            {
                // Only the cards this post owns: one that a more specific post also lists goes there,
                // not to the post that links the whole archive.
                var names = new HashSet<string>(entry.ClaimedCards ?? [], StringComparer.OrdinalIgnoreCase);
                if (names.Count == 0) continue;
                var items = _items
                    .Where(item => !item.IsAlreadyInLibrary && names.Contains(item.FileName))
                    .ToList();
                if (items.Count == 0) continue;

                var request = new ImportReviewEditRequest(
                    true, false, false, entry.Post.Id, entry.Post.ProviderId, null, null, 0);
                if (ImportReviewEditService.Validate(request) != ImportReviewEditStatus.Ready) continue;

                var prepared = await _reviewEditService.PrepareAsync(request, CancellationToken.None);
                if (prepared.Status != ImportReviewEditStatus.Ready) continue;

                _captureUndo(ManualAssignmentSource.FlatReview, items);
                var applied = 0;
                foreach (var item in items)
                {
                    if (!prepared.Edit!.Apply(item)) continue;
                    _removeItemFromManualContainers(item);
                    item.ErrorMessage = null;
                    item.Status = ImportItemStatus.ReadyToImport;
                    _placeItemInTree(item);
                    applied++;
                }
                if (applied > 0) { cards += applied; posts++; }
            }

            await _reResolveDestinations();
            _updateCounts();
            _review.Workspace.SetSelection(_ => false);
            _review.ReviewBatchStatusText = GetLocalizedString("Import_Review_BatchApplied");
            _reconcileReview();
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.AuthorCheckApply", ex);
            _review.ReviewBatchStatusText = GetLocalizedString("Import_Review_ActionFailed");
            throw;
        }
        finally { _setResolvingReview(false); }
        return (cards, posts);
    }

    private static string GetLocalizedString(string key) => UiText.Get(key);
}
