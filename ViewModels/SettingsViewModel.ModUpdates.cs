using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.ViewModels;

public partial class SettingsViewModel
{
    // ── Plugin and zipmod updates ───────────────────────────────
    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateAutoCheck"/>.</summary>
    [ObservableProperty]
    public partial bool ModUpdateAutoCheck { get; set; } = false;

    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateBuiltInEnabled"/>.</summary>
    [ObservableProperty]
    public partial bool ModUpdateBuiltInEnabled { get; set; } = true;

    /// <summary>The plain GitHub token; encrypted only when written to the config (see <see cref="SettingsService.ConfigData.ModUpdateGitHubToken"/>).</summary>
    [ObservableProperty]
    public partial string ModUpdateGitHubToken { get; set; } = string.Empty;

    /// <summary>The sources the user added; the built-in one is not in this list (<see cref="GetModUpdateSources"/> adds it).</summary>
    public IReadOnlyList<ModUpdateSource> ModUpdateUserSources { get; private set; } = [];

    private readonly Lock _modUpdateIgnoreSync = new();
    private readonly Lock _modUpdateSourceOrderSync = new();
    private List<ModUpdateIgnoreEntry> _modUpdateIgnoredItems = [];
    private List<string> _modUpdateSourceOrder = [];

    /// <summary>Raised when a setting that changes which sources are checked, or how, changed.</summary>
    public event Action? ModUpdateSettingsChanged;

    public IReadOnlyList<ModUpdateIgnoreEntry> GetIgnoredModUpdates()
    {
        lock (_modUpdateIgnoreSync) return [.. _modUpdateIgnoredItems];
    }

    public bool IsModUpdateIgnored(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_modUpdateIgnoreSync) return _modUpdateIgnoredItems.Any(entry => ModUpdateIgnoreKey.Comparer.Equals(entry.Key, key));
    }

    public bool IgnoreModUpdate(ModUpdateIgnoreEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Key)) return false;
        lock (_modUpdateIgnoreSync)
        {
            if (_modUpdateIgnoredItems.Any(existing => ModUpdateIgnoreKey.Comparer.Equals(existing.Key, entry.Key)))
                return false;
            _modUpdateIgnoredItems.Add(entry);
        }
        if (!_isLoading)
        {
            ScheduleSave();
            ModUpdateSettingsChanged?.Invoke();
        }
        return true;
    }

    public bool UnignoreModUpdate(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        bool removed;
        lock (_modUpdateIgnoreSync)
        {
            removed = _modUpdateIgnoredItems.RemoveAll(entry => ModUpdateIgnoreKey.Comparer.Equals(entry.Key, key)) > 0;
        }
        if (!removed) return false;
        if (!_isLoading)
        {
            ScheduleSave();
            ModUpdateSettingsChanged?.Invoke();
        }
        return true;
    }

    /// <summary>Every source in check priority order (highest first).</summary>
    public IReadOnlyList<ModUpdateSource> GetModUpdateSources()
    {
        ModUpdateSource[] all = [ModUpdateSource.BuiltIn with { Enabled = ModUpdateBuiltInEnabled }, .. ModUpdateUserSources];
        List<string> order;
        lock (_modUpdateSourceOrderSync)
        {
            if (_modUpdateSourceOrder.Count == 0) return all;
            order = [.. _modUpdateSourceOrder];
        }

        var byId = all.ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ModUpdateSource>(all.Length);
        foreach (var id in order)
        {
            if (byId.Remove(id, out var source)) ordered.Add(source);
        }
        foreach (var remaining in all)
        {
            if (byId.ContainsKey(remaining.Id)) ordered.Add(remaining);
        }
        return ordered;
    }

    /// <summary>Adds a source unless one with the same kind and location is already there.</summary>
    public bool AddModUpdateSource(ModUpdateSourceKind kind, string location)
    {
        location = location.Trim();
        if (location.Length == 0) return false;
        if (GetModUpdateSources().Any(source => source.Kind == kind
                && string.Equals(source.Location, location, StringComparison.OrdinalIgnoreCase)))
            return false;
        var added = new ModUpdateSource(Guid.NewGuid().ToString("N"), kind, location);
        ModUpdateUserSources = [.. ModUpdateUserSources, added];
        lock (_modUpdateSourceOrderSync)
        {
            if (_modUpdateSourceOrder.Count > 0) _modUpdateSourceOrder.Add(added.Id);
        }
        OnModUpdateSourcesChanged();
        return true;
    }

    public void RemoveModUpdateSource(string id)
    {
        if (ModUpdateUserSources.All(source => source.Id != id)) return;
        ModUpdateUserSources = [.. ModUpdateUserSources.Where(source => source.Id != id)];
        lock (_modUpdateSourceOrderSync)
        {
            _modUpdateSourceOrder.RemoveAll(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase));
        }
        OnModUpdateSourcesChanged();
    }

    public bool MoveModUpdateSource(string id, int delta)
    {
        if (delta == 0 || string.IsNullOrWhiteSpace(id)) return false;
        var current = GetModUpdateSources().Select(source => source.Id).ToList();
        var index = current.FindIndex(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase));
        var targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= current.Count) return false;
        var item = current[index];
        current.RemoveAt(index);
        current.Insert(targetIndex, item);
        return ReorderModUpdateSources(current);
    }

    public bool ReorderModUpdateSources(IReadOnlyList<string> orderedIds)
    {
        List<string> validIds = [ModUpdateSource.BuiltInId, .. ModUpdateUserSources.Select(source => source.Id)];
        var validSet = new HashSet<string>(validIds, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>(validIds.Count);

        foreach (var id in orderedIds)
        {
            if (validSet.Contains(id) && seen.Add(id)) normalized.Add(id);
        }
        foreach (var id in validIds)
        {
            if (seen.Add(id)) normalized.Add(id);
        }

        var currentOrder = GetModUpdateSources().Select(source => source.Id).ToList();
        if (currentOrder.SequenceEqual(normalized, StringComparer.OrdinalIgnoreCase)) return false;

        lock (_modUpdateSourceOrderSync)
        {
            _modUpdateSourceOrder = normalized;
        }
        OnModUpdateSourcesChanged();
        return true;
    }

    private List<string> GetModUpdateSourceOrder()
    {
        lock (_modUpdateSourceOrderSync) return [.. _modUpdateSourceOrder];
    }

    public void SetModUpdateSourceEnabled(string id, bool enabled)
    {
        if (id == ModUpdateSource.BuiltInId) { ModUpdateBuiltInEnabled = enabled; return; }
        if (ModUpdateUserSources.FirstOrDefault(source => source.Id == id) is not { } found || found.Enabled == enabled) return;
        ModUpdateUserSources = [.. ModUpdateUserSources.Select(source => source.Id == id ? source with { Enabled = enabled } : source)];
        OnModUpdateSourcesChanged();
    }

    private void OnModUpdateSourcesChanged()
    {
        OnPropertyChanged(nameof(ModUpdateUserSources));
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateAutoCheckChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateBuiltInEnabledChanged(bool value)
    {
        if (_isLoading) return;
        ScheduleSave();
        ModUpdateSettingsChanged?.Invoke();
    }

    partial void OnModUpdateGitHubTokenChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }

    /// <summary>See <see cref="SettingsService.ConfigData.ModUpdateGrouping"/>.</summary>
    [ObservableProperty]
    public partial string ModUpdateGrouping { get; set; } = "None";

    partial void OnModUpdateGroupingChanged(string value)
    {
        if (!_isLoading) ScheduleSave();
    }
}
