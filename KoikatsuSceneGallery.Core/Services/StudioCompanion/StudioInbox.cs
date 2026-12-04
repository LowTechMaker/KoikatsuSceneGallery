using System.Text.Json;

namespace KoikatsuSceneGallery.Services;

/// <summary>The <c>action</c> values of an inbox event (contract §3).</summary>
internal enum StudioInboxAction
{
    Used,
    Queued,
    Liked,
    Hidden,
    Rating,
}

/// <summary>
/// One thing the user did in Studio, written by the plugin as its own file in
/// <c>&lt;game&gt;\UserData\SceneGallery\inbox</c>.
/// </summary>
/// <param name="Flag">The value of a queued/liked/hidden event.</param>
/// <param name="Rating">The value of a rating event; null clears the user's rating.</param>
internal sealed record StudioInboxEvent(
    string Id,
    DateTimeOffset At,
    string? Hash,
    string Path,
    StudioInboxAction Action,
    bool Flag,
    int? Rating);

internal enum StudioInboxParseStatus
{
    Ok,
    /// <summary>Damaged, not ours, or an action this version does not know: set aside.</summary>
    Rejected,
    /// <summary>A newer contract version: left where it is for a newer gallery.</summary>
    FutureVersion,
}

internal sealed record StudioInboxParseResult(StudioInboxParseStatus Status, StudioInboxEvent? Event, string? Reason)
{
    public static StudioInboxParseResult Reject(string reason) => new(StudioInboxParseStatus.Rejected, null, reason);
}

/// <summary>Reads an inbox event. Never throws: a bad file is a result, not an exception.</summary>
internal static class StudioInboxEventParser
{
    public const string FormatName = "scenegallery-studio-event";
    public const int CurrentVersion = 1;

    public static StudioInboxParseResult Parse(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException ex) { return StudioInboxParseResult.Reject("not JSON: " + ex.Message); }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return StudioInboxParseResult.Reject("not an object");
            if (String(root, "format") != FormatName) return StudioInboxParseResult.Reject("format");
            if (!root.TryGetProperty("version", out var version) || !version.TryGetInt32(out var number))
                return StudioInboxParseResult.Reject("version");
            if (number > CurrentVersion) return new StudioInboxParseResult(StudioInboxParseStatus.FutureVersion, null, "version " + number);
            if (number < 1) return StudioInboxParseResult.Reject("version");

            var id = String(root, "id");
            var path = String(root, "path");
            if (string.IsNullOrWhiteSpace(id)) return StudioInboxParseResult.Reject("id");
            if (string.IsNullOrWhiteSpace(path)) return StudioInboxParseResult.Reject("path");
            if (!DateTimeOffset.TryParse(String(root, "at"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var at))
                return StudioInboxParseResult.Reject("at");
            var hash = String(root, "hash");

            root.TryGetProperty("value", out var value);
            var action = String(root, "action");
            StudioInboxEvent Event(StudioInboxAction kind, bool flag = false, int? rating = null)
                => new(id, at, string.IsNullOrWhiteSpace(hash) ? null : hash, path, kind, flag, rating);

            switch (action)
            {
                case "used":
                    return Ok(Event(StudioInboxAction.Used));
                case "queued" or "liked" or "hidden":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return StudioInboxParseResult.Reject("value");
                    var kind = action switch
                    {
                        "queued" => StudioInboxAction.Queued,
                        "liked" => StudioInboxAction.Liked,
                        _ => StudioInboxAction.Hidden,
                    };
                    return Ok(Event(kind, flag: value.GetBoolean()));
                case "rating":
                    if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                        return Ok(Event(StudioInboxAction.Rating));
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var rating) && rating is >= 0 and <= 2)
                        return Ok(Event(StudioInboxAction.Rating, rating: rating));
                    return StudioInboxParseResult.Reject("value");
                default:
                    return StudioInboxParseResult.Reject("action");
            }
        }

        static StudioInboxParseResult Ok(StudioInboxEvent e) => new(StudioInboxParseStatus.Ok, e, null);
    }

    private static string? String(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>What became of one event when the gallery tried to apply it.</summary>
internal enum StudioInboxApplyResult
{
    Applied,
    /// <summary>No card in the libraries has that path or hash any more: dropped.</summary>
    CardNotFound,
    /// <summary>Not something the gallery keeps (a rating on a character card, say): dropped.</summary>
    Ignored,
    /// <summary>Could not be saved now (a read-only state file, say): kept for the next pass.</summary>
    Retry,
}

/// <summary>Summary of one pass over an inbox folder.</summary>
internal sealed record StudioInboxPassResult(int Applied, int Dropped, int Rejected, int Kept);

/// <summary>
/// Applies the event files in one inbox folder, oldest first (the file names
/// start with UTC ticks), and cleans up after them: applied, duplicate and
/// card-gone events are deleted, broken ones moved to <c>rejected</c>, newer
/// versions and failures left for another pass (contract §3).
/// </summary>
internal sealed class StudioInboxProcessor
{
    /// <summary>Remembered ids, so an event whose delete failed is not applied twice.</summary>
    private const int RememberedIds = 4096;

    private readonly Func<StudioInboxEvent, CancellationToken, Task<StudioInboxApplyResult>> _apply;
    private readonly Action<string, Exception?>? _log;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _seenOrder = new();

    public StudioInboxProcessor(
        Func<StudioInboxEvent, CancellationToken, Task<StudioInboxApplyResult>> apply,
        Action<string, Exception?>? log = null)
    {
        _apply = apply;
        _log = log;
    }

    public async Task<StudioInboxPassResult> ProcessAsync(string inboxFolder, CancellationToken cancellationToken = default)
    {
        int applied = 0, dropped = 0, rejected = 0, kept = 0;
        string[] files;
        try
        {
            if (!Directory.Exists(inboxFolder)) return new StudioInboxPassResult(0, 0, 0, 0);
            files = Directory.GetFiles(inboxFolder, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("Could not list " + inboxFolder, ex);
            return new StudioInboxPassResult(0, 0, 0, 0);
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string json;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
                json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still being written or briefly locked; the next pass gets it.
                kept++;
                continue;
            }

            var parsed = StudioInboxEventParser.Parse(json);
            switch (parsed.Status)
            {
                case StudioInboxParseStatus.FutureVersion:
                    kept++;
                    continue;
                case StudioInboxParseStatus.Rejected:
                    _log?.Invoke($"Rejected {Path.GetFileName(file)}: {parsed.Reason}", null);
                    if (MoveToRejected(inboxFolder, file)) rejected++;
                    else kept++;
                    continue;
            }

            var e = parsed.Event!;
            if (WasSeen(e.Id))
            {
                if (TryDelete(file)) dropped++;
                else kept++;
                continue;
            }

            StudioInboxApplyResult result;
            try
            {
                result = await _apply(e, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Invoke($"Could not apply {Path.GetFileName(file)}", ex);
                kept++;
                continue;
            }

            switch (result)
            {
                case StudioInboxApplyResult.Applied:
                    // Remembered first: if the delete fails, the next pass deletes it unapplied.
                    Remember(e.Id);
                    TryDelete(file);
                    applied++;
                    break;
                case StudioInboxApplyResult.CardNotFound or StudioInboxApplyResult.Ignored:
                    _log?.Invoke(result == StudioInboxApplyResult.CardNotFound
                        ? $"No card for {Path.GetFileName(file)} ({e.Path}); dropped"
                        : $"{e.Action} does not apply to {e.Path}; dropped", null);
                    Remember(e.Id);
                    if (TryDelete(file)) dropped++;
                    else kept++;
                    break;
                default:
                    kept++;
                    break;
            }
        }

        return new StudioInboxPassResult(applied, dropped, rejected, kept);
    }

    private bool WasSeen(string id)
    {
        lock (_gate) return _seen.Contains(id);
    }

    private void Remember(string id)
    {
        lock (_gate)
        {
            if (!_seen.Add(id)) return;
            _seenOrder.Enqueue(id);
            while (_seenOrder.Count > RememberedIds)
                _seen.Remove(_seenOrder.Dequeue());
        }
    }

    private bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("Could not delete " + file, ex);
            return false;
        }
    }

    private bool MoveToRejected(string inboxFolder, string file)
    {
        try
        {
            var folder = Path.Combine(inboxFolder, StudioCompanionPaths.RejectedFolderName);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, Path.GetFileName(file));
            if (File.Exists(target))
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)}-{Guid.NewGuid():N}.json");
            File.Move(file, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("Could not set aside " + file, ex);
            return false;
        }
    }
}
