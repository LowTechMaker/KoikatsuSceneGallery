using System.ComponentModel;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Tracks which tabs in <c>SettingsPage</c> have been visited so their XAML
/// subtrees can stay unloaded (<c>x:Load</c>) until first shown.
/// </summary>
public sealed class SettingsTabLoadState : INotifyPropertyChanged
{
    private readonly bool[] _loaded = new bool[SettingsSearchIndex.TabKeys.Count];

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool General => _loaded[SettingsSearchIndex.General];
    public bool Folders => _loaded[SettingsSearchIndex.Folders];
    public bool Launcher => _loaded[SettingsSearchIndex.Launcher];
    public bool Filters => _loaded[SettingsSearchIndex.Filters];
    public bool Advanced => _loaded[SettingsSearchIndex.Advanced];
    public bool Plugins => _loaded[SettingsSearchIndex.Plugins];
    public bool Experimental => _loaded[SettingsSearchIndex.Experimental];

    public int LoadedCount => _loaded.Count(static loaded => loaded);

    public bool IsLoaded(int tabIndex)
        => tabIndex >= 0 && tabIndex < _loaded.Length && _loaded[tabIndex];

    public bool MarkLoaded(int tabIndex)
    {
        if (tabIndex < 0 || tabIndex >= _loaded.Length || _loaded[tabIndex])
            return false;

        _loaded[tabIndex] = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(PropertyNameFor(tabIndex)));
        return true;
    }

    public static string PropertyNameFor(int tabIndex) => tabIndex switch
    {
        SettingsSearchIndex.General => nameof(General),
        SettingsSearchIndex.Folders => nameof(Folders),
        SettingsSearchIndex.Launcher => nameof(Launcher),
        SettingsSearchIndex.Filters => nameof(Filters),
        SettingsSearchIndex.Advanced => nameof(Advanced),
        SettingsSearchIndex.Plugins => nameof(Plugins),
        SettingsSearchIndex.Experimental => nameof(Experimental),
        _ => throw new ArgumentOutOfRangeException(nameof(tabIndex)),
    };
}
