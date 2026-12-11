using System.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

public partial class ImportViewModel
{
    private bool _itemRefreshQueued;

    // GUARDRAIL: ImportPresentationState is the single source of truth for ImportPage visibility and command enablement.
    // Whenever you add or modify any display, visibility, or enablement condition in ImportViewModel or its sub-ViewModels,
    // you MUST also update ImportPresentationInput + ImportPresentationState.From(...) and trigger RefreshPresentation().
    private void RefreshPresentation()
    {
        if (Assignment is null) return;

        var next = ImportPresentationState.From(new ImportPresentationInput
        {
            Busy = new ImportBusyFlags
            {
                IsAnalyzing = Intake.IsAnalyzing,
                IsImporting = IsImporting,
                IsResolvingReview = IsResolvingReview,
                IsArtworkLookupPending = LinkMatch.IsArtworkLookupPending,
            },
            Workspace = new ImportWorkspaceCounts
            {
                HasItems = HasItems,
                HasUnknownItems = HasUnknownItems,
                IncludeUnidentified = IncludeUnidentified,
                ImportableCount = ImportableCount,
                UnidentifiedImportableCount = UnidentifiedImportableCount,
                InstallableModsCount = ModsPane.InstallableCount,
            },
            Review = new ImportReviewSelectionState
            {
                ReviewItemCount = Review.ReviewStates.Count,
                FilteredReviewItemCount = Review.ReviewedItemsView.Count,
                SelectedReviewCount = Review.SelectedReviewCount,
                HasActiveRatingFilter = Review.SelectedReviewFilter != "All",
                HasReviewBatchStatus = !string.IsNullOrWhiteSpace(Review.ReviewBatchStatusText),
            },
            Links = new ImportLinkBannerFlags
            {
                HasLinkMatchText = !string.IsNullOrWhiteSpace(LinkMatch.LinkMatchText),
                HasLinkMissingText = !string.IsNullOrWhiteSpace(LinkMatch.LinkMissingText),
                HasLinkUnstartedText = !string.IsNullOrWhiteSpace(LinkMatch.LinkUnstartedText),
                HasLinkInLibraryText = !string.IsNullOrWhiteSpace(LinkMatch.LinkInLibraryText),
                CanCheckAuthors = AuthorCheck.CanCheckAuthors,
            },
        });

        if (next == _presentation) return;

        Presentation = next;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsReviewWorkspaceEnabled));
        OnPropertyChanged(nameof(CanConfirmImport));
        OnPropertyChanged(nameof(CardsToImportCount));
        ConfirmImportCommand.NotifyCanExecuteChanged();
        RefreshLibraryIndexCommand.NotifyCanExecuteChanged();
    }

    private void OnBoardAnalyzingChanged()
    {
        HasAnalyzingItems = Board.AnalyzingItems.Count > 0;
        OnPropertyChanged(nameof(AnalysisPendingCount));
    }

    private void OnBoardFetchFailedChanged()
    {
        HasFetchFailedItems = Board.FetchFailedGroups.Count > 0;
        Assignment.UpdateSelectionCounts();
    }

    private void OnBoardUnknownChanged()
    {
        HasUnknownItems = Board.UnknownGroups.Count > 0;
        Assignment.UpdateSelectionCounts();
    }

    private void OnModsChanged()
    {
        Review.Workspace.SetMods(ModsPane.Items);
        UpdateCounts();
        NotifyReviewWorkspaceState();
    }

    private void OnModSelectionChanged()
    {
        Review.Workspace.RefreshModSelection();
        NotifyReviewWorkspaceState();
    }

    private void OnReviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
        if (e.PropertyName == nameof(ImportReviewViewModel.ReviewBatchStatusText))
            RefreshPresentation();
    }

    private void OnExecutionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

    private void RaiseImportStateTexts()
    {
        RefreshPresentation();
        OnPropertyChanged(nameof(ImportableCount));
        OnPropertyChanged(nameof(ImportActionText));
        OnPropertyChanged(nameof(ImportCompactActionText));
        OnPropertyChanged(nameof(ImportPlanText));
        OnPropertyChanged(nameof(ModsPane.InstallableCount));
        OnPropertyChanged(nameof(IncludeUnidentifiedText));
    }

    private void OnAuthorCheckPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

    private void OnLinkMatchPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
        if (e.PropertyName is nameof(ImportLinkMatchViewModel.IsArtworkLookupPending)
            or nameof(ImportLinkMatchViewModel.LinkMatchText)
            or nameof(ImportLinkMatchViewModel.LinkMissingText)
            or nameof(ImportLinkMatchViewModel.LinkUnstartedText)
            or nameof(ImportLinkMatchViewModel.LinkInLibraryText))
        {
            RefreshPresentation();
        }
        if (e.PropertyName is nameof(ImportLinkMatchViewModel.IsArtworkLookupPending))
            NotifyReviewWorkspaceState();
    }

    private void OnIntakePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ImportIntakeViewModel.IsAnalyzing):
                RefreshPresentation();
                OnPropertyChanged("IsAnalyzing");
                OnIntakeIsAnalyzingChanged();
                break;
            case nameof(ImportIntakeViewModel.AnalysisTotalCount):
            case nameof(ImportIntakeViewModel.AnalysisCompletedCount):
                OnPropertyChanged("AnalysisTotalCount");
                OnPropertyChanged("AnalysisCompletedCount");
                OnPropertyChanged("AnalysisProgressPercent");
                OnPropertyChanged("AnalysisStatusText");
                break;
        }
    }

    private void OnIntakeIsAnalyzingChanged()
    {
        if (Intake.IsAnalyzing)
        {
            // New cards are coming: a result kept from the previous post no longer describes the list.
            if (string.IsNullOrWhiteSpace(LinkMatch.ReviewArtworkId)) ClearLinkMatch();
            NotifyReviewWorkspaceState();
            return;
        }

        ReconcileReviewStates();
        // After the reconcile: a match started earlier would see the list without the new cards.
        // A URL is waiting, so match the cards that just arrived.
        if (!string.IsNullOrWhiteSpace(LinkMatch.ReviewArtworkId))
            ScheduleLinkMatch(LinkMatch.ReviewArtworkId);
    }

    private void OnBoardReset()
    {
        Assignment.Reset();
        Intake.ResetProgress();
        ClearReviewStates();
    }

    private void OnBoardItemsChanged()
    {
        if (_suspendItemCollectionRefresh) return;
        // Adding files raises this once per file. The analysis state has to be right at once
        // (it decides whether the loading indicator shows); the counts and the review list are
        // refreshed once per dispatcher turn, not once per file.
        UpdateAnalysisProgress();
        QueueItemRefresh();
    }

    // Background Phase 2 analysis publishes metadata onto ImportItems via AwaitedUiPublication,
    // which triggers PropertyChanged on the UI thread for hundreds of cards in rapid bursts.
    // Because counts and the review list are only observed once the dispatcher turn settles,
    // QueueItemRefresh coalesces those bursts into a single recount + review reconcile per turn.
    private void QueueItemRefresh()
    {
        if (_itemRefreshQueued) return;
        _itemRefreshQueued = true;
        if (!_dispatcher.TryEnqueue(RunItemRefresh))
            RunItemRefresh();
    }

    private void RunItemRefresh()
    {
        _itemRefreshQueued = false;
        UpdateCounts();
        ReconcileReviewStatesIfVisible();
    }

    private void OnBoardItemChanged(ImportItem item, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ImportItem.Rating))
        {
            QueueItemRefresh();
            return;
        }
        if (e.PropertyName != nameof(ImportItem.Status))
        {
            if (e.PropertyName is nameof(ImportItem.DestinationPath) or nameof(ImportItem.ArtworkId))
                QueueItemRefresh();
            return;
        }
        UpdateAnalysisProgress();
        if (item.Status != ImportItemStatus.ReadyToImport)
        {
            QueueItemRefresh();
            return;
        }

        // Phase 2 completes through AwaitedUiPublication on the dispatcher. An earlier
        // destination pass can therefore have observed this item while it was still Analyzing
        // and skipped it; coalesce one final resolution pass so every ready card gets a destination.
        if (Board.AnalyzingItems.Contains(item))
        {
            if (item.AuthorId is not null)
                Board.PlaceItemInTree(item);
            else
                Board.MoveFetchFailed(item);
        }

        DebouncedReResolveAsync().Observe(_logger, "Import.ReadyStateResolve");
        QueueItemRefresh();
    }

    private void OnAssignmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
    }

    private void UpdateCounts()
    {
        HasItems = Items.Count > 0 || ModsPane.Items.Count > 0;
        var ready = Items.Where(i => i.Status is ImportItemStatus.ReadyToImport or ImportItemStatus.Completed).ToList();
        R18GCount = ready.Count(i => i.Rating == ContentRating.R18G);
        R18Count = ready.Count(i => i.Rating == ContentRating.R18);
        AllAgesCount = ready.Count(i => i.Rating == ContentRating.AllAges);
        SceneCount = Items.Count(i => i.CardType == CardType.Scene);
        CharaCount = Items.Count(i => i.CardType == CardType.Character);
        CoordCount = Items.Count(i => i.CardType == CardType.Coordinate);
        CompletedCount = Items.Count(i => i.Status == ImportItemStatus.Completed);
        ReadyWithoutDestinationCount = Items.Count(i => i.Status == ImportItemStatus.ReadyToImport
                                                        && string.IsNullOrWhiteSpace(i.DestinationPath));
        RefreshPresentation();
        OnPropertyChanged(nameof(ImportableCount));
        OnPropertyChanged(nameof(ImportActionText));
        OnPropertyChanged(nameof(ImportCompactActionText));
        OnPropertyChanged(nameof(ImportPlanText));
        OnPropertyChanged(nameof(IncludeUnidentifiedText));
    }
}
