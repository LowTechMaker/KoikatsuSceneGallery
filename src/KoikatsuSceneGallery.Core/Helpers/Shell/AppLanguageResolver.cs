namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Maps system and user-configured BCP-47 language tags to the three resource
/// languages compiled into the application (<c>en-US</c>, <c>zh-Hans</c>, <c>zh-Hant</c>).
/// </summary>
public static class AppLanguageResolver
{
    public const string DefaultLanguage = "en-US";
    public const string SimplifiedChinese = "zh-Hans";
    public const string TraditionalChinese = "zh-Hant";

    /// <summary>
    /// Maps a BCP-47 tag (for example <c>zh-TW</c>, <c>zh-HK</c>, <c>zh-Hant-TW</c>,
    /// <c>zh-CN</c>, <c>en-GB</c>) to one of the supported resource tags, or
    /// <see langword="null"/> when empty or unsupported.
    /// </summary>
    public static string? TryMapToSupported(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
            return null;

        var normalized = languageTag.Trim().Replace('_', '-');
        var parts = normalized.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;

        var primary = parts[0];
        if (primary.Equals("en", StringComparison.OrdinalIgnoreCase))
            return DefaultLanguage;

        if (!primary.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return null;

        if (parts.Length == 1)
            return SimplifiedChinese;

        for (var i = 1; i < parts.Length; i++)
        {
            var subtag = parts[i];
            if (subtag.Equals("Hant", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("TW", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("HK", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("MO", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("CHT", StringComparison.OrdinalIgnoreCase))
            {
                return TraditionalChinese;
            }
        }

        for (var i = 1; i < parts.Length; i++)
        {
            var subtag = parts[i];
            if (subtag.Equals("Hans", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("CN", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("SG", StringComparison.OrdinalIgnoreCase)
                || subtag.Equals("CHS", StringComparison.OrdinalIgnoreCase))
            {
                return SimplifiedChinese;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves the effective supported resource language from a persisted
    /// configuration override and an ordered list of OS preferred UI languages.
    /// </summary>
    public static string ResolveEffective(string? configuredLanguageTag, IEnumerable<string>? systemLanguages)
    {
        if (!string.IsNullOrWhiteSpace(configuredLanguageTag))
            return TryMapToSupported(configuredLanguageTag) ?? DefaultLanguage;

        if (systemLanguages is not null)
        {
            foreach (var systemTag in systemLanguages)
            {
                var mapped = TryMapToSupported(systemTag);
                if (mapped is not null)
                    return mapped;
            }
        }

        return DefaultLanguage;
    }

    /// <summary>
    /// Formats a double-null-terminated Win32 <c>SetProcessPreferredUILanguages</c>
    /// buffer so both the app's <c>resources.pri</c> (<c>zh-Hant</c>/<c>zh-Hans</c>)
    /// and WinUI's framework resources (<c>zh-TW</c>/<c>zh-CN</c>) select the same language.
    /// </summary>
    public static string ToWin32PreferredLanguageBuffer(string effectiveLanguageTag)
    {
        var resolved = TryMapToSupported(effectiveLanguageTag) ?? DefaultLanguage;
        return resolved switch
        {
            TraditionalChinese => "zh-Hant\0zh-TW\0\0",
            SimplifiedChinese => "zh-Hans\0zh-CN\0\0",
            _ => "en-US\0\0",
        };
    }
}
