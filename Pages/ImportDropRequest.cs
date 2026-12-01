namespace KoikatsuSceneGallery.Pages;

/// <summary>Files dropped on the window outside this page, to be added on arrival.</summary>
public sealed record ImportDropRequest(IReadOnlyList<Windows.Storage.IStorageItem> Items);
