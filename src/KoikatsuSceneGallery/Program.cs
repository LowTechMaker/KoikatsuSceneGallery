using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KoikatsuSceneGallery;

/// <summary>
/// The application's entry point, taking the place of the one XAML generates
/// (<c>DISABLE_XAML_GENERATED_MAIN</c> in KoikatsuSceneGallery.csproj).
/// </summary>
/// <remarks>
/// The UI language has to be in place <em>before</em> <see cref="Application.Start"/>.
/// That call is where MRT Core and XAML resolve the language list, so an override
/// applied afterwards — as the App constructor used to do — arrived too late for
/// every <c>x:Uid</c> string and for every WinUI built-in string (the NavigationView's
/// own settings item most visibly), which then stayed in the system language no
/// matter what the app had saved.
/// <para>
/// The generated Main only ever ran <see cref="Application.Start"/>, so this is the
/// same sequence with the saved language applied first; the rest of start-up
/// (services, plugins, theme, <c>InitializeComponent</c>) still happens in the App
/// constructor.
/// </para>
/// </remarks>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Same order as the generated Main: COM wrappers, then the language, then XAML.
        WinRT.ComWrappersSupport.InitializeComWrappers();
        AppLanguage.ApplyStartup(SettingsService.LanguageOf(new SettingsService().LoadStartupConfigSync()));
        Application.Start(_ =>
        {
            // Without this the UI thread has no SynchronizationContext and every
            // await in the application resumes on the thread pool.
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
