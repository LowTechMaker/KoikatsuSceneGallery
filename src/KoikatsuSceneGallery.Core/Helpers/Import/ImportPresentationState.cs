namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Busy / in-progress operation flags observed by the import workspace.
/// </summary>
public sealed record ImportBusyFlags
{
    public static readonly ImportBusyFlags None = new();

    public bool IsAnalyzing { get; init; }
    public bool IsImporting { get; init; }
    public bool IsResolvingReview { get; init; }
    public bool IsArtworkLookupPending { get; init; }
}

/// <summary>
/// Item counts and unidentified-inclusion settings observed by the import workspace.
/// </summary>
public sealed record ImportWorkspaceCounts
{
    public static readonly ImportWorkspaceCounts Empty = new();

    public bool HasItems { get; init; }
    public bool HasUnknownItems { get; init; }
    public bool IncludeUnidentified { get; init; } = true;
    public int ImportableCount { get; init; }
    public int UnidentifiedImportableCount { get; init; }
    public int InstallableModsCount { get; init; }
}

/// <summary>
/// Review queue counts and filter/batch-status flags observed by the import workspace.
/// </summary>
public sealed record ImportReviewSelectionState
{
    public static readonly ImportReviewSelectionState Empty = new();

    public int ReviewItemCount { get; init; }
    public int FilteredReviewItemCount { get; init; }
    public int SelectedReviewCount { get; init; }
    public bool HasActiveRatingFilter { get; init; }
    public bool HasReviewBatchStatus { get; init; }
}

/// <summary>
/// Link-matching summary banner and author-check flags observed by the import workspace.
/// </summary>
public sealed record ImportLinkBannerFlags
{
    public static readonly ImportLinkBannerFlags None = new();

    public bool HasLinkMatchText { get; init; }
    public bool HasLinkMissingText { get; init; }
    public bool HasLinkUnstartedText { get; init; }
    public bool HasLinkInLibraryText { get; init; }
    public bool CanCheckAuthors { get; init; }
}

/// <summary>
/// Raw inputs observed by the import workspace, grouped into cohesive init-only sub-records so
/// callers cannot misalign positional boolean parameters, and kept free of WinUI dependencies.
/// </summary>
public sealed record ImportPresentationInput
{
    public static readonly ImportPresentationInput Empty = new();

    public ImportBusyFlags Busy { get; init; } = ImportBusyFlags.None;
    public ImportWorkspaceCounts Workspace { get; init; } = ImportWorkspaceCounts.Empty;
    public ImportReviewSelectionState Review { get; init; } = ImportReviewSelectionState.Empty;
    public ImportLinkBannerFlags Links { get; init; } = ImportLinkBannerFlags.None;
}

/// <summary>
/// Single source of truth for import page visibility, empty/loading states, and command enablement.
/// Exposes pure boolean/count semantics; XAML converts booleans to <c>Visibility</c> at the UI boundary.
/// </summary>
public sealed record ImportPresentationState
{
    public required bool HasItems { get; init; }
    public required bool ShowDropZone { get; init; }
    public required bool ShowBoard { get; init; }
    public required bool IsIdle { get; init; }
    public required bool IsReviewWorkspaceEnabled { get; init; }
    public required bool ShowDropPrompt { get; init; }
    public required bool ShowDropZoneAnalysisProgress { get; init; }
    public required bool ShowAnalysisLoading { get; init; }
    public required bool ShowTransactionProgress { get; init; }
    public required ImportStep CurrentStep { get; init; }
    public required int CardsToImportCount { get; init; }
    public required int InstallableModsCount { get; init; }
    public required bool CanStartImport { get; init; }
    public required bool ShowIncludeUnidentifiedOption { get; init; }
    public required bool CanRefreshLibraryIndex { get; init; }
    public required bool CanClearWorkspace { get; init; }
    public required bool CanEditSubfolderThreshold { get; init; }
    public required bool CanOpenAddFilesOverlay { get; init; }
    public required bool ShowManualLinkSection { get; init; }
    public required bool HasSelectedReviewItems { get; init; }
    public required bool CanFetchArtworkForSelection { get; init; }
    public required bool ShowSelectionBar { get; init; }
    public required bool ShowSelectionPrompt { get; init; }
    public required bool ShowAuthorCheckAction { get; init; }
    public required bool ShowReviewBatchStatus { get; init; }
    public required bool ShowLinkMatchSummary { get; init; }
    public required bool ShowLinkMissing { get; init; }
    public required bool ShowLinkUnstarted { get; init; }
    public required bool ShowLinkInLibrary { get; init; }
    public required bool ShowUnknownEmpty { get; init; }
    public required bool ShowUnknownLoading { get; init; }
    public required bool ShowEmptyReviewWorkspace { get; init; }
    public required bool ShowFilteredReviewEmpty { get; init; }
    public required bool ShowFlatReviewWorkspace { get; init; }
    public required bool ShowReviewFilteredEmpty { get; init; }
    public required bool ShowClearRatingFilter { get; init; }

    public static readonly ImportPresentationState Empty = From(ImportPresentationInput.Empty);

    /// <summary>
    /// Computes an immutable presentation snapshot from the current workspace state.
    /// </summary>
    public static ImportPresentationState From(ImportPresentationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var busy = input.Busy ?? ImportBusyFlags.None;
        var workspace = input.Workspace ?? ImportWorkspaceCounts.Empty;
        var review = input.Review ?? ImportReviewSelectionState.Empty;
        var links = input.Links ?? ImportLinkBannerFlags.None;

        var hasItems = workspace.HasItems;
        var isAnalyzing = busy.IsAnalyzing;
        var isImporting = busy.IsImporting;
        var isIdle = !isAnalyzing && !isImporting;
        var isReviewWorkspaceEnabled = isIdle && !busy.IsResolvingReview;

        var importableCount = Math.Max(0, workspace.ImportableCount);
        var unidentifiedCount = Math.Max(0, workspace.UnidentifiedImportableCount);
        var cardsToImportCount = workspace.IncludeUnidentified
            ? importableCount
            : Math.Max(0, importableCount - unidentifiedCount);
        var installableModsCount = Math.Max(0, workspace.InstallableModsCount);

        var hasSelectedReviewItems = review.SelectedReviewCount > 0;
        var reviewItemCount = Math.Max(0, review.ReviewItemCount);
        var filteredReviewItemCount = Math.Max(0, review.FilteredReviewItemCount);

        return new ImportPresentationState
        {
            HasItems = hasItems,
            ShowDropZone = !hasItems,
            ShowBoard = hasItems,
            IsIdle = isIdle,
            IsReviewWorkspaceEnabled = isReviewWorkspaceEnabled,
            ShowDropPrompt = !hasItems && isIdle,
            ShowDropZoneAnalysisProgress = !hasItems && isAnalyzing,
            ShowAnalysisLoading = isAnalyzing,
            ShowTransactionProgress = isImporting,
            CurrentStep = ImportPagePolicy.CurrentStep(hasItems, isAnalyzing, isImporting),
            CardsToImportCount = cardsToImportCount,
            InstallableModsCount = installableModsCount,
            CanStartImport = isReviewWorkspaceEnabled && !busy.IsArtworkLookupPending
                && (cardsToImportCount > 0 || installableModsCount > 0),
            ShowIncludeUnidentifiedOption = unidentifiedCount > 0,
            CanRefreshLibraryIndex = isIdle,
            CanClearWorkspace = isIdle,
            CanEditSubfolderThreshold = isIdle,
            CanOpenAddFilesOverlay = !isImporting,
            ShowManualLinkSection = hasItems,
            HasSelectedReviewItems = hasSelectedReviewItems,
            CanFetchArtworkForSelection = isReviewWorkspaceEnabled && hasSelectedReviewItems,
            ShowSelectionBar = hasSelectedReviewItems,
            ShowSelectionPrompt = !hasSelectedReviewItems,
            ShowAuthorCheckAction = links.CanCheckAuthors,
            ShowReviewBatchStatus = review.HasReviewBatchStatus,
            ShowLinkMatchSummary = links.HasLinkMatchText,
            ShowLinkMissing = links.HasLinkMissingText,
            ShowLinkUnstarted = links.HasLinkUnstartedText,
            ShowLinkInLibrary = links.HasLinkInLibraryText,
            ShowUnknownEmpty = !isAnalyzing && !workspace.HasUnknownItems,
            ShowUnknownLoading = isAnalyzing && !workspace.HasUnknownItems,
            ShowEmptyReviewWorkspace = !isAnalyzing && reviewItemCount == 0,
            ShowFilteredReviewEmpty = !isAnalyzing && reviewItemCount > 0 && filteredReviewItemCount == 0,
            ShowFlatReviewWorkspace = reviewItemCount > 0,
            ShowReviewFilteredEmpty = filteredReviewItemCount == 0,
            ShowClearRatingFilter = review.HasActiveRatingFilter,
        };
    }
}
