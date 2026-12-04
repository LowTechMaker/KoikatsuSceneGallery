using System.Globalization;
using System.Text.RegularExpressions;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>One entry a directory listing points at.</summary>
/// <param name="Name">The link text, HTML-decoded.</param>
/// <param name="Href">The raw <c>href</c> attribute value.</param>
/// <param name="IsDirectory">Whether the entry is a folder to crawl.</param>
/// <param name="LastModified">Apache/nginx last-modified, when the listing has one.</param>
/// <param name="Size">The file size in bytes, when the listing says; null for <c>-</c> or a folder.</param>
public sealed record AutoIndexEntry(string Name, string Href, bool IsDirectory, DateTimeOffset? LastModified, long? Size);

/// <summary>
/// Parses Apache <c>mod_autoindex</c> and nginx autoindex HTML into the entries below a folder,
/// ignoring the parent link, the sort/search links and any link that leaves the folder. Unknown HTML
/// yields nothing rather than an error: a listing that cannot be read simply offers no files to a source.
/// </summary>
public static class AutoIndexParser
{
    private static readonly Regex AnchorRegex = new(
        @"<a\s[^>]*href\s*=\s*(?:""(?<href>[^""]*)""|'(?<href>[^']*)')[^>]*>(?<text>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex DateRegex = new(
        @"(?<iso>\d{4}-\d{2}-\d{2} \d{2}:\d{2})|(?<named>\d{2}-[A-Za-z]{3}-\d{4} \d{2}:\d{2})",
        RegexOptions.Compiled);

    // Apache "76K"/"1.2M"; nginx plain bytes. A date's numbers are excluded by the '-'/':' lookarounds.
    private static readonly Regex SizeRegex = new(
        @"(?<![\w:.+-])(?<num>\d+(?:\.\d+)?)(?<unit>[KMG])?(?![\w:.+-])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<AutoIndexEntry> Parse(string html, Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(baseUri);

        var basePrefix = baseUri.AbsolutePath.EndsWith('/') ? baseUri.AbsolutePath : baseUri.AbsolutePath + "/";
        var entries = new List<AutoIndexEntry>();
        var matches = AnchorRegex.Matches(html);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var href = System.Net.WebUtility.HtmlDecode(match.Groups["href"].Value).Trim();
            if (string.IsNullOrEmpty(href)) continue;
            if (href.StartsWith('?') || href.StartsWith('#')) continue; // sort / filter
            if (href is "../" or ".." or "./" or "/") continue;

            var text = System.Net.WebUtility.HtmlDecode(TagRegex.Replace(match.Groups["text"].Value, "")).Trim();
            if (text.Equals("Parent Directory", StringComparison.OrdinalIgnoreCase)) continue;
            var isDirectory = href.EndsWith('/');
            if (text.Length == 0) text = href;

            Uri target;
            try { target = new Uri(baseUri, href); }
            catch (UriFormatException) { continue; }
            if (!SameOrigin(target, baseUri)) continue;
            if (!target.AbsolutePath.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)) continue;

            // The row's tail (up to the next link) holds the date and size on both Apache and nginx.
            var tailEnd = i + 1 < matches.Count ? matches[i + 1].Index : html.Length;
            var start = match.Index + match.Length;
            var tail = html[start..Math.Min(tailEnd, start + 400)];

            DateTimeOffset? lastModified = null;
            var dateMatch = DateRegex.Match(tail);
            if (dateMatch.Success)
            {
                lastModified = ParseDate(dateMatch.Groups["iso"].Success ? dateMatch.Groups["iso"].Value : dateMatch.Groups["named"].Value);
                tail = tail[..dateMatch.Index] + tail[(dateMatch.Index + dateMatch.Length)..];
            }

            long? size = null;
            if (!isDirectory)
            {
                var sizeMatch = SizeRegex.Match(tail);
                if (sizeMatch.Success)
                {
                    var number = sizeMatch.Groups["num"].Value + sizeMatch.Groups["unit"].Value;
                    size = ParseSize(number);
                }
            }

            entries.Add(new AutoIndexEntry(text, href, isDirectory, lastModified, size));
        }
        return entries;
    }

    /// <summary>Apache and nginx both print <c>YYYY-MM-DD HH:mm</c>; nginx sometimes <c>DD-Mon-YYYY HH:mm</c>.</summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        string[] formats =
        [
            "yyyy-MM-dd HH:mm",
            "dd-MMM-yyyy HH:mm",
            "dd-MMM-yyyy HH:mm:ss",
        ];
        return DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : null;
    }

    /// <summary>Apache <c>76K</c>/<c>1.2M</c>/<c>512</c>, or nginx <c>12345</c>; <c>-</c> is null.</summary>
    public static long? ParseSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text == "-") return null;

        var unit = text[^1];
        if (unit is 'K' or 'k' or 'M' or 'm' or 'G' or 'g')
        {
            var number = text[..^1];
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return null;
            var multiplier = char.ToUpperInvariant(unit) switch { 'K' => 1024d, 'M' => 1024d * 1024, 'G' => 1024d * 1024 * 1024, _ => 1d };
            return (long)(value * multiplier);
        }
        return long.TryParse(text, out var bytes) ? bytes : null;
    }

    private static bool SameOrigin(Uri target, Uri start)
        => string.Equals(target.Scheme, start.Scheme, StringComparison.OrdinalIgnoreCase)
           && string.Equals(target.Host, start.Host, StringComparison.OrdinalIgnoreCase)
           && target.Port == start.Port;
}
