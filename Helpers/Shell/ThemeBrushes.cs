using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Resolves theme brushes against a <see cref="FrameworkElement"/>'s <see cref="FrameworkElement.ActualTheme"/>.
/// In WinUI 3, indexing <c>Application.Current.Resources[key]</c> directly evaluates against the
/// app's startup theme rather than a subtree's overridden <c>RequestedTheme</c>, which produces
/// white-on-white controls when a Light subtree runs inside a Dark-mode app.
/// </summary>
internal static class ThemeBrushes
{
    public static Brush Resolve(FrameworkElement element, string key, Brush? fallback = null)
    {
        var isLight = element.ActualTheme == ElementTheme.Light;
        if (TryResolveFromDictionary(element.Resources, key, isLight, out var local))
            return local;

        if (Application.Current?.Resources is { } appResources)
        {
            if (TryResolveFromDictionary(appResources, key, isLight, out var themed))
                return themed;

            if (appResources.TryGetValue(key, out var plain) && plain is Brush plainBrush)
                return plainBrush;
        }

        return fallback ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    private static bool TryResolveFromDictionary(
        ResourceDictionary? dictionary,
        string key,
        bool isLight,
        out Brush brush)
    {
        brush = null!;
        if (dictionary is null)
            return false;

        if (TryResolveFromThemeDictionaries(dictionary, key, isLight, out brush))
            return true;

        for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (TryResolveFromDictionary(dictionary.MergedDictionaries[i], key, isLight, out brush))
                return true;
        }

        return false;
    }

    private static bool TryResolveFromThemeDictionaries(
        ResourceDictionary dictionary,
        string key,
        bool isLight,
        out Brush brush)
    {
        brush = null!;
        if (dictionary.ThemeDictionaries.Count == 0)
            return false;

        var primaryKey = isLight ? "Light" : "Dark";
        if (TryGetBrushFromThemeEntry(dictionary, primaryKey, key, out brush))
            return true;

        if (!isLight && TryGetBrushFromThemeEntry(dictionary, "Default", key, out brush))
            return true;

        return false;
    }

    private static bool TryGetBrushFromThemeEntry(
        ResourceDictionary dictionary,
        string themeKey,
        string resourceKey,
        out Brush brush)
    {
        brush = null!;
        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var entry)
            && entry is ResourceDictionary themeDict
            && themeDict.TryGetValue(resourceKey, out var value)
            && value is Brush resolved)
        {
            brush = resolved;
            return true;
        }

        return false;
    }
}
