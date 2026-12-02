using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class NotificationBatcherTests
{
    [Fact]
    public void NotifyWithoutActiveScopeFiresImmediately()
    {
        var fired = 0;
        var batcher = new NotificationBatcher(() => fired++);

        batcher.Notify();
        batcher.Notify();

        Assert.Equal(2, fired);
    }

    [Fact]
    public void DeferCoalescesMultipleNotificationsIntoSingleFlush()
    {
        var fired = 0;
        var batcher = new NotificationBatcher(() => fired++);

        using (batcher.Defer())
        {
            for (var i = 0; i < 100; i++)
                batcher.Notify();
            Assert.Equal(0, fired);
        }

        Assert.Equal(1, fired);
    }

    [Fact]
    public void DeferWithoutNotificationsDoesNotFireOnDispose()
    {
        var fired = 0;
        var batcher = new NotificationBatcher(() => fired++);

        using (batcher.Defer())
        {
        }

        Assert.Equal(0, fired);
    }

    [Fact]
    public void NestedScopesDeferUntilOutermostScopeDisposes()
    {
        var fired = 0;
        var batcher = new NotificationBatcher(() => fired++);

        using (batcher.Defer())
        {
            batcher.Notify();
            using (var inner = batcher.Defer())
            {
                batcher.Notify();
                inner.Dispose();
                Assert.Equal(0, fired);
                inner.Dispose();
                Assert.Equal(0, fired);
            }

            Assert.Equal(0, fired);
        }

        Assert.Equal(1, fired);
    }

    [Fact]
    public void ExceptionDuringScopeStillFlushesPendingOnDispose()
    {
        var fired = 0;
        var batcher = new NotificationBatcher(() => fired++);

        Action act = () =>
        {
            using var _ = batcher.Defer();
            batcher.Notify();
            throw new InvalidOperationException("boom");
        };

        Assert.Throws<InvalidOperationException>(act);

        Assert.Equal(1, fired);
    }
}
