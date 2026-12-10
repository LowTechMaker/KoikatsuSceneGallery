using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Controls;

public enum LibrarySearchMenuAction
{
    HomeKind,
    Back,
    PickEntry,
    Empty,
}

public sealed class LibrarySearchMenuItem
{
    public LibrarySearchMenuAction Action { get; }
    public LibraryFacetKind? Kind { get; }
    public LibraryFacetEntry? FacetEntry { get; }
    public string Text { get; }
    public string Detail { get; }

    private LibrarySearchMenuItem(
        LibrarySearchMenuAction action,
        LibraryFacetKind? kind,
        LibraryFacetEntry? facetEntry,
        string text,
        string detail)
    {
        Action = action;
        Kind = kind;
        FacetEntry = facetEntry;
        Text = text;
        Detail = detail;
    }

    public static LibrarySearchMenuItem Home(LibraryFacetKind kind, string text, string detail)
        => new(LibrarySearchMenuAction.HomeKind, kind, null, text, detail);

    public static LibrarySearchMenuItem Back(string text)
        => new(LibrarySearchMenuAction.Back, null, null, text, "");

    public static LibrarySearchMenuItem Entry(LibraryFacetEntry entry)
        => new(LibrarySearchMenuAction.PickEntry, entry.Kind, entry, entry.Label, entry.Count.ToString("N0"));

    public static LibrarySearchMenuItem Empty(string text)
        => new(LibrarySearchMenuAction.Empty, null, null, text, "");

    // Returning empty prevents AutoSuggestBox from overwriting the search text on SuggestionChosen.
    public override string ToString() => "";
}

public sealed partial class LibraryBrowser
{
    private LibraryFacetKind? _menuPage;
    private readonly Dictionary<string, AuthorKey> _authorKeyLookup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TagCloudEntry> _tagEntryLookup = new(StringComparer.OrdinalIgnoreCase);

    private bool CanShowSearchMenu => _adapter is not null && _scope is null && _groupKey is null;

    internal void ApplyLibraryFacet(LibraryFacetFilter filter)
    {
        if (_adapter is null) return;
        if (_groupKey is not null)
        {
            _groupKey = null;
            _groupTitle = "";
            _groupSearch = "";
        }

        _menuPage = null;
        SearchBox.ItemsSource = null;
        SearchBox.IsSuggestionListOpen = false;
        SetSearchText("");
        VM.SearchText = "";
        VM.FacetFilter = filter;
        MarkItemsDirty();
        Refresh();
        ScrollFirst();
    }

    private void Search_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!CanShowSearchMenu)
        {
            SearchBox.ItemsSource = null;
            SearchBox.IsSuggestionListOpen = false;
            return;
        }

        if (!SearchBox.IsSuggestionListOpen)
            _menuPage = null;

        if (_menuPage is { } page)
            ShowSearchMenuList(page);
        else if (string.IsNullOrEmpty(SearchBox.Text))
            ShowSearchMenuHome();
    }

    private void Search_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!SearchBox.IsSuggestionListOpen)
            _menuPage = null;
    }

    private void Search_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not LibrarySearchMenuItem item)
            return;

        switch (item.Action)
        {
            case LibrarySearchMenuAction.HomeKind when item.Kind is { } kind:
                ShowSearchMenuList(kind);
                break;

            case LibrarySearchMenuAction.Back:
                _menuPage = null;
                SetSearchText("");
                ShowSearchMenuHome();
                break;

            case LibrarySearchMenuAction.Empty:
                if (_menuPage is { } currentPage)
                    ReopenSearchMenuLater(currentPage);
                break;

            case LibrarySearchMenuAction.PickEntry when item.FacetEntry is { } entry:
                _menuPage = null;
                SearchBox.ItemsSource = null;
                SearchBox.IsSuggestionListOpen = false;
                ApplyPickedFacet(entry);
                SetSearchText("");
                ApplySearch(refresh: false);
                MarkItemsDirty();
                Refresh();
                ScrollFirst();
                break;
        }
    }

    private bool HandleSearchMenuTextChanged(string text)
    {
        if (!CanShowSearchMenu)
        {
            _menuPage = null;
            SearchBox.ItemsSource = null;
            return false;
        }

        if (_menuPage is { } page)
        {
            ShowSearchMenuList(page);
            return true;
        }

        if (string.IsNullOrEmpty(text))
            ShowSearchMenuHome();
        else
        {
            SearchBox.ItemsSource = null;
            SearchBox.IsSuggestionListOpen = false;
        }

        return false;
    }

    private void ShowSearchMenuHome()
    {
        _menuPage = null;
        var tags = BuildTagEntries();
        var authors = BuildAuthorEntries();
        var items = new List<LibrarySearchMenuItem>(2);
        if (tags.Count > 0)
            items.Add(LibrarySearchMenuItem.Home(LibraryFacetKind.Tag, UiText.Get("SearchMenu_Tags"), $"{tags.Count} \u203A"));
        if (authors.Count > 0)
            items.Add(LibrarySearchMenuItem.Home(LibraryFacetKind.Author, UiText.Get("SearchMenu_Authors"), $"{authors.Count} \u203A"));

        if (items.Count == 0)
        {
            SearchBox.ItemsSource = null;
            SearchBox.IsSuggestionListOpen = false;
            return;
        }

        SearchBox.ItemsSource = items;
        ReopenSearchMenuLater(null);
    }

    private void ShowSearchMenuList(LibraryFacetKind kind)
    {
        _menuPage = kind;
        var all = kind == LibraryFacetKind.Author ? BuildAuthorEntries() : BuildTagEntries();
        var filtered = FacetIndex.Filter(all, SearchBox.Text);
        var items = new List<LibrarySearchMenuItem>(filtered.Count + 2)
        {
            LibrarySearchMenuItem.Back(UiText.Get("SearchMenu_Back")),
        };

        if (filtered.Count == 0)
            items.Add(LibrarySearchMenuItem.Empty(UiText.Get("SearchMenu_Empty")));
        else
            items.AddRange(filtered.Select(LibrarySearchMenuItem.Entry));

        SearchBox.ItemsSource = items;
        ReopenSearchMenuLater(kind);
    }

    private void ReopenSearchMenuLater(LibraryFacetKind? expectedPage)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (CanShowSearchMenu && _menuPage == expectedPage && SearchBox.FocusState != FocusState.Unfocused)
                SearchBox.IsSuggestionListOpen = true;
        });
    }

    private IReadOnlyList<LibraryFacetEntry> BuildAuthorEntries()
    {
        _authorKeyLookup.Clear();
        if (_adapter is null)
            return [];

        var pairs = new List<(string Key, string Name)>();
        foreach (var card in _adapter.Cards)
        {
            if ((card as IAuthorOwner)?.Author is not { } author || string.IsNullOrWhiteSpace(author.Name))
                continue;

            var key = $"{author.Key.ProviderId}\u001F{author.Key.Id}";
            _authorKeyLookup[key] = author.Key;
            pairs.Add((key, author.Name));
        }

        return FacetIndex.BuildAuthors(pairs);
    }

    private IReadOnlyList<LibraryFacetEntry> BuildTagEntries()
    {
        _tagEntryLookup.Clear();
        var tagCloud = App.Services.GetService<TagCloudService>();
        if (tagCloud is null)
            return [];

        var groups = tagCloud.AllTags ?? tagCloud.Cloud ?? [];
        var scoped = TagCloudProviderScope.Scope(groups, _settings.EffectiveBrowseOrigin);
        var mergedKeys = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var allEntries = new List<TagCloudEntry>();
        foreach (var group in scoped)
        {
            foreach (var entry in group.Tags)
            {
                allEntries.Add(entry);
                if (!mergedKeys.TryGetValue(entry.Name, out var keys))
                {
                    keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    mergedKeys[entry.Name] = keys;
                }
                foreach (var key in entry.PostKeys)
                    keys.Add(key);
            }
        }

        var built = FacetIndex.BuildTags(allEntries);
        foreach (var item in built)
        {
            if (mergedKeys.TryGetValue(item.Key, out var keys))
                _tagEntryLookup[item.Key] = new TagCloudEntry(item.Key, item.RawName is not null ? item.Label : null, item.Count, [.. keys]);
        }

        return built;
    }

    private void ApplyPickedFacet(LibraryFacetEntry entry)
    {
        if (entry.Kind == LibraryFacetKind.Author)
        {
            if (_authorKeyLookup.TryGetValue(entry.Key, out var authorKey))
                VM.FacetFilter = new LibraryFacetFilter(LibraryFacetKind.Author, entry.Key, entry.Label, AuthorKey: authorKey);
            return;
        }

        if (_tagEntryLookup.TryGetValue(entry.Key, out var tagEntry))
        {
            var tagCloud = App.Services.GetRequiredService<TagCloudService>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var list in tagCloud.CardsFor(tagEntry).Values)
            {
                foreach (var card in list)
                    paths.Add(card.FilePath);
            }
            VM.FacetFilter = new LibraryFacetFilter(LibraryFacetKind.Tag, entry.Key, entry.Label, CardPaths: paths);
        }
    }
}
