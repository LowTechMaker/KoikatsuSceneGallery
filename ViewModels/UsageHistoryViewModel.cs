using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>One row of the usage history, resolved against the live library.</summary>
public sealed class UsageHistoryRow(UsageRecord record, CardBase? card)
{
    public UsageRecord Record { get; } = record;

    /// <summary>Null once the file has been moved or deleted since it was recorded.</summary>
    public CardBase? Card { get; } = card;

    public string FileName => Path.GetFileName(Record.FilePath);
    public string WhenText => Record.At.LocalDateTime.ToString("yyyy/MM/dd HH:mm");
    public string OriginText => Record.OriginUrl ?? UiText.Get("Usage_NoOrigin");
    public bool HasOrigin => !string.IsNullOrWhiteSpace(Record.OriginUrl);
    public Uri? ThumbnailUri => Card?.ThumbnailUri;
}

// Internal because it depends on LibraryRegistry, which is app-internal.
internal sealed partial class UsageHistoryViewModel(
    UsageRecordService records,
    CardStateService states,
    LibraryRegistry libraries) : ObservableObject
{
    public ObservableCollection<UsageHistoryRow> Rows { get; } = [];
    public ObservableCollection<UsageHistoryRow> FilteredRows { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool OnlyWithOrigin { get; set; }

    public IReadOnlyList<CardBase> SceneCards { get; private set; } = [];
    public IReadOnlyList<CardBase> CharacterCards { get; private set; } = [];
    public IReadOnlyList<CardBase> CoordinateCards { get; private set; } = [];
    public IReadOnlyDictionary<string, DateTimeOffset> LastUsedByPath { get; private set; } =
        new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

    public int LiveCardCount => SceneCards.Count + CharacterCards.Count + CoordinateCards.Count;
    public int OriginCount { get; private set; }
    public bool HasAnyOrigin => OriginCount > 0;
    public bool IsEmpty => !IsLoading && Rows.Count == 0;

    partial void OnOnlyWithOriginChanged(bool value) => RebuildFilteredRows();

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            await states.EnsureLoadedAsync();
            var logEntries = await records.ReadAsync();
            var cardStateUses = states.Snapshot()
                .Where(entry => entry.State is { LastUsedAt: not null, Hidden: false })
                .Select(entry => (entry.FullPath, entry.State.LastUsedAt!.Value))
                .ToArray();

            var merged = UsageHistoryMerger.Merge(
                logEntries,
                cardStateUses,
                records.ClearedAt,
                path =>
                {
                    var links = FilenameLinkParser.Parse(path);
                    return links.PixivUrl ?? links.BepisDbUrl;
                });

            // Resolved once per load rather than per row: a large library makes
            // the per-row lookup the expensive part otherwise.
            var byPath = libraries.All
                .SelectMany(library => library.Cards)
                .DistinctBy(card => card.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(card => card.FilePath, StringComparer.OrdinalIgnoreCase);

            var rows = new List<UsageHistoryRow>(merged.Count);
            var scenes = new List<CardBase>();
            var characters = new List<CardBase>();
            var coordinates = new List<CardBase>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var originCount = 0;

            foreach (var entry in merged)
            {
                byPath.TryGetValue(entry.FilePath, out var card);
                var row = new UsageHistoryRow(entry, card);
                rows.Add(row);
                if (row.HasOrigin) originCount++;

                if (card is not null && seenPaths.Add(card.FilePath))
                {
                    switch (card)
                    {
                        case SceneCard:
                            scenes.Add(card);
                            break;
                        case CharacterCard:
                            characters.Add(card);
                            break;
                        case CoordinateCard:
                            coordinates.Add(card);
                            break;
                    }
                }
            }

            Rows.Clear();
            foreach (var row in rows)
                Rows.Add(row);

            SceneCards = scenes;
            CharacterCards = characters;
            CoordinateCards = coordinates;
            LastUsedByPath = UsageHistoryMerger.LatestUseByPath(merged);
            OriginCount = originCount;
            RebuildFilteredRows();
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(LiveCardCount));
            OnPropertyChanged(nameof(OriginCount));
            OnPropertyChanged(nameof(HasAnyOrigin));
        }
    }

    public async Task ClearAsync()
    {
        await records.ClearAsync();
        Rows.Clear();
        FilteredRows.Clear();
        SceneCards = [];
        CharacterCards = [];
        CoordinateCards = [];
        LastUsedByPath = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        OriginCount = 0;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(LiveCardCount));
        OnPropertyChanged(nameof(OriginCount));
        OnPropertyChanged(nameof(HasAnyOrigin));
    }

    /// <summary>Entries with a derivable origin URL as tab-separated lines for export.</summary>
    public string ToPlainText() => UsageHistoryMerger.FormatOriginExport(Rows.Select(row => row.Record));

    private void RebuildFilteredRows()
    {
        FilteredRows.Clear();
        foreach (var row in Rows)
        {
            if (!OnlyWithOrigin || row.HasOrigin)
                FilteredRows.Add(row);
        }
    }
}
