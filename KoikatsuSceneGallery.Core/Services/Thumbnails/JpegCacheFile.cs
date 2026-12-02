namespace KoikatsuSceneGallery.Services;

/// <summary>What a look at a cache JPG on disk found.</summary>
internal enum JpegCacheFileState
{
    /// <summary>No file at that path.</summary>
    Missing,
    /// <summary>Read, and both JPEG markers are there.</summary>
    Complete,
    /// <summary>Read, and a marker is missing: a confirmed bad file, safe to delete.</summary>
    Incomplete,
    /// <summary>
    /// Could not be read right now (a sharing violation from an antivirus scan, the
    /// indexer, or an atomic replace in progress). Says nothing about the content,
    /// so the file must be left alone.
    /// </summary>
    Unreadable,
}

internal static class JpegCacheFile
{
    public static JpegCacheFileState Inspect(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            if (stream.Length < 4)
                return JpegCacheFileState.Incomplete;

            var first = stream.ReadByte();
            var second = stream.ReadByte();
            stream.Seek(-2, SeekOrigin.End);
            var penultimate = stream.ReadByte();
            var last = stream.ReadByte();

            return first == 0xFF && second == 0xD8 && penultimate == 0xFF && last == 0xD9
                ? JpegCacheFileState.Complete
                : JpegCacheFileState.Incomplete;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return JpegCacheFileState.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JpegCacheFileState.Unreadable;
        }
    }

    public static bool IsComplete(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4
        && bytes[0] == 0xFF
        && bytes[1] == 0xD8
        && bytes[^2] == 0xFF
        && bytes[^1] == 0xD9;

    public static bool IsComplete(string filePath) =>
        Inspect(filePath) == JpegCacheFileState.Complete;
}
