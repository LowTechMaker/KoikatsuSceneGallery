using System.Globalization;
using System.Runtime.InteropServices;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Normalizes and applies the user's UI language override at startup before XAML
/// and MRT Core initialize resources.
/// </summary>
internal static class AppLanguage
{
    private const uint MuiLanguageName = 0x08;
    private const int AppModelErrorNoPackage = unchecked((int)0x80073D54);

    public static string Normalize(string? languageTag)
        => languageTag?.Trim() ?? string.Empty;

    /// <summary>
    /// Reads the current user's ordered preferred UI languages from Windows, falling back
    /// to <see cref="CultureInfo.CurrentUICulture"/> and <see cref="CultureInfo.InstalledUICulture"/>.
    /// </summary>
    public static IReadOnlyList<string> GetSystemPreferredLanguages()
    {
        try
        {
            uint numLanguages = 0;
            uint cchBuffer = 0;
            if (!GetUserPreferredUILanguages(MuiLanguageName, out numLanguages, null, ref cchBuffer)
                && cchBuffer > 1)
            {
                var buffer = new char[cchBuffer];
                if (GetUserPreferredUILanguages(MuiLanguageName, out numLanguages, buffer, ref cchBuffer))
                {
                    var parsed = ParseMultiSz(buffer);
                    if (parsed.Count > 0)
                        return parsed;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to .NET UI cultures below.
        }

        var fallback = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(CultureInfo.CurrentUICulture.Name))
            fallback.Add(CultureInfo.CurrentUICulture.Name);
        if (!string.IsNullOrWhiteSpace(CultureInfo.InstalledUICulture.Name))
            fallback.Add(CultureInfo.InstalledUICulture.Name);
        return fallback;
    }

    internal static IReadOnlyList<string> ParseMultiSz(char[] buffer)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
                continue;
            if (i == start)
                break;
            result.Add(new string(buffer, start, i - start));
            start = i + 1;
        }
        return result;
    }

    public static void ApplyStartup(string? languageTag, IAppLogger? logger = null)
    {
        var configured = Normalize(languageTag);
        var effective = AppLanguageResolver.ResolveEffective(configured, GetSystemPreferredLanguages());

        try
        {
            // Always assign even when empty so switching back to "Follow System"
            // clears Windows's persisted package language override.
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = configured;
        }
        catch (Exception ex)
        {
            if (ex is not COMException { HResult: AppModelErrorNoPackage })
                logger?.LogError("AppLanguage.PrimaryLanguageOverride", ex);
        }

        try
        {
            // Unpackaged WinUI 3 MRT Core reads the Win32 process preferred UI
            // languages for x:Uid and built-in template resources. Always apply the
            // resolved supported language (including for "Follow System") so MRT Core
            // does not fall back to default en-US on zh-TW / zh-CN systems.
            var preferredBuffer = AppLanguageResolver.ToWin32PreferredLanguageBuffer(effective).ToCharArray();
            SetProcessPreferredUILanguages(MuiLanguageName, preferredBuffer, out _);
        }
        catch (Exception ex)
        {
            logger?.LogError("AppLanguage.SetProcessPreferredUILanguages", ex);
        }

        try
        {
            var culture = CultureInfo.GetCultureInfo(effective);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException)
        {
            // Ignore unrecognized tags; MRT Core will fall back to default resources.
        }

        UiText.ConfigureLanguage(effective);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserPreferredUILanguages(
        uint dwFlags,
        out uint pulNumLanguages,
        [Out] char[]? pwszLanguagesBuffer,
        ref uint pcchLanguagesBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessPreferredUILanguages(
        uint dwFlags,
        char[]? pwszLanguagesBuffer,
        out uint pulNumLanguages);
}
