using System.Text.Json.Serialization;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>Where a source lists its files.</summary>
public enum ModUpdateSourceKind
{
    /// <summary>Every repository of a GitHub user or organisation (Location: <c>IllusionMods</c>).</summary>
    GitHubOwner,
    /// <summary>One GitHub repository (Location: <c>owner/repo</c>).</summary>
    GitHubRepo,
    /// <summary>A web server's directory listing, crawled below the given URL (Location: absolute http(s) URL ending in <c>/</c>).</summary>
    HttpDirectory,
}

/// <summary>
/// One place updates are looked for. The built-in IllusionMods source cannot be removed,
/// only switched off.
/// </summary>
public sealed record ModUpdateSource(string Id, ModUpdateSourceKind Kind, string Location, bool Enabled = true, bool IsBuiltIn = false)
{
    public const string BuiltInId = "builtin-illusionmods";

    public static ModUpdateSource BuiltIn { get; } = new(BuiltInId, ModUpdateSourceKind.GitHubOwner, "IllusionMods", Enabled: true, IsBuiltIn: true);
}

/// <summary>What kind of file an update replaces.</summary>
public enum ArtifactKind
{
    /// <summary>A BepInEx plugin or patcher assembly (<c>.dll</c>) identified by its <c>[BepInPlugin]</c> GUID.</summary>
    Plugin,
    /// <summary>A Sideloader mod (<c>.zipmod</c>/<c>.zip</c>) identified by its manifest GUID.</summary>
    Zipmod,
}

/// <summary>
/// One file in a game folder that can be updated. <paramref name="Path"/> is where it is now
/// (for a disabled plugin, the disabled file); <paramref name="Guid"/> is null for an assembly
/// without <c>[BepInPlugin]</c>, which is matched by file name only and never updated.
/// </summary>
public sealed record InstalledArtifact(
    ArtifactKind Kind,
    ModGame Game,
    string Path,
    string FileName,
    string? Guid,
    string? Version,
    string? Name,
    bool Enabled = true);

/// <summary>Everything installed in the configured game folders, the input every source reader filters against.</summary>
public sealed record InstalledInventory(IReadOnlyList<InstalledArtifact> Artifacts)
{
    public static InstalledInventory Empty { get; } = new([]);

    /// <summary>The games that have anything installed; a reader skips assets for other games.</summary>
    public IReadOnlySet<ModGame> Games => Artifacts.Select(artifact => artifact.Game).ToHashSet();
}

/// <summary>
/// Where to download a remote file. <paramref name="Url"/> is the file itself when
/// <paramref name="EntryPath"/> is null; otherwise it is a zip archive and the file is the
/// entry at <paramref name="EntryPath"/> (forward slashes, as stored in the archive).
/// </summary>
public sealed record RemoteLocation(string Url, string? EntryPath = null);

/// <summary>Where a remote file was found, for display and grouping on the updates page.</summary>
/// <param name="Owner">The GitHub owner (user or organization), or the web host for a web folder.</param>
/// <param name="Repository">The GitHub repository name, or for a web folder the folder path below the source (e.g. "Sideloader Modpack/[Author]"; "" for the source folder itself).</param>
/// <param name="Release">The release tag; null for a web folder.</param>
/// <param name="PublishedAt">The release's published_at; for a web folder the file's listed modified time when the listing has one, else null.</param>
/// <param name="Container">The release asset or file the artifact came from (e.g. "KK_Plugins_2026-12-02.zip").</param>
/// <param name="PageUrl">The release page (https://github.com/{owner}/{repo}/releases/tag/{escaped tag}) or the folder URL.</param>
public sealed record RemoteOrigin(
    string Owner,
    string Repository,
    string? Release,
    DateTimeOffset? PublishedAt,
    string? Container,
    string PageUrl);

/// <summary>A file a source offers, with the identity and version read from the file itself.</summary>
/// <param name="Game">The game the containing asset is for; null when the asset names no game.</param>
/// <param name="SupportedGames">
/// For a zipmod, the games its own manifest allows (from <see cref="ZipmodManifest.SupportedGames"/>);
/// null for a plugin or when not read. The comparer uses it so a generically named zipmod is not offered
/// to a game its manifest excludes.
/// </param>
/// <param name="Origin">Where the file came from (repository/release or web folder), for display and grouping; null for a result cached before origins were recorded.</param>
/// <param name="Processes">
/// For a plugin, the distinct <c>[BepInProcess("...")]</c> process names its plugin class declares, in
/// declaration order; null or empty when it declares none (loads in any process), and null for a zipmod.
/// </param>
public sealed record RemoteArtifact(
    string SourceId,
    ArtifactKind Kind,
    ModGame? Game,
    string Guid,
    string Version,
    string? Name,
    string FileName,
    RemoteLocation Location,
    long? Size = null,
    IReadOnlyList<ModGame>? SupportedGames = null,
    RemoteOrigin? Origin = null,
    IReadOnlyList<string>? Processes = null);

/// <summary>An installed file and the newer remote file that replaces it.</summary>
public sealed record ModUpdateCandidate(InstalledArtifact Installed, RemoteArtifact Remote);

/// <summary>Why a source could not be read. Follows docs/plugin-conventions.md "External API failure classification".</summary>
public enum SourceFailureKind
{
    /// <summary>The owner, repository or URL does not exist (confirmed 404).</summary>
    NotFound,
    /// <summary>The response came back but not in the expected shape.</summary>
    SchemaError,
    /// <summary>Network failure, timeout or a 5xx: try again later.</summary>
    TransientError,
    /// <summary>GitHub's API quota is used up until <see cref="SourceFailure.RetryAfter"/>.</summary>
    RateLimited,
}

public sealed record SourceFailure(SourceFailureKind Kind, string Message, DateTimeOffset? RetryAfter = null);

/// <summary>
/// The result of reading one source. A source that failed part-way still returns what it read;
/// <paramref name="Failure"/> then says why the rest is missing.
/// </summary>
public sealed record SourceScanResult(string SourceId, IReadOnlyList<RemoteArtifact> Artifacts, SourceFailure? Failure = null);

/// <summary>Reads one kind of source. Implementations must not throw for network or format problems: they return a <see cref="SourceFailure"/>.</summary>
public interface IModUpdateSourceReader
{
    bool CanRead(ModUpdateSource source);

    /// <summary>
    /// Lists the remote files relevant to <paramref name="inventory"/>. A reader only opens
    /// remote files whose name matches something installed, so a large source costs little.
    /// Throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task<SourceScanResult> ScanAsync(ModUpdateSource source, InstalledInventory inventory, CancellationToken ct);
}

/// <summary>The outcome of installing one update.</summary>
public sealed record ModUpdateInstallOutcome(ModUpdateCandidate Candidate, bool Succeeded, string? InstalledPath, string? BackupPath, string? Error);

/// <summary>An installed plugin, zipmod, or app plugin the user chose not to update.</summary>
public sealed record ModUpdateIgnoreEntry
{
    [JsonConstructor]
    public ModUpdateIgnoreEntry(string key, string displayName, string kindLabel, string? detail = null)
    {
        Key = key;
        DisplayName = displayName;
        KindLabel = kindLabel;
        Detail = detail;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public string KindLabel { get; }
    public string? Detail { get; }

    [JsonIgnore]
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>Stable, case-insensitive ignore keys for update candidates and app plugins.</summary>
public static class ModUpdateIgnoreKey
{
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static string Of(InstalledArtifact installed)
    {
        var prefix = installed.Kind == ArtifactKind.Plugin ? "plugin" : "zipmod";
        var id = !string.IsNullOrWhiteSpace(installed.Guid) ? installed.Guid : installed.FileName;
        return $"{prefix}:{installed.Game}:{id}";
    }

    public static string Of(ModUpdateCandidate candidate) => Of(candidate.Installed);

    public static string OfAppPlugin(string pluginId) => $"app-plugin:{pluginId}";
}
