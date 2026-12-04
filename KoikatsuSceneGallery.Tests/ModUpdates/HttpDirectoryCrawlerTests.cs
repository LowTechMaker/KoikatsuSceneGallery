using System.Net;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class HttpDirectoryCrawlerTests
{
    private const string RootHtml = """
        <html><body><table>
        <tr><td><a href="../">../</a></td></tr>
        <tr><td class="indexcolname"><a href="sub/">sub/</a></td><td class="indexcollastmod">2026-01-01 10:00</td><td class="indexcolsize">-</td></tr>
        <tr><td class="indexcolname"><a href="Nami%20v1.2.zipmod">Nami v1.2.zipmod</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">76K</td></tr>
        <tr><td class="indexcolname"><a href="/other/Leak.zipmod">Leak.zipmod</a></td><td class="indexcollastmod">2026-01-02 10:00</td><td class="indexcolsize">1K</td></tr>
        </table></body></html>
        """;

    private const string SubHtml = """
        <html><body><table>
        <tr><td class="indexcolname"><a href="Other.zipmod">Other.zipmod</a></td><td class="indexcollastmod">2026-01-03 10:00</td><td class="indexcolsize">2K</td></tr>
        <tr><td class="indexcolname"><a href="notes.txt">notes.txt</a></td><td class="indexcollastmod">2026-01-03 10:00</td><td class="indexcolsize">1K</td></tr>
        </table></body></html>
        """;

    [Fact]
    public async Task CrawlsSubfoldersAndCollectsOnlyModFiles()
    {
        using var handler = new FakeHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/download/" => TestHttp.Html(RootHtml),
            "/download/sub/" => TestHttp.Html(SubHtml),
            _ => TestHttp.Status(HttpStatusCode.NotFound),
        });
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));

        var result = await crawler.CrawlAsync(
            new Uri("https://example.test/download/"), new Dictionary<string, DirectoryCacheEntry>(), CancellationToken.None);

        Assert.Null(result.Failure);
        Assert.Equal(2, result.Files.Count);
        Assert.Contains(result.Files, file => file.Name == "Nami v1.2.zipmod" && file.Size == 76 * 1024);
        Assert.Contains(result.Files, file => file.Name == "Other.zipmod" && file.Size == 2 * 1024);
        Assert.DoesNotContain(result.Files, file => file.Name == "Leak.zipmod");
        Assert.DoesNotContain(result.Files, file => file.Name == "notes.txt");
    }

    [Fact]
    public async Task ReusesBodyOnNotModified()
    {
        using var handler = new FakeHttpHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/download/sub/")
                return TestHttp.Status(HttpStatusCode.NotFound);
            return request.Headers.TryGetValues("If-None-Match", out var tags) && tags.Contains("\"root\"")
                ? TestHttp.Status(HttpStatusCode.NotModified)
                : TestHttp.Html(RootHtml, "\"root\"");
        });
        using var client = new HttpClient(handler);
        var crawler = new HttpDirectoryCrawler(client, TimeSpan.FromSeconds(5));
        var cache = new Dictionary<string, DirectoryCacheEntry>();
        var start = new Uri("https://example.test/download/");

        var first = await crawler.CrawlAsync(start, cache, CancellationToken.None);
        var second = await crawler.CrawlAsync(start, cache, CancellationToken.None);

        Assert.Null(first.Failure);
        Assert.Null(second.Failure);
        Assert.Contains(first.Files, file => file.Name == "Nami v1.2.zipmod");
        Assert.Contains(second.Files, file => file.Name == "Nami v1.2.zipmod");
        Assert.Contains(handler.Requests, request => request.IfNoneMatch == "\"root\"");
    }
}
