using KoikatsuSceneGallery.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.XamlTestHost;

/// <summary>
/// Proves that <c>x:Uid</c> strings follow the language the entry point applied.
/// x:Uid is resolved by the XAML framework from the application's PRI through the
/// MRT default context, not through <c>UiText</c>, which is why it can stay in the
/// system language while the rest of the app follows the setting; a check that only
/// reads <c>UiText</c> would never notice. Runs in a process of its own per language,
/// because the framework resolves a control's resources when it first parses it.
/// </summary>
internal static class XUidLanguageChecks
{
    // Both strings come from x:Uid alone (CommandPalette.xaml: Palette_Query and
    // Palette_NoResults), so nothing else in the control can account for the value.
    private static readonly Dictionary<string, Expected> Strings = new(StringComparer.Ordinal)
    {
        ["en-US"] = new(
            NoResults: "Nothing matches. Try fewer words, or part of a file name.",
            Placeholder: "Search pages, commands, settings, authors and cards"),
        ["zh-Hant"] = new(
            NoResults: "找不到符合的項目。試著少打幾個字，或只輸入檔名的一部分。",
            Placeholder: "搜尋頁面、指令、設定、作者與卡片"),
        ["zh-Hans"] = new(
            NoResults: "找不到匹配的项目。试着少输入几个字，或只输入文件名的一部分。",
            Placeholder: "搜索页面、命令、设置、作者与卡片"),
    };

    internal static void Run(string languageTag)
    {
        if (!Strings.TryGetValue(languageTag, out var expected))
            throw new InvalidOperationException($"No expected strings recorded for '{languageTag}'.");

        EnsureApplicationResources();

        // Parsing this control is what resolves its x:Uid strings.
        var palette = new CommandPalette();
        var noResults = Find<TextBlock>(palette, "EmptyText").Text;
        var placeholder = Find<TextBox>(palette, "QueryBox").PlaceholderText;

        Require(
            noResults == expected.NoResults,
            $"x:Uid Palette_NoResults.Text is '{noResults}', expected '{expected.NoResults}' for {languageTag} (system language: {SystemLanguage()})");
        Require(
            placeholder == expected.Placeholder,
            $"x:Uid Palette_Query.PlaceholderText is '{placeholder}', expected '{expected.Placeholder}' for {languageTag} (system language: {SystemLanguage()})");
        Console.WriteLine($"PASS: x:Uid strings follow the app language ({languageTag})");
    }

    // The host never constructs the production App, so the merged dictionaries its
    // controls rely on (the WinUI control resources and our own token styles) are
    // added here before the first control is parsed.
    private static void EnsureApplicationResources()
    {
        var application = Application.Current
            ?? throw new InvalidOperationException("There is no application to give resources to.");
        if (application.Resources.MergedDictionaries.Count > 0) return;
        application.Resources.MergedDictionaries.Add(new XamlControlsResources());
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Styles/Tokens.xaml") });
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Styles/SettingsStyles.xaml") });
    }

    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement
        => root.FindName(name) as T
            ?? throw new InvalidOperationException($"The control no longer exposes '{name}' for the x:Uid check.");

    /// <summary>The display language the machine runs the check under, for the failure message.</summary>
    private static string SystemLanguage()
    {
        try { return Windows.Globalization.ApplicationLanguages.Languages[0]; }
        catch (Exception) { return "unavailable"; }
    }

    private static void Require(bool value, string operation)
    {
        if (!value) throw new InvalidOperationException("x:Uid language check failed: " + operation);
    }

    private readonly record struct Expected(string NoResults, string Placeholder);
}
