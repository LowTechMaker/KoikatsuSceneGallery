using System.Text;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Atomically replaces destination files by writing to a unique sibling
/// temporary file, flushing to disk, and retrying transient Windows move locks.
/// </summary>
internal static class AtomicFileReplace
{
    internal const int DefaultMaxAttempts = 5;
    internal static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMilliseconds(40);

    public static Task WriteAsync(
        string path,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken = default,
        bool writeThrough = true)
        => WriteAsync(path, writeAsync, cancellationToken, writeThrough, DefaultMaxAttempts, initialDelay: null, move: null);

    internal static async Task WriteAsync(
        string path,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken,
        bool writeThrough,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? initialDelay = null,
        Action<string, string>? move = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(writeAsync);
        cancellationToken.ThrowIfCancellationRequested();

        string? temporaryPath = null;
        try
        {
            temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            var options = writeThrough
                ? FileOptions.Asynchronous | FileOptions.WriteThrough
                : FileOptions.Asynchronous;

            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                options))
            {
                await writeAsync(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            await MoveWithRetryAsync(
                temporaryPath,
                path,
                cancellationToken,
                maxAttempts,
                initialDelay,
                move).ConfigureAwait(false);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
                TryDelete(temporaryPath);
        }
    }

    public static Task WriteLinesAsync(
        string path,
        IEnumerable<string> lines,
        Encoding encoding,
        CancellationToken cancellationToken = default)
        => WriteLinesAsync(path, lines, encoding, cancellationToken, DefaultMaxAttempts, initialDelay: null, move: null);

    internal static Task WriteLinesAsync(
        string path,
        IEnumerable<string> lines,
        Encoding encoding,
        CancellationToken cancellationToken,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? initialDelay = null,
        Action<string, string>? move = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(encoding);

        return WriteAsync(
            path,
            async (stream, ct) =>
            {
                await using var writer = new StreamWriter(stream, encoding, bufferSize: 4096, leaveOpen: true);
                foreach (var line in lines)
                    await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            },
            cancellationToken,
            writeThrough: true,
            maxAttempts: maxAttempts,
            initialDelay: initialDelay,
            move: move);
    }

    public static void Write(
        string path,
        Action<Stream> write,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? initialDelay = null,
        Action<string, string>? move = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(write);

        string? temporaryPath = null;
        try
        {
            temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            MoveWithRetry(temporaryPath, path, maxAttempts, initialDelay, move);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
                TryDelete(temporaryPath);
        }
    }

    internal static async Task MoveWithRetryAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken = default,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? initialDelay = null,
        Action<string, string>? move = null)
    {
        var attempts = Math.Max(1, maxAttempts);
        var baseDelay = initialDelay ?? DefaultInitialDelay;
        var doMove = move ?? ((src, dst) => File.Move(src, dst, overwrite: true));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                doMove(sourcePath, destinationPath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt + 1 >= attempts) throw;
                var delay = TimeSpan.FromTicks(baseDelay.Ticks * (attempt + 1));
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                else
                    cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static void MoveWithRetry(
        string sourcePath,
        string destinationPath,
        int maxAttempts,
        TimeSpan? initialDelay,
        Action<string, string>? move)
    {
        var attempts = Math.Max(1, maxAttempts);
        var baseDelay = initialDelay ?? DefaultInitialDelay;
        var doMove = move ?? ((src, dst) => File.Move(src, dst, overwrite: true));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                doMove(sourcePath, destinationPath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt + 1 >= attempts) throw;
                var delay = TimeSpan.FromTicks(baseDelay.Ticks * (attempt + 1));
                if (delay > TimeSpan.Zero)
                    Thread.Sleep(delay);
            }
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
