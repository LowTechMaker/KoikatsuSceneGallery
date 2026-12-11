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
            // The WinAppSDK copy of ApplicationLanguages works without a package
            // identity, and it is what MRT Core consults for x:Uid strings. The
            // resolved language is assigned even for "Follow System" (never ""):
            // unpackaged MRT Core otherwise ignores the system list and falls back to
            // the PRI's default language, which is en-US.
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = effective;
        }
        catch (Exception ex)
        {
            logger?.LogError("AppLanguage.WinAppSdkPrimaryLanguageOverride", ex);
        }

        try
        {
            // Always assign even when empty so switching back to "Follow System"
            // clears Windows's persisted package language override. Without package
            // identity this throws AppModelErrorNoPackage, which is expected and kept
            // out of the crash log; the call above is what does the work then.
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = configured;
        }
        catch (Exception ex)
        {
            if (ex.HResult != AppModelErrorNoPackage)
                logger?.LogError("AppLanguage.PrimaryLanguageOverride", ex);
        }

        try
        {
            // WinUI's own strings live in the .mui files beside it and follow the
            // Win32 process preferred UI languages — its settings item was the one
            // string that stayed in the system language. This runs before
            // Application.Start now, so the framework sees it when it first looks
            // them up, and a failure is reported instead of being silently ignored.
            var preferredBuffer = AppLanguageResolver.ToWin32PreferredLanguageBuffer(effective).ToCharArray();
            if (!SetProcessPreferredUILanguages(MuiLanguageName, preferredBuffer, out _))
            {
                logger?.LogError(
                    "AppLanguage.SetProcessPreferredUILanguages",
                    new InvalidOperationException(
                        $"SetProcessPreferredUILanguages rejected '{effective}' "
                        + $"(Win32 error {Marshal.GetLastWin32Error()})."));
            }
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
