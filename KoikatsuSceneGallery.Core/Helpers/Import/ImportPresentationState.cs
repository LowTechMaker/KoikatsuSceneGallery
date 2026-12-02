namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Raw inputs observed by the import workspace, used to compute <see cref="ImportPresentationState"/>
/// without any WinUI dependencies so visibility and enablement rules stay unit-testable in Core.
/// </summary>
public sealed record ImportPresentationInput(
    bool HasItems = false,
    bool IsAnalyzing = false,
    bool IsImporting = false,
    bool IsResolvingReview = false,
    bool IsArtworkLookupPending = false,
    bool HasUnknownItems = false,
    bool IncludeUnidentified = true,
    int ImportableCount = 0,
    int UnidentifiedImportableCount = 0,
    int InstallableModsCount = 0,
    int ReviewItemCount = 0,
    int FilteredReviewItemCount = 0,
    int SelectedReviewCount = 0,
    bool HasActiveRatingFilter = false,
    bool HasReviewBatchStatus = false,
    bool HasLinkMatchText = false,
    bool HasLinkMissingText = false,
    bool HasLinkUnstartedText = false,
    bool HasLinkInLibraryText = false,
    bool CanCheckAuthors = false);

/// <summary>
/// Single source of truth for import page visibility, empty/loading states, and command enablement.
/// Exposes pure boolean/count semantics; XAML converts booleans to <c>Visibility</c> at the UI boundary.
/// </summary>
public sealed record ImportPresentationState(
    bool HasItems,
    bool ShowDropZone,
    bool ShowBoard,
    bool IsIdle,
    bool IsReviewWorkspaceEnabled,
    bool ShowDropPrompt,
    bool ShowDropZoneAnalysisProgress,
    bool ShowAnalysisLoading,
    bool ShowTransactionProgress,
    ImportStep CurrentStep,
    int CardsToImportCount,
    int InstallableModsCount,
    bool CanStartImport,
    bool ShowIncludeUnidentifiedOption,
    bool CanRefreshLibraryIndex,
    bool CanClearWorkspace,
    bool CanEditSubfolderThreshold,
    bool CanOpenAddFilesOverlay,
    bool ShowManualLinkSection,
    bool HasSelectedReviewItems,
    bool CanFetchArtworkForSelection,
    bool ShowSelectionBar,
    bool ShowSelectionPrompt,
    bool ShowAuthorCheckAction,
    bool ShowReviewBatchStatus,
    bool ShowLinkMatchSummary,
    bool ShowLinkMissing,
    bool ShowLinkUnstarted,
    bool ShowLinkInLibrary,
    bool ShowUnknownEmpty,
    bool ShowUnknownLoading,
    bool ShowEmptyReviewWorkspace,
    bool ShowFilteredReviewEmpty,
    bool ShowFlatReviewWorkspace,
    bool ShowReviewFilteredEmpty,
    bool ShowClearRatingFilter)
{
    public static readonly ImportPresentationState Empty = From(new ImportPresentationInput());

    /// <summary>
    /// Computes an immutable presentation snapshot from the current workspace state.
    /// </summary>
    public static ImportPresentationState From(ImportPresentationInput input)
    {
        var hasItems = input.HasItems;
        var isAnalyzing = input.IsAnalyzing;
        var isImporting = input.IsImporting;
        var isIdle = !isAnalyzing && !isImporting;
        var isReviewWorkspaceEnabled = isIdle && !input.IsResolvingReview;

        var importableCount = Math.Max(0, input.ImportableCount);
        var unidentifiedCount = Math.Max(0, input.UnidentifiedImportableCount);
        var cardsToImportCount = input.IncludeUnidentified
            ? importableCount
            : Math.Max(0, importableCount - unidentifiedCount);
        var installableModsCount = Math.Max(0, input.InstallableModsCount);

        var hasSelectedReviewItems = input.SelectedReviewCount > 0;
        var reviewItemCount = Math.Max(0, input.ReviewItemCount);
        var filteredReviewItemCount = Math.Max(0, input.FilteredReviewItemCount);

        return new ImportPresentationState(
            HasItems: hasItems,
            ShowDropZone: !hasItems,
            ShowBoard: hasItems,
            IsIdle: isIdle,
            IsReviewWorkspaceEnabled: isReviewWorkspaceEnabled,
            ShowDropPrompt: !hasItems && isIdle,
            ShowDropZoneAnalysisProgress: !hasItems && isAnalyzing,
            ShowAnalysisLoading: isAnalyzing,
            ShowTransactionProgress: isImporting,
            CurrentStep: ImportPagePolicy.CurrentStep(hasItems, isAnalyzing, isImporting),
            CardsToImportCount: cardsToImportCount,
            InstallableModsCount: installableModsCount,
            CanStartImport: isReviewWorkspaceEnabled && !input.IsArtworkLookupPending
                && (cardsToImportCount > 0 || installableModsCount > 0),
            ShowIncludeUnidentifiedOption: unidentifiedCount > 0,
            CanRefreshLibraryIndex: isIdle,
            CanClearWorkspace: isIdle,
            CanEditSubfolderThreshold: isIdle,
            CanOpenAddFilesOverlay: !isImporting,
            ShowManualLinkSection: hasItems,
            HasSelectedReviewItems: hasSelectedReviewItems,
            CanFetchArtworkForSelection: isReviewWorkspaceEnabled && hasSelectedReviewItems,
            ShowSelectionBar: hasSelectedReviewItems,
            ShowSelectionPrompt: !hasSelectedReviewItems,
            ShowAuthorCheckAction: input.CanCheckAuthors,
            ShowReviewBatchStatus: input.HasReviewBatchStatus,
            ShowLinkMatchSummary: input.HasLinkMatchText,
            ShowLinkMissing: input.HasLinkMissingText,
            ShowLinkUnstarted: input.HasLinkUnstartedText,
            ShowLinkInLibrary: input.HasLinkInLibraryText,
            ShowUnknownEmpty: !isAnalyzing && !input.HasUnknownItems,
            ShowUnknownLoading: isAnalyzing && !input.HasUnknownItems,
            ShowEmptyReviewWorkspace: !isAnalyzing && reviewItemCount == 0,
            ShowFilteredReviewEmpty: !isAnalyzing && reviewItemCount > 0 && filteredReviewItemCount == 0,
            ShowFlatReviewWorkspace: reviewItemCount > 0,
            ShowReviewFilteredEmpty: filteredReviewItemCount == 0,
            ShowClearRatingFilter: input.HasActiveRatingFilter);
    }
}
