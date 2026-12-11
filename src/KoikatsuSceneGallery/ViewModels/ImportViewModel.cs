using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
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

    // Cards from finished batches whose file name gave an artwork id. Checked
    // once nothing else runs, then cleared; whatever does not qualify stays
    // in the review workspace like any other card.
    private readonly HashSet<ImportItem> _autoImportCandidates = [];

    private DispatcherTimer? _warningTimer;
    private readonly SettingsService _settingsService;
    private readonly IAppLogger _logger;
    private Task _settingsLoaded;

    internal ImportBoard Board { get; }
    internal ImportIntakeViewModel Intake { get; }
    internal ImportModsViewModel ModsPane { get; }
    internal ImportLinkMatchViewModel LinkMatch { get; }

    // Flat collection used by ImportService (source of truth for all items)
    public ObservableCollection<ImportItem> Items => Board.Items;

    internal ImportReviewViewModel Review { get; }
    internal ImportExecutionViewModel Execution { get; }
    internal ImportAssignmentViewModel Assignment { get; }
    internal ImportAuthorCheckViewModel AuthorCheck { get; }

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

    // Enter right after a paste: let the match that is already running finish, so the
    // fetch applies to the cards it selected. Bounded, because the fetch must not stall.
    private Task WaitForLinkMatchAsync() => LinkMatch.WaitForMatchAsync();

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

    internal ImportViewModel(
        ImportService importService,
        ImportExecutionCoordinator executionCoordinator,
        SettingsService settingsService,
        CapabilityRegistry capabilities,
        DispatcherQueue dispatcher,
        IAppLogger logger,
        IBackgroundActivityCenter? activities = null,
        Func<InstalledModService?>? getInstalledModService = null)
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

        ModsPane = new ImportModsViewModel(settingsService, logger, path => Intake.ArchiveNameOf(path), activityCenter, getInstalledModService);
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

    private static string GetLocalizedString(string key) => UiText.Get(key);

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

    // ── Manual assignment (ImportAssignmentViewModel) ───────────────────────
    public string? ResolveAuthorName(string authorId) => Assignment.ResolveAuthorName(authorId);

    private void UpdateSelectionCounts() => Assignment.UpdateSelectionCounts();

    private void CaptureUndo(ManualAssignmentSource source, IReadOnlyList<ImportItem> items) =>
        Assignment.Capture(source, items);
}
