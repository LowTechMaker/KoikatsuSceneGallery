namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>What reading one repository's releases last found, so it is only re-read when <c>pushed_at</c> or the inventory changed.</summary>
public sealed record GitHubRepoScan(
    string Repository,
    DateTimeOffset PushedAt,
    string Fingerprint,
    IReadOnlyList<RemoteArtifact> Artifacts)
{
    /// <summary>
    /// Mixed into <see cref="Fingerprint"/> so a scan cached before origins/processes were recorded
    /// (written by an older build) misses and is rebuilt once; then it matches again and the cache
    /// keeps working.
    /// </summary>
    internal const string SignatureVersion = "origin-v1";
}

/// <summary>
/// Reads a GitHub owner's (or one repository's) latest releases and turns each release asset into
/// <see cref="RemoteArtifact"/>s through <see cref="RemoteArchiveInspector"/>. Conditional requests and
/// the per-repository <c>pushed_at</c> gate keep the unauthenticated quota low; a failure in one
/// repository is reported but does not stop the others.
/// </summary>
public sealed class GitHubSourceReader : IModUpdateSourceReader
{
    private readonly GitHubReleaseClient _client;
    private readonly RemoteArchiveInspector _inspector;

    public GitHubSourceReader(GitHubReleaseClient client, RemoteArchiveInspector inspector)
    {
        _client = client;
        _inspector = inspector;
    }

    public bool CanRead(ModUpdateSource source)
        => source.Kind is ModUpdateSourceKind.GitHubOwner or ModUpdateSourceKind.GitHubRepo;

    async Task<SourceScanResult> IModUpdateSourceReader.ScanAsync(
        ModUpdateSource source, InstalledInventory inventory, CancellationToken ct)
        => await ScanAsync(
            source, inventory,
            new Dictionary<string, GitHubCachedResponse>(StringComparer.Ordinal),
            new Dictionary<string, InspectedAsset>(StringComparer.Ordinal),
            new Dictionary<string, GitHubRepoScan>(StringComparer.OrdinalIgnoreCase),
            progress: null,
            ct).ConfigureAwait(false);

    public async Task<SourceScanResult> ScanAsync(
        ModUpdateSource source,
        InstalledInventory inventory,
        IDictionary<string, GitHubCachedResponse> responses,
        IDictionary<string, InspectedAsset> inspected,
        IDictionary<string, GitHubRepoScan> repoScans,
        IProgress<ModUpdateProgress>? progress,
        CancellationToken ct)
    {
        // The scan cache also stores the release page, so a mod's page URL survives a cached scan.
        var fingerprint = $"{InventoryFingerprint.Of(inventory)}|{GitHubRepoScan.SignatureVersion}";
        var artifacts = new List<RemoteArtifact>();
        SourceFailure? failure = null;

        IReadOnlyList<GitHubRepo> repos;
        if (source.Kind == ModUpdateSourceKind.GitHubRepo)
        {
            var (owner, name) = SplitRepo(source.Location);
            progress?.Report(new ModUpdateProgress(source.Id, $"Reading {source.Location}…", null));
            var (repo, repoFailure) = await _client.GetRepoAsync(owner, name, responses, ct).ConfigureAwait(false);
            if (repoFailure is not null) return new SourceScanResult(source.Id, [], repoFailure);
            if (repo is null) return new SourceScanResult(source.Id, [], null);
            repos = [repo];
        }
        else
        {
            progress?.Report(new ModUpdateProgress(source.Id, $"Listing {source.Location}'s repositories…", null));
            var (ownerRepos, listFailure) = await _client.ListOwnerReposAsync(source.Location, responses, ct).ConfigureAwait(false);
            failure = listFailure;
            repos = ownerRepos;
        }

        // An owner listing hides forks and archived repos (noise); an explicit repo is read as asked,
        // so a fork the user named on purpose is not silently skipped.
        var ordered = (source.Kind == ModUpdateSourceKind.GitHubRepo ? repos : repos.Where(repo => !repo.Archived && !repo.Fork))
            .OrderBy(repo => repo.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var repo = ordered[index];
            progress?.Report(new ModUpdateProgress(source.Id,
                $"Checking {repo.FullName} ({index + 1}/{ordered.Count})…",
                ordered.Count == 0 ? null : (double)index / ordered.Count));

            if (repoScans.TryGetValue(repo.FullName, out var scan)
                && scan.PushedAt == repo.PushedAt
                && string.Equals(scan.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                artifacts.AddRange(scan.Artifacts);
                continue;
            }

            var (release, releaseFailure) = await _client.GetLatestReleaseAsync(repo, responses, ct).ConfigureAwait(false);
            if (releaseFailure is not null)
            {
                failure ??= releaseFailure;
                continue;
            }
            if (release is null) continue;

            var found = new List<RemoteArtifact>();
            foreach (var asset in release.Assets.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var game = ReleaseAssetSelector.Classify(asset.Name);
                if (game == AssetGame.OtherGame) continue;
                if (game is AssetGame.Koikatsu or AssetGame.KoikatsuSunshine
                    && !inventory.Games.Contains(ReleaseAssetSelector.ToModGame(game)!.Value))
                    continue;

                // Include the inventory fingerprint: what the inspector extracts depends on the installed
                // names, so a mod installed after this asset was first inspected must re-trigger inspection.
                var signature = $"{asset.Id}:{asset.Size}:{asset.UpdatedAt:O}:{fingerprint}";
                if (!inspected.TryGetValue(asset.DownloadUrl, out var cached) || cached.Signature != signature)
                {
                    cached = await _inspector.InspectAsync(
                        asset.DownloadUrl, asset.Name, game, signature, inventory, ct).ConfigureAwait(false);
                    if (cached is not null) inspected[asset.DownloadUrl] = cached with { PageUrl = PageUrlOf(repo, release) };
                }
                if (cached is null) continue;

                var origin = OriginOf(repo, release, asset.Name, cached.PageUrl);
                foreach (var mod in cached.Mods)
                    found.Add(ToRemote(source.Id, mod, asset.Name, asset.Size, origin));
            }

            artifacts.AddRange(found);
            repoScans[repo.FullName] = new GitHubRepoScan(repo.FullName, repo.PushedAt, fingerprint, found);
        }

        return new SourceScanResult(source.Id, artifacts, failure);
    }

    private static string PageUrlOf(GitHubRepo repo, GitHubRelease release)
        => $"https://github.com/{repo.FullName}/releases/tag/{Uri.EscapeDataString(release.TagName)}";

    private static RemoteOrigin OriginOf(GitHubRepo repo, GitHubRelease release, string assetName, string? pageUrl)
        => new(
            repo.Owner,
            repo.Name,
            release.TagName,
            release.PublishedAt == DateTimeOffset.MinValue ? null : release.PublishedAt,
            assetName,
            pageUrl ?? PageUrlOf(repo, release));

    private static RemoteArtifact ToRemote(
        string sourceId, InspectedMod mod, string assetName, long? assetSize, RemoteOrigin origin)
        => new(
            sourceId,
            mod.Kind,
            mod.Game,
            mod.Guid,
            mod.Version ?? "0",
            mod.Name,
            mod.Location.EntryPath is { } entryPath ? Path.GetFileName(entryPath) : assetName,
            mod.Location,
            mod.Kind == ArtifactKind.Zipmod && mod.Location.EntryPath is null ? assetSize : null,
            mod.SupportedGames,
            origin,
            mod.Processes);

    private static (string Owner, string Name) SplitRepo(string location)
    {
        var slash = location.IndexOf('/');
        return slash <= 0 || slash == location.Length - 1
            ? throw new ArgumentException($"A GitHub repository source must be 'owner/repo', not '{location}'.", nameof(location))
            : (location[..slash], location[(slash + 1)..]);
    }
}
