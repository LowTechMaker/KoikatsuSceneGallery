using System.Text;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// A stable key for a mod file name with the parts that change between versions taken out,
/// so <c>[00974] One Piece Nami Tattoos v1.0.zipmod</c> and <c>[00974] One Piece Nami Tattoos v1.2.zipmod</c>
/// share a key. Used only to decide which remote archives are worth opening; the GUID read
/// from the file is what actually matches.
/// </summary>
public static class ModFileNameKey
{
    public static string Of(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return string.Empty;
        var stem = Path.GetFileNameWithoutExtension(fileName.Trim());

        var tokens = stem.Split([' ', '_', '-', '.', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(tokens.Length);
        foreach (var token in tokens)
        {
            if (IsVersionToken(token)) continue;
            kept.Add(token.ToLowerInvariant());
        }

        var builder = new StringBuilder(stem.Length);
        foreach (var token in kept)
        {
            if (builder.Length > 0) builder.Append(' ');
            builder.Append(token);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Whether a single word is (only) a version: <c>v1.0</c>, <c>v1.0.2b</c>, <c>_v2</c>,
    /// <c>r21.1</c>, <c>1.2.3</c>, or a date such as <c>2026-12-02</c>. A word that carries a
    /// letter other than a leading <c>v</c>/<c>r</c> (e.g. <c>BetterPenetration</c>) is not a version.
    /// </summary>
    public static bool IsVersionToken(string token)
    {
        if (token.Length == 0) return false;
        var text = token;
        var first = char.ToLowerInvariant(text[0]);
        if ((first == 'v' || first == 'r') && text.Length > 1 && char.IsDigit(text[1]))
            text = text[1..];

        var sawDigit = false;
        foreach (var ch in text)
        {
            if (char.IsDigit(ch)) { sawDigit = true; continue; }
            if (ch is '.' or '_' or '-') continue;
            // A trailing type suffix like "2b" or "3c" is still a version; letters only allowed after a digit.
            if (sawDigit && char.IsLetter(ch)) continue;
            return false;
        }
        return sawDigit;
    }
}
