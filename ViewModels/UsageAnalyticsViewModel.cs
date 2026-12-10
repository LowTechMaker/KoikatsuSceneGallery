using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

public sealed class TagUsageRow
{
    internal TagUsageRow(int rank, TagUsageStat stat)
    {
        Stat = stat;
        RankText = $"#{rank}";
        DisplayName = stat.DisplayName;
        SecondaryName = string.Equals(stat.DisplayName, stat.RawName, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : stat.RawName;
        ProviderLabel = PlatformDisplayName.For(stat.ProviderId);
        SharePercent = Math.Clamp(stat.ShareOfMax * 100.0, 0.0, 100.0);
        UseCountText = UiText.Format("Analytics_UseCount", stat.UseCount.ToString("N0"));
        CardCountText = UiText.Format("Analytics_TagCardCount", stat.UsedCardCount.ToString("N0"), stat.LibraryCardCount.ToString("N0"));
        SourceBreakdownText = UiText.Format("Analytics_SourceBreakdown", stat.AppUseCount.ToString("N0"), stat.StudioUseCount.ToString("N0"));
        LastUsedText = stat.LastUsedAt is { } at ? at.LocalDateTime.ToString("yyyy/MM/dd HH:mm") : string.Empty;
    }

    public TagUsageStat Stat { get; }
    public string RankText { get; }
    public string DisplayName { get; }
    public string SecondaryName { get; }
    public bool HasSecondaryName => !string.IsNullOrEmpty(SecondaryName);
    public string ProviderLabel { get; }
    public double SharePercent { get; }
    public string UseCountText { get; }
    public string CardCountText { get; }
    public string SourceBreakdownText { get; }
    public string LastUsedText { get; }
    public IReadOnlyList<string> CardPaths => Stat.CardPaths;
}

public sealed class AuthorUsageRow
{
    internal AuthorUsageRow(int rank, AuthorUsageStat stat)
    {
        Stat = stat;
        RankText = $"#{rank}";
        DisplayName = stat.DisplayName;
        ProviderLabel = PlatformDisplayName.For(stat.ProviderId);
        AuthorKey = new AuthorKey(stat.ProviderId, stat.AuthorId);
        SharePercent = Math.Clamp(stat.ShareOfMax * 100.0, 0.0, 100.0);
        UseCountText = UiText.Format("Analytics_UseCount", stat.UseCount.ToString("N0"));
        CardCountText = UiText.Format("Analytics_AuthorCardCount", stat.UsedCardCount.ToString("N0"), stat.LibraryCardCount.ToString("N0"));
        TopTagsText = stat.TopTags.Count > 0 ? string.Join(" · ", stat.TopTags) : string.Empty;
        SourceBreakdownText = UiText.Format("Analytics_SourceBreakdown", stat.AppUseCount.ToString("N0"), stat.StudioUseCount.ToString("N0"));
        LastUsedText = stat.LastUsedAt is { } at ? at.LocalDateTime.ToString("yyyy/MM/dd HH:mm") : string.Empty;
    }

    public AuthorUsageStat Stat { get; }
    public string RankText { get; }
    public string DisplayName { get; }
    public string ProviderLabel { get; }
    public AuthorKey AuthorKey { get; }
    public double SharePercent { get; }
    public string UseCountText { get; }
    public string CardCountText { get; }
    public string TopTagsText { get; }
    public bool HasTopTags => !string.IsNullOrEmpty(TopTagsText);
    public string SourceBreakdownText { get; }
    public string LastUsedText { get; }
    public IReadOnlyList<string> CardPaths => Stat.CardPaths;
}

public sealed class CardUsageRow
{
    internal CardUsageRow(int rank, CardUsageStat stat, CardBase? card)
    {
        Stat = stat;
        Card = card;
        RankText = $"#{rank}";
        Title = stat.Title;
        KindLabel = stat.Kind switch
        {
            UsageAnalyticsCardKind.Character => UiText.Get("Analytics_KindLabelChara"),
            UsageAnalyticsCardKind.Coordinate => UiText.Get("Analytics_KindLabelCoord"),
            _ => UiText.Get("Analytics_KindLabelScene"),
        };
        var author = string.IsNullOrWhiteSpace(stat.AuthorName) ? string.Empty : stat.AuthorName.Trim();
        Subtitle = author.Length == 0 ? KindLabel : $"{KindLabel} · {author}";
        SharePercent = Math.Clamp(stat.ShareOfMax * 100.0, 0.0, 100.0);
        UseCountText = UiText.Format("Analytics_UseCount", stat.UseCount.ToString("N0"));
        SourceBreakdownText = UiText.Format("Analytics_SourceBreakdown", stat.AppUseCount.ToString("N0"), stat.StudioUseCount.ToString("N0"));
        LastUsedText = stat.LastUsedAt is { } at ? at.LocalDateTime.ToString("yyyy/MM/dd HH:mm") : string.Empty;
        ThumbnailUri = card?.ThumbnailUri;
    }

    public CardUsageStat Stat { get; }
    public CardBase? Card { get; }
    public string RankText { get; }
    public string Title { get; }
    public string KindLabel { get; }
    public string Subtitle { get; }
    public double SharePercent { get; }
    public string UseCountText { get; }
    public string SourceBreakdownText { get; }
    public string LastUsedText { get; }
    public Uri? ThumbnailUri { get; }
}

internal sealed partial class UsageAnalyticsViewModel(
    UsageRecordService records,
    CardStateService states,
    LibraryRegistry libraries,
    GalleryViewModel scenes,
    TagDictionaryService tagDictionary,
    PostSidecarCache sidecarCache,
    CapabilityRegistry capabilities,
    IAppLogger logger) : ObservableObject
{
    private const int DisplayTagLimit = 40;
    private const int DisplayAuthorLimit = 40;
    private const int DisplayCardLimit = 18;

    private int _loadGeneration;
    private Dictionary<string, CardBase> _cardsByPath = new(PathComparison.Comparer);

    public ObservableCollection<TagUsageRow> TopTags { get; } = [];
    public ObservableCollection<AuthorUsageRow> TopAuthors { get; } = [];
    public ObservableCollection<CardUsageRow> TopCards { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial UsageAnalyticsTimeRange SelectedRange { get; set; } = UsageAnalyticsTimeRange.AllTime;

    [ObservableProperty]
    public partial UsageAnalyticsCardKind SelectedKind { get; set; } = UsageAnalyticsCardKind.All;

    [ObservableProperty]
    public partial UsageAnalyticsSource SelectedSource { get; set; } = UsageAnalyticsSource.All;

    [ObservableProperty]
    public partial bool IncludeHidden { get; set; }

    public int TotalUses { get; private set; }
    public int AppUses { get; private set; }
    public int StudioUses { get; private set; }
    public int UnattributedUses { get; private set; }
    public int UniqueCardsUsed { get; private set; }
    public int UniqueAuthorsUsed { get; private set; }
    public int UniqueTagsUsed { get; private set; }

    public TagUsageRow? TopTagRow => TopTags.Count > 0 ? TopTags[0] : null;
    public AuthorUsageRow? TopAuthorRow => TopAuthors.Count > 0 ? TopAuthors[0] : null;

    public bool HasData => TotalUses > 0;
    public bool IsEmpty => !IsLoading && !HasData;
    public bool HasTags => TopTags.Count > 0;
    public bool HasAuthors => TopAuthors.Count > 0;
    public bool HasCards => TopCards.Count > 0;

    public bool HasActiveFilters =>
        SelectedRange != UsageAnalyticsTimeRange.AllTime
        || SelectedKind != UsageAnalyticsCardKind.All
        || SelectedSource != UsageAnalyticsSource.All
        || IncludeHidden;

    public string TotalUsesText => TotalUses.ToString("N0");
    public string UniqueCardsUsedText => UniqueCardsUsed.ToString("N0");

    public string SourceBreakdownText => UnattributedUses > 0
        ? UiText.Format("Analytics_SourceBreakdownWithLegacy", AppUses.ToString("N0"), StudioUses.ToString("N0"), UnattributedUses.ToString("N0"))
        : UiText.Format("Analytics_SourceBreakdown", AppUses.ToString("N0"), StudioUses.ToString("N0"));

    public string CardsSummaryDetailText => UiText.Format(
        "Analytics_CardsSummaryDetail",
        UniqueAuthorsUsed.ToString("N0"),
        UniqueTagsUsed.ToString("N0"));

    public string TopTagTitleText => TopTagRow?.DisplayName ?? UiText.Get("Analytics_NoSelection");
    public string TopTagDetailText => TopTagRow is { } top
        ? $"{top.UseCountText} · {top.ProviderLabel}"
        : string.Empty;

    public string TopAuthorTitleText => TopAuthorRow?.DisplayName ?? UiText.Get("Analytics_NoSelection");
    public string TopAuthorDetailText => TopAuthorRow is { } top
        ? $"{top.UseCountText} · {top.ProviderLabel}"
        : string.Empty;

    public string SubtitleText => HasData
        ? UiText.Format(
            "Analytics_SubtitleSummary",
            TotalUses.ToString("N0"),
            UniqueCardsUsed.ToString("N0"),
            UniqueTagsUsed.ToString("N0"),
            UniqueAuthorsUsed.ToString("N0"))
        : UiText.Get("Analytics_SubtitleEmpty");

    public void ResetFilters()
    {
        SelectedRange = UsageAnalyticsTimeRange.AllTime;
        SelectedKind = UsageAnalyticsCardKind.All;
        SelectedSource = UsageAnalyticsSource.All;
        IncludeHidden = false;
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        IsLoading = true;
        OnPropertyChanged(nameof(IsEmpty));

        try
        {
            // Snapshot UI-thread collections once before hopping off the UI thread.
            var seeds = new List<CardSeed>();
            var liveCards = new List<CardBase>();
            var byPath = new Dictionary<string, CardBase>(PathComparison.Comparer);
            foreach (var library in libraries.All)
            {
                var kind = library.Kind switch
                {
                    LibraryKind.Characters => UsageAnalyticsCardKind.Character,
                    LibraryKind.Coordinates => UsageAnalyticsCardKind.Coordinate,
                    _ => UsageAnalyticsCardKind.Scene,
                };
                foreach (var card in library.Cards)
                {
                    if (!byPath.TryAdd(card.FilePath, card)) continue;
                    liveCards.Add(card);
                    var author = (card as IAuthorOwner)?.Author;
                    var rawTitle = card switch
                    {
                        CharacterCard c when !string.IsNullOrWhiteSpace(c.CharacterName) => c.CharacterName,
                        CoordinateCard c when !string.IsNullOrWhiteSpace(c.CoordinateName) => c.CoordinateName,
                        _ => Path.GetFileNameWithoutExtension(card.FileName),
                    };
                    seeds.Add(new CardSeed(
                        card,
                        card.FilePath,
                        card.FileName,
                        kind,
                        rawTitle,
                        author?.Key.ProviderId,
                        author?.Key.Id,
                        author?.Name));
                }
            }

            var query = new UsageAnalyticsQuery(
                SelectedRange,
                SelectedKind,
                SelectedSource,
                IncludeHidden,
                DisplayTagLimit,
                DisplayAuthorLimit,
                DisplayCardLimit);

            await states.EnsureLoadedAsync();
            var logEntries = await records.ReadAsync();
            var clearedAt = records.ClearedAt;
            cancellationToken.ThrowIfCancellationRequested();

            // Discover sidecars and read any uncached author directories off the UI thread.
            var directories = await Task.Run(
                () => PostSidecarLocator.AuthorDirectories(liveCards, logger),
                cancellationToken);
            if (directories.Count > 0)
            {
                await sidecarCache.GetOrReadAsync(
                    new PostMetadataStore(),
                    directories,
                    (dir, ex) => logger.LogError("Analytics.ReadSidecars", ex, dir),
                    cancellationToken,
                    AppLimits.IoWorkers);
            }

            // Touch the dictionary language tag before entering Task.Run.
            _ = tagDictionary.Language;

            var report = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sidecars = sidecarCache.SnapshotByPostKey();
                var stateByPath = new Dictionary<string, CardState>(PathComparison.Comparer);
                foreach (var (path, state) in states.Snapshot())
                    stateByPath[path] = state;

                var resolver = scenes.RatingResolver;
                var snapshots = new List<AnalyticsCardSnapshot>(seeds.Count);
                foreach (var seed in seeds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var postKey = CardGroupKey.For(seed.Card, capabilities, logger);
                    sidecars.TryGetValue(postKey, out var sidecar);
                    var scenePost = seed.Kind == UsageAnalyticsCardKind.Scene ? resolver.PostInfo(postKey) : null;

                    var title = seed.Kind == UsageAnalyticsCardKind.Scene
                        ? HomeCardText.Title(
                            scenePost?.Title ?? sidecar?.Title,
                            seed.FileName,
                            Path.GetFileName(Path.GetDirectoryName(seed.FilePath)),
                            resolver.FolderArtworkId(seed.Card),
                            seed.AuthorId)
                        : seed.RawTitle;

                    var tagProvider = sidecar?.ProviderId ?? seed.ProviderId ?? string.Empty;
                    var rawTags = sidecar is { Tags.Count: > 0 } ? sidecar.Tags : (scenePost?.Tags ?? []);
                    var tags = rawTags.Count == 0 || string.IsNullOrWhiteSpace(tagProvider)
                        ? Array.Empty<AnalyticsTagRef>()
                        : rawTags.Select(t => new AnalyticsTagRef(tagProvider, t.Name, t.Item2)).ToArray();

                    stateByPath.TryGetValue(seed.FilePath, out var state);
                    snapshots.Add(new AnalyticsCardSnapshot(
                        seed.FilePath,
                        seed.Kind,
                        title,
                        seed.ProviderId,
                        seed.AuthorId,
                        seed.AuthorName,
                        tags,
                        state?.UseCount ?? 0,
                        state?.LastUsedAt,
                        state?.Liked ?? false,
                        state?.Hidden ?? false));
                }

                return UsageAnalyticsAggregator.Build(
                    logEntries,
                    snapshots,
                    query,
                    DateTimeOffset.Now,
                    clearedAt,
                    (providerId, rawName, translated) =>
                    {
                        var cached = tagDictionary.Cached(providerId, rawName);
                        if (!string.IsNullOrWhiteSpace(cached?.Translation))
                            return cached.Translation!;
                        return string.IsNullOrWhiteSpace(translated) ? rawName : translated!;
                    });
            }, cancellationToken);

            if (generation != Volatile.Read(ref _loadGeneration))
                return;

            _cardsByPath = byPath;

            TopTags.Clear();
            for (var i = 0; i < report.TopTags.Count; i++)
                TopTags.Add(new TagUsageRow(i + 1, report.TopTags[i]));

            TopAuthors.Clear();
            for (var i = 0; i < report.TopAuthors.Count; i++)
                TopAuthors.Add(new AuthorUsageRow(i + 1, report.TopAuthors[i]));

            TopCards.Clear();
            for (var i = 0; i < report.TopCards.Count; i++)
            {
                var stat = report.TopCards[i];
                byPath.TryGetValue(stat.FilePath, out var card);
                TopCards.Add(new CardUsageRow(i + 1, stat, card));
            }

            TotalUses = report.TotalUses;
            AppUses = report.AppUses;
            StudioUses = report.StudioUses;
            UnattributedUses = report.UnattributedUses;
            UniqueCardsUsed = report.UniqueCardsUsed;
            UniqueAuthorsUsed = report.UniqueAuthorsUsed;
            UniqueTagsUsed = report.UniqueTagsUsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (generation == Volatile.Read(ref _loadGeneration))
            {
                IsLoading = false;
                RaiseSummaryNotifications();
            }
        }
    }

    public IReadOnlyDictionary<LibraryKind, IReadOnlyList<CardBase>> ResolveCardsByKind(IReadOnlyList<string> paths)
    {
        var scenesList = new List<CardBase>();
        var charaList = new List<CardBase>();
        var coordList = new List<CardBase>();
        var seen = new HashSet<string>(PathComparison.Comparer);

        foreach (var path in paths)
        {
            if (!seen.Add(path) || !_cardsByPath.TryGetValue(path, out var card))
                continue;

            switch (card)
            {
                case SceneCard:
                    scenesList.Add(card);
                    break;
                case CharacterCard:
                    charaList.Add(card);
                    break;
                case CoordinateCard:
                    coordList.Add(card);
                    break;
            }
        }

        var result = new Dictionary<LibraryKind, IReadOnlyList<CardBase>>();
        if (scenesList.Count > 0) result[LibraryKind.Scenes] = scenesList;
        if (charaList.Count > 0) result[LibraryKind.Characters] = charaList;
        if (coordList.Count > 0) result[LibraryKind.Coordinates] = coordList;
        return result;
    }

    private void RaiseSummaryNotifications()
    {
        OnPropertyChanged(nameof(TotalUses));
        OnPropertyChanged(nameof(AppUses));
        OnPropertyChanged(nameof(StudioUses));
        OnPropertyChanged(nameof(UnattributedUses));
        OnPropertyChanged(nameof(UniqueCardsUsed));
        OnPropertyChanged(nameof(UniqueAuthorsUsed));
        OnPropertyChanged(nameof(UniqueTagsUsed));
        OnPropertyChanged(nameof(TopTagRow));
        OnPropertyChanged(nameof(TopAuthorRow));
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(HasAuthors));
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(TotalUsesText));
        OnPropertyChanged(nameof(UniqueCardsUsedText));
        OnPropertyChanged(nameof(SourceBreakdownText));
        OnPropertyChanged(nameof(CardsSummaryDetailText));
        OnPropertyChanged(nameof(TopTagTitleText));
        OnPropertyChanged(nameof(TopTagDetailText));
        OnPropertyChanged(nameof(TopAuthorTitleText));
        OnPropertyChanged(nameof(TopAuthorDetailText));
        OnPropertyChanged(nameof(SubtitleText));
    }

    private sealed record CardSeed(
        CardBase Card,
        string FilePath,
        string FileName,
        UsageAnalyticsCardKind Kind,
        string RawTitle,
        string? ProviderId,
        string? AuthorId,
        string? AuthorName);
}
