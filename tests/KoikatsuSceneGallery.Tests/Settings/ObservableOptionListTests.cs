using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Settings;

public sealed class ObservableOptionListTests
{
    [Theory]
    [InlineData("1920x1080", "1920x1080")]
    [InlineData(" 1920 X 1080 ", "1920x1080")]
    [InlineData("1280×720", "1280x720")]
    public void ResolutionOptionListAcceptsAndNormalizesPositiveValues(string raw, string expected)
    {
        var list = ResolutionOptionList.Create();

        var status = list.TryAdd(raw, out var added);

        Assert.Equal(OptionListAddStatus.Added, status);
        Assert.Equal(expected, added);
        Assert.Equal([expected], list.Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-resolution")]
    [InlineData("0x1080")]
    [InlineData("-1920x1080")]
    [InlineData("1920x-1")]
    public void ResolutionOptionListRejectsInvalidOrNonPositiveValues(string? raw)
    {
        var list = ResolutionOptionList.Create();

        var status = list.TryAdd(raw, out var added);

        Assert.Equal(OptionListAddStatus.Invalid, status);
        Assert.Null(added);
        Assert.Empty(list.Items);
    }

    [Fact]
    public async Task AddAsyncRejectsDuplicatesWithoutPersistingOrNotifying()
    {
        var list = ResolutionOptionList.Create();
        var saves = 0;
        var notifications = 0;

        var first = await list.AddAsync(
            "1920x1080",
            () => { saves++; return Task.CompletedTask; },
            () => notifications++);
        var duplicate = await list.AddAsync(
            "1920 X 1080",
            () => { saves++; return Task.CompletedTask; },
            () => notifications++);

        Assert.Equal(OptionListAddStatus.Added, first);
        Assert.Equal(OptionListAddStatus.Duplicate, duplicate);
        Assert.Equal(1, saves);
        Assert.Equal(1, notifications);
        Assert.Equal(["1920x1080"], list.Items);
    }

    [Fact]
    public async Task RemoveAsyncSkipsMissingItemsAndNotifiesForRemovedItems()
    {
        var list = ResolutionOptionList.Create();
        list.ReplaceAll(["1920x1080", "2560x1440"]);
        var saves = 0;
        var notifications = 0;

        var missing = await list.RemoveAsync(
            "1280x720",
            () => { saves++; return Task.CompletedTask; },
            () => notifications++);
        var removed = await list.RemoveAsync(
            "1920x1080",
            () => { saves++; return Task.CompletedTask; },
            () => notifications++);

        Assert.False(missing);
        Assert.True(removed);
        Assert.Equal(1, saves);
        Assert.Equal(1, notifications);
        Assert.Equal(["2560x1440"], list.Items);
    }

    [Fact]
    public void ReplaceAllResetsItemsAndHandlesNull()
    {
        var list = ResolutionOptionList.Create();
        list.ReplaceAll(["1920x1080"]);
        Assert.Equal(["1920x1080"], list.ToList());
        Assert.Contains("1920x1080", list.ToHashSet());

        list.ReplaceAll(null);

        Assert.Empty(list.Items);
    }
}
