namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Writes a file through a temporary sibling and a move, so a game file the
/// launcher edits (setup.xml, a BepInEx .cfg) is never left half written.
/// The JSON stores use <see cref="AtomicJsonFile"/>.
/// </summary>
internal static class AtomicTextFile
{
    public static void Write(string path, Action<Stream> write)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null) File.Delete(temporaryPath);
        }
    }

    public static void WriteAllText(string path, string text)
        => Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
            writer.Write(text);
        });
}
