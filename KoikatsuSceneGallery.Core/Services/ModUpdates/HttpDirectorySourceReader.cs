namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Reads a web server's directory listing, finds the mod files below it, and turns each into a
/// <see cref="RemoteArtifact"/>: zipmods by reading their manifest over Range reads when the file name
/// resembles something installed, DLLs by downloading the (small) file whole and reading its
/// <c>[BepInPlugin]</c>. Network and format problems become a <see cref="SourceFailure"/>, never an
/// exception except cancellation.
/// </summary>
public sealed class HttpDirectorySourceReader : IModUpdateSourceReader
{
    private const string DirectorySignatureVersion = "origin-v1";

    private readonly HttpDirectoryCrawler _crawler;
    private readonly RemoteArchiveInspector _inspector;

    public HttpDirectorySourceReader(HttpDirectoryCrawler crawler, RemoteArchiveInspector inspector)
    {
        _crawler = crawler;
        _inspector = inspector;
    }

    public bool CanRead(ModUpdateSource source) => source.Kind == ModUpdateSourceKind.HttpDirectory;

    async Task<SourceScanResult> IModUpdateSourceReader.ScanAsync(
        ModUpdateSource source, InstalledInventory inventory, CancellationToken ct)
        => await ScanAsync(
            source, inventory,
            new Dictionary<string, DirectoryCacheEntry>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, InspectedAsset>(StringComparer.Ordinal),
            progress: null,
            ct).ConfigureAwait(false);

    public async Task<SourceScanResult> ScanAsync(
        ModUpdateSource source,
        InstalledInventory inventory,
        IDictionary<string, DirectoryCacheEntry> directories,
        IDictionary<string, InspectedAsset> inspected,
        IProgress<ModUpdateProgress>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(source.Location, UriKind.Absolute, out var start)
            || (start.Scheme != Uri.UriSchemeHttp && start.Scheme != Uri.UriSchemeHttps))
            return new SourceScanResult(source.Id, [], new SourceFailure(SourceFailureKind.SchemaError,
                $"The source location '{source.Location}' is not an absolute http(s) URL."));
        if (!start.AbsoluteUri.EndsWith('/')) start = new Uri(start.AbsoluteUri + "/");

        progress?.Report(new ModUpdateProgress(source.Id, $"Listing {source.Location}…", null));
        var crawl = await _crawler.CrawlAsync(start, directories, ct).ConfigureAwait(false);
        var artifacts = new List<RemoteArtifact>();
        var failure = crawl.Failure;
        // The signature version makes a result cached before origins were recorded miss once and be
        // rebuilt; afterwards it matches again and the cache keeps its use.
        var fingerprint = $"{InventoryFingerprint.Of(inventory)}|{DirectorySignatureVersion}";

        var ordered = crawl.Files
            .OrderBy(file => file.Url.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var file = ordered[index];
            var game = ReleaseAssetSelector.Classify(file.Name);
            if (game == AssetGame.OtherGame) continue;
            if (game is AssetGame.Koikatsu or AssetGame.KoikatsuSunshine
                && !inventory.Games.Contains(ReleaseAssetSelector.ToModGame(game)!.Value))
                continue;

            progress?.Report(new ModUpdateProgress(source.Id,
                $"Reading {file.Name} ({index + 1}/{ordered.Count})…",
                ordered.Count == 0 ? null : (double)index / ordered.Count));

            // Include the inventory fingerprint: what the inspector extracts depends on the installed
            // names, so a mod installed after this file was first inspected must re-trigger inspection.
            var signature = $"{file.Size}:{file.LastModified:O}:{fingerprint}";
            if (!inspected.TryGetValue(file.Url.AbsoluteUri, out var cached) || cached.Signature != signature)
            {
                try
                {
                    cached = await _inspector.InspectAsync(
                        file.Url.AbsoluteUri, file.Name, game, signature, inventory, ct).ConfigureAwait(false);
                    if (cached is not null) cached = cached with { PageUrl = file.Url.AbsoluteUri };
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
                {
                    failure ??= new SourceFailure(SourceFailureKind.TransientError, $"{file.Name}: {ex.Message}");
                    continue;
                }
                if (cached is not null) inspected[file.Url.AbsoluteUri] = cached;
            }
            if (cached is null) continue;

            var origin = OriginOf(start, file);
            foreach (var mod in cached.Mods)
            {
                artifacts.Add(new RemoteArtifact(
                    source.Id,
                    mod.Kind,
                    mod.Game,
                    mod.Guid,
                    mod.Version ?? "0",
                    mod.Name,
                    Path.GetFileName(mod.Location.EntryPath ?? file.Name),
                    mod.Location,
                    mod.Kind == ArtifactKind.Zipmod && mod.Location.EntryPath is null ? file.Size : null,
                    mod.SupportedGames,
                    origin,
                    mod.Processes));
            }
        }

        return new SourceScanResult(source.Id, artifacts, failure);
    }

    private static RemoteOrigin OriginOf(Uri start, DirectoryFile file)
    {
        // The folder path below the source, e.g. "Sideloader Modpack/[Author]"; "" for the source folder itself.
        var below = Uri.UnescapeDataString(start.MakeRelativeUri(file.Url).ToString());
        var slash = below.LastIndexOf('/');
        var folder = slash < 0 ? string.Empty : below[..slash].Trim('/');
        return new RemoteOrigin(start.Host, folder, null, file.LastModified, file.Name, start.AbsoluteUri);
    }
}
