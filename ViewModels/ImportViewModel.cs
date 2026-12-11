using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Collections;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// Coordinates the import workflow across specialized sub-ViewModels (<see cref="Intake"/>,
/// <see cref="ModsPane"/>, <see cref="LinkMatch"/>, <see cref="AuthorCheck"/>,
/// <see cref="Review"/>, <see cref="Execution"/>, and <see cref="Assignment"/>) and the
/// shared <see cref="Board"/>. Presentation and enablement rules are isolated in
/// <see cref="Presentation"/> (<see cref="ImportPresentationState"/>) so this class remains
/// focused on data orchestration, command routing, and concurrency boundaries.
/// </summary>
public partial class ImportViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly ImportResolutionCoordinator<ResolveDiagnosticResult> _resolutionCoordinator = new();
    private readonly ImportArtworkAssignment _artworkAssignment;
    private readonly ImportReviewEditService _reviewEditService;
    private readonly CapabilityRegistry _capabilities;
    private readonly DispatcherQueue _dispatcher;

    internal ImportBoard Board { get; }
    internal ImportIntakeViewModel Intake { get; }
    internal ImportModsViewModel ModsPane { get; }
    internal ImportLinkMatchViewModel LinkMatch { get; }

    // Flat collection used by ImportService (source of truth for all items)
    public ObservableCollection<ImportItem> Items => Board.Items;

    internal ImportReviewViewModel Review { get; }
    internal ImportExecutionViewModel Execution { get; }
    internal ImportAssignmentViewModel Assignment { get; }

    private bool _suspendItemCollectionRefresh;
    private ImportPresentationState _presentation = ImportPresentationState.Empty;

    /// <summary>
    /// Immutable presentation snapshot driving workspace visibility, empty/loading states, and command enablement.
    /// </summary>
    public ImportPresentationState Presentation
    {
        get => _presentation;
        private set => SetProperty(ref _presentation, value);
    }

    [ObservableProperty]
    public partial bool IsImporting { get; set; }
    partial void OnIsImportingChanged(bool value) => RefreshPresentation();

    [ObservableProperty]
    public partial bool HasItems { get; set; }
    partial void OnHasItemsChanged(bool value) => RefreshPresentation();

    public bool IsEmpty => Presentation.ShowDropZone;
    public bool IsIdle => Presentation.IsIdle;
    public bool IsReviewWorkspaceEnabled => Presentation.IsReviewWorkspaceEnabled;

    [ObservableProperty]
    public partial bool IsResolvingReview { get; set; }
    partial void OnIsResolvingReviewChanged(bool value)
    {
        RefreshPresentation();
        NotifyReviewWorkspaceState();
        // A batch that finished during a review edit left its candidates waiting.
        if (!value)
            AutoImportIdentifiedAsync().Observe(_logger, "Import.AutoImport");
    }

    public int ImportableCount => Items.Count(item => ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath));
    public bool CanConfirmImport => Presentation.CanStartImport;

    /// <summary>
    /// Importable cards with no identified author. They go to the unknown
    /// folder, which the user should agree to rather than discover later.
    /// </summary>
    public int UnidentifiedImportableCount => Items.Count(item =>
        ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath)
        && !ImportReviewPolicy.IsIdentified(item.Status, !string.IsNullOrWhiteSpace(item.AuthorId)));

    public string ImportActionText => LinkMatch.IsArtworkLookupPending
        ? GetLocalizedString("Import_Action_LookupPending")
        : string.Format(GetLocalizedString("Import_ActionCount"), ImportableCount);
    public string ImportCompactActionText => LinkMatch.IsArtworkLookupPending
        ? GetLocalizedString("Import_Action_LookupPendingCompact")
        : string.Format(GetLocalizedString("Import_ActionCountCompact"), ImportableCount);



    internal static int MissingNamesShown => ImportLinkMatchViewModel.MissingNamesShown;
    internal static string NamesWithMore(IReadOnlyList<string> names) => ImportLinkMatchViewModel.NamesWithMore(names);




    private void ScheduleLinkMatch(string? input) => LinkMatch.Schedule(input);

    private void ClearLinkMatch() => LinkMatch.Clear();

    internal ImportAuthorCheckViewModel AuthorCheck { get; }





    // Enter right after a paste: let the match that is already running finish, so the
    // fetch applies to the cards it selected. Bounded, because the fetch must not stall.
    private Task WaitForLinkMatchAsync() => LinkMatch.WaitForMatchAsync();

    // Fills the post-URL box from clipboard text. Fetching and applying stay with the user.
    // Returns true when the box took the text.





    [ObservableProperty]
    public partial bool HasAnalyzingItems { get; set; }

    [ObservableProperty]
    public partial bool HasFetchFailedItems { get; set; }

    [ObservableProperty]
    public partial bool HasUnknownItems { get; set; }
    partial void OnHasUnknownItemsChanged(bool value) => RefreshPresentation();

    public int AnalysisPendingCount => Board.AnalyzingItems.Count;



    // Summary counts
    [ObservableProperty] public partial int R18GCount { get; set; }
    [ObservableProperty] public partial int R18Count { get; set; }
    [ObservableProperty] public partial int AllAgesCount { get; set; }
    [ObservableProperty] public partial int SceneCount { get; set; }
    [ObservableProperty] public partial int CharaCount { get; set; }
    [ObservableProperty] public partial int CoordCount { get; set; }
    [ObservableProperty] public partial int CompletedCount { get; set; }
    [ObservableProperty]
    public partial int ReadyWithoutDestinationCount { get; set; }

    [ObservableProperty] public partial bool ShowRejectedWarning { get; set; }
    [ObservableProperty] public partial int RejectedCount { get; set; }

    // ── Mods and archives ───────────────────────────────────────────
    // Zipmods dropped with the cards get their own section of the list. They are not part of
    // the library: their box means "install", and the import button installs the checked ones
    // into the gallery's folder under each game's mods folder.





    /// <summary>Whether unidentified cards go to the unknown folder with the rest. Shown, with their count, beside the import button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportPlanText))]
    public partial bool IncludeUnidentified { get; set; } = true;
    partial void OnIncludeUnidentifiedChanged(bool value) => RefreshPresentation();

    public int CardsToImportCount => Presentation.CardsToImportCount;
    public string IncludeUnidentifiedText => string.Format(GetLocalizedString("Import_IncludeUnidentified"), UnidentifiedImportableCount);

    /// <summary>What pressing Import will do, in a sentence.</summary>
    public string ImportPlanText
    {
        get
        {
            if (LinkMatch.IsArtworkLookupPending) return GetLocalizedString("Import_Action_LookupPending");
            var cards = CardsToImportCount;
            var mods = ModsPane.InstallableCount;
            return (cards, mods) switch
            {
                (0, 0) => GetLocalizedString("Import_Plan_Nothing"),
                (_, 0) => string.Format(GetLocalizedString("Import_Plan_Cards"), cards),
                (0, _) => string.Format(GetLocalizedString("Import_Plan_Mods"), mods),
                _ => string.Format(GetLocalizedString("Import_Plan_CardsAndMods"), cards, mods),
            };
        }
    }

    private Task StageModsAsync(IReadOnlyList<string> filePaths) => ModsPane.StageAsync(filePaths);

    internal void RemoveMod(ModReviewItem mod)
    {
        if (!IsReviewWorkspaceEnabled) return;
        ModsPane.Remove(mod);
    }

    /// <summary>The Mods header's box: install every installable mod, or none.</summary>
    internal void ToggleAllMods()
    {
        if (!IsReviewWorkspaceEnabled) return;
        ModsPane.ToggleAll();
    }

    private void ClearMods() => ModsPane.Clear();

    private Task<(int Installed, List<string> Failures)> InstallCheckedModsAsync() => ModsPane.InstallCheckedAsync();

    [ObservableProperty]
    public partial double ArtworkSubfolderThreshold { get; set; } = 1;

    [ObservableProperty]
    public partial bool UseVisualSimilarity { get; set; }

    private DispatcherTimer? _warningTimer;
    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private Task _settingsLoaded;

    internal ImportViewModel(
        ImportService importService,
        ImportExecutionCoordinator executionCoordinator,
        SettingsService settingsService,
        CapabilityRegistry capabilities,
        DispatcherQueue dispatcher,
        IAppLogger logger,
        IBackgroundActivityCenter? activities = null)
    {
        var activityCenter = activities ?? NullBackgroundActivityCenter.Instance;
        _importService = importService;
        _artworkAssignment = new ImportArtworkAssignment(importService.FetchArtworkInfoAsync);
        _reviewEditService = new ImportReviewEditService(importService.ResolveReviewArtworkInput,
            importService.FetchArtworkInfoAsync, (id, provider) => Assignment!.ResolveAuthor(id, provider).Name);
        _settingsService = settingsService;
        _capabilities = capabilities;
        _dispatcher = dispatcher;
        _logger = logger;

        Review = new ImportReviewViewModel(
            GetLocalizedString,
            action => _dispatcher.TryEnqueue(() => action()),
            capabilities.All<IAuthorSource>().Select(p => p.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase),
            capabilities.All<IArtworkSource>().Select(p => p.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase),
            () => Items.Count,
            () => ImportableCount,
            () => ReadyWithoutDestinationCount,
            () => Items.Count > 0 && Items.All(item => item.IsAlreadyInLibrary),
            () => IsReviewWorkspaceEnabled,
            ToggleAllMods);
        Review.PropertyChanged += OnReviewPropertyChanged;
        Review.StateChanged += RaiseImportStateTexts;

        _settingsLoaded = LoadSettingsAsync();

        Board = new ImportBoard(
            () => UseVisualSimilarity,
            items => CardGroupingService.GroupByVisualSimilarity(items),
            item => Assignment!.RememberBaseline(item),
            (name, id, providerId) => Assignment!.AddBatchAuthorIfLoaded(name, id, providerId),
            () => Assignment!.EnsureAuthorsLoaded());
        Intake = new ImportIntakeViewModel(
            importService, dispatcher, logger, Board, _settingsLoaded,
            StageModsAsync, OnBatchAnalyzedAsync, AfterBatchAsync, activityCenter, _resolutionCoordinator);

        ModsPane = new ImportModsViewModel(settingsService, logger, path => Intake.ArchiveNameOf(path), activityCenter);
        ModsPane.ModsChanged += OnModsChanged;
        ModsPane.SelectionChanged += OnModSelectionChanged;
        ModsPane.StatusChanged += () =>
        {
            RefreshPresentation();
            NotifyReviewWorkspaceState();
        };

        LinkMatch = new ImportLinkMatchViewModel(
            importService,
            new PostLinkLookup(capabilities.All<ILinkInspector>(), logger),
            logger,
            () => Review.ReviewStates,
            () => Review.HasSelectedReviewItems,
            () => IsReviewWorkspaceEnabled,
            predicate => Review.Workspace.SetSelection(predicate),
            () => ModsPane.Items,
            ct => ModsPane.GetInstalledNameLookupAsync(ct));
        LinkMatch.PropertyChanged += OnLinkMatchPropertyChanged;

        AuthorCheck = new ImportAuthorCheckViewModel(
            importService,
            capabilities,
            LinkMatch,
            _reviewEditService,
            Review,
            Items,
            logger,
            () => IsReviewWorkspaceEnabled,
            value => IsResolvingReview = value,
            CaptureUndo,
            RemoveItemFromManualContainers,
            PlaceItemInTree,
            () => ReResolveDestinationsAsync(),
            UpdateCounts,
            ReconcileReviewStatesIfVisible);
        AuthorCheck.PropertyChanged += OnAuthorCheckPropertyChanged;

        Execution = new ImportExecutionViewModel(
            importService,
            executionCoordinator,
            logger,
            Items,
            () => CanConfirmImport,
            () => IncludeUnidentified,
            value => IsImporting = value,
            value => IsResolvingReview = value,
            RemoveItemsFromWorkspace,
            UpdateCounts,
            ReconcileReviewStatesIfVisible,
            InstallCheckedModsAsync,
            AutoImportIdentifiedAsync,
            activityCenter);
        Execution.PropertyChanged += OnExecutionPropertyChanged;

        Assignment = new ImportAssignmentViewModel(
            importService,
            _artworkAssignment,
            Board,
            Items,
            Review,
            _dispatcher,
            _logger,
            () => IsReviewWorkspaceEnabled,
            PlaceItemInTree,
            RemoveItemFromManualContainers,
            () => ReResolveDestinationsAsync(),
            UpdateCounts);
        Assignment.PropertyChanged += OnAssignmentPropertyChanged;

        Board.Reset += OnBoardReset;
        Board.ItemsChanged += OnBoardItemsChanged;
        Board.ItemChanged += OnBoardItemChanged;
        Board.AnalyzingChanged += OnBoardAnalyzingChanged;
        Board.FetchFailedChanged += OnBoardFetchFailedChanged;
        Board.UnknownChanged += OnBoardUnknownChanged;
        Intake.PropertyChanged += OnIntakePropertyChanged;

        RefreshPresentation();
    }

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
    private bool _itemRefreshQueued;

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

    private void PlaceItemInTree(ImportItem item) => Board.PlaceItemInTree(item);

    private void MoveFetchFailed(ImportItem item) => Board.MoveFetchFailed(item);

    public Task<ReverseImageSearchResult?> SearchSauceNaoForFetchFailedGroupAsync(
        ImportArtworkGroup group,
        CancellationToken ct) => Assignment.SearchSauceNaoForFetchFailedGroupAsync(group, ct);

    public Task<ReverseImageSearchResult?> SearchSauceNaoForUnknownGroupAsync(
        ImportUnknownGroup group,
        CancellationToken ct) => Assignment.SearchSauceNaoForUnknownGroupAsync(group, ct);

    public Task<ReverseImageSearchResult?> SearchSauceNaoForFilesAsync(
        IReadOnlyList<ImportItem> files,
        CancellationToken ct) => Assignment.SearchSauceNaoForFilesAsync(files, ct);

    public Task ApplySauceNaoResultToFetchFailedGroupAsync(
        ImportArtworkGroup group,
        ReverseImageSearchResult result,
        ContentRating rating) => Assignment.ApplySauceNaoResultToFetchFailedGroupAsync(group, result, rating);

    public Task ApplySauceNaoResultToUnknownGroupAsync(
        ImportUnknownGroup group,
        ReverseImageSearchResult result,
        ContentRating rating) => Assignment.ApplySauceNaoResultToUnknownGroupAsync(group, result, rating);




    private void MoveToUnknown(ImportItem item) => Board.MoveToUnknown(item);

    private void FlushPendingUnknowns() => Board.FlushPendingUnknowns();

    // Cards from finished batches whose file name gave an artwork id. Checked
    // once nothing else runs, then cleared; whatever does not qualify stays
    // in the review workspace like any other card.
    private readonly HashSet<ImportItem> _autoImportCandidates = [];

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

    private static string GetLocalizedString(string key) => UiText.Get(key);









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

    private void ShowRejectedFiles(int count)
    {
        RejectedCount = count;
        ShowRejectedWarning = true;

        _warningTimer?.Stop();
        _warningTimer = new DispatcherTimer { Interval = AppTiming.ToastLong };
        _warningTimer.Tick += (_, _) =>
        {
            _warningTimer.Stop();
            ShowRejectedWarning = false;
        };
        _warningTimer.Start();
    }

    private async Task LoadSettingsAsync()
    {
        var config = await _settingsService.LoadConfigAsync();
        ArtworkSubfolderThreshold = config.ArtworkSubfolderThreshold;
        UseVisualSimilarity = config.UseVisualSimilarity;
    }

    partial void OnArtworkSubfolderThresholdChanged(double value)
    {
        if (HasItems)
            DebouncedReResolveAsync().Observe(_logger, "Import.DebouncedResolve");
    }

    partial void OnUseVisualSimilarityChanged(bool value)
    {
        RegroupUnknowns();

        if (HasItems)
            DebouncedReResolveAsync().Observe(_logger, "Import.DebouncedResolve");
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
    [RelayCommand] private Task ApplyReviewAuthorAsync() => ApplyReviewChangesAsync(false, true, false);
    [RelayCommand] private Task ApplyReviewRatingAsync() => ApplyReviewChangesAsync(false, false, true);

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



    private void RemoveItemFromManualContainers(ImportItem item) => Board.RemoveItemFromManualContainers(item);

    // ── Manual assignment (ImportAssignmentViewModel) ───────────────────────
    public string? ResolveAuthorName(string authorId) => Assignment.ResolveAuthorName(authorId);

    private void UpdateSelectionCounts() => Assignment.UpdateSelectionCounts();

    private void CaptureUndo(ManualAssignmentSource source, IReadOnlyList<ImportItem> items) =>
        Assignment.Capture(source, items);

    private void OnAssignmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
    }

}
