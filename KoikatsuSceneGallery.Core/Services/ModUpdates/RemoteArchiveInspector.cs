using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// The remote zip entries worth instantiating their <see cref="RemoteArtifact"/>s: either the whole
/// release asset is one mod (a lone <c>.zipmod</c>/<c>.zip</c> with a root manifest), or one innermost
/// file inside a bundle (a zip with the right <paramref name="Game"/>).
/// </summary>
/// <param name="SupportedGames">
/// The games a zipmod's manifest allows; null for a plugin.
/// </param>
/// <param name="Processes">
/// The <c>[BepInProcess]</c> names a plugin declares in declaration order; null or empty when it
/// declares none; null for a zipmod.
/// </param>
public sealed record InspectedMod(
    ArtifactKind Kind,
    string Guid,
    string? Version,
    string? Name,
    RemoteLocation Location,
    ModGame? Game,
    IReadOnlyList<ModGame>? SupportedGames,
    IReadOnlyList<string>? Processes = null);

/// <summary>What <see cref="RemoteArchiveInspector"/> caches for one asset so an unchanged one is never reopened.</summary>
/// <param name="AssetUrl">The asset's download URL (a cache identity).</param>
/// <param name="Signature">A validator: the etag/size/updated time the asset was last read at; a change means re-read.</param>
/// <param name="Mods">The mods found, already carrying their locations.</param>
/// <param name="PageUrl">
/// The release (or folder) page the asset belongs to, so a cached mod keeps a usable link once the
/// reader no longer re-reads the release; null when the source does not know one.
/// </param>
public sealed record InspectedAsset(string AssetUrl, string Signature, IReadOnlyList<InspectedMod> Mods, string? PageUrl = null);

/// <summary>
/// Reads a remote release asset over <see cref="HttpRangeStream"/> and finds the installed files it
/// carries a newer copy of: DLLs by their <c>[BepInPlugin]</c> GUID, zipmods by their manifest GUID.
/// Reads only the zip's central directory and the matching entries when the server supports Range;
/// falls back to a whole download (capped by <paramref name="maxWholeDownloadBytes"/>) when it does not.
/// </summary>
public sealed class RemoteArchiveInspector
{
    private readonly HttpClient _client;
    private readonly long _maxWholeDownloadBytes;
    private readonly TimeSpan _timeout;

    public RemoteArchiveInspector(HttpClient client, long maxWholeDownloadBytes)
        : this(client, maxWholeDownloadBytes, Timeout.InfiniteTimeSpan)
    {
    }

    /// <summary>
    /// Creates an inspector that bounds every request by <paramref name="timeout"/> (linked with the
    /// caller's token), so a stalled mirror cannot hang a check forever.
    /// </summary>
    public RemoteArchiveInspector(HttpClient client, long maxWholeDownloadBytes, TimeSpan timeout)
    {
        _client = client;
        _maxWholeDownloadBytes = maxWholeDownloadBytes;
        _timeout = timeout;
    }

    /// <summary>
    /// The mods in <paramref name="assetUrl"/> that are newer copies of something installed. Only
    /// entries that match an installed file (by file name or by <see cref="ModFileNameKey"/>) are opened.
    /// </summary>
    public async Task<InspectedAsset?> InspectAsync(
        string assetUrl,
        string fileName,
        AssetGame game,
        string signature,
        InstalledInventory inventory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (!ReleaseAssetSelector.IsReadableAsset(fileName)) return null;

        var assetGame = ReleaseAssetSelector.ToModGame(game);
        var wantedPlugins = PluginWanted(inventory);
        var wantedZipmods = ZipmodWanted(inventory);

        // A lone .zipmod/.dll is the mod itself; a .zip or a bundle's .dll is read from inside.
        var mods = new List<InspectedMod>();
        try
        {
            var url = new Uri(assetUrl);
            if (!HttpsOnlyRedirectHandler.IsHttps(url))
                throw new NotSupportedException($"Refusing non-HTTPS mod URL '{url}'.");
            if (fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = await DownloadWholeAsync(url, ct).ConfigureAwait(false);
                if (ReadPlugin(bytes) is { } plugin) mods.Add(plugin with { Location = new RemoteLocation(assetUrl), Game = assetGame });
            }
            else
            {
                await InspectArchiveAsync(url, fileName, assetGame, inventory, wantedPlugins, wantedZipmods, mods, ct).ConfigureAwait(false);
            }
        }
        catch (RangeNotSupportedException)
        {
            // Run the fallback under the same failure guards, so a timeout, oversize body or transient error
            // during the whole download becomes "nothing to offer" rather than escaping InspectAsync.
            try
            {
                return await WholeDownloadFallbackAsync(assetUrl, fileName, assetGame, inventory, signature, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
            {
                return null;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // the request's own timeout elapsed: nothing to offer, and the source scan keeps going
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
        {
            return null; // not a readable archive: nothing to offer
        }

        return new InspectedAsset(assetUrl, signature, mods);
    }

    private async Task InspectArchiveAsync(
        Uri url,
        string fileName,
        ModGame? assetGame,
        InstalledInventory inventory,
        IReadOnlyCollection<PluginWantedEntry> wantedPlugins,
        IReadOnlyCollection<string> wantedZipmods,
        List<InspectedMod> mods,
        CancellationToken ct)
    {
        await using var stream = await OpenSourceAsync(url, ct).ConfigureAwait(false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        // The whole asset can be one mod (a lone .zipmod or a zip that is a zipmod) rather than a bundle.
        var rootManifest = archive.Entries.FirstOrDefault(e => e.FullName.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase));
        if (rootManifest is { Length: <= 1024 * 1024 })
        {
            using var manifestStream = rootManifest.Open();
            if (ZipmodManifestReader.Parse(manifestStream) is { } manifest)
            {
                mods.Add(ToZipmod(manifest, new RemoteLocation(url.AbsoluteUri), assetGame));
                return;
            }
        }

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/')) continue;
            var entryName = Path.GetFileName(entry.FullName);
            var extension = Path.GetExtension(entryName);

            if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (!MatchesPlugin(entryName, wantedPlugins)) continue;
                if (entry.Length > _maxWholeDownloadBytes) continue;
                using var buffer = new MemoryStream();
                using (var source = entry.Open()) await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
                if (ReadPlugin(buffer.ToArray()) is { } plugin)
                    mods.Add(plugin with { Location = new RemoteLocation(url.AbsoluteUri, entry.FullName), Game = assetGame });
            }
            else if (ZipmodManifestReader.HasModExtension(entryName))
            {
                if (!MatchesZipmod(entryName, wantedZipmods)) continue;
                if (entry.Length > _maxWholeDownloadBytes) continue;
                using var buffer = new MemoryStream();
                using (var source = entry.Open()) await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
                if (ReadZipmod(buffer.ToArray(), entryName, new RemoteLocation(url.AbsoluteUri, entry.FullName), assetGame) is { } zipmod)
                    mods.Add(zipmod);
            }
        }
    }

    private async Task<InspectedAsset?> WholeDownloadFallbackAsync(
        string assetUrl, string fileName, ModGame? assetGame, InstalledInventory inventory, string signature, CancellationToken ct)
    {
        var url = new Uri(assetUrl);
        if (!HttpsOnlyRedirectHandler.IsHttps(url))
            throw new NotSupportedException($"Refusing non-HTTPS mod URL '{url}'.");
        var bytes = await DownloadWholeAsync(url, ct).ConfigureAwait(false);
        var mods = new List<InspectedMod>();
        if (fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadPlugin(bytes) is { } plugin) mods.Add(plugin with { Location = new RemoteLocation(assetUrl), Game = assetGame });
        }
        else if (ZipmodManifestReader.HasModExtension(Path.GetFileName(fileName)) && TryRootManifest(bytes) is { } manifest)
        {
            mods.Add(ToZipmod(manifest, new RemoteLocation(assetUrl), assetGame));
        }
        else
        {
            try
            {
                using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.FullName.EndsWith('/')) continue;
                    var entryName = Path.GetFileName(entry.FullName);
                    if (entryName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && MatchesPlugin(entryName, PluginWanted(inventory)))
                    {
                        if (entry.Length > _maxWholeDownloadBytes) continue;
                        using var buffer = new MemoryStream();
                        using (var source = entry.Open()) await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
                        if (ReadPlugin(buffer.ToArray()) is { } plugin)
                            mods.Add(plugin with { Location = new RemoteLocation(assetUrl, entry.FullName), Game = assetGame });
                    }
                    else if (ZipmodManifestReader.HasModExtension(entryName) && MatchesZipmod(entryName, ZipmodWanted(inventory)))
                    {
                        if (entry.Length > _maxWholeDownloadBytes) continue;
                        using var buffer = new MemoryStream();
                        using (var source = entry.Open()) await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
                        if (ReadZipmod(buffer.ToArray(), entryName, new RemoteLocation(assetUrl, entry.FullName), assetGame) is { } zipmod)
                            mods.Add(zipmod);
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        }
        return new InspectedAsset(assetUrl, signature, mods);
    }

    private async Task<Stream> OpenSourceAsync(Uri url, CancellationToken ct)
    {
        try
        {
            return await HttpRangeStream.OpenAsync(_client, url, _timeout, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // A server that will not do HEAD/Range: fetch the whole thing (the caller caps it).
            return new MemoryStream(await DownloadWholeAsync(url, ct).ConfigureAwait(false), writable: false);
        }
    }

    private async Task<byte[]> DownloadWholeAsync(Uri url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(_timeout);
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } declared && declared > _maxWholeDownloadBytes)
            throw new IOException($"The asset at {url} is larger than the {_maxWholeDownloadBytes / (1024 * 1024)} MB cap.");

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > _maxWholeDownloadBytes)
                throw new IOException($"The asset at {url} is larger than the {_maxWholeDownloadBytes / (1024 * 1024)} MB cap.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cts.Token).ConfigureAwait(false);
        }
        return buffer.ToArray();
    }

    private static ZipmodManifest? TryRootManifest(byte[] bytes)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > 1024 * 1024) return null;
            using var stream = entry.Open();
            return ZipmodManifestReader.Parse(stream);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static InspectedMod? ReadPlugin(byte[] assembly)
    {
        try
        {
            var (guid, name, version) = BepInExPluginCatalog.ReadBepInPlugin(new MemoryStream(assembly, writable: false));
            if (string.IsNullOrWhiteSpace(guid)) return null;
            var processes = BepInExPluginCatalog.ReadBepInProcesses(new MemoryStream(assembly, writable: false));
            return new InspectedMod(ArtifactKind.Plugin, guid!, version ?? "0", name, default!, null, null,
                processes.Count > 0 ? processes : null);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static InspectedMod? ReadZipmod(byte[] bytes, string entryName, RemoteLocation location, ModGame? assetGame)
    {
        var manifest = TryRootManifest(bytes);
        return manifest is null ? null : ToZipmod(manifest, location, assetGame);
    }

    private static InspectedMod ToZipmod(ZipmodManifest manifest, RemoteLocation location, ModGame? assetGame)
    {
        var supported = manifest.SupportedGames();
        // Leave the game unnamed unless the asset or manifest pins it to exactly one, so a multi-game
        // zipmod is filtered per-game by ModUpdateComparer against the manifest's SupportedGames.
        var game = assetGame ?? (supported.Count == 1 ? supported[0] : null);
        return new InspectedMod(ArtifactKind.Zipmod, manifest.Guid, manifest.Version ?? "0", manifest.Name, location, game, supported);
    }

    private sealed record PluginWantedEntry(string FileName, string Key);

    private static IReadOnlyCollection<PluginWantedEntry> PluginWanted(InstalledInventory inventory)
        => inventory.Artifacts
            .Where(a => a.Kind == ArtifactKind.Plugin)
            .Select(a => new PluginWantedEntry(a.FileName, ModFileNameKey.Of(a.FileName)))
            .ToList();

    private static IReadOnlyCollection<string> ZipmodWanted(InstalledInventory inventory)
        => inventory.Artifacts
            .Where(a => a.Kind == ArtifactKind.Zipmod)
            .Select(a => ModFileNameKey.Of(a.FileName))
            .ToList();

    private static bool MatchesPlugin(string entryName, IReadOnlyCollection<PluginWantedEntry> wanted)
        => wanted.Any(entry => entry.FileName.Equals(entryName, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesZipmod(string entryName, IReadOnlyCollection<string> wantedKeys)
    {
        var key = ModFileNameKey.Of(entryName);
        return key.Length > 0 && wantedKeys.Contains(key);
    }
}
