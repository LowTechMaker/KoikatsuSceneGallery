using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

public class CharacterCardService : PngCardScanService<CharacterCard>
{
    private readonly CharacterAnnotationStore? _annotations;

    /// <summary>
    /// The store is optional so existing callers keep working; without it the
    /// cards simply carry no annotations.
    /// </summary>
    internal CharacterCardService(CharacterAnnotationStore? annotations = null)
        => _annotations = annotations;

    protected override CharacterCard CreateCard(
        string filePath, long fileSize, DateTime dateModified, DateTime dateCreated, int width, int height) =>
        new()
        {
            FilePath = filePath,
            FileSize = fileSize,
            DateModified = dateModified,
            DateCreated = dateCreated,
            Width = width,
            Height = height,
        };

    protected override void OnCardCreated(CharacterCard card) => ApplyAnnotations(card);

    internal void ApplyAnnotations(CharacterCard card)
    {
        // Applied here because this is the one place every card is built —
        // the parallel scan, warm cache restore and file watcher all come through
        // it — and it already runs off the UI thread. The store reads at most once
        // per directory, so this costs a dictionary lookup per card.
        if (_annotations?.GetForCard(card.FilePath) is { } annotation)
        {
            card.VersionKind = annotation.ParsedKind;
            card.IsSuperseded = annotation.IsSuperseded;
            card.VersionNote = annotation.Note;
            card.CharacterGroupKey = annotation.GroupKey;
        }
    }
}
