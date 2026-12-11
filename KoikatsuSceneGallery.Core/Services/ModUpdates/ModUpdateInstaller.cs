using System.Collections.Concurrent;
using System.Text.Json;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Installs one chosen update: downloads the remote file (a whole download or a single entry out of a
/// range-read zip), writes it to a temporary <c>*.sgtmp</c> sibling, verifies its GUID and version by
/// re-reading it, backs up and removes the old file, and moves the new one into place. A failure or a
/// cancel leaves the game exactly as it was: the temporary is deleted and the old file goes back.
/// </summary>
public sealed class ModUpdateInstaller
{
    private readonly HttpClient _client;
    private readonly long _maxWholeDownloadBytes;
    private readonly TimeSpan _timeout;
    private Action<string, string>? _finalMove;

    public ModUpdateInstaller(HttpClient client, long maxWholeDownloadBytes)
        : this(client, maxWholeDownloadBytes, Timeout.InfiniteTimeSpan)
    {
    }

    /// <summary>
    /// Creates an installer that bounds every request by <paramref name="timeout"/> (linked with the
    /// caller's token), so a stalled mirror cannot hang an install forever.
    /// </summary>
    public ModUpdateInstaller(HttpClient client, long maxWholeDownloadBytes, TimeSpan timeout)
    {
        _client = client;
        _maxWholeDownloadBytes = maxWholeDownloadBytes;
        _timeout = timeout;
    }

    /// <summary>
    /// Test seam: replaces the final move of the new file into place, so the rollback path can be
    /// exercised deterministically without depending on an OS-specific failure.
    /// </summary>
    internal Action<string, string>? FinalMoveOverride
    {
        get => _finalMove;
        set => _finalMove = value;
    }

    public async Task<ModUpdateInstallOutcome> InstallAsync(
        ModUpdateCandidate candidate,
        string backupDirectory,
        string logPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);

        var installed = candidate.Installed;
        var remote = candidate.Remote;
        var temporary = $"{installed.Path}.{Guid.NewGuid():N}.sgtmp";
        string? backupPath = null;
        string? clashBackupPath = null;
        string? clashRestoreTarget = null;
        var movedOld = false;
        try
        {
            // Resolve the destination first: a hostile remote file name must be refused before any file is
            // touched (in particular before the original is backed up and removed).
            var destination = DestinationPath(installed, remote);

            // Make sure the folder holding the old copy exists before the temp file is written beside it.
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await DownloadToFileAsync(remote.Location, temporary, progress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (!Verify(temporary, remote))
                throw new InvalidDataException($"The downloaded file does not report the expected id/version ({remote.Guid} {remote.Version}).");

            // Back the old copy up (keeping its path relative to the game folder), then drop it.
            backupPath = await BackupAsync(installed, backupDirectory, ct).ConfigureAwait(false);
            movedOld = true;
            if (!string.Equals(Path.GetFullPath(destination), Path.GetFullPath(installed.Path), StringComparison.OrdinalIgnoreCase)
                && File.Exists(destination))
            {
                // The renamed target already exists (unrelated file with the same name): move it aside too.
                clashRestoreTarget = destination;
                clashBackupPath = await BackupPathAsync(destination, backupDirectory, ct).ConfigureAwait(false);
            }

            await AtomicFileReplace.MoveWithRetryAsync(temporary, destination, ct, move: _finalMove).ConfigureAwait(false);
            AppendLog(logPath, candidate, backupPath, destination, succeeded: true, error: null);
            return new ModUpdateInstallOutcome(candidate, true, destination, backupPath, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The request's own timeout elapsed (the caller never cancelled): treat it as a failed install.
            await RollbackAsync(temporary, backupPath, installed.Path, clashBackupPath, clashRestoreTarget, movedOld).ConfigureAwait(false);
            var message = $"The server did not finish within {_timeout.TotalSeconds:0}s.";
            AppendLog(logPath, candidate, backupPath, null, succeeded: false, error: message);
            return new ModUpdateInstallOutcome(candidate, false, null, backupPath, message);
        }
        catch (OperationCanceledException)
        {
            // The caller cancelled while `ct` is already cancelled: restore with an independent token so
            // the move back is not itself aborted and the original file is not lost.
            await RollbackAsync(temporary, backupPath, installed.Path, clashBackupPath, clashRestoreTarget, movedOld).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException or NotSupportedException)
        {
            await RollbackAsync(temporary, backupPath, installed.Path, clashBackupPath, clashRestoreTarget, movedOld).ConfigureAwait(false);
            AppendLog(logPath, candidate, backupPath, null, succeeded: false, error: ex.Message);
            return new ModUpdateInstallOutcome(candidate, false, null, backupPath, ex.Message);
        }
    }

    // Best-effort rollback that must not honour a cancelled caller token: the temp is deleted, a moved
    // clash is put back where it was, and the original is moved back from its backup.
    private static async Task RollbackAsync(
        string temporary, string? backupPath, string originalPath, string? clashBackupPath, string? clashRestoreTarget, bool movedOld)
    {
        AtomicFileReplace.TryDelete(temporary);
        if (clashBackupPath is not null && clashRestoreTarget is not null)
            await RestoreAsync(clashBackupPath, clashRestoreTarget, CancellationToken.None).ConfigureAwait(false);
        if (movedOld && backupPath is not null)
            await RestoreAsync(backupPath, originalPath, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task DownloadToFileAsync(RemoteLocation location, string path, IProgress<double>? progress, CancellationToken ct)
    {
        var url = new Uri(location.Url);
        if (!HttpsOnlyRedirectHandler.IsHttps(url))
            throw new NotSupportedException($"Refusing non-HTTPS mod download URL '{url}'.");
        await AtomicFileReplace.WriteAsync(path, async (stream, token) =>
        {
            if (location.EntryPath is null)
            {
                await DownloadWholeIntoAsync(url, stream, token, progress).ConfigureAwait(false);
            }
            else
            {
                await ExtractEntryIntoAsync(url, location.EntryPath, stream, token, progress).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    private async Task DownloadWholeIntoAsync(Uri url, Stream destination, CancellationToken ct, IProgress<double>? progress)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(_timeout);
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        if (total is { } declared && declared > _maxWholeDownloadBytes)
            throw new IOException($"The asset at {url} is larger than the {_maxWholeDownloadBytes / (1024 * 1024)} MB cap.");
        await using var body = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await CopyAsync(body, destination, total, _maxWholeDownloadBytes, cts.Token, progress).ConfigureAwait(false);
    }

    private async Task ExtractEntryIntoAsync(Uri url, string entryPath, Stream destination, CancellationToken ct, IProgress<double>? progress)
    {
        try
        {
            await using var stream = await HttpRangeStream.OpenAsync(_client, url, _timeout, ct).ConfigureAwait(false);
            using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true);
            await CopyEntryAsync(archive, entryPath, url, destination, ct, progress).ConfigureAwait(false);
        }
        catch (RangeNotSupportedException)
        {
            var bytes = await DownloadWholeAsync(url, ct).ConfigureAwait(false);
            using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(bytes, writable: false), System.IO.Compression.ZipArchiveMode.Read);
            await CopyEntryAsync(archive, entryPath, url, destination, ct, progress).ConfigureAwait(false);
        }
    }

    private static async Task CopyEntryAsync(
        System.IO.Compression.ZipArchive archive, string entryPath, Uri url, Stream destination,
        CancellationToken ct, IProgress<double>? progress)
    {
        var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals(entryPath, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"The archive at {url} has no entry {entryPath}.");
        await using var entryStream = entry.Open();
        await CopyAsync(entryStream, destination, entry.Length, null, ct, progress).ConfigureAwait(false);
    }

    private async Task<byte[]> DownloadWholeAsync(Uri url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(_timeout);
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } declared && declared > _maxWholeDownloadBytes)
            throw new IOException($"The asset at {url} is larger than the {_maxWholeDownloadBytes / (1024 * 1024)} MB cap.");
        await using var body = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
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

    private static async Task CopyAsync(Stream source, Stream destination, long? total, long? cap, CancellationToken ct, IProgress<double>? progress)
    {
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            copied += read;
            if (cap is { } max && copied > max)
                throw new IOException($"The downloaded file is larger than the {max / (1024 * 1024)} MB cap.");
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            if (total is > 0) progress?.Report(Math.Min(1d, (double)copied / total.Value));
        }
        if (total is > 0) progress?.Report(1d);
    }

    private static bool Verify(string path, RemoteArtifact remote)
    {
        if (remote.Kind == ArtifactKind.Plugin)
        {
            var (guid, _, version) = BepInExPluginCatalog.ReadBepInPlugin(path);
            return string.Equals(guid, remote.Guid, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(version ?? "0", remote.Version, StringComparison.OrdinalIgnoreCase);
        }

        var manifest = ZipmodManifestReader.TryRead(path);
        return manifest is not null
               && string.Equals(manifest.Guid, remote.Guid, StringComparison.OrdinalIgnoreCase)
               && string.Equals(manifest.Version ?? "0", remote.Version, StringComparison.OrdinalIgnoreCase);
    }

    private static string DestinationPath(InstalledArtifact installed, RemoteArtifact remote)
    {
        if (remote.Kind == ArtifactKind.Plugin)
            return installed.Path; // same file (a disabled plugin keeps its disabled name)

        var directory = Path.GetDirectoryName(installed.Path)!;
        var name = SafeLeafName(remote.FileName, directory);
        var desired = Path.Combine(directory, name);
        if (string.Equals(Path.GetFullPath(desired), Path.GetFullPath(installed.Path), StringComparison.OrdinalIgnoreCase))
            return installed.Path;
        return UniqueDestination(desired, installed.Path);
    }

    /// <summary>
    /// Reduces a remote file name or entry path to a single safe file name in <paramref name="directory"/>,
    /// rejecting <c>.</c>/<c>..</c>, invalid characters and anything that would resolve outside it.
    /// </summary>
    private static string SafeLeafName(string remoteFileName, string directory)
    {
        // A remote name or entry path may carry separators ("./a/z.zipmod"); only the last segment is a
        // usable file name. Any "." / ".." segment is treated as a hostile path, not silently flattened,
        // so "a/../../x.zipmod" is refused rather than turned into "x.zipmod".
        var segments = remoteFileName.Replace('\\', '/').Split('/');
        if (segments.Any(s => s is "." or ".."))
            throw new InvalidDataException($"The remote file name '{remoteFileName}' contains a relative path segment.");
        var name = segments.LastOrDefault() ?? string.Empty;
        if (string.IsNullOrEmpty(name))
            throw new InvalidDataException($"The remote file name '{remoteFileName}' is not a usable file name.");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException($"The remote file name '{remoteFileName}' contains invalid characters.");

        var root = Path.GetFullPath(directory);
        var resolved = Path.GetFullPath(Path.Combine(root, name));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The remote file name '{remoteFileName}' would resolve outside {directory}.");
        return name;
    }

    private static string UniqueDestination(string desired, string leaving)
    {
        if (!File.Exists(desired) || string.Equals(Path.GetFullPath(desired), Path.GetFullPath(leaving), StringComparison.OrdinalIgnoreCase))
            return desired;
        return PathNaming.Unique(desired);
    }

    private static Task<string> BackupAsync(InstalledArtifact installed, string backupDirectory, CancellationToken ct)
        => BackupPathAsync(installed.Path, backupDirectory, ct);

    private static async Task<string> BackupPathAsync(string sourcePath, string backupDirectory, CancellationToken ct)
    {
        var relative = RelativeToGame(sourcePath);
        var target = PathNaming.Unique(Path.Combine(backupDirectory, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await AtomicFileReplace.MoveWithRetryAsync(sourcePath, target, ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// The path relative to the game folder, worked out from a <c>\BepInEx\</c> or <c>\mods\</c> segment,
    /// so backups of the two games do not collide and the layout is recognisable.
    /// </summary>
    private static string RelativeToGame(string path)
    {
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            if (segments[i].Equals("BepInEx", StringComparison.OrdinalIgnoreCase)
                || segments[i].Equals("mods", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(segments[i..]);
        }
        return Path.GetFileName(path);
    }

    private static async Task RestoreAsync(string backupPath, string originalPath, CancellationToken ct)
    {
        if (!File.Exists(backupPath)) return;
        try
        {
            await AtomicFileReplace.MoveWithRetryAsync(backupPath, originalPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the backup still holds the file, and the log names where.
        }
    }

    private static void AppendLog(string logPath, ModUpdateCandidate candidate, string? backupPath, string? destination, bool succeeded, string? error)
    {
        if (string.IsNullOrEmpty(logPath)) return;
        try
        {
            var directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var line = JsonSerializer.Serialize(new
            {
                time = DateTimeOffset.UtcNow,
                kind = candidate.Remote.Kind.ToString(),
                game = candidate.Installed.Game.ToString(),
                guid = candidate.Remote.Guid,
                from = candidate.Installed.Version,
                to = candidate.Remote.Version,
                source = candidate.Remote.SourceId,
                installed = candidate.Installed.Path,
                destination,
                backup = backupPath,
                succeeded,
                error,
            });
            File.AppendAllLines(logPath, [line]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
