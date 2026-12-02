namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Writes a file through a temporary sibling and a move, so a game file the
/// launcher edits (setup.xml, a BepInEx .cfg) is never left half written.
/// The JSON stores use <see cref="AtomicJsonFile"/>.
/// </summary>
internal static class AtomicTextFile
{
    public static void Write(string path, Action<Stream> write)
        => AtomicFileReplace.Write(path, write);

    public static void WriteAllText(string path, string text)
        => Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
            writer.Write(text);
        });
}
