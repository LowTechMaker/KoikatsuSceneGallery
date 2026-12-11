using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class AsyncOperationDrainTests
{
    [Fact]
    public async Task StopAsyncRejectsNewWorkAndWaitsForAllActiveLeases()
    {
        var drain = new AsyncOperationDrain();
        var lease1 = drain.TryEnter();
        var lease2 = drain.TryEnter();
        Assert.NotNull(lease1);
        Assert.NotNull(lease2);
        Assert.False(drain.IsStopping);

        var stopping = drain.StopAsync();
        Assert.True(drain.IsStopping);
        Assert.False(stopping.IsCompleted);
        Assert.Null(drain.TryEnter());
        Assert.Same(stopping, drain.StopAsync());

        lease1!.Dispose();
        lease1.Dispose();
        Assert.False(stopping.IsCompleted);

        lease2!.Dispose();
        await stopping.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task StopAsyncCompletesImmediatelyWhenIdleAndStaysStopped()
    {
        var drain = new AsyncOperationDrain();
        var stopping = drain.StopAsync();

        await stopping.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(drain.IsStopping);
        Assert.Null(drain.TryEnter());
        Assert.Same(stopping, drain.StopAsync());
    }
}
