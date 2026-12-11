using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Everything about the last update check that is worth keeping between runs: the results, the
/// conditional-request validators (so an unchanged GitHub answer costs no quota), and what each
/// remote release archive held (so an unchanged asset is never reopened).
/// </summary>
public sealed record ModUpdateStateDocument(
    int SchemaVersion,
    DateTimeOffset? LastCheckedAt,
    IReadOnlyList<ModUpdateCandidate> LastUpdates,
    IReadOnlyList<SourceScanResult> LastSources,
    IReadOnlyList<GitHubCachedResponse> GitHubResponses,
    IReadOnlyList<DirectoryCacheEntry> Directories,
    IReadOnlyList<InspectedAsset> InspectedAssets,
    IReadOnlyList<GitHubRepoScan> RepoScans)
{
    public static ModUpdateStateDocument Empty { get; } = new(
        ModUpdateStateFile.CurrentSchemaVersion, null, [], [], [], [], [], []);
}

/// <summary>
/// Reads and writes <see cref="ModUpdateStateDocument"/> atomically. A missing, older or corrupt file
/// reads as <see cref="ModUpdateStateDocument.Empty"/>: the state is a cache, and losing it means the
/// next check costs a little more, not that anything installed is wrong.
/// </summary>
public static class ModUpdateStateFile
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ModUpdateStateDocument Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return ModUpdateStateDocument.Empty;
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<ModUpdateStateDocument>(stream, JsonOptions);
            return document is { SchemaVersion: CurrentSchemaVersion } ? Normalize(document) : ModUpdateStateDocument.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ModUpdateStateDocument.Empty;
        }
    }

    public static async Task SaveAsync(string path, ModUpdateStateDocument document, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await AtomicJsonFile.WriteAsync(path, document, JsonOptions, ct).ConfigureAwait(false);
    }

    private static ModUpdateStateDocument Normalize(ModUpdateStateDocument document)
        => document with
        {
            LastUpdates = document.LastUpdates ?? [],
            LastSources = document.LastSources ?? [],
            GitHubResponses = document.GitHubResponses ?? [],
            Directories = document.Directories ?? [],
            InspectedAssets = document.InspectedAssets ?? [],
            RepoScans = document.RepoScans ?? [],
        };
}
