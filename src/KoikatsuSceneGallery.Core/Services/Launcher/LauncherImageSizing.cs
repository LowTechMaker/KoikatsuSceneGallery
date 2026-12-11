using System.Buffers.Binary;

namespace KoikatsuSceneGallery.Services;

/// <summary>A picture's size in pixels, as stored in its file.</summary>
public readonly record struct ImagePixelSize(int Width, int Height);

/// <summary>
/// How large to decode the launcher's pictures. A 4K or 8K screenshot, or a tall
/// <c>Chara.png</c>, decoded at its own size costs hundreds of megabytes and a long
/// first frame; the window never shows more than the screen, so they are decoded at
/// most that large. Pure .NET: the page turns the answer into
/// <c>DecodePixelWidth</c> / <c>DecodePixelHeight</c>.
/// </summary>
public static class LauncherImageSizing
{
    /// <summary>The background is drawn a little larger than the window (parallax and its 1.04 scale).</summary>
    public const double BackgroundOverscan = 1.08;

    /// <summary>
    /// The width to decode a picture that must cover a <paramref name="viewWidth"/> by
    /// <paramref name="viewHeight"/> area (<c>UniformToFill</c>), or null to decode it
    /// at its own size: when it is not larger than needed, or its size is unknown
    /// (decoding an unknown aspect by width alone could leave it short of the height).
    /// </summary>
    public static int? CoverDecodeWidth(ImagePixelSize? natural, int viewWidth, int viewHeight, double overscan = BackgroundOverscan)
    {
        if (natural is not { Width: > 0, Height: > 0 } size || viewWidth <= 0 || viewHeight <= 0) return null;
        var scale = Math.Max(viewWidth * overscan / size.Width, viewHeight * overscan / size.Height);
        if (scale >= 1) return null;
        return Math.Max(1, (int)Math.Ceiling(size.Width * scale));
    }

    /// <summary>
    /// The height to decode a picture shown at most <paramref name="viewHeight"/> tall
    /// (<c>Uniform</c>, sized by height), or null when it is not taller than that.
    /// With its size unknown the view's height is used: decoding is then never larger
    /// than the screen, only possibly larger than the file.
    /// </summary>
    public static int? FitDecodeHeight(ImagePixelSize? natural, int viewHeight)
    {
        if (viewHeight <= 0) return null;
        if (natural is not { Height: > 0 } size) return viewHeight;
        return size.Height > viewHeight ? viewHeight : null;
    }

    /// <summary>
    /// The size stored in a PNG, JPEG, BMP or WebP file's header, read without decoding
    /// the picture (a few hundred bytes at most); null for anything else or a broken file.
    /// </summary>
    public static ImagePixelSize? ReadPixelSize(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            return ReadPixelSize(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static ImagePixelSize? ReadPixelSize(Stream stream)
    {
        Span<byte> head = stackalloc byte[30];
        var read = ReadAtMost(stream, head);
        if (read < 24) return null;

        // PNG: the IHDR chunk comes first, width and height big-endian at 16 and 20.
        if (head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
            return Valid(BinaryPrimitives.ReadInt32BigEndian(head[16..]), BinaryPrimitives.ReadInt32BigEndian(head[20..]));

        // BMP: BITMAPINFOHEADER width and height little-endian at 18 and 22 (height negative when top-down).
        if (head[0] == (byte)'B' && head[1] == (byte)'M' && read >= 26)
            return Valid(BinaryPrimitives.ReadInt32LittleEndian(head[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(head[22..])));

        // WebP: RIFF....WEBP, then VP8 / VP8L / VP8X.
        if (head[0] == (byte)'R' && head[1] == (byte)'I' && head[8] == (byte)'W' && head[9] == (byte)'E' && read >= 30)
            return ReadWebP(head[12..read]);

        // JPEG: walk the segments to the first start-of-frame.
        if (head[0] == 0xFF && head[1] == 0xD8)
        {
            stream.Position = 2;
            return ReadJpeg(stream);
        }
        return null;
    }

    private static ImagePixelSize? ReadWebP(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < 18) return null;
        if (chunk[0] == 'V' && chunk[1] == 'P' && chunk[2] == '8' && chunk[3] == ' ')
            return Valid(BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(chunk[16..]) & 0x3FFF);
        if (chunk[0] == 'V' && chunk[1] == 'P' && chunk[2] == '8' && chunk[3] == 'L')
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(chunk[9..]);
            return Valid((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk[0] == 'V' && chunk[1] == 'P' && chunk[2] == '8' && chunk[3] == 'X')
            return Valid(1 + (chunk[12] | chunk[13] << 8 | chunk[14] << 16), 1 + (chunk[15] | chunk[16] << 8 | chunk[17] << 16));
        return null;
    }

    private static ImagePixelSize? ReadJpeg(Stream stream)
    {
        Span<byte> marker = stackalloc byte[4];
        Span<byte> frame = stackalloc byte[5];
        // A header bigger than this is not a picture worth reading the size of.
        for (var segments = 0; segments < 256; segments++)
        {
            if (ReadAtMost(stream, marker[..2]) < 2 || marker[0] != 0xFF) return null;
            var type = marker[1];
            if (type == 0xFF) { stream.Position -= 1; continue; }          // fill byte
            if (type is 0xD8 or 0x01 || type is >= 0xD0 and <= 0xD7) continue; // no length
            if (ReadAtMost(stream, marker[2..4]) < 2) return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(marker[2..4]);
            if (length < 2) return null;
            // SOF0..SOF15, except DHT (C4), JPG (C8) and DAC (CC).
            if (type is >= 0xC0 and <= 0xCF && type is not (0xC4 or 0xC8 or 0xCC))
            {
                if (ReadAtMost(stream, frame) < 5) return null;
                return Valid(BinaryPrimitives.ReadUInt16BigEndian(frame[3..]), BinaryPrimitives.ReadUInt16BigEndian(frame[1..]));
            }
            if (type == 0xDA) return null; // image data before any frame header
            stream.Position += length - 2;
        }
        return null;
    }

    private static int ReadAtMost(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static ImagePixelSize? Valid(int width, int height)
        => width > 0 && height > 0 ? new ImagePixelSize(width, height) : null;
}
