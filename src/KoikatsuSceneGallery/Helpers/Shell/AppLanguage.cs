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

    public static void ApplyStartup(string? languageTag, IAppLogger? logger = null)
    {
        var lang = Normalize(languageTag);

        try
        {
            // Always assign even when empty so switching back to "Follow System"
            // clears Windows's persisted package language override.
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = lang;
        }
        catch (Exception ex)
        {
            if (ex is not COMException { HResult: AppModelErrorNoPackage })
                logger?.LogError("AppLanguage.PrimaryLanguageOverride", ex);
        }

        try
        {
            // Unpackaged WinUI 3 MRT Core reads the Win32 process preferred UI
            // languages for x:Uid and built-in template resources.
            if (!string.IsNullOrEmpty(lang))
                SetProcessPreferredUILanguages(MuiLanguageName, $"{lang}\0\0", out _);
            else
                SetProcessPreferredUILanguages(0, null, out _);
        }
        catch (Exception ex)
        {
            logger?.LogError("AppLanguage.SetProcessPreferredUILanguages", ex);
        }

        if (!string.IsNullOrEmpty(lang))
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(lang);
                CultureInfo.DefaultThreadCurrentUICulture = culture;
                CultureInfo.CurrentUICulture = culture;
            }
            catch (CultureNotFoundException)
            {
                // Ignore unrecognized tags; MRT Core will fall back to default resources.
            }
        }

        UiText.ConfigureLanguage(lang);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessPreferredUILanguages(
        uint dwFlags,
        string? pwszLanguagesBuffer,
        out uint pulNumLanguages);
}
