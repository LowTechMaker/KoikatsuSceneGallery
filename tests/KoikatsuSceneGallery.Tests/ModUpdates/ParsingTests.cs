using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModFileNameKeyTests
{
    [Theory]
    [InlineData("[00974] One Piece Nami Tattoos v1.0.zipmod", "[00974] one piece nami tattoos")]
    [InlineData("[00974] One Piece Nami Tattoos v1.2b.zipmod", "[00974] one piece nami tattoos")]
    [InlineData("[00974] One Piece Nami Tattoos 2026-12-02.zipmod", "[00974] one piece nami tattoos")]
    [InlineData("KK_BepisPlugins_r21.1.4.1.zip", "kk bepisplugins")]
    [InlineData("Some_Mod_Name_1.2.3.zipmod", "some mod name")]
    public void RemovesVersionTokensAndNormalizes(string fileName, string expected)
        => Assert.Equal(expected, ModFileNameKey.Of(fileName));

    [Theory]
    [InlineData("v1.0", true)]
    [InlineData("v1.0.2b", true)]
    [InlineData("r21.1", true)]
    [InlineData("1.2.3", true)]
    [InlineData("2026-12-02", true)]
    [InlineData("BetterPenetration", false)]
    [InlineData("[00974]", false)]
    public void RecognizesVersionTokens(string token, bool expected)
        => Assert.Equal(expected, ModFileNameKey.IsVersionToken(token));
}

public sealed class ReleaseAssetSelectorTests
{
    [Theory]
    [InlineData("KK_Plugins_2026-12-02.zip", AssetGame.Koikatsu)]
    [InlineData("KKS_ModdingAPI_v1.48.1.zip", AssetGame.KoikatsuSunshine)]
    [InlineData("IllusionFixes_Koikatsu_v22.3.zip", AssetGame.Koikatsu)]
    [InlineData("IllusionFixes_KoikatsuSunshine_v22.3.zip", AssetGame.KoikatsuSunshine)]
    [InlineData("AI_SomeMod.zip", AssetGame.OtherGame)]
    [InlineData("HS2_SomeMod.zip", AssetGame.OtherGame)]
    [InlineData("SomeMod_v1.0.zipmod", AssetGame.Generic)]
    [InlineData("SomeMod_v1.0.zip", AssetGame.Generic)]
    [InlineData("SomeMod.txt", AssetGame.OtherGame)]
    public void ClassifiesByGameToken(string fileName, AssetGame expected)
        => Assert.Equal(expected, ReleaseAssetSelector.Classify(fileName));
}

public sealed class AutoIndexParserTests
{
    private static readonly Uri ApacheBase = new("https://example.test/download/KKEC/00974/");

    [Fact]
    public void ParsesApacheRowsAndIgnoresParentAndSortLinks()
    {
        const string html = """
            <html><body>
            <a href="?C=N;O=D">Name</a>
            <a href="/download/KKEC/">Parent Directory</a>
            <a href="sub/">sub/</a>
            <table>
            <tr><td class="indexcolname"><a href="%5b00974%5d%20One%20Piece%20Nami%20Tattoos%20v1.0.zipmod">[00974] One Piece Nami Tattoos v1.0.zipmod</a></td><td class="indexcollastmod">2023-02-03 18:48  </td><td class="indexcolsize"> 76K</td></tr>
            </table>
            </body></html>
            """;

        var entries = AutoIndexParser.Parse(html, ApacheBase);

        var file = Assert.Single(entries, entry => !entry.IsDirectory);
        Assert.Equal("[00974] One Piece Nami Tattoos v1.0.zipmod", file.Name);
        Assert.Equal(76 * 1024, file.Size);
        Assert.Equal(2023, file.LastModified?.Year);
        Assert.DoesNotContain(entries, entry => entry.Href.StartsWith('?') || entry.Href.Contains("KKEC/\""));
        Assert.Contains(entries, entry => entry.IsDirectory && entry.Name == "sub/");
    }

    [Fact]
    public void ParsesNginxRows()
    {
        const string html = """
            <html><body><pre>
            <a href="../">../</a>
            <a href="nami.zipmod">nami.zipmod</a>   03-Feb-2023 18:48   12345
            <a href="folder/">folder/</a>           03-Feb-2023 19:00   -
            </pre></body></html>
            """;
        var baseUri = new Uri("https://example.test/download/");

        var entries = AutoIndexParser.Parse(html, baseUri);

        var file = Assert.Single(entries, entry => !entry.IsDirectory);
        Assert.Equal(12345, file.Size);
        Assert.Equal(2023, file.LastModified?.Year);
        Assert.Contains(entries, entry => entry.IsDirectory && entry.Name == "folder/");
        Assert.DoesNotContain(entries, entry => entry.Href == "../");
    }

    [Fact]
    public void IgnoresLinksThatLeaveTheFolder()
    {
        const string html = """
            <a href="../other.zipmod">other.zipmod</a>
            <a href="/download/OTHER/a.zipmod">a.zipmod</a>
            """;

        var entries = AutoIndexParser.Parse(html, ApacheBase);

        Assert.Empty(entries);
    }
}
