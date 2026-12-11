using System.Net;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class HttpRangeStreamTests
{
    private static byte[] Sample(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++) data[i] = (byte)(i % 251);
        return data;
    }

    [Fact]
    public async Task ReadsBlocksWithRangeRequests()
    {
        var data = Sample(200_000);
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(data) : TestHttp.Range(request, data));
        using var client = new HttpClient(handler);
        var url = new Uri("https://example.test/files/big.zip");

        await using var stream = await HttpRangeStream.OpenAsync(client, url, CancellationToken.None);
        Assert.Equal(data.Length, stream.Length);

        var first = new byte[16];
        Assert.Equal(16, stream.Read(first, 0, first.Length));
        Assert.Equal(data[..16], first);

        stream.Seek(150_000, SeekOrigin.Begin);
        var tail = new byte[32];
        Assert.Equal(32, stream.Read(tail, 0, tail.Length));
        Assert.Equal(data[150_000..150_032], tail);

        Assert.Contains(handler.Requests, request => request.Method == HttpMethod.Get && request.Range is not null);
    }

    [Fact]
    public async Task ThrowsWhenServerIgnoresRangeProbe()
    {
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Status(HttpStatusCode.MethodNotAllowed) : TestHttp.Whole([1, 2, 3]));
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<RangeNotSupportedException>(
            () => HttpRangeStream.OpenAsync(client, new Uri("https://example.test/a.zip"), CancellationToken.None));
    }

    [Fact]
    public async Task ThrowsWhenBlockRequestGetsWholeBody()
    {
        var data = Sample(1000);
        using var handler = new FakeHttpHandler(request =>
            request.Method == HttpMethod.Head ? TestHttp.Head(data) : TestHttp.Whole(data));
        using var client = new HttpClient(handler);

        await using var stream = await HttpRangeStream.OpenAsync(client, new Uri("https://example.test/a.zip"), CancellationToken.None);
        var buffer = new byte[4];
        Assert.Throws<RangeNotSupportedException>(() => stream.Read(buffer, 0, buffer.Length));
    }

    [Fact]
    public async Task TimesOutWhenServerNeverAnswers()
    {
        using var handler = new StallingHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => HttpRangeStream.OpenAsync(client, new Uri("https://example.test/a.zip"), TimeSpan.FromMilliseconds(150), CancellationToken.None));
    }
}
