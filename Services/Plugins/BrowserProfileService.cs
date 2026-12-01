using System.Text.Json;
using SceneGallery.PluginCore;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// The host's WebView2 profiles (ADR-005): user data folders under
/// <c>Profiles\&lt;id&gt;</c>, lent to plugins by the slots their manifests
/// declare. Plugins whose slots name the same default profile share it, so the
/// user signs in once; a slot that allows it can be given the plugin's own
/// profile instead (stored in <c>browser-profiles.json</c>, chosen in the UI
/// from M3 on).
/// </summary>
internal sealed class BrowserProfileService
{
    public const string ChoicesFileName = "browser-profiles.json";

    private sealed record SlotOwner(string PluginId, string PluginStorage, ManifestBrowserProfile Slot);

    private readonly string _profilesRoot;
    private readonly string _choicesPath;
    private readonly Action<string, string> _log;
    private readonly object _gate = new();
    private readonly List<SlotOwner> _slots = [];
    private readonly HashSet<string> _separate = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _leases = new(StringComparer.Ordinal);
    // Profiles whose legacy folder could not be moved: use the legacy folder this session.
    private readonly Dictionary<string, string> _fallbackFolders = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _prepare = new(1, 1);

    /// <param name="log">(source, message) to the plugin log.</param>
    public BrowserProfileService(string profilesRoot, string choicesPath, Action<string, string> log)
    {
        _profilesRoot = profilesRoot;
        _choicesPath = choicesPath;
        _log = log;
        LoadChoices();
    }

    /// <summary>Makes a loaded plugin's slots known, so sharing can be worked out.</summary>
    public void RegisterSlots(string pluginId, string pluginStorage, IReadOnlyList<ManifestBrowserProfile> slots)
    {
        lock (_gate)
        {
            foreach (var slot in slots)
                _slots.Add(new SlotOwner(pluginId, pluginStorage, slot));
        }
    }

    /// <summary>The profile a plugin's slot maps to right now.</summary>
    public string ProfileFor(string pluginId, string slot)
    {
        lock (_gate)
        {
            var owner = FindSlot(pluginId, slot);
            return MapLocked(owner);
        }
    }

    /// <summary>Whether the user gave this slot its own profile.</summary>
    public bool IsSeparate(string pluginId, string slot)
    {
        lock (_gate) return _separate.Contains(ChoiceKey(pluginId, slot));
    }

    /// <summary>Gives a slot its own profile, or returns it to the shared one. Takes effect on the next acquire.</summary>
    public void SetSeparate(string pluginId, string slot, bool separate)
    {
        lock (_gate)
        {
            var owner = FindSlot(pluginId, slot);
            if (separate && !owner.Slot.AllowSeparate)
                throw new InvalidOperationException($"Plugin '{pluginId}' does not allow a separate profile for '{slot}'.");
            var changed = separate ? _separate.Add(ChoiceKey(pluginId, slot)) : _separate.Remove(ChoiceKey(pluginId, slot));
            if (changed) SaveChoicesLocked();
        }
    }

    /// <summary>
    /// A plugin's declared slots as the settings page shows them: the profile
    /// each maps to now and the other plugins (ids, ordinal order) whose slots
    /// map to the same profile. Uses the same mapping as acquiring, so what
    /// the page reports is what the next acquire gets.
    /// </summary>
    public IReadOnlyList<BrowserProfileSlotState> SlotsFor(string pluginId)
    {
        lock (_gate)
        {
            return _slots
                .Where(s => s.PluginId == pluginId)
                .Select(owner =>
                {
                    var profileId = MapLocked(owner);
                    IReadOnlyList<string> sharedWith = _slots
                        .Where(s => s.PluginId != pluginId && MapLocked(s) == profileId)
                        .Select(s => s.PluginId)
                        .Distinct(StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal)
                        .ToList();
                    return new BrowserProfileSlotState(
                        owner.Slot.Slot,
                        profileId,
                        owner.Slot.AllowSeparate,
                        IsSeparateLocked(owner),
                        sharedWith);
                })
                .ToList();
        }
    }

    /// <summary>Leases currently held on a profile.</summary>
    public int LeaseCount(string profileId)
    {
        lock (_gate) return _leases.GetValueOrDefault(profileId);
    }

    /// <summary>The per-plugin view handed out as <see cref="IPluginContext.Browser"/>.</summary>
    public IBrowserProfiles For(string pluginId) => new PluginView(this, pluginId);

    internal async Task<IBrowserProfileLease> AcquireAsync(string pluginId, string slot, CancellationToken ct)
    {
        SlotOwner owner;
        string profileId;
        lock (_gate)
        {
            owner = FindSlot(pluginId, slot);
            profileId = MapLocked(owner);
        }

        // Creating the folder and moving a legacy login run one at a time, so
        // two plugins sharing a profile cannot race on the first move.
        await _prepare.WaitAsync(ct).ConfigureAwait(false);
        string folder;
        try
        {
            folder = Prepare(owner, profileId);
        }
        finally
        {
            _prepare.Release();
        }

        bool shared;
        lock (_gate)
        {
            _leases[profileId] = _leases.GetValueOrDefault(profileId) + 1;
            shared = _slots.Count(s => MapLocked(s) == profileId) > 1;
        }
        return new Lease(this, profileId, folder, shared);
    }

    private void Release(string profileId)
    {
        lock (_gate)
        {
            var count = _leases.GetValueOrDefault(profileId) - 1;
            if (count <= 0) _leases.Remove(profileId);
            else _leases[profileId] = count;
        }
    }

    private string Prepare(SlotOwner owner, string profileId)
    {
        lock (_gate)
        {
            if (_fallbackFolders.TryGetValue(profileId, out var fallback))
                return fallback;
        }

        var folder = Path.Combine(_profilesRoot, profileId);
        if (Directory.Exists(folder))
        {
            if (LegacyFolder(owner) is { } leftover && Directory.Exists(leftover))
                _log(owner.PluginId, $"Profile '{profileId}' already exists; the earlier login folder {leftover} was left as it is.");
            return folder;
        }

        Directory.CreateDirectory(_profilesRoot);

        // A new profile brings an earlier login along: the legacy folder of
        // any plugin whose slot maps here, not only the caller's, so the order
        // in which plugins first use a shared profile does not matter. With
        // several candidates the first by plugin id wins; the rest stay put.
        SlotOwner? source;
        lock (_gate)
        {
            source = _slots
                .Where(s => MapLocked(s) == profileId && LegacyFolder(s) is { } path && Directory.Exists(path))
                .OrderBy(s => s.PluginId, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        if (source is not null && LegacyFolder(source) is { } legacy)
        {
            try
            {
                Directory.Move(legacy, folder);
                _log(source.PluginId, $"Moved the earlier login folder into profile '{profileId}'.");
                return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep using the old folder until a later start can move it;
                // creating an empty profile now would sign the user out.
                _log(source.PluginId, $"Could not move the earlier login folder into profile '{profileId}' ({ex.Message}); using it where it is this session.");
                lock (_gate) _fallbackFolders[profileId] = legacy;
                return legacy;
            }
        }

        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string? LegacyFolder(SlotOwner owner)
        => owner.Slot.LegacyFolder is { } relative ? Path.Combine(owner.PluginStorage, relative) : null;

    private SlotOwner FindSlot(string pluginId, string slot)
        => _slots.FirstOrDefault(s => s.PluginId == pluginId && s.Slot.Slot == slot)
           ?? throw new ArgumentException($"Browser profile slot '{slot}' is not declared in the plugin's manifest.", nameof(slot));

    private bool IsSeparateLocked(SlotOwner owner)
        => owner.Slot.AllowSeparate && _separate.Contains(ChoiceKey(owner.PluginId, owner.Slot.Slot));

    private string MapLocked(SlotOwner owner)
        => IsSeparateLocked(owner) ? SeparateProfileId(owner) : owner.Slot.DefaultProfile;

    private static string SeparateProfileId(SlotOwner owner)
    {
        var id = $"{owner.PluginId}-{owner.Slot.Slot}";
        // Plugin "pixiv" with slot "account" spells its own default profile
        // "pixiv-account"; without a suffix "separate" would stay shared.
        return string.Equals(id, owner.Slot.DefaultProfile, StringComparison.OrdinalIgnoreCase) ? $"{id}-own" : id;
    }

    private static string ChoiceKey(string pluginId, string slot) => $"{pluginId}/{slot}";

    private void LoadChoices()
    {
        if (!File.Exists(_choicesPath)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_choicesPath));
            if (document.RootElement.TryGetProperty("separate", out var separate) && separate.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in separate.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } key)
                        _separate.Add(key);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Falling back to shared profiles is safe: no login data is touched.
            _log("host", $"{ChoicesFileName} could not be read ({ex.Message}); every plugin uses its default profile.");
        }
    }

    private void SaveChoicesLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_choicesPath)!);
            AtomicFileWriter.Write(_choicesPath, stream =>
            {
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteNumber("schema", 1);
                writer.WriteStartArray("separate");
                foreach (var key in _separate.Order(StringComparer.Ordinal))
                    writer.WriteStringValue(key);
                writer.WriteEndArray();
                writer.WriteEndObject();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("host", $"Saving {ChoicesFileName} failed: {ex.Message}");
        }
    }

    private sealed class PluginView(BrowserProfileService owner, string pluginId) : IBrowserProfiles
    {
        public Task<IBrowserProfileLease> AcquireAsync(string slot, CancellationToken ct)
            => owner.AcquireAsync(pluginId, slot, ct);
    }

    private sealed class Lease(BrowserProfileService owner, string profileId, string folder, bool shared) : IBrowserProfileLease
    {
        private int _disposed;

        public string ProfileId => profileId;

        public string UserDataFolder => folder;

        public bool IsShared => shared;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Release(profileId);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>One browser-profile slot of a plugin, as the settings page shows it.</summary>
/// <param name="Slot">The slot name from the manifest.</param>
/// <param name="ProfileId">The profile the slot maps to now.</param>
/// <param name="AllowSeparate">Whether the manifest lets the user give the slot its own profile.</param>
/// <param name="IsSeparate">Whether the slot uses its own profile.</param>
/// <param name="SharedWith">The other plugins on the same profile: ids from
/// <see cref="BrowserProfileService.SlotsFor"/>, display names of loaded plugins from
/// <see cref="PluginService.BrowserProfilesFor"/>.</param>
internal sealed record BrowserProfileSlotState(
    string Slot,
    string ProfileId,
    bool AllowSeparate,
    bool IsSeparate,
    IReadOnlyList<string> SharedWith);
