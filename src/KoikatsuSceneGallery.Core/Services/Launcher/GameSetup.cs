using System.Globalization;
using System.Xml.Linq;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The game's own display settings, <c>UserData/setup.xml</c> (root <c>&lt;Setting&gt;</c>),
/// as IllusionLaunchers' <c>ConfigSettingXml</c> reads and writes them.
/// </summary>
public sealed record GameSetup
{
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    /// <summary>0 performance, 1 normal, 2 quality.</summary>
    public int Quality { get; init; } = 1;
    public bool FullScreen { get; init; }
    /// <summary>The monitor index.</summary>
    public int Display { get; init; }
    /// <summary>The game's own language; 0 is Japanese, the only one built in.</summary>
    public int Language { get; init; }

    /// <summary>The <c>Size</c> text the game shows, e.g. "1280 x 720 (16 : 9)".</summary>
    public string SizeText => FormatSize(Width, Height);

    public static string FormatSize(int width, int height)
    {
        var divisor = Gcd(width, height);
        var ratio = divisor == 0 ? "" : $" ({width / divisor} : {height / divisor})";
        return string.Create(CultureInfo.InvariantCulture, $"{width} x {height}{ratio}");
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
}

/// <summary>The outcome of reading setup.xml.</summary>
/// <param name="Corrupted">The file was there but could not be read; <see cref="Setup"/> holds defaults.</param>
public sealed record GameSetupRead(GameSetup Setup, bool Exists, bool Corrupted);

public static class GameSetupFile
{
    public static string PathFor(string gameFolder) => Path.Combine(gameFolder, "UserData", "setup.xml");

    /// <remarks>
    /// IllusionLaunchers deletes a corrupt file on sight; here nothing is touched until
    /// the user saves, so a file the game itself could still read is not lost.
    /// </remarks>
    public static GameSetupRead Read(string gameFolder)
    {
        var path = PathFor(gameFolder);
        if (!File.Exists(path)) return new GameSetupRead(new GameSetup(), Exists: false, Corrupted: false);
        try
        {
            var root = XDocument.Load(path).Root;
            if (root is null || root.Name.LocalName != "Setting") throw new FormatException("No <Setting> root.");
            var defaults = new GameSetup();
            return new GameSetupRead(new GameSetup
            {
                Width = Int(root, "Width", defaults.Width),
                Height = Int(root, "Height", defaults.Height),
                Quality = Int(root, "Quality", defaults.Quality),
                FullScreen = Bool(root, "FullScreen", defaults.FullScreen),
                Display = Int(root, "Display", defaults.Display),
                Language = Int(root, "Language", defaults.Language),
            }, Exists: true, Corrupted: false);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException or IOException or UnauthorizedAccessException)
        {
            return new GameSetupRead(new GameSetup(), Exists: true, Corrupted: true);
        }
    }

    /// <summary>Writes the settings, keeping any element this class does not know about.</summary>
    public static void Write(string gameFolder, GameSetup setup)
    {
        var path = PathFor(gameFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        XDocument document;
        try
        {
            document = File.Exists(path) ? XDocument.Load(path) : NewDocument();
            if (document.Root?.Name.LocalName != "Setting") document = NewDocument();
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException)
        {
            document = NewDocument();
        }

        var root = document.Root!;
        Set(root, "Size", setup.SizeText);
        Set(root, "Width", setup.Width.ToString(CultureInfo.InvariantCulture));
        Set(root, "Height", setup.Height.ToString(CultureInfo.InvariantCulture));
        Set(root, "Quality", setup.Quality.ToString(CultureInfo.InvariantCulture));
        Set(root, "FullScreen", setup.FullScreen ? "true" : "false");
        Set(root, "Display", setup.Display.ToString(CultureInfo.InvariantCulture));
        Set(root, "Language", setup.Language.ToString(CultureInfo.InvariantCulture));

        AtomicTextFile.Write(path, stream => document.Save(stream));
    }

    private static XDocument NewDocument() => new(new XDeclaration("1.0", "utf-8", null), new XElement("Setting"));

    private static void Set(XElement root, string name, string value)
    {
        var element = root.Element(name);
        if (element is null) root.Add(new XElement(name, value));
        else element.Value = value;
    }

    private static int Int(XElement root, string name, int fallback)
        => int.TryParse(root.Element(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static bool Bool(XElement root, string name, bool fallback)
        => bool.TryParse(root.Element(name)?.Value, out var value) ? value : fallback;
}
