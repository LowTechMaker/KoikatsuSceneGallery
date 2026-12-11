using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

public partial class ImportViewModel
{
    [RelayCommand]
    private void SetReviewFilter(string filter) => Review.SetFilter(filter);

    [RelayCommand]
    private void RemoveReviewSelection()
    {
        if (!IsIdle) return;
        var selected = Review.ReviewedItemsView.OfType<ImportItemReviewState>()
            .Where(s => s.IsSelected && s.CanSelect).Select(s => s.Item).ToArray();
        RemoveItemsFromWorkspace(selected);
    }

    [RelayCommand]
    private void RemoveReviewItem(ImportItemReviewState? state)
    {
        if (!IsIdle || state is null || !Items.Contains(state.Item)) return;
        RemoveItemsFromWorkspace([state.Item]);
    }

    public async Task ApplySearchResultToSelectionAsync(IReadOnlyList<ImportItem> selected, ReverseImageSearchResult result, ContentRating rating)
    {
        if (!IsIdle) return;
        var current = selected.Where(Items.Contains).ToList();
        CaptureUndo(ManualAssignmentSource.FlatReview, current);
        foreach (var item in current)
        {
            RemoveItemFromManualContainers(item);
            ImportSearchResultAssignment.Apply(item, result, rating, ImportSearchResultAssignmentMode.FlatReview);
            PlaceItemInTree(item);
        }
        await ReResolveDestinationsAsync(); UpdateCounts();
    }

    private void ReconcileReviewStatesIfVisible() => Review.Reconcile(Items);

    private void ReconcileReviewStates() => Review.Reconcile(Items);

    private void ClearReviewStates()
    {
        ClearLinkMatch();
        Review.Clear();
    }

    private void NotifyReviewWorkspaceState() => Review.NotifyState();

    public void ToggleReviewRow(ImportReviewRow row) => Review.Toggle(row.Items);

    /// <summary>A section or group header's box: selects or clears its cards; for the Mods section, install all or none.</summary>
    public void ToggleReviewHeader(ImportReviewRow row) => Review.ToggleHeader(row);

    public void ToggleReviewCollapsed(ImportReviewRow row) => Review.ToggleCollapsed(row.Section);

    /// <summary>The box above the list: everything selectable, or nothing.</summary>
    public void SelectAllReview(bool select) => Review.SelectAll(select);

    [RelayCommand]
    private async Task FetchReviewArtworkAsync()
    {
        await WaitForLinkMatchAsync();
        await ApplyReviewChangesAsync(true, false, false);
    }

    [RelayCommand]
    private Task ApplyReviewAuthorAsync() => ApplyReviewChangesAsync(false, true, false);

    [RelayCommand]
    private Task ApplyReviewRatingAsync() => ApplyReviewChangesAsync(false, false, true);

    [RelayCommand]
    private Task ApplyReviewBatchOverrideAsync() => ApplyReviewChangesAsync(true, true, true);

    private async Task ApplyReviewChangesAsync(bool applyArtwork, bool applyAuthor, bool applyRating)
    {
        if (!IsReviewWorkspaceEnabled) return;
        var selected = Review.SelectedVisibleReviewItems;
        if (selected.Count == 0) return;

        var request = new ImportReviewEditRequest(applyArtwork, applyAuthor, applyRating,
            LinkMatch.ReviewArtworkId, LinkMatch.ReviewArtworkProviderId, Review.ReviewAuthorId, Review.ReviewAuthorProviderId,
            Review.ReviewRatingOverrideIndex);
        var validation = ImportReviewEditService.Validate(request);
        if (validation != ImportReviewEditStatus.Ready)
        {
            Review.ReviewBatchStatusText = ReviewEditStatusText(validation);
            return;
        }

        IsResolvingReview = true;
        Review.ReviewBatchStatusText = GetLocalizedString("Import_Review_Working");
        try
        {
            var result = await _reviewEditService.PrepareAsync(request, CancellationToken.None);
            if (result.Status != ImportReviewEditStatus.Ready)
            {
                Review.ReviewBatchStatusText = ReviewEditStatusText(result.Status);
                return;
            }

            CaptureUndo(ManualAssignmentSource.FlatReview, selected);
            foreach (var item in selected)
            {
                if (result.Edit!.Apply(item))
                {
                    RemoveItemFromManualContainers(item);
                    item.ErrorMessage = null;
                    item.Status = ImportItemStatus.ReadyToImport;
                    PlaceItemInTree(item);
                }
            }

            await ReResolveDestinationsAsync();
            UpdateCounts();
            Review.Workspace.SetSelection(_ => false); // one recount, not one per selected card
            if (applyAuthor) { Review.ReviewAuthorProviderId = null; Review.ReviewAuthorId = null; }
            if (applyArtwork)
            {
                LinkMatch.KeepMatchOnClear = true;
                try { LinkMatch.ReviewArtworkProviderId = null; LinkMatch.ReviewArtworkId = null; }
                finally { LinkMatch.KeepMatchOnClear = false; }
            }
            if (applyRating) Review.ReviewRatingOverrideIndex = 0;
            Review.ReviewBatchStatusText = GetLocalizedString("Import_Review_BatchApplied");
            ReconcileReviewStatesIfVisible();
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.ReviewEdit", ex);
            Review.ReviewBatchStatusText = GetLocalizedString("Import_Review_ActionFailed");
        }
        finally { IsResolvingReview = false; }
    }

    private static string ReviewEditStatusText(ImportReviewEditStatus status) => GetLocalizedString(status switch
    {
        ImportReviewEditStatus.IdentityPairRequired => "Import_Review_IdentityPairRequired",
        ImportReviewEditStatus.NoChanges => "Import_Review_NoChanges",
        ImportReviewEditStatus.InputUnresolved => "Import_Review_InputUnresolved",
        ImportReviewEditStatus.FetchUnchanged => "Import_Review_FetchUnchanged",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    });
}
