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

public partial class ImportViewModel : ObservableObject
{
    /// <summary>
    /// Files the rating of the cards an import committed (the card state
    /// service's <c>FileImportedRatingsAsync</c>). Set by the app; null leaves
    /// ratings to the folders, as in tests that build this alone.
    /// </summary>
    internal Func<IReadOnlyList<string>, IEnumerable<ImportItem>, Task>? FileCommittedRatings { get; set; }

    private readonly ImportService _importService;
    private readonly ImportArtworkAssignment _artworkAssignment;
    private readonly ImportReviewEditService _reviewEditService;
    private readonly ImportExecutionCoordinator _executionCoordinator;
    private readonly CapabilityRegistry _capabilities;
    private readonly DispatcherQueue _dispatcher;

    internal ImportBoard Board { get; }
    internal ImportIntakeViewModel Intake { get; }
    internal ImportModsViewModel ModsPane { get; }
    internal ImportLinkMatchViewModel LinkMatch { get; }
    public IAsyncRelayCommand AddFilesCommand => Intake.AddFilesCommand;

    // Flat collection used by ImportService (source of truth for all items)
    public ObservableCollection<ImportItem> Items => Board.Items;

    // Tree collections for the matched tab
    public ObservableCollection<ImportItem> AnalyzingItems => Board.AnalyzingItems;
    public ObservableCollection<ImportRatingGroup> MatchedGroups => Board.MatchedGroups;

    // Items whose artwork ID was parsed but API fetch returned null (deleted/private),
    // grouped by artwork ID so multi-page posts stay together.
    public ObservableCollection<ImportArtworkGroup> FetchFailedGroups => Board.FetchFailedGroups;

    // Grouped collection for the unknown tab (filename didn't match any provider pattern)
    public ObservableCollection<ImportUnknownGroup> UnknownGroups => Board.UnknownGroups;

    // Flattened, UI-only projection of all workspace items. This deliberately does
    // not replace the legacy groups used by the manual-assignment workflows.
    public ObservableCollection<ImportItemReviewState> ReviewStates => _reviewWorkspace.States;
    public AdvancedCollectionView ReviewedItemsView { get; }
    public ObservableCollection<string> ReviewAuthorProviderIds { get; } = [];
    public ObservableCollection<string> ReviewArtworkProviderIds { get; } = [];

    // Authors available for manual assignment, split for grouped display
    public ObservableCollection<SelectableAuthor> BatchAuthors { get; } = [];
    public ObservableCollection<SelectableAuthor> LibraryAuthors { get; } = [];
    private bool _authorsLoaded;

    private readonly ImportManualAssignmentHistory _manualHistory = new();
    private readonly ImportReviewWorkspace _reviewWorkspace;
    private bool _suspendItemCollectionRefresh;

    public bool IsAnalyzing => Intake.IsAnalyzing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanConfirmImport))]
    [NotifyPropertyChangedFor(nameof(IsReviewWorkspaceEnabled))]
    [NotifyCanExecuteChangedFor(nameof(RefreshLibraryIndexCommand), nameof(ConfirmImportCommand))]
    public partial bool IsImporting { get; set; }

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasItems { get; set; }

    public bool IsEmpty => !HasItems;
    public bool IsIdle => !IsAnalyzing && !IsImporting;
    public bool IsReviewWorkspaceEnabled => IsIdle && !IsResolvingReview;
    [ObservableProperty]
    public partial bool IsResolvingReview { get; set; }
    partial void OnIsResolvingReviewChanged(bool value)
    {
        NotifyReviewWorkspaceState();
        // A batch that finished during a review edit left its candidates waiting.
        if (!value)
            AutoImportIdentifiedAsync().Observe(_logger, "Import.AutoImport");
    }
    public int ImportableCount => Items.Count(item => ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath));
    public bool CanConfirmImport => IsReviewWorkspaceEnabled && !IsArtworkLookupPending
        && (CardsToImportCount > 0 || ModsToInstallCount > 0);

    /// <summary>
    /// A post URL typed but not yet applied. Importing then would file the
    /// cards it was meant for without that post, so the import waits until a
    /// fetch succeeds (which empties the box) or the user clears it. A failed
    /// fetch leaves the text, and so the cards still unidentified, in place.
    /// </summary>
    public bool IsArtworkLookupPending => LinkMatch.IsArtworkLookupPending;

    /// <summary>
    /// Importable cards with no identified author. They go to the unknown
    /// folder, which the user should agree to rather than discover later.
    /// </summary>
    public int UnidentifiedImportableCount => Items.Count(item =>
        ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath)
        && !ImportReviewPolicy.IsIdentified(item.Status, !string.IsNullOrWhiteSpace(item.AuthorId)));
    public Visibility AnalysisLoadingVisibility => IsAnalyzing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FlatReviewWorkspaceVisibility => ReviewStates.Count > 0
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility EmptyReviewWorkspaceVisibility => !IsAnalyzing && ReviewStates.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility FilteredReviewEmptyVisibility => !IsAnalyzing && ReviewStates.Count > 0 && ReviewedItemsView.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility UnknownEmptyVisibility => !IsAnalyzing && !HasUnknownItems
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility UnknownLoadingVisibility => IsAnalyzing && !HasUnknownItems
        ? Visibility.Visible
        : Visibility.Collapsed;
    public int ReviewFilterIndex
    {
        get => SelectedReviewFilter switch { "AllAges" => 1, "R18" => 2, "R18G" => 3, _ => 0 };
        set => SelectedReviewFilter = value switch { 1 => "AllAges", 2 => "R18", 3 => "R18G", _ => "All" };
    }
    public ObservableCollection<ImportReviewRow> ReviewRows => _reviewWorkspace.Rows;
    public IReadOnlyList<ImportItem> SelectedVisibleReviewItems => _reviewWorkspace.SelectedItems;

    public string ReviewSummaryText => string.Format(GetLocalizedString("Import_Review_Summary"), Items.Count, ImportableCount);
    public string ReviewSelectionText => string.Format(GetLocalizedString("Import_Review_SelectionCount"), ReviewedItemsView.Count, SelectedReviewCount);
    public string ImportActionText => IsArtworkLookupPending
        ? GetLocalizedString("Import_Action_LookupPending")
        : string.Format(GetLocalizedString("Import_ActionCount"), ImportableCount);
    public string ImportCompactActionText => IsArtworkLookupPending
        ? GetLocalizedString("Import_Action_LookupPendingCompact")
        : string.Format(GetLocalizedString("Import_ActionCountCompact"), ImportableCount);
    public Visibility ReviewSelectionEditorVisibility => HasSelectedReviewItems
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility ReviewSelectionPromptVisibility => HasSelectedReviewItems
        ? Visibility.Collapsed
        : Visibility.Visible;
    public string ReviewEmptyTitle => ReadyWithoutDestinationCount > 0
        ? GetLocalizedString("Import_Review_NoDestination_Title")
        : GetLocalizedString(Items.Count > 0 && Items.All(item => item.IsAlreadyInLibrary)
            ? "Import_Review_AlreadyInLibrary_Title" : "Import_ReviewEmpty_Title");
    public string ReviewEmptyDescription => ReadyWithoutDestinationCount > 0
        ? string.Format(GetLocalizedString("Import_Review_NoDestination_Description"), ReadyWithoutDestinationCount)
        : GetLocalizedString(Items.Count > 0 && Items.All(item => item.IsAlreadyInLibrary)
            ? "Import_Review_AlreadyInLibrary_Description" : "Import_ReviewEmpty_Description");

    public int SelectedReviewCount => _reviewWorkspace.SelectedCount;
    public bool HasSelectedReviewItems => SelectedReviewCount > 0;
    public string SelectedReviewCountText => string.Format(GetLocalizedString("Import_SelectionCount"), SelectedReviewCount);
    public bool? IsAllReviewSelected
    {
        get => _reviewWorkspace.AllSelected;
        set { if (_reviewWorkspace.AllSelected != value) _reviewWorkspace.SelectAll(value); }
    }
    public string SelectedReviewFilter
    {
        get => _reviewWorkspace.Filter;
        set { if (_reviewWorkspace.Filter != value) _reviewWorkspace.SetFilter(value); }
    }

    [ObservableProperty]
    public partial string? ReviewAuthorProviderId { get; set; }

    [ObservableProperty]
    public partial string? ReviewAuthorId { get; set; }

    internal static int MissingNamesShown => ImportLinkMatchViewModel.MissingNamesShown;
    internal static string NamesWithMore(IReadOnlyList<string> names) => ImportLinkMatchViewModel.NamesWithMore(names);

    public string? ReviewArtworkProviderId
    {
        get => LinkMatch.ReviewArtworkProviderId;
        set => LinkMatch.ReviewArtworkProviderId = value;
    }

    public string? ReviewArtworkId
    {
        get => LinkMatch.ReviewArtworkId;
        set => LinkMatch.ReviewArtworkId = value;
    }

    public string LinkMatchText => LinkMatch.LinkMatchText;
    public Visibility LinkMatchVisibility => LinkMatch.LinkMatchVisibility;
    public string LinkMissingText => LinkMatch.LinkMissingText;
    public Visibility LinkMissingVisibility => LinkMatch.LinkMissingVisibility;
    public IReadOnlyList<ListedFile> LinkMissingFiles => LinkMatch.LinkMissingFiles;
    public IReadOnlyList<ListedFile> LinkInLibraryFiles => LinkMatch.LinkInLibraryFiles;
    public IReadOnlyList<UnstartedFolder> LinkUnstartedFolders => LinkMatch.LinkUnstartedFolders;
    public string LinkUnstartedText => LinkMatch.LinkUnstartedText;
    public Visibility LinkUnstartedVisibility => LinkMatch.LinkUnstartedVisibility;
    public string LinkInLibraryText => LinkMatch.LinkInLibraryText;
    public Visibility LinkInLibraryVisibility => LinkMatch.LinkInLibraryVisibility;

    private void ScheduleLinkMatch(string? input) => LinkMatch.Schedule(input);

    private void ClearLinkMatch() => LinkMatch.Clear();

    // ── Checking an author's posts against the cards in the list ───────────────

    /// <summary>Whether an author check can work: something lists an author's posts and something reads their links.</summary>
    public bool CanCheckAuthors => _capabilities.All<IAuthorPostSource>().Count > 0 && LinkMatch.HasInspectors;
    public Visibility AuthorCheckVisibility => CanCheckAuthors ? Visibility.Visible : Visibility.Collapsed;

    public bool HasReviewCards => Items.Count > 0;

    /// <summary>File names of every card in the list, for the author check.</summary>
    public IReadOnlyList<string> ReviewCardNames => Items.Select(item => item.FileName).ToList();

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

        var libraryHas = await LinkMatch.GetLibraryLookupAsync(ct);
        var checker = new AuthorPostChecker(
            lister.ListPostsAsync,
            (id, token) => _importService.FetchArtworkInfoAsync(id, token),
            (description, token) => LinkMatch.InspectPostLinksAsync(description, token));
        return await checker.CheckAsync(author, cards, libraryHas, progress, ct);
    }

    /// <summary>
    /// Fetches each post an author check found and applies it to the dropped cards that post
    /// lists: the same thing the post-address box does for the selected cards, for every post
    /// of the check at once. Returns how many cards and how many posts were applied.
    /// </summary>
    internal async Task<(int Cards, int Posts)> ApplyAuthorCheckAsync(IReadOnlyList<AuthorPostCheckEntry> entries)
    {
        if (!IsReviewWorkspaceEnabled || entries.Count == 0) return (0, 0);

        IsResolvingReview = true;
        ReviewBatchStatusText = GetLocalizedString("Import_Review_Working");
        int cards = 0, posts = 0;
        try
        {
            foreach (var entry in entries)
            {
                // Only the cards this post owns: one that a more specific post also lists goes there,
                // not to the post that links the whole archive.
                var names = new HashSet<string>(entry.ClaimedCards ?? [], StringComparer.OrdinalIgnoreCase);
                if (names.Count == 0) continue;
                var items = Items
                    .Where(item => !item.IsAlreadyInLibrary && names.Contains(item.FileName))
                    .ToList();
                if (items.Count == 0) continue;

                var request = new ImportReviewEditRequest(
                    true, false, false, entry.Post.Id, entry.Post.ProviderId, null, null, 0);
                if (ImportReviewEditService.Validate(request) != ImportReviewEditStatus.Ready) continue;

                var prepared = await _reviewEditService.PrepareAsync(request, CancellationToken.None);
                if (prepared.Status != ImportReviewEditStatus.Ready) continue;

                CaptureUndo(ManualAssignmentSource.FlatReview, items);
                var applied = 0;
                foreach (var item in items)
                {
                    if (!prepared.Edit!.Apply(item)) continue;
                    RemoveItemFromManualContainers(item);
                    item.ErrorMessage = null;
                    item.Status = ImportItemStatus.ReadyToImport;
                    PlaceItemInTree(item);
                    applied++;
                }
                if (applied > 0) { cards += applied; posts++; }
            }

            await ReResolveDestinationsAsync();
            UpdateCounts();
            _reviewWorkspace.SetSelection(_ => false);
            ReviewBatchStatusText = GetLocalizedString("Import_Review_BatchApplied");
            ReconcileReviewStatesIfVisible();
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.AuthorCheckApply", ex);
            ReviewBatchStatusText = GetLocalizedString("Import_Review_ActionFailed");
            throw;
        }
        finally { IsResolvingReview = false; }
        return (cards, posts);
    }

    // Enter right after a paste: let the match that is already running finish, so the
    // fetch applies to the cards it selected. Bounded, because the fetch must not stall.
    private Task WaitForLinkMatchAsync() => LinkMatch.WaitForMatchAsync();

    // Fills the post-URL box from clipboard text. Fetching and applying stay with the user.
    // Returns true when the box took the text.
    public bool TryFillArtworkFromClipboard(string? text) => LinkMatch.TryFillFromClipboard(text);

    [ObservableProperty]
    public partial int ReviewRatingOverrideIndex { get; set; }

    [ObservableProperty]
    public partial string ReviewBatchStatusText { get; set; } = string.Empty;
    public Visibility ReviewBatchStatusVisibility => string.IsNullOrWhiteSpace(ReviewBatchStatusText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnReviewBatchStatusTextChanged(string value) => OnPropertyChanged(nameof(ReviewBatchStatusVisibility));
    public Visibility ClearReviewRatingFilterVisibility => SelectedReviewFilter == "All" ? Visibility.Collapsed : Visibility.Visible;
    public string ReviewFilterEmptyText => GetLocalizedString("Import_Review_FilterEmpty.Text");

    public string TransactionProgressCountsText => ExecutionProgress is null
        ? string.Empty
        : string.Format(
            GetLocalizedString("Import_Progress_Counters"),
            ExecutionProgress.SuccessCount,
            ExecutionProgress.FailedCount,
            ExecutionProgress.WarningCount);

    [ObservableProperty]
    public partial bool HasAnalyzingItems { get; set; }

    [ObservableProperty]
    public partial bool HasFetchFailedItems { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnknownEmptyVisibility), nameof(UnknownLoadingVisibility))]
    public partial bool HasUnknownItems { get; set; }

    public int AnalysisPendingCount => Board.AnalyzingItems.Count;
    public int AnalysisTotalCount => Intake.AnalysisTotalCount;
    public int AnalysisCompletedCount => Intake.AnalysisCompletedCount;
    public int AnalysisProgressPercent => Intake.AnalysisProgressPercent;
    public string AnalysisStatusText => Intake.AnalysisStatusText;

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

    // Summary counts
    [ObservableProperty] public partial int R18GCount { get; set; }
    [ObservableProperty] public partial int R18Count { get; set; }
    [ObservableProperty] public partial int AllAgesCount { get; set; }
    [ObservableProperty] public partial int SceneCount { get; set; }
    [ObservableProperty] public partial int CharaCount { get; set; }
    [ObservableProperty] public partial int CoordCount { get; set; }
    [ObservableProperty] public partial int CompletedCount { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReviewEmptyTitle), nameof(ReviewEmptyDescription))]
    public partial int ReadyWithoutDestinationCount { get; set; }

    [ObservableProperty] public partial bool ShowRejectedWarning { get; set; }
    [ObservableProperty] public partial int RejectedCount { get; set; }

    // ── Mods and archives ───────────────────────────────────────────
    // Zipmods dropped with the cards get their own section of the list. They are not part of
    // the library: their box means "install", and the import button installs the checked ones
    // into the gallery's folder under each game's mods folder.
    public IReadOnlyList<ModReviewItem> Mods => ModsPane.Items;

    /// <summary>The outcome of the last import: cards, mods, links and what was skipped, in one place.</summary>
    [ObservableProperty] public partial bool ShowImportResult { get; set; }
    [ObservableProperty] public partial string ImportResultTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImportResultMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial Microsoft.UI.Xaml.Controls.InfoBarSeverity ImportResultSeverity { get; set; }

    /// <summary>Whether unidentified cards go to the unknown folder with the rest. Shown, with their count, beside the import button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportPlanText), nameof(CanConfirmImport))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmImportCommand))]
    public partial bool IncludeUnidentified { get; set; } = true;

    public int ModsToInstallCount => ModsPane.InstallableCount;
    public int CardsToImportCount => IncludeUnidentified ? ImportableCount : ImportableCount - UnidentifiedImportableCount;
    public string IncludeUnidentifiedText => string.Format(GetLocalizedString("Import_IncludeUnidentified"), UnidentifiedImportableCount);
    public Visibility IncludeUnidentifiedVisibility => UnidentifiedImportableCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What pressing Import will do, in a sentence.</summary>
    public string ImportPlanText
    {
        get
        {
            if (IsArtworkLookupPending) return GetLocalizedString("Import_Action_LookupPending");
            var cards = CardsToImportCount;
            var mods = ModsToInstallCount;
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
    [NotifyCanExecuteChangedFor(nameof(UndoManualAssignmentCommand))]
    public partial bool CanUndoManualAssignment { get; set; }

    [ObservableProperty]
    public partial double ArtworkSubfolderThreshold { get; set; } = 1;

    [ObservableProperty]
    public partial bool UseVisualSimilarity { get; set; }

    private DispatcherTimer? _warningTimer;
    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private Task _settingsLoaded;

    internal ImportViewModel(ImportService importService, ImportExecutionCoordinator executionCoordinator, SettingsService settingsService, CapabilityRegistry capabilities, DispatcherQueue dispatcher, IAppLogger logger)
    {
        _importService = importService;
        _artworkAssignment = new ImportArtworkAssignment(importService.FetchArtworkInfoAsync);
        _reviewEditService = new ImportReviewEditService(importService.ResolveReviewArtworkInput,
            importService.FetchArtworkInfoAsync, (id, provider) => ResolveAuthor(id, provider).Name);
        _executionCoordinator = executionCoordinator;
        _settingsService = settingsService;
        _capabilities = capabilities;
        _dispatcher = dispatcher;
        _logger = logger;

        _reviewWorkspace = new ImportReviewWorkspace(GetLocalizedString,
            action => _dispatcher.TryEnqueue(() => action()));
        ReviewedItemsView = new AdvancedCollectionView(_reviewWorkspace.VisibleItems, false);
        _reviewWorkspace.Changed += OnReviewWorkspaceChanged;
        _reviewWorkspace.RowsChanged += OnReviewRowsChanged;
        foreach (var id in capabilities.All<IAuthorSource>().Select(p => p.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase))
            ReviewAuthorProviderIds.Add(id);
        foreach (var id in capabilities.All<IArtworkSource>().Select(p => p.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase))
            ReviewArtworkProviderIds.Add(id);

        _settingsLoaded = LoadSettingsAsync();

        Board = new ImportBoard(
            () => UseVisualSimilarity,
            items => CardGroupingService.GroupByVisualSimilarity(items),
            _manualHistory.RememberBaseline,
            AddBatchAuthorIfLoaded,
            EnsureAuthorsLoaded);
        Intake = new ImportIntakeViewModel(
            importService, dispatcher, logger, Board, _settingsLoaded,
            StageModsAsync, OnBatchAnalyzedAsync, AfterBatchAsync);

        ModsPane = new ImportModsViewModel(settingsService, logger, path => Intake.ArchiveNameOf(path));
        ModsPane.ModsChanged += OnModsChanged;
        ModsPane.SelectionChanged += OnModSelectionChanged;
        ModsPane.StatusChanged += () => NotifyReviewWorkspaceState();

        LinkMatch = new ImportLinkMatchViewModel(
            importService,
            new PostLinkLookup(capabilities.All<ILinkInspector>(), logger),
            logger,
            () => ReviewStates,
            () => HasSelectedReviewItems,
            () => IsReviewWorkspaceEnabled,
            predicate => _reviewWorkspace.SetSelection(predicate),
            () => ModsPane.Items,
            ct => ModsPane.GetInstalledNameLookupAsync(ct));
        LinkMatch.PropertyChanged += OnLinkMatchPropertyChanged;

        Board.Reset += OnBoardReset;
        Board.ItemsChanged += OnBoardItemsChanged;
        Board.ItemChanged += OnBoardItemChanged;
        Board.AnalyzingChanged += OnBoardAnalyzingChanged;
        Board.FetchFailedChanged += OnBoardFetchFailedChanged;
        Board.UnknownChanged += OnBoardUnknownChanged;
        Intake.PropertyChanged += OnIntakePropertyChanged;
    }

    private void OnBoardAnalyzingChanged()
    {
        HasAnalyzingItems = Board.AnalyzingItems.Count > 0;
        OnPropertyChanged(nameof(AnalysisPendingCount));
    }

    private void OnBoardFetchFailedChanged()
    {
        HasFetchFailedItems = Board.FetchFailedGroups.Count > 0;
        UpdateSelectedFetchFailedCount();
    }

    private void UpdateSelectedFetchFailedCount() =>
        SelectedFetchFailedCount = Board.FetchFailedGroups.Count(g => g.IsSelected);

    private void OnBoardUnknownChanged()
    {
        HasUnknownItems = Board.UnknownGroups.Count > 0;
        UpdateSelectedUnknownCount();
    }

    private void UpdateSelectedUnknownCount() =>
        SelectedUnknownCount = Board.UnknownGroups.Count(g => g.IsSelected);

    private void OnModsChanged()
    {
        _reviewWorkspace.SetMods(ModsPane.Items);
        UpdateCounts();
        NotifyReviewWorkspaceState();
    }

    private void OnModSelectionChanged()
    {
        _reviewWorkspace.RefreshModSelection();
        NotifyReviewWorkspaceState();
    }

    private void OnLinkMatchPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
        if (e.PropertyName is nameof(ImportLinkMatchViewModel.IsArtworkLookupPending))
            NotifyReviewWorkspaceState();
    }

    private void EnsureAuthorsLoaded()
    {
        if (_authorsLoaded) return;
        _authorsLoaded = true;
        LoadAvailableAuthorsAsync().Observe(_logger, "Import.LoadAvailableAuthors");
    }

    private void OnIntakePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ImportIntakeViewModel.IsAnalyzing):
                OnPropertyChanged(nameof(IsAnalyzing));
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(CanConfirmImport));
                OnPropertyChanged(nameof(AnalysisLoadingVisibility));
                OnPropertyChanged(nameof(UnknownEmptyVisibility));
                OnPropertyChanged(nameof(UnknownLoadingVisibility));
                RefreshLibraryIndexCommand.NotifyCanExecuteChanged();
                ConfirmImportCommand.NotifyCanExecuteChanged();
                OnIntakeIsAnalyzingChanged();
                break;
            case nameof(ImportIntakeViewModel.AnalysisTotalCount):
            case nameof(ImportIntakeViewModel.AnalysisCompletedCount):
                OnPropertyChanged(nameof(AnalysisTotalCount));
                OnPropertyChanged(nameof(AnalysisCompletedCount));
                OnPropertyChanged(nameof(AnalysisProgressPercent));
                OnPropertyChanged(nameof(AnalysisStatusText));
                break;
        }
    }

    private void OnIntakeIsAnalyzingChanged()
    {
        if (Intake.IsAnalyzing)
        {
            // New cards are coming: a result kept from the previous post no longer describes the list.
            if (string.IsNullOrWhiteSpace(ReviewArtworkId)) ClearLinkMatch();
            NotifyReviewWorkspaceState();
            return;
        }

        ReconcileReviewStates();
        // After the reconcile: a match started earlier would see the list without the new cards.
        // A URL is waiting, so match the cards that just arrived.
        if (!string.IsNullOrWhiteSpace(ReviewArtworkId))
            ScheduleLinkMatch(ReviewArtworkId);
    }

    [RelayCommand]
    private void ToggleAllUnknownSelection()
    {
        bool shouldSelect = SelectedUnknownCount < UnknownGroups.Count;
        foreach (var group in UnknownGroups)
            group.IsSelected = shouldSelect;

        UpdateSelectedUnknownCount();
    }

    [RelayCommand]
    private void ToggleAllFetchFailedSelection()
    {
        bool shouldSelect = SelectedFetchFailedCount < FetchFailedGroups.Count;
        foreach (var group in FetchFailedGroups)
            group.IsSelected = shouldSelect;

        UpdateSelectedFetchFailedCount();
    }

    [RelayCommand]
    private void SetBatchRatingForFetchFailed(ContentRating rating)
    {
        foreach (var group in FetchFailedGroups.Where(g => g.IsSelected))
            foreach (var item in group.Files)
                item.Rating = rating;

        UpdateCounts();
    }

    [RelayCommand]
    private void SetBatchRatingForUnknown(ContentRating rating)
    {
        foreach (var group in UnknownGroups.Where(g => g.IsSelected))
            foreach (var item in group.Files)
                item.Rating = rating;

        UpdateCounts();
    }

    private void OnBoardReset()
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
        Intake.ResetProgress();
        CanUndoManualAssignment = false;
        _authorsLoaded = false;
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

    // Every property an import step sets on a card lands here. A step touches hundreds of
    // cards and several properties on each, and each landing used to recount every card and
    // re-reconcile the whole review list, which is quadratic and froze the page. The counts
    // and the list are only read once the step is over, so one pass per dispatcher turn serves.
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

        // Phase 2 completes through a dispatcher callback.  The preceding
        // destination pass can therefore have observed this item while it was
        // still Analyzing and skipped it.  Coalesce one final pass after Ready
        // transitions so every accepted card receives a destination.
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

    private async Task LoadAvailableAuthorsAsync()
    {
        try
        {
            var known = await _importService.GetKnownAuthorsAsync(CancellationToken.None);
            _dispatcher.TryEnqueue(() =>
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Batch authors first (from current import)
                foreach (var ratingGroup in MatchedGroups)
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

    public string? ResolveAuthorName(string authorId)
        => ResolveAuthor(authorId).Name;

    private (string Name, string? ProviderId) ResolveAuthor(string authorId, string? preferredProviderId = null)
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

    public async Task<ReverseImageSearchResult?> SearchSauceNaoForFetchFailedGroupAsync(
        ImportArtworkGroup group,
        CancellationToken ct) =>
        await SearchSauceNaoForFilesAsync(group.Files, ct);

    public async Task<ReverseImageSearchResult?> SearchSauceNaoForUnknownGroupAsync(
        ImportUnknownGroup group,
        CancellationToken ct) =>
        await SearchSauceNaoForFilesAsync(group.Files, ct);

    public async Task<ReverseImageSearchResult?> SearchSauceNaoForFilesAsync(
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

    public async Task ApplySauceNaoResultToFetchFailedGroupAsync(
        ImportArtworkGroup group,
        ReverseImageSearchResult result,
        ContentRating rating)
    {
        var files = group.Files.ToList();
        if (files.Count == 0)
            return;

        CaptureUndo(ManualAssignmentSource.FetchFailed, files);

        foreach (var item in files)
            ImportSearchResultAssignment.Apply(item, result, rating, ImportSearchResultAssignmentMode.FetchFailed);

        FetchFailedGroups.Remove(group);

        foreach (var item in files)
            PlaceItemInTree(item);

        AddBatchAuthorIfLoaded(result.AuthorName, result.AuthorId, result.ArtworkId?.ProviderId);

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    public async Task ApplySauceNaoResultToUnknownGroupAsync(
        ImportUnknownGroup group,
        ReverseImageSearchResult result,
        ContentRating rating)
    {
        var files = group.Files.ToList();
        if (files.Count == 0)
            return;

        CaptureUndo(ManualAssignmentSource.Unknown, files);

        foreach (var item in files)
            ImportSearchResultAssignment.Apply(item, result, rating, ImportSearchResultAssignmentMode.Unknown);

        UnknownGroups.Remove(group);

        foreach (var item in files)
            PlaceItemInTree(item);

        AddBatchAuthorIfLoaded(result.AuthorName, result.AuthorId, result.ArtworkId?.ProviderId);

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    private void AddBatchAuthorIfLoaded(string authorName, string authorId, string? providerId)
    {
        if (!_authorsLoaded) return;
        var key = AuthorKey(providerId, authorId);
        if (BatchAuthors.Any(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) return;
        var libraryMatch = LibraryAuthors.FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (libraryMatch is not null)
            LibraryAuthors.Remove(libraryMatch);
        BatchAuthors.Add(new SelectableAuthor(authorName, authorId, providerId));
    }

    private void MoveToUnknown(ImportItem item) => Board.MoveToUnknown(item);

    private void FlushPendingUnknowns() => Board.FlushPendingUnknowns();

    [RelayCommand]
    private async Task AssignAuthorToUnknownGroupAsync(ImportUnknownGroup group)
    {
        if (!group.CanAssignAuthor) return;

        var files = group.Files.ToList();
        CaptureUndo(ManualAssignmentSource.Unknown, files);

        var id = group.ManualAuthorId.Trim();
        var author = ResolveAuthor(id, group.ManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, id, author.Name, author.ProviderId, ImportAuthorAssignmentMode.Unknown);

        UnknownGroups.Remove(group);
        foreach (var item in files)
            PlaceItemInTree(item);

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    [RelayCommand]
    private async Task AssignArtworkIdToUnknownGroupAsync(ImportUnknownGroup group)
    {
        if (!group.CanAssignArtworkId) return;

        var files = group.Files.ToList();
        CaptureUndo(ManualAssignmentSource.Unknown, files);

        UnknownGroups.Remove(group);

        var artworkId = _importService.CreateManualArtworkId(group.ManualArtworkId);

        await _artworkAssignment.ApplyAsync(files, artworkId, AnalyzingItems.Add, CancellationToken.None);

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    private bool CanAssignBatchAuthorIdToUnknown() =>
        SelectedUnknownCount > 0 && !string.IsNullOrWhiteSpace(BatchManualAuthorId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchAuthorIdToUnknown))]
    private async Task AssignBatchAuthorIdToUnknownAsync()
    {
        var groups = UnknownGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchManualAuthorId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        CaptureUndo(ManualAssignmentSource.Unknown, files);

        var id = BatchManualAuthorId.Trim();
        var author = ResolveAuthor(id, BatchManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, id, author.Name, author.ProviderId, ImportAuthorAssignmentMode.Unknown);

        foreach (var group in groups)
            UnknownGroups.Remove(group);

        foreach (var item in files)
            PlaceItemInTree(item);

        BatchManualAuthorId = null;
        BatchManualAuthorProviderId = null;

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    private bool CanAssignBatchArtworkIdToUnknown() =>
        SelectedUnknownCount > 0 && !string.IsNullOrWhiteSpace(BatchManualArtworkId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchArtworkIdToUnknown))]
    private async Task AssignBatchArtworkIdToUnknownAsync()
    {
        var groups = UnknownGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchManualArtworkId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        CaptureUndo(ManualAssignmentSource.Unknown, files);

        var artworkId = _importService.CreateManualArtworkId(BatchManualArtworkId);

        foreach (var group in groups)
            UnknownGroups.Remove(group);

        await _artworkAssignment.ApplyAsync(files, artworkId, AnalyzingItems.Add, CancellationToken.None);

        BatchManualArtworkId = null;

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    [RelayCommand]
    private void RemoveUnknownGroup(ImportUnknownGroup group)
    {
        var files = group.Files.ToList();
        UnknownGroups.Remove(group);
        foreach (var item in files)
            Items.Remove(item);
        UpdateCounts();
    }

    [RelayCommand]
    private void RemoveUnknownItem(ImportItem item)
    {
        foreach (var group in UnknownGroups.ToList())
        {
            if (!group.Files.Remove(item)) continue;
            if (group.Files.Count == 0)
                UnknownGroups.Remove(group);
            break;
        }
        Items.Remove(item);
        UpdateCounts();
    }


    // Cards from finished batches whose file name gave an artwork id. Checked
    // once nothing else runs, then cleared; whatever does not qualify stays
    // in the review workspace like any other card.
    private readonly HashSet<ImportItem> _autoImportCandidates = [];

    /// <summary>
    /// Everything a finished analysis batch sets off: publish the unknown groups, resolve
    /// destinations, remember the cards the auto-import may take, and report rejected files.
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
    /// Waits for every batch to finish, because another batch's destination
    /// resolution would otherwise run over cards being moved. The last batch
    /// to finish, or the import that was running, picks up the rest.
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

        await ExecuteImportAsync(eligible, "Import_Summary_AutoSuccess");
    }

    /// <summary>
    /// Asks the user what to do with each conflict, after everything else was imported. Null
    /// means the question was dismissed: the conflicting cards stay in the list, undecided.
    /// </summary>
    public Func<IReadOnlyList<ImportConflict>, Task<IReadOnlyDictionary<ImportConflict, ImportConflictChoice>?>>? ResolveConflicts { get; set; }

    [RelayCommand(CanExecute = nameof(CanConfirmImport))]
    private Task ConfirmImportAsync() => ImportAllAsync();

    /// <summary>
    /// Imports every importable card (the unidentified ones too when <see cref="IncludeUnidentified"/>),
    /// then asks about the conflicts that were held back, then installs the checked mods, and
    /// reports all of it in one place.
    /// </summary>
    public async Task ImportAllAsync()
    {
        if (!CanConfirmImport)
            return;

        var includeUnidentified = IncludeUnidentified;
        var importItems = Items
            .Where(item => ImportReviewPolicy.CanExecute(item.Status, item.DestinationPath)
                && (includeUnidentified
                    || ImportReviewPolicy.IsIdentified(item.Status, !string.IsNullOrWhiteSpace(item.AuthorId))))
            .ToArray();
        var report = new ImportReport();
        ShowImportResult = false;
        IsResolvingReview = true; // keeps the list still while the steps below run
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
                conflicts.AddRange(Items
                    .Where(item => item.IsInLibraryElsewhere && !item.ElsewhereDecided)
                    .Select(item => new ImportConflict(item, ImportConflictKind.InLibraryElsewhere, item.DestinationPath!, item.ExistingLibraryPath!)));
                if (conflicts.Count > 0 && ResolveConflicts is { } ask)
                    await ApplyConflictChoicesAsync(conflicts, await ask(conflicts), report);
            }

            var (installed, failures) = await InstallCheckedModsAsync();
            report.ModsInstalled += installed;
            report.Failures.AddRange(failures);
        }
        finally
        {
            IsResolvingReview = false;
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

        if (linked.Count > 0) RemoveItemsFromWorkspace(linked);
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
        UpdateCounts();
        ReconcileReviewStatesIfVisible();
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

    private sealed record ImportBatchOutcome(int Imported, bool Failed, IReadOnlyList<ImportConflict> Conflicts);

    /// <summary>
    /// Imports the cards whose destination is free, and holds back each card whose destination
    /// holds a different card of the same name: that one used to roll the whole batch back.
    /// </summary>
    private async Task<ImportBatchOutcome> ExecuteImportAsync(ImportItem[] importItems, string successResource, bool autoContinue = true)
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
            await AutoImportIdentifiedAsync();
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
        IsImporting = true;

        try
        {
            var result = await _executionCoordinator.ExecuteAsync(plans, snapshot =>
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
            });

            if (result.Receipt.IsFullySuccessful)
            {
                _importService.RegisterCommittedLibraryFiles(result.CommittedPaths);
                // Before the items leave the workspace: their ratings are what gets filed.
                if (FileCommittedRatings is { } fileRatings)
                    await fileRatings(result.CommittedPaths, planItems);
                RemoveItemsFromWorkspace(planItems);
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
            IsImporting = false;
        }
    }

    [RelayCommand]
    private void CancelImport() => _executionCoordinator.Cancel();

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

    /// <summary>
    /// Turns the items into plans, giving a card a different name when another card
    /// in the batch already claimed its destination, and holding back a card whose
    /// destination already holds a different card in the library.
    /// </summary>
    /// <remarks>
    /// Two download folders often hold a card of the same name. Both resolve to one
    /// destination, and the executor stops at the second: the whole batch rolled
    /// back, and the user left to hunt the pair down by hand. So the clash is settled
    /// here instead. The same card — same card data, whatever its preview — keeps the
    /// shared destination, where the executor folds it as a duplicate; a different
    /// card gets a suffixed name, as a local import already does.
    ///
    /// A library file of that name with a different card is a question for the user
    /// (rename, overwrite or skip), asked once the rest is in; see <see cref="ImportAllAsync"/>.
    ///
    /// Reads file contents for clashing names, so it runs off the UI thread.
    /// </remarks>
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
                        source, destination, claimed, File.Exists, IsSameCard);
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

    // One recount for the whole batch: removing cards one at a time recounted and re-reconciled
    // the list after each, which for a thousand cards is a thousand passes over a thousand cards.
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
            CanUndoManualAssignment = _manualHistory.RetainOnly(Items);
            UpdateCounts();
            UpdateAnalysisProgress();
            ReconcileReviewStatesIfVisible();
        }
    }

    private static string GetLocalizedString(string key) => UiText.Get(key);

    [RelayCommand]
    private async Task AssignAuthorAsync(ImportArtworkGroup group)
    {
        if (!group.CanAssignAuthor) return;

        var files = group.Files.ToList();
        CaptureUndo(ManualAssignmentSource.FetchFailed, files);

        var authorId = group.ManualAuthorId.Trim();
        var author = ResolveAuthor(authorId, group.ManualAuthorProviderId);

        ImportAuthorAssignment.Apply(files, authorId, author.Name, author.ProviderId, ImportAuthorAssignmentMode.FetchFailedSingle);

        FetchFailedGroups.Remove(group);

        foreach (var item in files)
            PlaceItemInTree(item);

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    private bool CanAssignBatchAuthorIdToFetchFailed() =>
        SelectedFetchFailedCount > 0 && !string.IsNullOrWhiteSpace(BatchFetchFailedAuthorId);

    [RelayCommand(CanExecute = nameof(CanAssignBatchAuthorIdToFetchFailed))]
    private async Task AssignBatchAuthorIdToFetchFailedAsync()
    {
        var groups = FetchFailedGroups.Where(g => g.IsSelected).ToList();
        if (groups.Count == 0 || string.IsNullOrWhiteSpace(BatchFetchFailedAuthorId))
            return;

        var files = groups.SelectMany(g => g.Files).ToList();
        if (files.Count == 0)
            return;

        CaptureUndo(ManualAssignmentSource.FetchFailed, files);

        var authorId = BatchFetchFailedAuthorId.Trim();
        var author = ResolveAuthor(authorId, BatchFetchFailedAuthorProviderId);

        ImportAuthorAssignment.Apply(files, authorId, author.Name, author.ProviderId, ImportAuthorAssignmentMode.FetchFailedBatch);

        foreach (var group in groups)
            FetchFailedGroups.Remove(group);

        foreach (var item in files)
            PlaceItemInTree(item);

        BatchFetchFailedAuthorId = null;
        BatchFetchFailedAuthorProviderId = null;
        UpdateSelectedFetchFailedCount();

        await ReResolveDestinationsAsync();
        UpdateCounts();
    }

    [RelayCommand(CanExecute = nameof(CanUndoManualAssignment))]
    private async Task UndoManualAssignmentAsync()
    {
        var undo = _manualHistory.TakeUndo();
        if (undo is null) return;
        CanUndoManualAssignment = false;

        var unknownItems = new List<ImportItem>();
        foreach (var state in undo.Items)
        {
            RemoveItemFromManualContainers(state.Item);
            ImportManualAssignmentHistory.Restore(state);

            if (undo.Source == ManualAssignmentSource.FlatReview)
            {
                RemoveItemFromManualContainers(state.Item);
                if (!string.IsNullOrWhiteSpace(state.Item.AuthorId)) PlaceItemInTree(state.Item);
                else if (state.Item.ArtworkId is not null) MoveFetchFailed(state.Item);
                else unknownItems.Add(state.Item);
            }
            else if (undo.Source == ManualAssignmentSource.Unknown)
                unknownItems.Add(state.Item);
            else if (undo.Source == ManualAssignmentSource.FetchFailed)
                MoveFetchFailed(state.Item);
        }

        if (unknownItems.Count > 0)
        {
            AddUnknownGroups(GroupUnknownItems(unknownItems));

            if (!_authorsLoaded && UnknownGroups.Count > 0)
            {
                _authorsLoaded = true;
                LoadAvailableAuthorsAsync().Observe(_logger, "Import.RefreshAvailableAuthors");
            }
        }

        await ReResolveDestinationsAsync();
        UpdateCounts();
        ReviewBatchStatusText = GetLocalizedString("Import_Review_Undone");
    }

    [RelayCommand]
    private void Clear()
    {
        Intake.CancelAll();
        _importService.CancelPendingResolution();
        _executionCoordinator.Cancel();
        _manualHistory.Clear();
        CanUndoManualAssignment = false;
        Items.Clear();
        ClearMods();
        Intake.ClearArchiveOrigins();
        Intake.DeleteStagingInBackground();
        ShowImportResult = false;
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

    private async Task DebouncedReResolveAsync()
    {
        try
        {
            await ReResolveDestinationsAsync(debounce: true);
        }
        catch (OperationCanceledException ex) { _logger.LogError("Import.DebouncedResolveCanceled", ex); }
    }

    private async Task ReResolveDestinationsAsync(CancellationToken ct = default, bool debounce = false)
    {
        var diagnostics = await _importService.ReResolveWithDetailedDiagnosticsAsync(
            Items,
            _dispatcher,
            ct,
            (int)ArtworkSubfolderThreshold,
            UseVisualSimilarity,
            debounce);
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
    private void SetReviewFilter(string filter) => _reviewWorkspace.SetFilter(filter);

    [RelayCommand]
    private void RemoveReviewSelection()
    {
        if (!IsIdle) return;
        var selected = ReviewedItemsView.OfType<ImportItemReviewState>()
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

    private void ReconcileReviewStatesIfVisible()
    {
        ReconcileReviewStates();
    }

    private void ReconcileReviewStates() => _reviewWorkspace.Reconcile(Items);

    private void ClearReviewStates()
    {
        ClearLinkMatch();
        _reviewWorkspace.Clear();
        ReviewBatchStatusText = string.Empty;
        NotifyReviewWorkspaceState();
    }

    private void OnReviewWorkspaceChanged()
    {
        OnPropertyChanged(nameof(SelectedReviewFilter));
        OnPropertyChanged(nameof(ReviewFilterIndex));
        OnPropertyChanged(nameof(SelectedReviewCount));
        OnPropertyChanged(nameof(SelectedReviewCountText));
        OnPropertyChanged(nameof(IsAllReviewSelected));
        OnPropertyChanged(nameof(HasSelectedReviewItems));
        OnPropertyChanged(nameof(SelectedVisibleReviewItems));
        OnPropertyChanged(nameof(ReviewSelectionEditorVisibility));
        OnPropertyChanged(nameof(ReviewSelectionPromptVisibility));
        NotifyReviewWorkspaceState();
    }

    private void OnReviewRowsChanged() { }

    private void NotifyReviewWorkspaceState()
    {
        OnPropertyChanged(nameof(ReviewFilterEmptyText));
        OnPropertyChanged(nameof(ClearReviewRatingFilterVisibility));
        OnPropertyChanged(nameof(FlatReviewWorkspaceVisibility));
        OnPropertyChanged(nameof(EmptyReviewWorkspaceVisibility));
        OnPropertyChanged(nameof(FilteredReviewEmptyVisibility));
        OnPropertyChanged(nameof(CanConfirmImport));
        OnPropertyChanged(nameof(IsReviewWorkspaceEnabled));
        OnPropertyChanged(nameof(ImportableCount));
        ConfirmImportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ReviewSummaryText));
        OnPropertyChanged(nameof(ImportActionText));
        OnPropertyChanged(nameof(ImportCompactActionText));
        OnPropertyChanged(nameof(ImportPlanText));
        OnPropertyChanged(nameof(CardsToImportCount));
        OnPropertyChanged(nameof(ModsToInstallCount));
        OnPropertyChanged(nameof(IncludeUnidentifiedText));
        OnPropertyChanged(nameof(IncludeUnidentifiedVisibility));
        OnPropertyChanged(nameof(ReviewSelectionText));
        OnPropertyChanged(nameof(ReviewEmptyTitle));
        OnPropertyChanged(nameof(ReviewEmptyDescription));
    }

    public void ToggleReviewRow(ImportReviewRow row)
    {
        if (IsReviewWorkspaceEnabled) _reviewWorkspace.Toggle(row.Items);
    }

    /// <summary>A section or group header's box: selects or clears its cards; for the Mods section, install all or none.</summary>
    public void ToggleReviewHeader(ImportReviewRow row)
    {
        if (!IsReviewWorkspaceEnabled) return;
        if (row.Section == ImportReviewSection.Mods) ToggleAllMods();
        else _reviewWorkspace.Toggle(row.Items);
    }

    public void ToggleReviewCollapsed(ImportReviewRow row) => _reviewWorkspace.ToggleCollapsed(row.Section);

    /// <summary>The box above the list: everything selectable, or nothing.</summary>
    public void SelectAllReview(bool select)
    {
        if (IsReviewWorkspaceEnabled) _reviewWorkspace.SelectAll(select);
    }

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
        var selected = SelectedVisibleReviewItems;
        if (selected.Count == 0) return;

        var request = new ImportReviewEditRequest(applyArtwork, applyAuthor, applyRating,
            ReviewArtworkId, ReviewArtworkProviderId, ReviewAuthorId, ReviewAuthorProviderId,
            ReviewRatingOverrideIndex);
        var validation = ImportReviewEditService.Validate(request);
        if (validation != ImportReviewEditStatus.Ready)
        {
            ReviewBatchStatusText = ReviewEditStatusText(validation);
            return;
        }

        IsResolvingReview = true;
        ReviewBatchStatusText = GetLocalizedString("Import_Review_Working");
        try
        {
            var result = await _reviewEditService.PrepareAsync(request, CancellationToken.None);
            if (result.Status != ImportReviewEditStatus.Ready)
            {
                ReviewBatchStatusText = ReviewEditStatusText(result.Status);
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
            _reviewWorkspace.SetSelection(_ => false); // one recount, not one per selected card
            if (applyAuthor) { ReviewAuthorProviderId = null; ReviewAuthorId = null; }
            if (applyArtwork)
            {
                LinkMatch.KeepMatchOnClear = true;
                try { ReviewArtworkProviderId = null; ReviewArtworkId = null; }
                finally { LinkMatch.KeepMatchOnClear = false; }
            }
            if (applyRating) ReviewRatingOverrideIndex = 0;
            ReviewBatchStatusText = GetLocalizedString("Import_Review_BatchApplied");
            ReconcileReviewStatesIfVisible();
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.ReviewEdit", ex);
            ReviewBatchStatusText = GetLocalizedString("Import_Review_ActionFailed");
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
    }

    private void CaptureUndo(ManualAssignmentSource source, IReadOnlyList<ImportItem> items)
    {
        _manualHistory.Capture(source, items);
        CanUndoManualAssignment = true;
    }

    private void RemoveItemFromManualContainers(ImportItem item) => Board.RemoveItemFromManualContainers(item);
}
