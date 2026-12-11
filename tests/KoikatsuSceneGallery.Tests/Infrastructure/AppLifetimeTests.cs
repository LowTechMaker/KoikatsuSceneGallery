using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class AppLifetimeTests
{
    [Fact]
    public void SignalShutdownCancelsTokenAndIsIdempotent()
    {
        using var lifetime = new AppLifetime();
        var token = lifetime.ShutdownToken;

        Assert.False(lifetime.IsShuttingDown);
        Assert.False(token.IsCancellationRequested);

        lifetime.SignalShutdown();

        Assert.True(lifetime.IsShuttingDown);
        Assert.True(token.IsCancellationRequested);

        lifetime.SignalShutdown();
        lifetime.Dispose();
        lifetime.Dispose();

        Assert.True(lifetime.IsShuttingDown);
    }
}
