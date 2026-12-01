using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Appends unhandled-exception details to a crash log under the app's local data
/// folder. There is no debugger attached in a packaged-zip test build, so this
/// is the only way a tester can hand back a stack trace. Best-effort: any failure
/// to write is swallowed so logging can never itself crash the app.
/// </summary>
public static class CrashLog
{
    public const long MaxLogBytes = 2 * 1024 * 1024;
    public const long TrimTargetBytes = 1 * 1024 * 1024;

    private static readonly object Gate = new();

    public static string LogPath => Path.Combine(AppPaths.LocalFolder, AppFiles.CrashLog);

    public static void Write(string source, Exception? ex) =>
        Write(LogPath, source, ex, MaxLogBytes, TrimTargetBytes);

    public static void Write(
        string logPath,
        string source,
        Exception? ex,
        long maxBytes = MaxLogBytes,
        long trimTargetBytes = TrimTargetBytes)
    {
        if (ex is null) return;
        try
        {
            var entry =
                $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] ===={Environment.NewLine}" +
                ex + Environment.NewLine + Environment.NewLine;
            lock (Gate)
            {
                TrimIfNeeded(logPath, maxBytes, trimTargetBytes);
                File.AppendAllText(logPath, entry);
            }
        }
        catch
        {
            // Never let the logger throw.
        }
    }

    private static void TrimIfNeeded(string logPath, long maxBytes, long trimTargetBytes)
    {
        if (!File.Exists(logPath))
            return;

        var info = new FileInfo(logPath);
        if (!info.Exists || info.Length <= maxBytes)
            return;

        if (trimTargetBytes <= 0)
        {
            File.WriteAllBytes(logPath, []);
            return;
        }

        byte[] tail;
        using (var readStream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (readStream.Length <= maxBytes)
                return;

            var startOffset = Math.Max(0L, readStream.Length - trimTargetBytes);
            var lengthToRead = (int)(readStream.Length - startOffset);
            tail = new byte[lengthToRead];
            readStream.Seek(startOffset, SeekOrigin.Begin);
            readStream.ReadExactly(tail);
        }

        var startIndex = 0;
        var newlineIndex = Array.IndexOf(tail, (byte)'\n');
        if (newlineIndex >= 0 && newlineIndex + 1 < tail.Length)
        {
            startIndex = newlineIndex + 1;
        }
        else
        {
            while (startIndex < tail.Length && (tail[startIndex] & 0xC0) == 0x80)
                startIndex++;
        }

        using var writeStream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        writeStream.Write(tail.AsSpan(startIndex));
    }
}
