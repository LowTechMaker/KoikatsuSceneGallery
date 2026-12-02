using KoikatsuSceneGallery.Helpers;
using Xunit;

namespace KoikatsuSceneGallery.Tests.Shell;

public sealed class SettingsTabLoadStateTests
{
    [Fact]
    public void StartsWithNoTabsLoaded()
    {
        var state = new SettingsTabLoadState();

        Assert.Equal(0, state.LoadedCount);
        Assert.False(state.General);
        Assert.False(state.Folders);
        Assert.False(state.Launcher);
        Assert.False(state.Filters);
        Assert.False(state.Advanced);
        Assert.False(state.Plugins);
        Assert.False(state.Experimental);
    }

    [Fact]
    public void MarkLoadedSetsOnlyTargetTabAndRaisesExactPropertyChanged()
    {
        var state = new SettingsTabLoadState();
        var raised = new List<string?>();
        state.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.True(state.MarkLoaded(SettingsSearchIndex.Filters));

        Assert.Equal([nameof(SettingsTabLoadState.Filters)], raised);
        Assert.Equal(1, state.LoadedCount);
        Assert.True(state.Filters);
        Assert.False(state.General);
        Assert.False(state.Folders);
        Assert.False(state.Launcher);
        Assert.False(state.Advanced);
        Assert.False(state.Plugins);
        Assert.False(state.Experimental);
    }

    [Fact]
    public void MarkLoadedIsIdempotentAndIgnoresOutOfRangeIndices()
    {
        var state = new SettingsTabLoadState();
        var raised = new List<string?>();
        state.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.False(state.MarkLoaded(-1));
        Assert.False(state.MarkLoaded(SettingsSearchIndex.TabKeys.Count));
        Assert.False(state.IsLoaded(-1));
        Assert.False(state.IsLoaded(SettingsSearchIndex.TabKeys.Count));

        Assert.True(state.MarkLoaded(SettingsSearchIndex.Launcher));
        Assert.False(state.MarkLoaded(SettingsSearchIndex.Launcher));

        Assert.Equal([nameof(SettingsTabLoadState.Launcher)], raised);
        Assert.Equal(1, state.LoadedCount);
    }

    [Fact]
    public void EverySettingsSearchIndexTabMapsToItsLoadProperty()
    {
        var state = new SettingsTabLoadState();
        for (var i = 0; i < SettingsSearchIndex.TabKeys.Count; i++)
        {
            var propertyName = SettingsTabLoadState.PropertyNameFor(i);
            var property = typeof(SettingsTabLoadState).GetProperty(propertyName);
            Assert.NotNull(property);
            Assert.False((bool)property!.GetValue(state)!);

            Assert.True(state.MarkLoaded(i));
            Assert.True(state.IsLoaded(i));
            Assert.True((bool)property.GetValue(state)!);
        }

        Assert.Equal(SettingsSearchIndex.TabKeys.Count, state.LoadedCount);
    }
}
