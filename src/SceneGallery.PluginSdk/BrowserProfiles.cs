namespace SceneGallery.PluginSdk;

/// <summary>
/// Browser profiles owned by the host. A profile is a WebView2 user data
/// folder; plugins that sign in to the same account share one, so the user
/// signs in once. The SDK hands out only the folder: the WebView2 code that
/// uses it lives in the shared Core, so that every plugin on one profile
/// talks to the same browser instance.
/// </summary>
public interface IBrowserProfiles
{
    /// <summary>
    /// Lends the profile mapped to <paramref name="slot"/>, which must be
    /// declared in the plugin's manifest. Dispose the lease when done; the
    /// host may delete or move a profile only while nobody holds it.
    /// </summary>
    Task<IBrowserProfileLease> AcquireAsync(string slot, CancellationToken ct);
}

public interface IBrowserProfileLease : IAsyncDisposable
{
    /// <summary>The host profile, e.g. "pixiv-account", or a plugin's own when the user chose a separate sign-in.</summary>
    string ProfileId { get; }

    /// <summary>The WebView2 user data folder. Exists.</summary>
    string UserDataFolder { get; }

    /// <summary>
    /// Whether another plugin may use the same profile. Clearing browsing data
    /// on a shared profile signs the user out of those plugins too, and the
    /// plugin should say so on the button that does it.
    /// </summary>
    bool IsShared { get; }
}
