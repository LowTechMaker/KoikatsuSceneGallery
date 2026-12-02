using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Works out each scene card's rating from the source chosen in settings:
/// the platform's (post sidecar, else the rating folder) or the user's own
/// (<see cref="UserCardRatingStore"/>, else the platform's).
/// </summary>
/// <remarks>
/// The platform ratings are read once per library load into a post-key map,
/// keyed through <see cref="CardGroupKey"/> — the same identity the grid groups
/// by and the tag page matches with — so no card is ever hashed or its sidecar
/// read one by one. User ratings are looked up by path; a card moved since it
/// was rated is only recognised by its hash, which the rating and detail pages
/// compute, and they update the stored path.
///
/// The same read keeps each post's title and tags, which the home page shows
/// instead of file names: one pass over the sidecars per load, off the UI
/// thread, and a dictionary lookup per tile afterwards.
/// </remarks>
internal sealed class SceneRatingResolver(
    CapabilityRegistry plugins,
    UserCardRatingStore userRatings,
    IAppLogger logger,
    PostSidecarCache? sidecarCache = null,
    CancellationToken shutdownToken = default)
{
    private readonly PostMetadataStore _store = new();
    private readonly PostSidecarCache _sidecarCache = sidecarCache ?? new PostSidecarCache();
    private readonly Lock _snapshotLock = new();
    // Each save takes a number when it is asked for; only the newest may write.
    private long _saveSequence;
    private (IReadOnlyDictionary<string, int> Ratings, IReadOnlyDictionary<string, ScenePostInfo> Posts)? _persistedSnapshot;
    // Ratings and post info travel together, so a reader never sees the ratings of
    // one read with the titles of another. The start snapshot may fill the slot only
    // while it is empty; a live read replaces it unless a later read has started.
    private sealed record PostsState(
        IReadOnlyDictionary<string, int> Platform,
        IReadOnlyDictionary<string, ScenePostInfo> Posts);

    private static readonly PostsState NoPosts = new(
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, ScenePostInfo>(StringComparer.OrdinalIgnoreCase));

    private readonly SnapshotThenLiveSlot<PostsState> _postsState = new();
    private PostsState CurrentPosts => _postsState.Value ?? NoPosts;

    public bool UseUserRatings { get; set; }

    public UserCardRatingStore UserRatings => userRatings;

    /// <summary>Raised, on a background thread, after the sidecars were read again.</summary>
    public event Action? PostsReloaded;

    private int _generation;

    /// <summary>
    /// Reads the sidecars of <paramref name="cards"/> and the user rating files of
    /// <paramref name="roots"/>. Off the UI thread. Returns the number of sidecars
    /// read, or null when a later reload started meanwhile: the start reads the
    /// ratings of the cached cards first and again after the scan if it found new
    /// cards, and the earlier, smaller read must never overwrite the later one.
    /// </summary>
    public async Task<int?> ReloadAsync(IReadOnlyList<SceneCard> cards, IReadOnlyList<string> roots, CancellationToken token)
    {
        var generation = Interlocked.Increment(ref _generation);
        var directories = await Task.Run(() =>
        {
            userRatings.EnsureLoaded(roots);
            return PostSidecarLocator.AuthorDirectories(cards, logger);
        }, token);
        var summaries = await _sidecarCache.RefreshDirectoriesAsync(
            _store,
            directories,
            (dir, ex) => logger.LogError("SceneRating.ReadSidecars", ex, dir),
            token,
            AppLimits.IoWorkers);
        var (ratings, posts) = await Task.Run(() =>
        {
            var newest = new Dictionary<string, PostSidecarSummary>(StringComparer.OrdinalIgnoreCase);
            foreach (var summary in summaries)
            {
                token.ThrowIfCancellationRequested();
                // A post can have a sidecar in several author folders (one per
                // rating folder); the newest fetch speaks for the platform.
                var key = GalleryGrouping.GetKey(string.Empty, summary.ProviderId, summary.ArtworkId);
                if (!newest.TryGetValue(key, out var known) || summary.FetchedAt > known.FetchedAt)
                    newest[key] = summary;
            }
            return (
                newest.ToDictionary(p => p.Key, p => p.Value.Rating, StringComparer.OrdinalIgnoreCase),
                newest.ToDictionary(p => p.Key,
                    p => new ScenePostInfo(p.Value.Title, p.Value.Tags),
                    StringComparer.OrdinalIgnoreCase));
        }, token);
        if (!_postsState.TryPublishLive(
                new PostsState(ratings, posts),
                () => generation == Volatile.Read(ref _generation)))
        {
            return null;
        }
        PostsReloaded?.Invoke();
        // For the next start (LoadSnapshot): written off the caller's thread only when changed.
        SaveSnapshotAsync(ratings, posts).Observe(logger, "SceneRating.SaveSnapshot");
        return posts.Count;
    }

    // ------------------------------------------------------------ the start snapshot

    /// <summary>
    /// Whether ratings, titles and tags are known: from this run's read of the
    /// sidecars or from the snapshot of the last one.
    /// </summary>
    public bool HasPosts => _postsState.HasValue;

    private const string SnapshotFileName = AppFiles.ScenePostsSnapshot;
    private static string SnapshotPath => Path.Combine(AppPaths.LocalFolder, SnapshotFileName);

    /// <summary>
    /// Takes the ratings, titles and tags the last run read from the sidecars,
    /// so a start can label and filter its cached cards at once instead of
    /// waiting for every sidecar (about 12,000 of them, 3-15 s, measured in
    /// startup_timing.log). The read still runs after it and corrects whatever
    /// changed since. Off the UI thread. Returns whether a snapshot was taken.
    /// </summary>
    public bool LoadSnapshot(IReadOnlyList<string> roots)
    {
        if (HasPosts) return true;
        try
        {
            userRatings.EnsureLoaded(roots);
            if (ScenePostsSnapshotStore.Load(SnapshotPath) is not var (ratings, posts))
                return false;
            lock (_snapshotLock)
                _persistedSnapshot = (ratings, posts);
            // A read that already finished this run is newer; keep it. Checked and
            // written under the slot's lock, so a read finishing right now cannot
            // slip between the check and the write.
            if (!_postsState.TryPublishSnapshot(new PostsState(ratings, posts))) return true;
            PostsReloaded?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            // A damaged snapshot only costs the wait it was there to save.
            logger.LogError("SceneRating.LoadSnapshot", ex);
            return false;
        }
    }

    private async Task SaveSnapshotAsync(
        IReadOnlyDictionary<string, int> ratings,
        IReadOnlyDictionary<string, ScenePostInfo> posts)
    {
        // Taken before the first await, so the order of the calls is the order of the numbers.
        var sequence = Interlocked.Increment(ref _saveSequence);
        try
        {
            (IReadOnlyDictionary<string, int> Ratings, IReadOnlyDictionary<string, ScenePostInfo> Posts)? previous;
            lock (_snapshotLock)
                previous = _persistedSnapshot;

            var written = await ScenePostsSnapshotStore.SaveIfChangedAsync(
                SnapshotPath,
                ratings,
                posts,
                previous?.Ratings,
                previous?.Posts,
                shutdownToken,
                stillCurrent: () => Volatile.Read(ref _saveSequence) == sequence).ConfigureAwait(false);
            if (written)
            {
                lock (_snapshotLock)
                    _persistedSnapshot = (ratings, posts);
            }
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
        {
            // Closing: the last snapshot on disk stays; the next start reads the sidecars anyway.
        }
        catch (Exception ex)
        {
            logger.LogError("SceneRating.SaveSnapshot", ex);
        }
    }

    public int Resolve(SceneCard card)
    {
        var known = CurrentPosts.Platform;
        int? platform = known.Count > 0 && known.TryGetValue(CardGroupKey.For(card, plugins, logger), out var rating)
            ? rating
            : null;
        int? user = UseUserRatings ? userRatings.TryGetByPath(card.FilePath) : null;
        return SceneRating.Resolve(card.FolderRating, platform, user, UseUserRatings);
    }

    /// <summary>The card's post key (<see cref="CardGroupKey"/>): <c>post:…</c> when it belongs to a post.</summary>
    public string PostKeyOf(CardBase card) => CardGroupKey.For(card, plugins, logger);

    /// <summary>The title and tags of the card's post, when a sidecar has them.</summary>
    public ScenePostInfo? PostInfo(string postKey) => CurrentPosts.Posts.GetValueOrDefault(postKey);

    /// <summary>
    /// The artwork id the card's folder name parses to through its author's
    /// provider, or null: the fallback title is in that folder's name.
    /// </summary>
    public string? FolderArtworkId(CardBase card)
    {
        var providerId = (card as IAuthorOwner)?.Author?.Key.ProviderId;
        var provider = plugins.All<IArtworkSource>().FirstOrDefault(p => p.ProviderId == providerId);
        try
        {
            return provider?.TryParseFolderName(Path.GetFileName(Path.GetDirectoryName(card.FilePath)) ?? "")?.Id;
        }
        catch (Exception ex)
        {
            logger.LogError("SceneRating.FolderArtworkId", ex, card.FilePath);
            return null;
        }
    }
}
