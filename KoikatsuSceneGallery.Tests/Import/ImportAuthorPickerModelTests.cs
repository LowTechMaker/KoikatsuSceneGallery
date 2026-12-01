using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Tests;

public sealed class ImportAuthorPickerModelTests
{
    private static readonly List<SelectableAuthor> Batch =
    [
        new("Batch Alice", "1001", "pixiv"),
        new("Batch Bob", "1002", "pixiv"),
    ];

    private static readonly List<SelectableAuthor> Library =
    [
        new("Library Alice", "2001", "pixiv"),
        new("Library Carol", "2002", null),
    ];

    private static ImportAuthorPickerModel Model() => new(() => Batch, () => Library);

    [Fact]
    public void EmptyQueryReturnsBatchAuthorsBeforeLibraryAuthors()
        => Assert.Equal(
            ["Batch Alice", "Batch Bob", "Library Alice", "Library Carol"],
            Model().Filter(null).Select(author => author.Name));

    [Fact]
    public void EmptyStringQueryBehavesLikeNoQuery()
        => Assert.Equal(Model().Filter(null), Model().Filter(""));

    [Fact]
    public void QueryMatchesNameCaseInsensitively()
        => Assert.Equal(
            ["Batch Alice", "Library Alice"],
            Model().Filter("alice").Select(author => author.Name));

    [Fact]
    public void QueryMatchesId()
        => Assert.Equal(["Library Carol"], Model().Filter("2002").Select(author => author.Name));

    [Fact]
    public void BatchVisibleCountCountsOnlyBatchAuthorsForTheQuery()
    {
        var model = Model();
        Assert.Equal(2, model.BatchVisibleCount(null));
        Assert.Equal(1, model.BatchVisibleCount("alice"));
        Assert.Equal(0, model.BatchVisibleCount("carol"));
    }

    [Fact]
    public void NoMatchReturnsAnEmptyList()
        => Assert.Empty(Model().Filter("nobody"));
}
