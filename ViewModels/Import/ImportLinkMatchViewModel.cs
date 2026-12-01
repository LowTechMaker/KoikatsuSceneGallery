using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The post-address box and the link match it starts: which listed files the dropped cards
/// cover, which the library already holds, and which the post never listed. Fetching and
/// applying stay with the user; this view model only answers what the post links.
/// </summary>
internal sealed partial class ImportLinkMatchViewModel : ObservableObject
{
    private readonly ImportService _importService;
    private readonly PostLinkLookup _postLinkLookup;
    private readonly IAppLogger _logger;
    private readonly Func<IReadOnlyList<ImportItemReviewState>> _reviewStates;
    private readonly Func<bool> _hasSelectedReviewItems;
    private readonly Func<bool> _isReviewWorkspaceEnabled;
    private readonly Action<Func<ImportItemReviewState, bool>> _setSelection;
    private readonly Func<IReadOnlyList<ModReviewItem>> _pendingMods;
    private readonly Func<CancellationToken, Task<Func<string, bool>>> _installedModsLookup;

    internal const int MissingNamesShown = 8;
    private static readonly TimeSpan LinkMatchDebounce = AppTiming.ImportLinkMatchDebounce;
    private static readonly TimeSpan LinkMatchFetchWait = AppTiming.ImportFetchWait;

    private CancellationTokenSource? _linkMatchCts;
    private Task _linkMatchTask = Task.CompletedTask;

    // The links of the post last looked up, so cards dropped in afterwards are matched at once.
    private (string Input, string PostId, IReadOnlyList<PostLinkInfo> Links)? _linkCache;

    // A fetch that succeeds empties the box, but the result of the match is still
    // wanted afterwards, so only the user emptying the box clears it.
    private bool _keepLinkMatchOnClear;

    // Remembered so a box the user has emptied is not refilled by the same clipboard text.
    private string? _lastOfferedClipboardText;

    // What the clipboard put in the box and nobody has touched since. Such text is ours to
    // replace or take back; text the user typed or pasted is theirs and is left alone.
    private string? _autoFilledValue;

    public ImportLinkMatchViewModel(
        ImportService importService,
        PostLinkLookup postLinkLookup,
        IAppLogger logger,
        Func<IReadOnlyList<ImportItemReviewState>> reviewStates,
        Func<bool> hasSelectedReviewItems,
        Func<bool> isReviewWorkspaceEnabled,
        Action<Func<ImportItemReviewState, bool>> setSelection,
        Func<IReadOnlyList<ModReviewItem>> pendingMods,
        Func<CancellationToken, Task<Func<string, bool>>> installedModsLookup)
    {
        _importService = importService;
        _postLinkLookup = postLinkLookup;
        _logger = logger;
        _reviewStates = reviewStates;
        _hasSelectedReviewItems = hasSelectedReviewItems;
        _isReviewWorkspaceEnabled = isReviewWorkspaceEnabled;
        _setSelection = setSelection;
        _pendingMods = pendingMods;
        _installedModsLookup = installedModsLookup;
    }

    internal bool HasInspectors => _postLinkLookup.HasInspectors;

    internal bool KeepMatchOnClear { get => _keepLinkMatchOnClear; set => _keepLinkMatchOnClear = value; }

    [ObservableProperty]
    public partial string? ReviewArtworkProviderId { get; set; }

    [ObservableProperty]
    public partial string? ReviewArtworkId { get; set; }
    // Only an empty box clears it: the user emptied it, or a fetch succeeded.
    partial void OnReviewArtworkIdChanged(string? value)
    {
        IsArtworkLookupPending = !string.IsNullOrWhiteSpace(value);
        if (_autoFilledValue is not null && value?.Trim() != _autoFilledValue) _autoFilledValue = null;
        ScheduleLinkMatch(value);
    }

    [ObservableProperty]
    public partial bool IsArtworkLookupPending { get; set; }

    // What the post's download links list, compared with the cards in the list.
    [ObservableProperty]
    public partial string LinkMatchText { get; set; } = string.Empty;
    public Visibility LinkMatchVisibility => string.IsNullOrWhiteSpace(LinkMatchText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnLinkMatchTextChanged(string value) => OnPropertyChanged(nameof(LinkMatchVisibility));

    [ObservableProperty]
    public partial string LinkMissingText { get; set; } = string.Empty;
    public Visibility LinkMissingVisibility => string.IsNullOrWhiteSpace(LinkMissingText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnLinkMissingTextChanged(string value) => OnPropertyChanged(nameof(LinkMissingVisibility));

    // The files behind the two texts below, with their addresses, so the page can make each name a link.
    [ObservableProperty]
    public partial IReadOnlyList<ListedFile> LinkMissingFiles { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListedFile> LinkInLibraryFiles { get; set; } = [];

    // Folders of the share that nothing has been taken from: episodes not being worked on.
    [ObservableProperty]
    public partial IReadOnlyList<UnstartedFolder> LinkUnstartedFolders { get; set; } = [];

    [ObservableProperty]
    public partial string LinkUnstartedText { get; set; } = string.Empty;
    public Visibility LinkUnstartedVisibility => string.IsNullOrWhiteSpace(LinkUnstartedText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnLinkUnstartedTextChanged(string value) => OnPropertyChanged(nameof(LinkUnstartedVisibility));

    // Listed files that no dropped card covers but the library already holds identically.
    [ObservableProperty]
    public partial string LinkInLibraryText { get; set; } = string.Empty;
    public Visibility LinkInLibraryVisibility => string.IsNullOrWhiteSpace(LinkInLibraryText) ? Visibility.Collapsed : Visibility.Visible;
    partial void OnLinkInLibraryTextChanged(string value) => OnPropertyChanged(nameof(LinkInLibraryVisibility));

    internal void Schedule(string? input) => ScheduleLinkMatch(input);

    internal void Clear() => ClearLinkMatch();

    internal Task WaitForMatchAsync() => WaitForLinkMatchAsync();

    internal Task<IReadOnlyList<PostLinkInfo>> InspectPostLinksAsync(string description, CancellationToken ct)
        => _postLinkLookup.InspectAsync(description, ct);

    internal Task<Func<string, long?, bool>?> GetLibraryLookupAsync(CancellationToken ct)
        => TryGetLibraryLookupAsync(ct);

    // Fills the post-URL box from clipboard text. Fetching and applying stay with the user.
    // Returns true when the box took the text.
    public bool TryFillFromClipboard(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value == _lastOfferedClipboardText) return false;
        // Only while nothing is selected (user request): the paste-and-search is
        // a browsing act, and a match would rewrite a selection the user already
        // made. With cards selected the box stays where it is and the copy is
        // not offered again later, either — deliberately: only the next copy
        // counts.
        if (_hasSelectedReviewItems()) return false;
        // A box holding an address the clipboard filled earlier does not block a
        // newer one: the row that holds the box is always visible now, so a
        // stale address could otherwise sit there and stop every later copy.
        var boxIsOurs = _autoFilledValue is not null && ReviewArtworkId?.Trim() == _autoFilledValue;
        if (!_isReviewWorkspaceEnabled() || _reviewStates().Count == 0
            || (!string.IsNullOrWhiteSpace(ReviewArtworkId) && !boxIsOurs)) return false;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        if (_importService.ResolveReviewArtworkInput(value, null) is null) return false;

        _lastOfferedClipboardText = value;
        ReviewArtworkId = value;
        _autoFilledValue = value; // after the assignment: changing the box resets it
        return true;
    }

    internal static string NamesWithMore(IReadOnlyList<string> names)
        => string.Join(", ", names.Take(MissingNamesShown))
           + (names.Count > MissingNamesShown
               ? string.Format(Text("Import_LinkMatch_MissingMore"), names.Count - MissingNamesShown)
               : string.Empty);

    private void ScheduleLinkMatch(string? input)
    {
        _linkMatchCts?.Cancel();
        _linkMatchCts?.Dispose();
        _linkMatchCts = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            if (!_keepLinkMatchOnClear) ClearLinkMatch();
            return;
        }
        if (!_postLinkLookup.HasInspectors
            || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return;

        var cts = _linkMatchCts = new CancellationTokenSource();
        _linkMatchTask = RunLinkMatchAsync(input.Trim(), cts.Token);
    }

    // The lookup found nothing to apply (no readable links, or no dropped card among the files).
    // An address the clipboard put in the box would then sit there with the import
    // button waiting on it, so take it back and keep the answer.
    private void TakeBackAutoFilledAddress(string input)
    {
        if (_autoFilledValue is null || _autoFilledValue != input || ReviewArtworkId?.Trim() != input) return;

        _keepLinkMatchOnClear = true;
        try { ReviewArtworkId = null; }
        finally { _keepLinkMatchOnClear = false; }
        _autoFilledValue = null;
        _lastOfferedClipboardText = null; // copying the same address again is a new request
    }

    private void ClearLinkMatch()
    {
        _linkCache = null;
        LinkMatchText = string.Empty;
        LinkMissingFiles = [];
        LinkInLibraryFiles = [];
        LinkUnstartedFolders = [];
        LinkUnstartedText = string.Empty;
        LinkMissingText = string.Empty;
        LinkInLibraryText = string.Empty;
    }

    // Runs in the background while the user looks at the post; nothing waits for it,
    // and a post with no readable links leaves the page exactly as it was.
    private async Task RunLinkMatchAsync(string input, CancellationToken ct)
    {
        try
        {
            string postId;
            IReadOnlyList<PostLinkInfo> links;
            if (_linkCache is { } cached && cached.Input == input)
                (postId, links) = (cached.PostId, cached.Links);
            else
            {
                await Task.Delay(LinkMatchDebounce, ct);
                var artworkId = _importService.ResolveReviewArtworkInput(input, ReviewArtworkProviderId);
                if (artworkId is null) return;

                var info = await _importService.FetchArtworkInfoAsync(artworkId, ct);
                if (info is null)
                {
                    ShowLinkStatus("Import_LinkMatch_NoPost", artworkId.Id);
                    TakeBackAutoFilledAddress(input);
                    return;
                }
                postId = info.ArtworkId.Id;
                links = await _postLinkLookup.InspectAsync(info.Description, ct);
                if (ct.IsCancellationRequested) return;
                if (links.Count == 0)
                {
                    ShowLinkStatus("Import_LinkMatch_NoLinks", postId);
                    TakeBackAutoFilledAddress(input);
                    return;
                }
                _linkCache = (input, postId, links);
            }

            // The list can hold thousands of cards: take the names here, on the UI thread,
            // and do the comparing, which runs a pattern per name, somewhere else.
            var cardNames = _reviewStates().Where(state => state.CanSelect).Select(state => state.Item.FileName).ToList();
        // Single-file links first: a big folder would otherwise fill the few names shown.
            var listed = links.OrderBy(link => link.IsFolder).SelectMany(link => link.Files).Select(file => new ListedFile(file.Name, file.Size, file.Url, file.Folder, file.FolderUrl)).ToList();
            var match = await Task.Run(() => PostLinkMatcher.MatchFiles(listed, cardNames, libraryHas: null), ct);
            if (ct.IsCancellationRequested) return;
            if (match.ListedCount == 0)
            {
                ShowLinkStatus("Import_LinkMatch_NoLinks", postId);
                TakeBackAutoFilledAddress(input);
                return;
            }

            if (match.Matched.Count > 0)
            {
                var matched = new HashSet<string>(match.Matched, StringComparer.OrdinalIgnoreCase);
                _setSelection(state => matched.Contains(state.Item.FileName));
            }

            ShowLinkMatch(postId, match);

            // The library scan can take a while the first time, so the selection and the
            // first answer above do not wait for it; the answer is refined once it is in.
            var inLibrary = await TryGetLibraryLookupAsync(ct);
            if (inLibrary is not null && !ct.IsCancellationRequested)
            {
                // Asks the disk about each candidate's size, so also off the UI thread.
                var refined = await Task.Run(() => PostLinkMatcher.MatchFiles(listed, cardNames, inLibrary), ct);
                if (ct.IsCancellationRequested) return;
                if (refined.InLibrary.Count > 0) ShowLinkMatch(postId, refined);
            }

            // Last, because emptying the box cancels this run. Nothing was selected, so
            // there is nothing for the user to apply.
            if (match.Matched.Count == 0) TakeBackAutoFilledAddress(input);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError("Import.LinkMatch", ex);
        }
    }

    private async Task<Func<string, long?, bool>?> TryGetLibraryLookupAsync(CancellationToken ct)
    {
        Func<string, long?, bool> library;
        try { library = await _importService.GetLibraryLookupAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError("Import.LinkMatch.Library", ex);
            return null;
        }

        // A zipmod the post links lives in the game, not in the library: it is not missing when
        // it is installed, or when it was dropped in to be installed.
        var pendingMods = _pendingMods().Select(mod => LibraryNameIndex.KeyOf(mod.Candidate.FileName)).ToHashSet(StringComparer.Ordinal);
        Func<string, bool> installedMods = _ => false;
        try { installedMods = await _installedModsLookup(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogError("Import.LinkMatch.Mods", ex); }

        return (name, size) => library(name, size)
            || (ZipmodManifestReader.HasModExtension(name)
                && (pendingMods.Contains(LibraryNameIndex.KeyOf(name)) || installedMods(name)));
    }

    // Says why nothing was matched: silence would look like the feature is broken.
    private void ShowLinkStatus(string resourceKey, string postId)
    {
        LinkMatchText = string.Format(Text(resourceKey), postId);
        LinkMissingFiles = [];
        LinkInLibraryFiles = [];
        LinkUnstartedFolders = [];
        LinkUnstartedText = string.Empty;
        LinkMissingText = string.Empty;
        LinkInLibraryText = string.Empty;
    }

    private void ShowLinkMatch(string artworkId, PostLinkMatch match)
    {
        var missing = match.Missing.Count;
        var inLibrary = match.InLibrary.Count;
        LinkMatchText = match.Matched.Count == 0
            ? string.Format(Text("Import_LinkMatch_NoMatch"), artworkId, match.ListedCount)
            : missing == 0 && inLibrary == 0 && match.Unlisted.Count == 0 && match.UnstartedFolders.Count == 0
                ? string.Format(Text("Import_LinkMatch_Complete"), artworkId, match.ListedCount, match.Matched.Count)
                : string.Format(Text("Import_LinkMatch_Summary"),
                    artworkId, match.ListedCount, match.Matched.Count, missing, match.Unlisted.Count);

        // The files first: the page rebuilds its links when the text changes and reads them then.
        LinkMissingFiles = match.MissingFiles;
        LinkInLibraryFiles = match.InLibraryFiles;
        LinkUnstartedFolders = match.UnstartedFolders;
        LinkUnstartedText = match.UnstartedFolders.Count == 0 ? string.Empty : Text("Import_LinkMatch_Unstarted");
        LinkMissingText = missing == 0 ? string.Empty : string.Format(
            Text("Import_LinkMatch_Missing"), NamesWithMore(match.Missing));
        LinkInLibraryText = inLibrary == 0 ? string.Empty : string.Format(
            Text("Import_LinkMatch_InLibrary"), NamesWithMore(match.InLibrary));
    }

    private async Task WaitForLinkMatchAsync()
    {
        if (_linkMatchTask.IsCompleted) return;
        try { await _linkMatchTask.WaitAsync(LinkMatchFetchWait); }
        catch (TimeoutException) { }
    }

    private static string Text(string key) => UiText.Get(key);
}
