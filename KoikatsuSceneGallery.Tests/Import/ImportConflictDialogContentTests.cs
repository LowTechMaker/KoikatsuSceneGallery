using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Tests;

public sealed class ImportConflictDialogContentTests
{
    private static ImportConflict Conflict(ImportConflictKind kind)
        => new(new ImportItem { SourceFilePath = "card.png" }, kind, "destination.png", "existing.png");

    [Fact]
    public void NameClashesOfferTheChoicesInEnumOrder()
        => Assert.Equal(
            [ImportConflictChoice.Skip, ImportConflictChoice.Rename, ImportConflictChoice.Overwrite],
            ImportConflictDialogContent.CommonChoices([Conflict(ImportConflictKind.NameClash)]));

    [Fact]
    public void InLibraryElsewhereOffersSkipLinksAndCopy()
        => Assert.Equal(
            [ImportConflictChoice.Skip, ImportConflictChoice.HardLink, ImportConflictChoice.SymbolicLink, ImportConflictChoice.Copy],
            ImportConflictDialogContent.CommonChoices([Conflict(ImportConflictKind.InLibraryElsewhere)]));

    [Fact]
    public void MixedKindsKeepOnlyTheChoiceEveryRowOffers()
        => Assert.Equal(
            [ImportConflictChoice.Skip],
            ImportConflictDialogContent.CommonChoices(
            [
                Conflict(ImportConflictKind.NameClash),
                Conflict(ImportConflictKind.InLibraryElsewhere),
            ]));

    [Fact]
    public void LinkHintIsShownOnlyForTheLibraryCopyCase()
    {
        Assert.True(ImportConflictDialogContent.NeedsLinkHint([Conflict(ImportConflictKind.InLibraryElsewhere)]));
        Assert.False(ImportConflictDialogContent.NeedsLinkHint([Conflict(ImportConflictKind.NameClash)]));
        Assert.True(ImportConflictDialogContent.NeedsLinkHint(
        [
            Conflict(ImportConflictKind.NameClash),
            Conflict(ImportConflictKind.InLibraryElsewhere),
        ]));
    }
}
