using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// The conflict dialog's choices that do not depend on XAML: which choices every row
/// offers, and whether the dialog explains the link choice.
/// </summary>
internal static class ImportConflictDialogContent
{
    /// <summary>The choices every conflict offers, in the enum's order.</summary>
    public static IReadOnlyList<ImportConflictChoice> CommonChoices(IReadOnlyList<ImportConflict> conflicts)
        => Enum.GetValues<ImportConflictChoice>()
            .Where(choice => conflicts.All(conflict => ImportConflictRules.ChoicesFor(conflict.Kind).Contains(choice)))
            .ToList();

    public static bool NeedsLinkHint(IReadOnlyList<ImportConflict> conflicts)
        => conflicts.Any(conflict => conflict.Kind == ImportConflictKind.InLibraryElsewhere);
}
