using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The execution half of the import page: turns workspace items into plans, runs the
/// transaction, asks the user about the conflicts that were held back, installs the checked
/// mods and reports the outcome. The parent view model owns the workspace, the derived texts
/// and the per-item tree placement; this class only calls back into it for those.
/// </summary>
internal sealed partial class ImportExecutionViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly ImportExecutionCoordinator _coordinator;
    private readonly IAppLogger _logger;
    private readonly ObservableCollection<ImportItem> _items;
    private readonly Func<bool> _canConfirm;
    private readonly Func<bool> _includeUnidentified;
    private readonly Action<bool> _setImporting;
    private readonly Action<bool> _setResolvingReview;
    private readonly Action<IReadOnlyList<ImportItem>> _removeFromWorkspace;
    private readonly Action _updateCounts;
    private readonly Action _reconcileReview;
    private readonly Func<Task<(int Installed, List<string> Failures)>> _installMods;
    private readonly Func<Task> _autoImport;
    private readonly IBackgroundActivityCenter _activities;

    /// <summary>
    /// Asks the user what to do with each conflict, after everything else was imported. Null
    /// means the question was dismissed: the conflicting cards stay in the list, undecided.
    /// </summary>
    internal Func<IReadOnlyList<ImportConflict>, Task<IReadOnlyDictionary<ImportConflict, ImportConflictChoice>?>>? ResolveConflicts { get; set; }

    /// <summary>
    /// Files the rating of the cards an import committed. Set by the app; null leaves ratings
    /// to the folders, as in tests that build this alone.
    /// </summary>
    internal Func<IReadOnlyList<string>, IEnumerable<ImportItem>, Task>? FileCommittedRatings { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransactionProgressCountsText))]
    internal partial ImportExecutionProgressSnapshot? ExecutionProgress { get; set; }

    [ObservableProperty]
    public partial string TransactionStatusText { get; set; } = string.Empty;

    // Why the last import was rolled back. The progress overlay that shows the phase text goes
    // away when the rollback ends, so without this the user is left with no explanation.
    [ObservableProperty]
    public partial bool ShowImportFailure { get; set; }

    [ObservableProperty]
    public partial string ImportFailureTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ImportFailureMessage { get; set; } = string.Empty;

    /// <summary>The outcome of the last import: cards, mods, links and what was skipped, in one place.</summary>
    [ObservableProperty] public partial bool ShowImportResult { get; set; }
    [ObservableProperty] public partial string ImportResultTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImportResultMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial Microsoft.UI.Xaml.Controls.InfoBarSeverity ImportResultSeverity { get; set; }

    public string TransactionProgressCountsText => ExecutionProgress is null
        ? string.Empty
        : string.Format(
            GetLocalizedString("Import_Progress_Counters"),
            ExecutionProgress.SuccessCount,
            ExecutionProgress.FailedCount,
            ExecutionProgress.WarningCount);

    internal ImportExecutionViewModel(
        ImportService importService,
        ImportExecutionCoordinator coordinator,
        IAppLogger logger,
        ObservableCollection<ImportItem> items,
        Func<bool> canConfirm,
        Func<bool> includeUnidentified,
        Action<bool> setImporting,
        Action<bool> setResolvingReview,
        Action<IReadOnlyList<ImportItem>> removeFromWorkspace,
        Action updateCounts,
        Action reconcileReview,
        Func<Task<(int Installed, List<string> Failures)>> installMods,
        Func<Task> autoImport,
        IBackgroundActivityCenter? activities = null)
    {
        _importService = importService;
        _coordinator = coordinator;
        _logger = logger;
        _items = items;
        _canConfirm = canConfirm;
        _includeUnidentified = includeUnidentified;
        _setImporting = setImporting;
        _setResolvingReview = setResolvingReview;
        _removeFromWorkspace = removeFromWorkspace;
        _updateCounts = updateCounts;
        _reconcileReview = reconcileReview;
        _installMods = installMods;
        _autoImport = autoImport;
        _activities = activities ?? NullBackgroundActivityCenter.Instance;
    }

    internal void Cancel() => _coordinator.Cancel();

    [RelayCommand]
    private void CancelImport() => Cancel();

    /// <summary>
    /// Imports every importable card (the unidentified ones too when included), then asks about
    /// the conflicts that were held back, then installs the checked mods, and reports all of it.
    /// </summary>
    internal async Task ImportAllAsync()
    {
        if (!_canConfirm())
            return;

        var includeUnidentified = _includeUnidentified();
        var importItems = _items
            .Where(item => ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath)
                && (includeUnidentified
                    || ImportReviewPolicy.IsIdentified(item.Status, !string.IsNullOrWhiteSpace(item.AuthorId))))
            .ToArray();
        var report = new ImportReport();
        ShowImportResult = false;
        _setResolvingReview(true); // keeps the list still while the steps below run
        try
        {
            var conflicts = new List<ImportConflict>();
            if (importItems.Length > 0)
            {
                var batch = await ExecuteImportAsync(importItems, "Import_Summary_Success", autoContinue: false);
                report.Imported += batch.Imported;
                report.TransactionFailed |= batch.Failed;
                conflicts.AddRange(batch.Conflicts);
            }

            if (!report.TransactionFailed)
            {
                conflicts.AddRange(_items
                    .Where(item => item.IsInLibraryElsewhere && !item.ElsewhereDecided)
                    .Select(item => new ImportConflict(item, ImportConflictKind.InLibraryElsewhere, item.DestinationPath!, item.ExistingLibraryPath!)));
                if (conflicts.Count > 0 && ResolveConflicts is { } ask)
                    await ApplyConflictChoicesAsync(conflicts, await ask(conflicts), report);
            }

            var (installed, failures) = await _installMods();
            report.ModsInstalled += installed;
            report.Failures.AddRange(failures);
        }
        finally
        {
            _setResolvingReview(false);
        }
        ShowReport(report);
    }

    private sealed class ImportReport
    {
        public int Imported, Linked, Skipped, ModsInstalled;
        public bool TransactionFailed;
        public List<string> Failures { get; } = [];
    }

    private void ShowReport(ImportReport report)
    {
        var lines = new List<string>();
        if (report.Imported > 0) lines.Add(string.Format(GetLocalizedString("Import_Result_Imported"), report.Imported));
        if (report.Linked > 0) lines.Add(string.Format(GetLocalizedString("Import_Result_Linked"), report.Linked));
        if (report.ModsInstalled > 0) lines.Add(string.Format(GetLocalizedString("Import_Result_ModsInstalled"), report.ModsInstalled));
        if (report.Skipped > 0) lines.Add(string.Format(GetLocalizedString("Import_Result_Skipped"), report.Skipped));
        lines.AddRange(report.Failures.Take(5));
        if (report.Failures.Count > 5) lines.Add(string.Format(GetLocalizedString("Import_Failure_More"), report.Failures.Count - 5));
        if (lines.Count == 0) return; // a rolled-back transaction has its own error bar

        var problems = report.Failures.Count > 0 || report.TransactionFailed;
        ImportResultTitle = GetLocalizedString(problems ? "Import_Result_TitleWithProblems" : "Import_Result_Title");
        ImportResultMessage = string.Join("\n", lines);
        ImportResultSeverity = problems ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;
        ShowImportResult = true;
    }

    private static ImportItemPlan PlanFor(ImportItem item, string destination)
        => new(item.SourceFilePath, destination, item.AuthorDirectoryPath, PostMetadataMapper.ToImportDocument(item, []))
        {
            MatchCardData = true,
        };

    private async Task ApplyConflictChoicesAsync(
        IReadOnlyList<ImportConflict> conflicts,
        IReadOnlyDictionary<ImportConflict, ImportConflictChoice>? choices,
        ImportReport report)
    {
        if (choices is null) return; // dismissed: decide another time

        var plans = new List<ImportItemPlan>();
        var planItems = new List<ImportItem>();
        var claimed = new Dictionary<string, string>(PathComparison.Comparer);
        var backup = new OverwriteBackup(Path.Combine(AppPaths.LocalFolder, AppFiles.ImportOverwrittenFolder, DateTime.Now.ToString(AppFiles.BackupTimestampFormat)));
        var linked = new List<ImportItem>();

        foreach (var conflict in conflicts)
        {
            var item = conflict.Item;
            var choice = choices.GetValueOrDefault(conflict, ImportConflictRules.DefaultFor(conflict.Kind));
            try
            {
                switch (choice)
                {
                    case ImportConflictChoice.Rename:
                        var renamed = await Task.Run(() => ImportConflictRules.RenamedDestination(item.SourceFilePath, conflict.Destination, claimed));
                        plans.Add(PlanFor(item, renamed));
                        planItems.Add(item);
                        break;
                    case ImportConflictChoice.Overwrite:
                        await Task.Run(() => backup.Move(conflict.ExistingPath));
                        plans.Add(PlanFor(item, conflict.Destination));
                        planItems.Add(item);
                        break;
                    case ImportConflictChoice.Copy:
                        plans.Add(PlanFor(item, conflict.Destination));
                        planItems.Add(item);
                        break;
                    case ImportConflictChoice.HardLink:
                    case ImportConflictChoice.SymbolicLink:
                        var error = await _importService.LinkToExistingAsync(item, conflict.Destination, conflict.ExistingPath,
                            symbolic: choice == ImportConflictChoice.SymbolicLink);
                        if (error is null) { linked.Add(item); report.Linked++; }
                        else report.Failures.Add($"{item.FileName}: {error}");
                        break;
                    default:
                        report.Skipped++;
                        if (conflict.Kind == ImportConflictKind.NameClash)
                        {
                            item.Status = ImportItemStatus.Skipped;
                            item.UserSkipped = true;
                            item.ErrorMessage = GetLocalizedString("Import_Conflict_SkippedNameClash");
                        }
                        else item.ElsewhereDecided = true;
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                report.Failures.Add($"{item.FileName}: {ex.Message}");
            }
        }

        if (linked.Count > 0) _removeFromWorkspace(linked);
        if (plans.Count > 0)
        {
            var (imported, failed) = await RunTransactionAsync(plans, planItems, "Import_Summary_Success");
            report.Imported += imported;
            report.TransactionFailed |= failed;
            if (failed)
            {
                foreach (var path in backup.Restore())
                    report.Failures.Add(string.Format(GetLocalizedString("Import_Conflict_RestoreFailed"), path));
            }
            else
            {
                foreach (var path in backup.BackupPaths) RecycleQuietly(path);
            }
        }
        _updateCounts();
        _reconcileReview();
    }

    // The replaced file was moved aside before the import; it goes to the recycle bin rather
    // than away for good, so an overwrite can still be undone by hand.
    private void RecycleQuietly(string path)
    {
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _logger.LogError("Import.RecycleOverwritten", ex, path);
        }
    }

    // The rollback line used to say "conflict or cancelled" whatever had actually gone wrong.
    // The failure type is known by then, so say it.
    private static string RollingBackText(TransactionFailureType failure)
    {
        var text = GetLocalizedString("Import_Phase_RollingBack");
        return failure is TransactionFailureType.None or TransactionFailureType.Cancelled
            ? text
            : text + Environment.NewLine + string.Format(GetLocalizedString("Import_Failure_" + failure), string.Empty);
    }

    // Names the file that stopped the import and why, and keeps the whole list in the log.
    // File names, not paths: the full paths are in the tooltip-free log, and on screen they
    // filled the page.
    private void ReportImportFailure(ImportExecutionResult result)
    {
        var summary = ImportFailureSummary.From(result.Receipt.ItemReceipts);
        if (summary is null) return; // cancelled by the user: nothing to explain

        var first = summary.First;
        var lines = new List<string>
        {
            string.Format(GetLocalizedString("Import_Failure_" + first.FailureType), Path.GetFileName(first.TargetFilePath)),
            string.Format(GetLocalizedString("Import_Failure_Source"), Path.GetFileName(first.SourceFilePath)),
            string.Format(GetLocalizedString("Import_Failure_Target"), Path.GetDirectoryName(first.TargetFilePath)),
            string.Format(GetLocalizedString("Import_Failure_Outcome"), result.SafelyRolledBackCount, result.ManualRecoveryCount),
        };
        if (summary.Total > 1)
            lines.Add(string.Format(GetLocalizedString("Import_Failure_More"), summary.Total - 1));
        lines.Add(GetLocalizedString("Import_Failure_Log"));

        ImportFailureTitle = GetLocalizedString("Import_Failure_Title");
        ImportFailureMessage = string.Join("\n", lines);
        ShowImportFailure = true;

        var everything = string.Join("; ", result.Receipt.ItemReceipts
            .Where(r => r.FailureType is not (TransactionFailureType.None or TransactionFailureType.Cancelled))
            .Select(r => $"{r.FailureType}: {r.SourceFilePath} -> {r.TargetFilePath}"));
        _ = Task.Run(() => _logger.LogError("Import.TransactionFailed", new InvalidOperationException(everything)));
    }

    internal sealed record ImportBatchOutcome(int Imported, bool Failed, IReadOnlyList<ImportConflict> Conflicts);

    /// <summary>
    /// Imports the cards whose destination is free, and holds back each card whose destination
    /// holds a different card of the same name: that one used to roll the whole batch back.
    /// </summary>
    internal async Task<ImportBatchOutcome> ExecuteImportAsync(ImportItem[] importItems, string successResource, bool autoContinue = true)
    {
        var (plans, conflicts) = await BuildExecutionPlansFromWorkspaceAsync(importItems);
        var held = conflicts.Select(conflict => conflict.Item).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var conflict in conflicts)
            conflict.Item.ErrorMessage = GetLocalizedString("Import_Conflict_Pending");

        var imported = 0;
        var failed = false;
        if (plans.Count > 0)
            (imported, failed) = await RunTransactionAsync(plans, importItems.Where(item => !held.Contains(item)).ToArray(), successResource);
        else if (conflicts.Count == 0)
            TransactionStatusText = GetLocalizedString("Import_Summary_NoEligible");

        // Batches that finished while this ran left their candidates waiting.
        if (autoContinue)
            await _autoImport();
        return new ImportBatchOutcome(imported, failed, conflicts);
    }

    private async Task<(int Imported, bool Failed)> RunTransactionAsync(
        IReadOnlyList<ImportItemPlan> plans, IReadOnlyList<ImportItem> planItems, string successResource)
    {
        ExecutionProgress = new ImportExecutionProgressSnapshot(
            ImportExecutionPhase.Executing,
            CompletedCount: 0,
            TotalCount: plans.Count,
            SuccessCount: 0,
            FailedCount: 0,
            ManualRecoveryRequiredCount: 0,
            WarningCount: 0,
            LastItemState: TransactionItemState.Prepared,
            LastFailureType: TransactionFailureType.None,
            LastWarningType: ImportExecutionWarningType.None);
        TransactionStatusText = GetLocalizedString("Import_Phase_Preparing");
        ShowImportFailure = false;
        _setImporting(true);
        using var activity = _activities.Begin(
            "import",
            GetLocalizedString("Activity_Import"),
            Cancel,
            TransactionStatusText,
            plans.Count > 0 ? 0.0 : null);

        try
        {
            var result = await _coordinator.ExecuteAsync(plans, snapshot =>
            {
                ExecutionProgress = snapshot;
                TransactionStatusText = snapshot.Phase switch
                {
                    ImportExecutionPhase.Executing => string.Format(
                        GetLocalizedString("Import_Phase_Executing"),
                        snapshot.CompletedCount,
                        snapshot.TotalCount),
                    ImportExecutionPhase.RollingBack => RollingBackText(snapshot.LastFailureType),
                    ImportExecutionPhase.Completed => GetLocalizedString("Import_Phase_Completed"),
                    _ => TransactionStatusText,
                };
                var counts = TransactionProgressCountsText;
                var detail = string.Join(" · ", new[] { TransactionStatusText, counts }.Where(s => s.Length > 0));
                activity.Report(
                    detail,
                    snapshot.TotalCount > 0 ? (double)snapshot.CompletedCount / snapshot.TotalCount : null);
            });

            if (result.Receipt.IsFullySuccessful)
            {
                _importService.RegisterCommittedLibraryFiles(result.CommittedPaths);
                // Before the items leave the workspace: their ratings are what gets filed.
                if (FileCommittedRatings is { } fileRatings)
                    await fileRatings(result.CommittedPaths, planItems);
                _removeFromWorkspace(planItems);
                TransactionStatusText = string.Format(GetLocalizedString(successResource), plans.Count);
                return (plans.Count, false);
            }

            TransactionStatusText = string.Format(
                GetLocalizedString("Import_Summary_Failed"),
                result.SafelyRolledBackCount,
                result.FailedCount,
                result.WarningCount,
                result.ManualRecoveryCount);
            ReportImportFailure(result);
            return (0, true);
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.Transaction", ex);
            TransactionStatusText = GetLocalizedString("Import_Summary_UnexpectedError");
            return (0, true);
        }
        finally
        {
            _setImporting(false);
        }
    }

    /// <summary>
    /// Turns the items into plans, giving a card a different name when another card in the
    /// batch already claimed its destination, and holding back a card whose destination
    /// already holds a different card in the library.
    /// </summary>
    private static Task<(List<ImportItemPlan> Plans, List<ImportConflict> Conflicts)> BuildExecutionPlansFromWorkspaceAsync(IReadOnlyList<ImportItem> importItems)
    {
        var snapshot = importItems
            .Select(item => (
                Item: item,
                item.SourceFilePath,
                Destination: item.DestinationPath!,
                item.AuthorDirectoryPath,
                Document: PostMetadataMapper.ToImportDocument(item, [])))
            .ToList();

        return Task.Run(() =>
        {
            var claimed = new Dictionary<string, string>(PathComparison.Comparer);
            var plans = new List<ImportItemPlan>(snapshot.Count);
            var conflicts = new List<ImportConflict>();
            foreach (var (item, source, destination, authorDirectory, document) in snapshot)
            {
                var resolved = destination;
                if (claimed.ContainsKey(destination))
                {
                    resolved = LocalDestinationNames.Resolve(
                        source, destination, claimed, PathExistence.FileExists, IsSameCard);
                }
                else
                {
                    claimed[destination] = source;
                }

                if (ImportConflictRules.IsNameClash(source, resolved))
                {
                    conflicts.Add(new ImportConflict(item, ImportConflictKind.NameClash, resolved, resolved));
                    continue;
                }

                plans.Add(new ImportItemPlan(source, resolved, authorDirectory, document)
                {
                    MatchCardData = true,
                });
            }

            return (plans, conflicts);
        });
    }

    private static bool IsSameCard(string left, string right)
    {
        try
        {
            return ImportDuplicateDetector.AreFilesIdentical(left, right)
                   || CardPayloadHash.AreSameCard(left, right);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string GetLocalizedString(string key) => UiText.Get(key);
}
