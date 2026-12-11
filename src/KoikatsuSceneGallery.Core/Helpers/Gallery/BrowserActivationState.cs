namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Whether a library browser is shown, and what its next activation owes the grid.
/// Kept apart from the control so the rules are testable without XAML.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Deactivation is idempotent: a host may deactivate on navigation and again on
/// Unloaded (AuthorDetailPage); only the first call may save state.</item>
/// <item>A scope set while hidden (a cached shelf page showing another shelf) must
/// start at the top, not where the previous scope was left.</item>
/// </list>
/// </remarks>
public sealed class BrowserActivationState
{
    private bool _scrollToTopOnActivate;

    public bool IsActive { get; private set; }

    /// <summary>Marks the browser shown; returns whether the grid must start at the top.</summary>
    public bool Activate()
    {
        IsActive = true;
        var toTop = _scrollToTopOnActivate;
        _scrollToTopOnActivate = false;
        return toTop;
    }

    /// <summary>Returns false (do nothing) when the browser is not active.</summary>
    public bool TryDeactivate()
    {
        if (!IsActive)
            return false;
        IsActive = false;
        return true;
    }

    /// <summary>
    /// The browser now shows a different scope. Returns whether to scroll to the top
    /// now (shown); otherwise the next <see cref="Activate"/> does it.
    /// </summary>
    public bool ScopeReset()
    {
        if (IsActive)
            return true;
        _scrollToTopOnActivate = true;
        return false;
    }
}
