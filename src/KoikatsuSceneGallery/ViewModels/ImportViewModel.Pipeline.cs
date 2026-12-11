using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

public partial class ImportViewModel
{
    private void PlaceItemInTree(ImportItem item) => Board.PlaceItemInTree(item);

    private void MoveFetchFailed(ImportItem item) => Board.MoveFetchFailed(item);

    private void MoveToUnknown(ImportItem item) => Board.MoveToUnknown(item);

    private void FlushPendingUnknowns() => Board.FlushPendingUnknowns();

    /// <summary>
    /// Runs after <see cref="ImportService.AnalyzeAsync"/> finishes a batch: because AnalyzeAsync
    /// already committed items to <see cref="Board"/> via <c>AwaitedUiPublication</c>,
    /// <see cref="Items"/> is coherent before we publish unknowns, resolve destinations, and queue auto-import.
    /// </summary>
    private async Task OnBatchAnalyzedAsync(IReadOnlyList<ImportItem> newItems, int rejected, CancellationToken ct)
    {
        // Flush buffered unknowns into groups (fingerprints already computed above)
        Board.FlushPendingUnknowns();

        // Re-resolve destinations after publishing unknown groups. Destination
        // resolution can involve library I/O; it must not delay or suppress the
        // cards that already need manual identification.
        await ReResolveDestinationsAsync(ct);

        // Only an id read from the file name counts: the user has not
        // touched these cards yet, so nothing about them came from a guess.
        foreach (var item in newItems.Where(static item => item.ArtworkId is not null))
            _autoImportCandidates.Add(item);

        if (rejected > 0)
            ShowRejectedFiles(rejected);
    }

    /// <summary>Runs once the batch has finished and stopped counting as analysis.</summary>
    private async Task AfterBatchAsync()
    {
        UpdateCounts();
        await AutoImportIdentifiedAsync();
    }

    /// <summary>
    /// Imports the candidates whose post was found, without waiting for the
    /// user to confirm them.
    /// </summary>
    /// <remarks>
    /// Waits for <see cref="IsReviewWorkspaceEnabled"/> so auto-import never races another
    /// active analysis batch, an ongoing import transaction, or a review edit that might move
    /// or modify the same cards.
    /// </remarks>
    private async Task AutoImportIdentifiedAsync()
    {
        if (_autoImportCandidates.Count == 0 || !IsReviewWorkspaceEnabled)
            return;

        var config = await _settingsService.LoadConfigAsync();
        if (!config.AutoImportIdentifiedPosts)
        {
            _autoImportCandidates.Clear();
            return;
        }
        if (!IsReviewWorkspaceEnabled)
            return;

        var eligible = _autoImportCandidates
            .Where(item => Items.Contains(item)
                && ImportReviewPolicy.CanAutoImport(
                    item.Status,
                    item.DestinationPath,
                    idFromFileName: item.ArtworkId is not null,
                    postFound: item.FetchedArtworkInfo is not null,
                    hasAuthor: !string.IsNullOrWhiteSpace(item.AuthorId)))
            .ToArray();
        _autoImportCandidates.Clear();
        if (eligible.Length == 0)
            return;

        await Execution.ExecuteImportAsync(eligible, "Import_Summary_AutoSuccess");
    }

    [RelayCommand(CanExecute = nameof(CanConfirmImport))]
    private Task ConfirmImportAsync() => Execution.ImportAllAsync();

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task RefreshLibraryIndexAsync()
    {
        _importService.InvalidateLibraryFileCache();
        try
        {
            await ReResolveDestinationsAsync();
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError("Import.RefreshLibraryIndexCanceled", ex);
        }
    }

    private void RemoveItemsFromWorkspace(IReadOnlyList<ImportItem> committedItems)
    {
        _suspendItemCollectionRefresh = true;
        try
        {
            foreach (var item in committedItems)
            {
                RemoveItemFromManualContainers(item);
                Items.Remove(item);
            }
        }
        finally
        {
            _suspendItemCollectionRefresh = false;
            Assignment.RetainUndo(Items);
            UpdateCounts();
            UpdateAnalysisProgress();
            ReconcileReviewStatesIfVisible();
        }
    }

    // Cancel all three async pipelines (intake analysis/extract, coordinator resolution,
    // and execution transaction) before clearing workspace state so in-flight AwaitedUiPublication
    // callbacks cannot re-populate or mutate cleared items.
    [RelayCommand]
    private void Clear()
    {
        Intake.CancelAll();
        _resolutionCoordinator.CancelAll();
        Execution.Cancel();
        Assignment.ClearHistory();
        Assignment.CanUndoManualAssignment = false;
        Items.Clear();
        ClearMods();
        Intake.ClearArchiveOrigins();
        Intake.DeleteStagingInBackground();
        Execution.ShowImportResult = false;
        HasItems = false;
        UpdateCounts();
    }

    private List<List<ImportItem>> GroupUnknownItems(IReadOnlyList<ImportItem> items) => Board.GroupUnknownItems(items);

    private void AddUnknownGroups(IEnumerable<List<ImportItem>> groups) => Board.AddUnknownGroups(groups);

    private void RegroupUnknowns() => Board.RegroupUnknowns();

    // Coalesces rapid threshold/similarity/ready-state changes into the single active resolution pass.
    private async Task DebouncedReResolveAsync()
    {
        try
        {
            await ReResolveDestinationsAsync(debounce: true);
        }
        catch (OperationCanceledException ex) { _logger.LogError("Import.DebouncedResolveCanceled", ex); }
    }

    // Delegates to ImportViewModel's own ImportResolutionCoordinator<ResolveDiagnosticResult>, which
    // serializes background library indexing, cancels superseded requests, coalesces bursts, and
    // publishes back to the UI thread through AwaitedUiPublication so stale runs never overwrite newer edits.
    private async Task ReResolveDestinationsAsync(CancellationToken ct = default, bool debounce = false)
    {
        var diagnostics = await _importService.ReResolveWithDetailedDiagnosticsAsync(
            Items,
            _dispatcher,
            ct,
            (int)ArtworkSubfolderThreshold,
            UseVisualSimilarity,
            debounce,
            _resolutionCoordinator);
        Debug.WriteLine(
            $"Import.ResolveDiagnostics: bg={diagnostics.BackgroundIndexElapsedMs}ms, "
            + $"library-scan-index={diagnostics.BgLibraryScanAndCandidateIndexElapsedMs}ms, "
            + $"byte-compare={diagnostics.BgByteComparisonElapsedMs}ms, "
            + $"folder-index={diagnostics.BgFolderIndexElapsedMs}ms, "
            + $"candidates={diagnostics.TotalCandidatesCompared}, "
            + $"identical={diagnostics.ActualIdenticalDuplicates}, "
            + $"mismatches={diagnostics.ActualContentMismatches}, "
            + $"queue={diagnostics.UiQueueDelayMs}ms, "
            + $"artwork-io={diagnostics.UiArtworkDirectoryLookupElapsedMs}ms, "
            + $"property={diagnostics.UiPropertyAssignmentElapsedMs}ms, "
            + $"destination-updates={diagnostics.DestinationPathAssignments}, "
            + $"already-in-library={diagnostics.StatusTransitionsToAlreadyInLibrary}");
        ReconcileReviewStatesIfVisible();
    }

    private void UpdateAnalysisProgress() => Intake.UpdateAnalysisProgress();

    private void RemoveItemFromManualContainers(ImportItem item) => Board.RemoveItemFromManualContainers(item);
}
