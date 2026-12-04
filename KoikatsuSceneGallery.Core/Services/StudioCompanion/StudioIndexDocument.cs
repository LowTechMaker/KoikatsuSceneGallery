using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The index the Studio companion plugin reads, one per game install at
/// <c>&lt;game&gt;\UserData\SceneGallery\index.json</c>. The contract lives in the
/// SceneGallery-InGamePicker repo (<c>docs/contract.md</c>, v1); the plugin is a
/// net35/net46 BepInEx plugin, so this shape is the only thing the two share.
/// </summary>
internal sealed record StudioIndexDocument(
    string Format,
    int Version,
    DateTimeOffset GeneratedAt,
    string Game,
    bool ModAnalysis,
    IReadOnlyList<StudioIndexCard> Cards)
{
    public const string FormatName = "scenegallery-studio-index";
    public const int CurrentVersion = 1;
}

/// <summary>One card in the index. Every field is written, nulls included (contract §2).</summary>
internal sealed record StudioIndexCard(
    string? Hash,
    string Path,
    string Kind,
    string Game,
    string? Title,
    string? Author,
    IReadOnlyList<string> Tags,
    int Rating,
    int? Sex,
    int Width,
    int Height,
    DateTimeOffset Modified,
    string? Thumb,
    IReadOnlyList<string>? RequiredMods,
    StudioIndexCardState State);

/// <summary>The user's relationship with the card, as the gallery knows it.</summary>
internal sealed record StudioIndexCardState(
    bool Queued,
    bool Liked,
    bool Hidden,
    int UseCount,
    DateTimeOffset? LastUsedAt,
    int? UserRating)
{
    public static StudioIndexCardState Empty { get; } = new(false, false, false, 0, null, null);
}

/// <summary>The <c>kind</c> values of the contract.</summary>
internal static class StudioCardKind
{
    public const string Scene = "scene";
    public const string Character = "chara";
    public const string Coordinate = "coord";
}

/// <summary>The <c>game</c> values of the contract.</summary>
internal static class StudioGameName
{
    public const string Koikatsu = "Koikatsu";
    public const string KoikatsuSunshine = "KoikatsuSunshine";
    public const string Unknown = "Unknown";
}

/// <summary>Where the exchange files live inside a game install (contract §1).</summary>
internal static class StudioCompanionPaths
{
    public const string FolderName = "SceneGallery";
    public const string IndexFileName = "index.json";
    public const string InboxFolderName = "inbox";
    public const string RejectedFolderName = "rejected";

    public static string Folder(string gameRoot) => Path.Combine(gameRoot, "UserData", FolderName);
    public static string Index(string gameRoot) => Path.Combine(Folder(gameRoot), IndexFileName);
    public static string Inbox(string gameRoot) => Path.Combine(Folder(gameRoot), InboxFolderName);
    public static string Rejected(string gameRoot) => Path.Combine(Inbox(gameRoot), RejectedFolderName);
}

/// <summary>JSON settings shared by the index writer and the inbox reader.</summary>
internal static class StudioCompanionJson
{
    /// <summary>
    /// camelCase, nulls written, and non-ASCII text left as is: the plugin's own
    /// small JSON reader does handle \u escapes, but titles and tags are mostly
    /// Japanese and the file is easier to inspect unescaped.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
}
