namespace SceneGallery.PluginSdk;

/// <summary>Whether a browser profile slot is signed in. Added in 2.1.</summary>
public enum AccountSignInState
{
    SignedIn,
    SignedOut,

    /// <summary>Could not tell: no WebView2 runtime, the site did not answer, or an error.</summary>
    Unknown,
}

/// <summary>The sign-in of one browser profile slot. Added in 2.1.</summary>
/// <param name="State">Signed in, signed out, or unknown.</param>
/// <param name="DisplayName">
/// The account's name for display only (e.g. the user's nickname), or null
/// when the plugin cannot or will not tell. Never a cookie, token or e-mail
/// address, and never used to identify the account.
/// </param>
public sealed record AccountStatus(AccountSignInState State, string? DisplayName = null);

/// <summary>
/// Reports the sign-in of one browser profile slot the plugin declared in its
/// manifest, so the app can show it in the plugin's settings dialog. Register
/// one per slot. Added in 2.1: a plugin that uses it must declare SDK 2.1.
/// </summary>
public interface IAccountStatus : IPluginCapability
{
    /// <summary>The slot this reports on, as declared in plugin.json.</summary>
    string Slot { get; }

    /// <summary>
    /// The slot's current sign-in. May open the profile and ask the site, so
    /// it can take a few seconds. The host calls it on a thread-pool thread
    /// under a deadline, cancels <paramref name="ct"/> when it stops waiting
    /// (deadline passed or the user closed the dialog), and treats an
    /// exception as <see cref="AccountSignInState.Unknown"/>. Return
    /// <see cref="AccountSignInState.Unknown"/> rather than throwing when the
    /// answer cannot be determined.
    /// </summary>
    Task<AccountStatus> GetStatusAsync(CancellationToken ct);
}
