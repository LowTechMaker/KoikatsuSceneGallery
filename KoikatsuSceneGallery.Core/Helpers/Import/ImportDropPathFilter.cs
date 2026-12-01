using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Which dropped paths the import page accepts: cards, and the zipmods authors ship
/// beside them. Pure, so the drop path rules can be tested without WinRT.
/// </summary>
public static class ImportDropPathFilter
{
    public static bool IsSupported(string path)
        => Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)
           || ZipmodManifestReader.HasModExtension(path);
}
