using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class ModUpdateIgnoreKeyTests
{
    [Fact]
    public void BuildsStableKeysForPluginsZipmodsAndAppPlugins()
    {
        var plugin = new InstalledArtifact(ArtifactKind.Plugin, ModGame.Koikatsu, @"C:\kk\BepInEx\plugins\a.dll", "a.dll", "com.example.plugin", "1.0", "Plugin A");
        var zipmod = new InstalledArtifact(ArtifactKind.Zipmod, ModGame.KoikatsuSunshine, @"C:\kks\mods\b.zipmod", "b.zipmod", "com.example.mod", "1.0", "Mod B");
        var noGuidPlugin = new InstalledArtifact(ArtifactKind.Plugin, ModGame.Koikatsu, @"C:\kk\BepInEx\plugins\c.dll", "c.dll", null, null, null);

        Assert.Equal("plugin:Koikatsu:com.example.plugin", ModUpdateIgnoreKey.Of(plugin));
        Assert.Equal("zipmod:KoikatsuSunshine:com.example.mod", ModUpdateIgnoreKey.Of(zipmod));
        Assert.Equal("plugin:Koikatsu:c.dll", ModUpdateIgnoreKey.Of(noGuidPlugin));
        Assert.Equal("app-plugin:fanbox", ModUpdateIgnoreKey.OfAppPlugin("fanbox"));

        var candidate = new ModUpdateCandidate(
            plugin,
            new RemoteArtifact("s", ArtifactKind.Plugin, ModGame.Koikatsu, "com.example.plugin", "2.0", "Plugin A", "a.dll", new RemoteLocation("https://example.test/a.zip")));
        Assert.Equal(ModUpdateIgnoreKey.Of(plugin), ModUpdateIgnoreKey.Of(candidate));
    }

    [Fact]
    public void EntryHasDetailReflectsNonEmptyDetail()
    {
        Assert.False(new ModUpdateIgnoreEntry("k", "Name", "Plugin", null).HasDetail);
        Assert.False(new ModUpdateIgnoreEntry("k", "Name", "Plugin", "   ").HasDetail);
        Assert.True(new ModUpdateIgnoreEntry("k", "Name", "Plugin", "a.dll").HasDetail);
        Assert.True(ModUpdateIgnoreKey.Comparer.Equals("PLUGIN:Koikatsu:A", "plugin:koikatsu:a"));
    }
}
