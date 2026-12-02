using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class ImportPresentationStateTests
{
    [Fact]
    public void EmptyIdleWorkspaceShowsDropZoneAndEnablesMaintenanceCommands()
    {
        var state = ImportPresentationState.Empty;

        Assert.False(state.HasItems);
        Assert.True(state.ShowDropZone);
        Assert.False(state.ShowBoard);
        Assert.True(state.IsIdle);
        Assert.True(state.IsReviewWorkspaceEnabled);
        Assert.True(state.ShowDropPrompt);
        Assert.False(state.ShowDropZoneAnalysisProgress);
        Assert.False(state.ShowAnalysisLoading);
        Assert.False(state.ShowTransactionProgress);
        Assert.Equal(ImportStep.Add, state.CurrentStep);
        Assert.True(state.CanRefreshLibraryIndex);
        Assert.True(state.CanClearWorkspace);
        Assert.True(state.CanEditSubfolderThreshold);
        Assert.True(state.CanOpenAddFilesOverlay);
    }

    [Fact]
    public void EmptyWorkspaceDisablesStartImportWithZeroCounts()
    {
        var state = ImportPresentationState.Empty;

        Assert.Equal(0, state.CardsToImportCount);
        Assert.Equal(0, state.InstallableModsCount);
        Assert.False(state.CanStartImport);
        Assert.False(state.ShowIncludeUnidentifiedOption);
    }

    [Fact]
    public void EmptyWorkspaceHidesSelectionBarAuthorCheckAndLinkBanners()
    {
        var state = ImportPresentationState.Empty;

        Assert.False(state.ShowManualLinkSection);
        Assert.False(state.HasSelectedReviewItems);
        Assert.False(state.CanFetchArtworkForSelection);
        Assert.False(state.ShowSelectionBar);
        Assert.True(state.ShowSelectionPrompt);
        Assert.False(state.ShowAuthorCheckAction);
        Assert.False(state.ShowReviewBatchStatus);
        Assert.False(state.ShowLinkMatchSummary);
        Assert.False(state.ShowLinkMissing);
        Assert.False(state.ShowLinkUnstarted);
        Assert.False(state.ShowLinkInLibrary);
    }

    [Fact]
    public void EmptyWorkspaceShowsEmptyPlaceholdersWithoutActiveFilters()
    {
        var state = ImportPresentationState.Empty;

        Assert.True(state.ShowUnknownEmpty);
        Assert.False(state.ShowUnknownLoading);
        Assert.True(state.ShowEmptyReviewWorkspace);
        Assert.False(state.ShowFilteredReviewEmpty);
        Assert.False(state.ShowFlatReviewWorkspace);
        Assert.True(state.ShowReviewFilteredEmpty);
        Assert.False(state.ShowClearRatingFilter);
    }

    [Fact]
    public void EmptyWorkspaceWhileAnalyzingShowsDropZoneSpinnerAndLocksActions()
    {
        var state = ImportPresentationState.From(new ImportPresentationInput
        {
            Busy = new ImportBusyFlags { IsAnalyzing = true },
            Workspace = new ImportWorkspaceCounts { HasItems = false },
        });

        Assert.True(state.ShowDropZone);
        Assert.False(state.ShowBoard);
        Assert.False(state.IsIdle);
        Assert.False(state.IsReviewWorkspaceEnabled);
        Assert.False(state.ShowDropPrompt);
        Assert.True(state.ShowDropZoneAnalysisProgress);
        Assert.True(state.ShowAnalysisLoading);
        Assert.Equal(ImportStep.Review, state.CurrentStep);
        Assert.False(state.CanRefreshLibraryIndex);
        Assert.False(state.CanClearWorkspace);
        Assert.False(state.CanEditSubfolderThreshold);
        Assert.True(state.CanOpenAddFilesOverlay);
        Assert.False(state.ShowUnknownEmpty);
        Assert.True(state.ShowUnknownLoading);
        Assert.False(state.ShowEmptyReviewWorkspace);
    }

    [Theory]
    [InlineData(5, 2, 0, true, 5, true)]
    [InlineData(5, 2, 0, false, 3, true)]
    [InlineData(2, 2, 0, true, 2, true)]
    [InlineData(2, 2, 0, false, 0, false)]
    [InlineData(0, 0, 1, false, 0, true)]
    [InlineData(2, 2, 1, false, 0, true)]
    [InlineData(0, 0, 0, true, 0, false)]
    public void StartImportRulesFollowIncludeUnidentifiedAndInstallableMods(
        int importableCount,
        int unidentifiedCount,
        int installableModsCount,
        bool includeUnidentified,
        int expectedCardsToImport,
        bool expectedCanStart)
    {
        var state = ImportPresentationState.From(new ImportPresentationInput
        {
            Workspace = new ImportWorkspaceCounts
            {
                HasItems = importableCount > 0 || installableModsCount > 0,
                IncludeUnidentified = includeUnidentified,
                ImportableCount = importableCount,
                UnidentifiedImportableCount = unidentifiedCount,
                InstallableModsCount = installableModsCount,
            },
        });

        Assert.Equal(expectedCardsToImport, state.CardsToImportCount);
        Assert.Equal(expectedCanStart, state.CanStartImport);
        Assert.Equal(unidentifiedCount > 0, state.ShowIncludeUnidentifiedOption);
    }

    [Fact]
    public void BlockingStatesDifferentiateResolvingReviewLookupPendingAndImporting()
    {
        var resolving = ImportPresentationState.From(new ImportPresentationInput
        {
            Busy = new ImportBusyFlags { IsResolvingReview = true },
            Workspace = new ImportWorkspaceCounts { HasItems = true, ImportableCount = 3 },
            Review = new ImportReviewSelectionState { SelectedReviewCount = 2 },
        });

        Assert.True(resolving.IsIdle);
        Assert.False(resolving.IsReviewWorkspaceEnabled);
        Assert.True(resolving.CanOpenAddFilesOverlay);
        Assert.True(resolving.CanClearWorkspace);
        Assert.False(resolving.CanStartImport);
        Assert.False(resolving.CanFetchArtworkForSelection);

        var lookupPending = ImportPresentationState.From(new ImportPresentationInput
        {
            Busy = new ImportBusyFlags { IsArtworkLookupPending = true },
            Workspace = new ImportWorkspaceCounts { HasItems = true, ImportableCount = 3 },
            Review = new ImportReviewSelectionState { SelectedReviewCount = 2 },
        });

        Assert.True(lookupPending.IsReviewWorkspaceEnabled);
        Assert.False(lookupPending.CanStartImport);
        Assert.True(lookupPending.CanFetchArtworkForSelection);

        var importing = ImportPresentationState.From(new ImportPresentationInput
        {
            Busy = new ImportBusyFlags { IsImporting = true },
            Workspace = new ImportWorkspaceCounts { HasItems = true, ImportableCount = 3 },
            Review = new ImportReviewSelectionState { SelectedReviewCount = 2 },
        });

        Assert.False(importing.IsIdle);
        Assert.False(importing.IsReviewWorkspaceEnabled);
        Assert.True(importing.ShowTransactionProgress);
        Assert.False(importing.CanOpenAddFilesOverlay);
        Assert.False(importing.CanStartImport);
        Assert.Equal(ImportStep.Import, importing.CurrentStep);
    }

    [Fact]
    public void SelectionAuthorCheckAndLinkFlagsReflectInputs()
    {
        var state = ImportPresentationState.From(new ImportPresentationInput
        {
            Workspace = new ImportWorkspaceCounts { HasItems = true },
            Review = new ImportReviewSelectionState
            {
                SelectedReviewCount = 2,
                HasReviewBatchStatus = true,
            },
            Links = new ImportLinkBannerFlags
            {
                CanCheckAuthors = true,
                HasLinkMatchText = true,
                HasLinkMissingText = true,
                HasLinkUnstartedText = true,
                HasLinkInLibraryText = true,
            },
        });

        Assert.True(state.ShowManualLinkSection);
        Assert.True(state.HasSelectedReviewItems);
        Assert.True(state.CanFetchArtworkForSelection);
        Assert.True(state.ShowSelectionBar);
        Assert.False(state.ShowSelectionPrompt);
        Assert.True(state.ShowAuthorCheckAction);
        Assert.True(state.ShowReviewBatchStatus);
        Assert.True(state.ShowLinkMatchSummary);
        Assert.True(state.ShowLinkMissing);
        Assert.True(state.ShowLinkUnstarted);
        Assert.True(state.ShowLinkInLibrary);
    }

    [Fact]
    public void ReviewFilterAndUnknownEmptyStatesReflectCounts()
    {
        var filteredOut = ImportPresentationState.From(new ImportPresentationInput
        {
            Workspace = new ImportWorkspaceCounts { HasItems = true, HasUnknownItems = false },
            Review = new ImportReviewSelectionState
            {
                ReviewItemCount = 4,
                FilteredReviewItemCount = 0,
                HasActiveRatingFilter = true,
            },
        });

        Assert.True(filteredOut.ShowUnknownEmpty);
        Assert.False(filteredOut.ShowUnknownLoading);
        Assert.False(filteredOut.ShowEmptyReviewWorkspace);
        Assert.True(filteredOut.ShowFilteredReviewEmpty);
        Assert.True(filteredOut.ShowFlatReviewWorkspace);
        Assert.True(filteredOut.ShowReviewFilteredEmpty);
        Assert.True(filteredOut.ShowClearRatingFilter);

        var populatedUnknownAndVisible = ImportPresentationState.From(new ImportPresentationInput
        {
            Workspace = new ImportWorkspaceCounts { HasItems = true, HasUnknownItems = true },
            Review = new ImportReviewSelectionState
            {
                ReviewItemCount = 4,
                FilteredReviewItemCount = 2,
                HasActiveRatingFilter = false,
            },
        });

        Assert.False(populatedUnknownAndVisible.ShowUnknownEmpty);
        Assert.False(populatedUnknownAndVisible.ShowUnknownLoading);
        Assert.False(populatedUnknownAndVisible.ShowFilteredReviewEmpty);
        Assert.False(populatedUnknownAndVisible.ShowReviewFilteredEmpty);
        Assert.False(populatedUnknownAndVisible.ShowClearRatingFilter);
    }

    [Fact]
    public void DefensiveClampingAndRecordEqualityHold()
    {
        var input = new ImportPresentationInput
        {
            Workspace = new ImportWorkspaceCounts
            {
                HasItems = true,
                IncludeUnidentified = false,
                ImportableCount = 1,
                UnidentifiedImportableCount = 5,
                InstallableModsCount = -3,
            },
        };

        var first = ImportPresentationState.From(input);
        var second = ImportPresentationState.From(input);

        Assert.Equal(0, first.CardsToImportCount);
        Assert.Equal(0, first.InstallableModsCount);
        Assert.False(first.CanStartImport);
        Assert.Equal(first, second);
    }
}
