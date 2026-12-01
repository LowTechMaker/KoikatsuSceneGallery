using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Collections;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using Microsoft.UI.Xaml;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The review list's state: the flat projection of every workspace item, its selection and
/// filter, the row model the page binds, and the texts that describe them. It owns the
/// <see cref="ImportReviewWorkspace"/>; applying an edit and removing items stay with the
/// view model that composes it.
/// </summary>
internal sealed partial class ImportReviewViewModel : ObservableObject
{
    private readonly ImportReviewWorkspace _workspace;
    private readonly Func<string, string> _text;
    private readonly Func<int> _itemCount;
    private readonly Func<int> _importableCount;
    private readonly Func<int> _readyWithoutDestinationCount;
    private readonly Func<bool> _allItemsInLibrary;
    private readonly Func<bool> _isReviewWorkspaceEnabled;
    private readonly Action _toggleAllMods;

    public ImportReviewViewModel(
        Func<string, string> text,
        Action<Action> dispatch,
        IEnumerable<string> authorProviderIds,
        IEnumerable<string> artworkProviderIds,
        Func<int> itemCount,
        Func<int> importableCount,
        Func<int> readyWithoutDestinationCount,
        Func<bool> allItemsInLibrary,
        Func<bool> isReviewWorkspaceEnabled,
        Action toggleAllMods)
    {
        _text = text;
        _itemCount = itemCount;
        _importableCount = importableCount;
        _readyWithoutDestinationCount = readyWithoutDestinationCount;
        _allItemsInLibrary = allItemsInLibrary;
        _isReviewWorkspaceEnabled = isReviewWorkspaceEnabled;
        _toggleAllMods = toggleAllMods;

        _workspace = new ImportReviewWorkspace(text, dispatch);
        _workspace.Changed += OnWorkspaceChanged;
        ReviewedItemsView = new AdvancedCollectionView(_workspace.VisibleItems, false);

        foreach (var id in authorProviderIds) ReviewAuthorProviderIds.Add(id);
        foreach (var id in artworkProviderIds) ReviewArtworkProviderIds.Add(id);
    }

    internal ImportReviewWorkspace Workspace => _workspace;

    public ObservableCollection<ImportItemReviewState> ReviewStates => _workspace.States;
    public AdvancedCollectionView ReviewedItemsView { get; }
    public ObservableCollection<string> ReviewAuthorProviderIds { get; } = [];
    public ObservableCollection<string> ReviewArtworkProviderIds { get; } = [];

    [ObservableProperty]
    public partial string? ReviewAuthorProviderId { get; set; }

    [ObservableProperty]
    public partial string? ReviewAuthorId { get; set; }

    [ObservableProperty]
    public partial int ReviewRatingOverrideIndex { get; set; }

    [ObservableProperty]
    public partial string ReviewBatchStatusText { get; set; } = string.Empty;
    public Visibility ReviewBatchStatusVisibility => string.IsNullOrWhiteSpace(ReviewBatchStatusText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnReviewBatchStatusTextChanged(string value) => OnPropertyChanged(nameof(ReviewBatchStatusVisibility));

    public Visibility ClearReviewRatingFilterVisibility => SelectedReviewFilter == "All" ? Visibility.Collapsed : Visibility.Visible;
    public string ReviewFilterEmptyText => _text("Import_Review_FilterEmpty.Text");

    public Visibility FlatReviewWorkspaceVisibility => ReviewStates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FilteredReviewEmptyVisibility => ReviewedItemsView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public int ReviewFilterIndex
    {
        get => SelectedReviewFilter switch { "AllAges" => 1, "R18" => 2, "R18G" => 3, _ => 0 };
        set => SelectedReviewFilter = value switch { 1 => "AllAges", 2 => "R18", 3 => "R18G", _ => "All" };
    }

    public ObservableCollection<ImportReviewRow> ReviewRows => _workspace.Rows;
    public IReadOnlyList<ImportItem> SelectedVisibleReviewItems => _workspace.SelectedItems;

    public string ReviewSummaryText => string.Format(_text("Import_Review_Summary"), _itemCount(), _importableCount());
    public string ReviewSelectionText => string.Format(_text("Import_Review_SelectionCount"), ReviewedItemsView.Count, SelectedReviewCount);

    public Visibility ReviewSelectionEditorVisibility => HasSelectedReviewItems ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReviewSelectionPromptVisibility => HasSelectedReviewItems ? Visibility.Collapsed : Visibility.Visible;

    public string ReviewEmptyTitle => _readyWithoutDestinationCount() > 0
        ? _text("Import_Review_NoDestination_Title")
        : _text(_itemCount() > 0 && _allItemsInLibrary()
            ? "Import_Review_AlreadyInLibrary_Title" : "Import_ReviewEmpty_Title");

    public string ReviewEmptyDescription => _readyWithoutDestinationCount() > 0
        ? string.Format(_text("Import_Review_NoDestination_Description"), _readyWithoutDestinationCount())
        : _text(_itemCount() > 0 && _allItemsInLibrary()
            ? "Import_Review_AlreadyInLibrary_Description" : "Import_ReviewEmpty_Description");

    public int SelectedReviewCount => _workspace.SelectedCount;
    public bool HasSelectedReviewItems => SelectedReviewCount > 0;
    public string SelectedReviewCountText => string.Format(_text("Import_SelectionCount"), SelectedReviewCount);

    public bool? IsAllReviewSelected
    {
        get => _workspace.AllSelected;
        set { if (_workspace.AllSelected != value) _workspace.SelectAll(value); }
    }

    public string SelectedReviewFilter
    {
        get => _workspace.Filter;
        set { if (_workspace.Filter != value) _workspace.SetFilter(value); }
    }

    /// <summary>Raised after every review-owned property was re-raised, so the owner can refresh its derived import texts.</summary>
    public event Action? StateChanged;

    public void Reconcile(IReadOnlyList<ImportItem> items) => _workspace.Reconcile(items);

    public void Clear()
    {
        _workspace.Clear();
        ReviewBatchStatusText = string.Empty;
        NotifyState();
    }

    public void SetFilter(string filter) => _workspace.SetFilter(filter);

    public void Toggle(IEnumerable<ImportItemReviewState> items)
    {
        if (_isReviewWorkspaceEnabled()) _workspace.Toggle(items);
    }

    /// <summary>A section or group header's box: selects or clears its cards; for the Mods section, install all or none.</summary>
    public void ToggleHeader(ImportReviewRow row)
    {
        if (!_isReviewWorkspaceEnabled()) return;
        if (row.Section == ImportReviewSection.Mods) _toggleAllMods();
        else _workspace.Toggle(row.Items);
    }

    public void ToggleCollapsed(ImportReviewSection section) => _workspace.ToggleCollapsed(section);

    public void SelectAll(bool select)
    {
        if (_isReviewWorkspaceEnabled()) _workspace.SelectAll(select);
    }

    public void SetSelection(Func<ImportItemReviewState, bool> selector) => _workspace.SetSelection(selector);

    public void NotifyState()
    {
        OnPropertyChanged(nameof(ReviewFilterEmptyText));
        OnPropertyChanged(nameof(ClearReviewRatingFilterVisibility));
        OnPropertyChanged(nameof(FlatReviewWorkspaceVisibility));
        OnPropertyChanged(nameof(FilteredReviewEmptyVisibility));
        OnPropertyChanged(nameof(ReviewSummaryText));
        OnPropertyChanged(nameof(ReviewSelectionText));
        OnPropertyChanged(nameof(ReviewEmptyTitle));
        OnPropertyChanged(nameof(ReviewEmptyDescription));
        OnPropertyChanged(nameof(SelectedReviewFilter));
        OnPropertyChanged(nameof(ReviewFilterIndex));
        OnPropertyChanged(nameof(SelectedReviewCount));
        OnPropertyChanged(nameof(SelectedReviewCountText));
        OnPropertyChanged(nameof(HasSelectedReviewItems));
        OnPropertyChanged(nameof(IsAllReviewSelected));
        OnPropertyChanged(nameof(SelectedVisibleReviewItems));
        OnPropertyChanged(nameof(ReviewSelectionEditorVisibility));
        OnPropertyChanged(nameof(ReviewSelectionPromptVisibility));
        StateChanged?.Invoke();
    }

    private void OnWorkspaceChanged() => NotifyState();
}
