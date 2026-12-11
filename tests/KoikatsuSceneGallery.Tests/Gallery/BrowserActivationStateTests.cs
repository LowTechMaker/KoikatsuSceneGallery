using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class BrowserActivationStateTests
{
    [Fact]
    public void DeactivateIsIdempotent()
    {
        var state = new BrowserActivationState();
        Assert.False(state.TryDeactivate());

        state.Activate();
        Assert.True(state.TryDeactivate());
        // Navigation deactivated it; Unloaded must not save state a second time.
        Assert.False(state.TryDeactivate());
        Assert.False(state.IsActive);
    }

    [Fact]
    public void ScopeChangedWhileHiddenStartsAtTheTopOnTheNextActivationOnly()
    {
        var state = new BrowserActivationState();
        state.Activate();
        state.TryDeactivate();

        // A cached shelf page shows another shelf while its browser is hidden.
        Assert.False(state.ScopeReset());
        Assert.True(state.Activate());

        state.TryDeactivate();
        // Coming back to the same shelf keeps its place.
        Assert.False(state.Activate());
    }

    [Fact]
    public void ScopeChangedWhileShownScrollsNow()
    {
        var state = new BrowserActivationState();
        state.Activate();

        Assert.True(state.ScopeReset());
        state.TryDeactivate();
        Assert.False(state.Activate());
    }

    [Fact]
    public void FirstActivationDoesNotForceTheTop()
    {
        Assert.False(new BrowserActivationState().Activate());
    }
}
