using Microsoft.Web.WebView2.Core;

namespace SceneGallery.PluginCore.WebView;

/// <summary>
/// One hidden WebView2 page on its own dispatcher thread, shown as a window
/// only when the user must sign in or pass a check. Plugins depend on this
/// interface so their tests can substitute a fake.
/// </summary>
public interface IWebViewPage
{
    Task EnsureInitializedAsync();

    Task RunOnWebViewThread(Func<CoreWebView2, Task> action);

    Task<T> RunOnWebViewThread<T>(Func<CoreWebView2, Task<T>> action);

    CoreWebView2WebResourceRequest CreateWebResourceGetRequest(string url, string headers);

    /// <summary>Shows the page as a window and navigates it to <paramref name="pageUrl"/>.</summary>
    Task ShowChallengeWindowAsync(string pageUrl);

    Task HideChallengeWindowAsync();
}
