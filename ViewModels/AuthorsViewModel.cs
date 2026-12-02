using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.ViewModels;

public enum AuthorSortMode
{
    Count,
    LastUpdated,
    Name,
}

public partial class AuthorGroupViewModel(string key, string header, bool showHeader = true, IEnumerable<AuthorSummary>? authors = null) : ObservableObject
{
    public string Key { get; } = key;

    public string Header { get; } = header;

    [ObservableProperty]
    public partial bool ShowHeader { get; set; } = showHeader;

    public ObservableCollection<AuthorSummary> Authors { get; } = authors is null
        ? new ObservableCollection<AuthorSummary>()
        : new ObservableCollection<AuthorSummary>(authors);

    public int AuthorCount => Authors.Count;

    public string CountText => AuthorCount > 0 ? $"({AuthorCount})" : "";

    public void NotifyCountChanged()
    {
        OnPropertyChanged(nameof(AuthorCount));
        OnPropertyChanged(nameof(CountText));
    }
}

public partial class AuthorIndexItemViewModel(string key, string display, AuthorGroupViewModel? group) : ObservableObject
{
    public string Key { get; } = key;

    public string Display { get; } = display;

    public AuthorGroupViewModel? Group { get; } = group;

    public bool IsAvailable => Group is not null;

    public double Opacity => IsAvailable ? 1.0 : 0.35;
}

public partial class AuthorProviderTabViewModel : ObservableObject
{
    public AuthorProviderTabViewModel(AuthorProviderInfo provider)
    {
        ProviderId = provider.ProviderId;
        DisplayName = provider.DisplayName;
        GroupedAuthors = new Microsoft.UI.Xaml.Data.CollectionViewSource
        { Source = Groups, IsSourceGrouped = true, ItemsPath = new Microsoft.UI.Xaml.PropertyPath(nameof(AuthorGroupViewModel.Authors)) };
    }

    public Microsoft.UI.Xaml.Data.CollectionViewSource GroupedAuthors { get; }

    public string ProviderId { get; }

    [ObservableProperty]
    public partial string DisplayName { get; set; }

    public ObservableCollection<AuthorSummary> Authors { get; } = [];

    public ObservableCollection<AuthorGroupViewModel> Groups { get; } = [];

    public ObservableCollection<AuthorIndexItemViewModel> QuickJumpItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasAuthors { get; set; }

    public bool IsEmpty => !HasAuthors;

    [ObservableProperty]
    public partial int AuthorCount { get; set; }

    public string CountText => AuthorCount > 0 ? $"({AuthorCount})" : "";

    partial void OnAuthorCountChanged(int value) => OnPropertyChanged(nameof(CountText));
}

/// <summary>
/// Backs the Authors page: an aggregated, count-sorted list of every author
/// detected across the three galleries. Rebuilds are debounced because
/// AuthorsChanged fires per card during a bulk gallery load.
/// </summary>
public partial class AuthorsViewModel : ObservableObject
{
    private static readonly TimeSpan RebuildDebounce = AppTiming.RebuildDebounce;

    private readonly AuthorInfoService _authorInfoService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly ThumbnailCacheService _thumbnailCacheService;
    private readonly GalleryViewModel _galleryViewModel;
    private readonly CharacterGalleryViewModel _characterGalleryViewModel;
    private readonly CoordinateGalleryViewModel _coordinateGalleryViewModel;
    private readonly DispatcherQueueTimer _rebuildTimer;
    private readonly LocalSourceRegistry? _localSourceRegistry;
    private Dictionary<AuthorDisplay, IReadOnlyList<string>>? _thumbnailCache;

    public ObservableCollection<AuthorProviderTabViewModel> ProviderTabs { get; } = [];

    /// <summary>
    /// Whether this page has anything to show. False when no online author
    /// provider is installed, which is not the same as no provider at all: the
    /// built-in local one is always registered but belongs to its own page.
    /// </summary>
    public bool HasProviderTabs => ProviderTabs.Count > 0;

    /// <summary>
    /// The platforms this page can list authors for.
    /// </summary>
    /// <remarks>
    /// Read from the installed providers rather than from whether any author
    /// was actually found: having authors is a capability of the plugin, and a
    /// platform with none yet is still the platform whose authors this page
    /// would show. Waiting for the scan would make the entry appear late on
    /// every launch.
    /// </remarks>
    public IReadOnlyList<string> ProvidersWithAuthors =>
        [.. ProviderTabs.Select(tab => tab.ProviderId)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasAuthors { get; set; }

    public bool IsEmpty => !HasAuthors;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => Rebuild();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortByName))]
    public partial AuthorSortMode SortMode { get; set; }

    public bool IsSortByName => SortMode == AuthorSortMode.Name;

    partial void OnSortModeChanged(AuthorSortMode value) => Rebuild();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRefreshing))]
    public partial bool IsRefreshing { get; set; }

    public bool IsNotRefreshing => !IsRefreshing;

    /// <summary>Numeric "done / total" progress while a refresh-all runs.</summary>
    [ObservableProperty]
    public partial string RefreshProgress { get; set; } = string.Empty;

    /// <summary>Authors refreshed so far in the running refresh-all.</summary>
    public int RefreshDone { get; private set; }

    /// <summary>Authors the running refresh-all will visit.</summary>
    public int RefreshTotal { get; private set; }

    private readonly IBackgroundActivityCenter _activities;
    private bool _refreshCancelRequested;

    /// <summary>
    /// Stops a refresh-all after the author it is on. Each author is one paced
    /// request to the platform, so a library with hundreds of authors runs for
    /// minutes, and until now the only way out was to close the app.
    /// </summary>
    public void CancelRefreshAll() => _refreshCancelRequested = true;

    public AuthorsViewModel(
        AuthorInfoService authorInfoService,
        DispatcherQueue dispatcher,
        SettingsViewModel settingsViewModel,
        ThumbnailCacheService thumbnailCacheService,
        GalleryViewModel galleryViewModel,
        CharacterGalleryViewModel characterGalleryViewModel,
        CoordinateGalleryViewModel coordinateGalleryViewModel,
        LocalSourceRegistry? localSourceRegistry = null,
        IBackgroundActivityCenter? activities = null)
    {
        _authorInfoService = authorInfoService;
        _settingsViewModel = settingsViewModel;
        _thumbnailCacheService = thumbnailCacheService;
        _galleryViewModel = galleryViewModel;
        _characterGalleryViewModel = characterGalleryViewModel;
        _coordinateGalleryViewModel = coordinateGalleryViewModel;
        _localSourceRegistry = localSourceRegistry;
        _activities = activities ?? NullBackgroundActivityCenter.Instance;
        // Local sources are authors too, so they belong directly under the local tab.
        foreach (var provider in OrderProviders(_authorInfoService.ProviderInfos))
        {
            ProviderTabs.Add(new AuthorProviderTabViewModel(provider));
        }

        _rebuildTimer = dispatcher.CreateTimer();
        _rebuildTimer.Interval = RebuildDebounce;
        _rebuildTimer.IsRepeating = false;
        _rebuildTimer.Tick += (_, _) => Rebuild();

        _authorInfoService.ProvidersChanged += SyncProviderTabs;
        _authorInfoService.AuthorsChanged += () =>
        {
            _thumbnailCache = null;
            _rebuildTimer.Start();
        };
        if (_localSourceRegistry is not null)
        {
            _localSourceRegistry.SourcesChanged += () =>
            {
                _thumbnailCache = null;
                dispatcher.TryEnqueue(() => _rebuildTimer.Start());
            };
        }
        Rebuild();
    }

    private static IReadOnlyList<AuthorProviderInfo> OrderProviders(IEnumerable<AuthorProviderInfo> providers) =>
        [.. providers
            .GroupBy(p => p.ProviderId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => LocalSourceIdentity.IsLocal(p.ProviderId))];

    private void SyncProviderTabs()
    {
        var ordered = OrderProviders(_authorInfoService.ProviderInfos);
        if (ProviderTabs.Count == ordered.Count &&
            ProviderTabs.Select(t => t.ProviderId).SequenceEqual(ordered.Select(p => p.ProviderId), StringComparer.OrdinalIgnoreCase) &&
            ProviderTabs.Select(t => t.DisplayName).SequenceEqual(ordered.Select(p => p.DisplayName), StringComparer.Ordinal))
        {
            return;
        }

        var existing = new Dictionary<string, AuthorProviderTabViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in ProviderTabs)
            existing.TryAdd(tab.ProviderId, tab);

        var desired = ordered
            .Select(p =>
            {
                if (existing.TryGetValue(p.ProviderId, out var tab))
                {
                    tab.DisplayName = p.DisplayName;
                    return tab;
                }
                return new AuthorProviderTabViewModel(p);
            })
            .ToList();

        for (var i = ProviderTabs.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(ProviderTabs[i]))
                ProviderTabs.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var target = desired[i];
            if (i < ProviderTabs.Count)
            {
                if (ReferenceEquals(ProviderTabs[i], target))
                    continue;

                var currentIndex = ProviderTabs.IndexOf(target);
                if (currentIndex >= 0)
                    ProviderTabs.Move(currentIndex, i);
                else
                    ProviderTabs.Insert(i, target);
            }
            else
            {
                ProviderTabs.Add(target);
            }
        }

        OnPropertyChanged(nameof(HasProviderTabs));
        OnPropertyChanged(nameof(ProvidersWithAuthors));
    }

    private void Rebuild()
    {
        SyncProviderTabs();

        var search = SearchText.Trim();
        var allSummaries = _authorInfoService.GetSummaries();
        IEnumerable<AuthorSummary> localSummaries = _localSourceRegistry is not null
            ? LocalSourceTileBuilder.Build(_localSourceRegistry.Sources, allSummaries).Select(tile => tile.Summary)
            : allSummaries.Where(s => LocalSourceIdentity.IsLocal(s.Display.Key.ProviderId) && s.TotalCount > 0);
        var remoteSummaries = allSummaries
            .Where(s => !LocalSourceIdentity.IsLocal(s.Display.Key.ProviderId) && s.TotalCount > 0);
        var filtered = remoteSummaries
            .Concat(localSummaries)
            .Where(s => MatchesSearch(s, search));

        var sorted = (SortMode switch
        {
            AuthorSortMode.Name => filtered
                .OrderBy(s => s.Display.Name, StringComparer.CurrentCultureIgnoreCase),
            AuthorSortMode.LastUpdated => filtered
                .OrderByDescending(s => s.LastUpdated)
                .ThenBy(s => s.Display.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered
                .OrderByDescending(s => s.TotalCount)
                .ThenBy(s => s.Display.Name, StringComparer.CurrentCultureIgnoreCase),
        }).ToList();

        var summaries = EnrichWithThumbnails(sorted);

        foreach (var tab in ProviderTabs)
        {
            var tabSummaries = summaries
                .Where(s => s.Display.Key.ProviderId.Equals(tab.ProviderId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            for (int i = 0; i < tabSummaries.Count; i++)
            {
                if (i < tab.Authors.Count)
                {
                    if (SummaryChanged(tab.Authors[i], tabSummaries[i]))
                        tab.Authors[i] = tabSummaries[i];
                }
                else
                    tab.Authors.Add(tabSummaries[i]);
            }
            while (tab.Authors.Count > tabSummaries.Count)
                tab.Authors.RemoveAt(tab.Authors.Count - 1);

            var sortByName = SortMode == AuthorSortMode.Name;

            List<AuthorGroupViewModel> groups = tabSummaries.Count == 0
                ? []
                : sortByName
                    ? BuildNameGroups(tabSummaries)
                    : [BuildUngroupedAuthors(tabSummaries)];

            SyncGroups(tab.Groups, groups);
            if (sortByName)
                SyncIndex(tab);
            else
                tab.QuickJumpItems.Clear();
            tab.AuthorCount = tab.Authors.Count;
            tab.HasAuthors = tab.Authors.Count > 0;
        }

        HasAuthors = ProviderTabs.Any(t => t.HasAuthors);
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshing) return;
        _refreshCancelRequested = false;
        RefreshDone = 0;
        IsRefreshing = true;
        using var activity = _activities.Begin("authors", UiText.Get("Activity_AuthorsRefresh"), CancelRefreshAll);
        try
        {
            // Sequential on purpose: each call queues behind the plugin's rate
            // limiter anyway, and one-at-a-time gives an honest progress count.
            var keys = ProviderTabs
                .SelectMany(t => t.Authors)
                .Select(s => s.Display.Key)
                .ToList();
            RefreshTotal = keys.Count;
            for (var i = 0; i < keys.Count && !_refreshCancelRequested; i++)
            {
                RefreshProgress = $"{i + 1} / {keys.Count}";
                activity.Report(RefreshProgress, keys.Count > 0 ? (double)RefreshDone / keys.Count : null);
                await _authorInfoService.RefreshAuthorAsync(keys[i]);
                RefreshDone = i + 1;
                activity.Report(RefreshProgress, keys.Count > 0 ? (double)RefreshDone / keys.Count : null);
            }
        }
        finally
        {
            IsRefreshing = false;
            RefreshProgress = string.Empty;
            AppToast.Show(
                UiText.Format("Activity_AuthorsDone", RefreshDone, RefreshTotal),
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success,
                key: "authors");
        }
    }

    public Task RefreshOneAsync(AuthorSummary summary)
        => _authorInfoService.RefreshAuthorAsync(summary.Display.Key);

    private static bool MatchesSearch(AuthorSummary summary, string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        return summary.Display.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
            summary.Display.Key.Id.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            summary.Display.ProfileUrl.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private static List<AuthorGroupViewModel> BuildNameGroups(IReadOnlyList<AuthorSummary> summaries)
        => summaries
            .GroupBy(s => GetGroupKey(s.Display.Name))
            .OrderBy(g => GetGroupOrder(g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AuthorGroupViewModel(g.Key, GetGroupHeader(g.Key), authors: g))
            .ToList();

    private static AuthorGroupViewModel BuildUngroupedAuthors(IReadOnlyList<AuthorSummary> summaries)
    {
        return new AuthorGroupViewModel("__all", string.Empty, showHeader: false, authors: summaries);
    }

    private static string GetGroupKey(string name)
    {
        var first = name.Trim().FirstOrDefault();
        if (first == default)
            return "#";

        if (char.IsAsciiLetter(first))
            return char.ToUpperInvariant(first).ToString();

        if (char.IsDigit(first))
            return "#";

        if (char.IsPunctuation(first) || char.IsSymbol(first))
            return "&";

        return "他";
    }

    private static string GetGroupHeader(string key)
        => key switch
        {
            "&" => UiText.Get("Authors_GroupSymbols"),
            "他" => UiText.Get("Authors_GroupOther"),
            _ => key,
        };

    private static int GetGroupOrder(string key)
    {
        if (key == "&") return -1;
        if (key == "#") return 0;
        if (key.Length == 1 && key[0] is >= 'A' and <= 'Z')
            return key[0] - 'A' + 1;
        return 100;
    }

    private static void SyncGroups(
        ObservableCollection<AuthorGroupViewModel> target,
        IReadOnlyList<AuthorGroupViewModel> source)
    {
        // Check if the group keys are identical — if so, update in place.
        // Otherwise clear-and-rebuild to avoid Replace events that trigger
        // re-entrant layout crashes inside the Pivot's ListView.
        bool sameStructure = target.Count == source.Count;
        if (sameStructure)
        {
            for (var i = 0; i < target.Count; i++)
            {
                if (target[i].Key != source[i].Key) { sameStructure = false; break; }
            }
        }

        if (sameStructure)
        {
            for (var i = 0; i < source.Count; i++)
            {
                SyncAuthors(target[i].Authors, source[i].Authors);
                target[i].ShowHeader = source[i].ShowHeader;
                target[i].NotifyCountChanged();
            }
            return;
        }

        target.Clear();
        foreach (var group in source)
            target.Add(group);
    }

    private static bool SummaryChanged(AuthorSummary a, AuthorSummary b) =>
        !ReferenceEquals(a.Display, b.Display) ||
        a.SceneCount != b.SceneCount ||
        a.CharacterCount != b.CharacterCount ||
        a.CoordinateCount != b.CoordinateCount ||
        !a.ThumbnailPaths.SequenceEqual(b.ThumbnailPaths, StringComparer.OrdinalIgnoreCase);

    private static void SyncAuthors(
        ObservableCollection<AuthorSummary> target,
        IReadOnlyList<AuthorSummary> source)
    {
        for (var i = 0; i < source.Count; i++)
        {
            if (i < target.Count)
            {
                if (SummaryChanged(target[i], source[i]))
                    target[i] = source[i];
            }
            else
                target.Add(source[i]);
        }

        while (target.Count > source.Count)
            target.RemoveAt(target.Count - 1);
    }

    private static void SyncIndex(AuthorProviderTabViewModel tab)
    {
        var groupMap = tab.Groups.ToDictionary(g => g.Key, StringComparer.Ordinal);
        var keys = new[] { "&", "#" }
            .Concat(Enumerable.Range('A', 26).Select(c => ((char)c).ToString()))
            .Concat(["他"])
            .Select(k =>
            {
                groupMap.TryGetValue(k, out var group);
                return new AuthorIndexItemViewModel(k, GetIndexDisplay(k), group);
            })
            .ToList();

        SyncIndexItems(tab.QuickJumpItems, keys.Where(i => i.IsAvailable).ToList());
    }

    private static string GetIndexDisplay(string key)
        => key == "他" ? UiText.Get("Authors_GroupOtherIndex") : key;

    private static void SyncIndexItems(
        ObservableCollection<AuthorIndexItemViewModel> target,
        IReadOnlyList<AuthorIndexItemViewModel> source)
    {
        for (var i = 0; i < source.Count; i++)
        {
            if (i < target.Count)
                target[i] = source[i];
            else
                target.Add(source[i]);
        }

        while (target.Count > source.Count)
            target.RemoveAt(target.Count - 1);
    }

    private const int MaxThumbnailsPerAuthor = 6;

    private List<AuthorSummary> EnrichWithThumbnails(List<AuthorSummary> summaries)
    {
        if (!_settingsViewModel.AuthorLiveTilesEnabled)
            return summaries;

        var thumbsByAuthor = _thumbnailCache ?? BuildThumbnailCache();
        if (thumbsByAuthor.Count == 0)
            return summaries;

        for (var i = 0; i < summaries.Count; i++)
        {
            if (thumbsByAuthor.TryGetValue(summaries[i].Display, out var paths) && paths.Count > 0)
                summaries[i] = summaries[i] with { ThumbnailPaths = paths };
        }

        return summaries;
    }

    private Dictionary<AuthorDisplay, IReadOnlyList<string>> BuildThumbnailCache()
    {
        var cache = _thumbnailCacheService;
        var result = new Dictionary<AuthorDisplay, IReadOnlyList<string>>();
        var temp = new Dictionary<AuthorDisplay, List<string>>();

        // Round-robin the card kinds so a prolific scene creator's live tile
        // still surfaces their characters and coordinates.
        var cardGroups = new IReadOnlyList<(CardBase Card, AuthorDisplay? Author)>[]
        {
            _galleryViewModel.Cards.Select(card => ((CardBase)card, card.Author)).ToList(),
            _characterGalleryViewModel.Cards.Select(card => ((CardBase)card, card.Author)).ToList(),
            _coordinateGalleryViewModel.Cards.Select(card => ((CardBase)card, card.Author)).ToList(),
        };
        var maxCount = cardGroups.Max(group => group.Count);
        for (var index = 0; index < maxCount; index++)
        {
            foreach (var cards in cardGroups)
            {
                if (index >= cards.Count || cards[index].Author is not { } author)
                    continue;

                if (!temp.TryGetValue(author, out var list))
                    temp[author] = list = [];
                if (list.Count >= MaxThumbnailsPerAuthor)
                    continue;

                var card = cards[index].Card;
                var path = card.ThumbnailPath
                    ?? cache.TryGetVerifiedCachedPath(card.FilePath, card.DateModified);
                if (path is not null && !list.Contains(path, StringComparer.OrdinalIgnoreCase))
                    list.Add(path);
            }
        }

        foreach (var (key, list) in temp)
            result[key] = list;

        _thumbnailCache = result;
        return result;
    }
}
