using System.Reflection;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

public enum PluginStatus
{
    Loaded,
    Failed,
}

/// <summary>One row of the plugin list.</summary>
/// <param name="Id">Manifest id; for an entry without a readable manifest, its folder or file name.</param>
/// <param name="Error">Why it failed, or for a loaded plugin, capabilities that were refused.</param>
public sealed record LoadedPluginInfo(
    string Id,
    string Name,
    string Version,
    PluginStatus Status,
    string? Error,
    string FilePath,
    string? Description = null,
    string? UpdateUrl = null,
    string? AvailableVersion = null,
    string? AvailableDownloadUrl = null,
    string? Changelog = null);

/// <summary>
/// Loads SDK 2.0 plugins (ADR-005) and is what the UI asks about them: the
/// plugin list and its status, settings and actions per plugin, update
/// information. What plugins offer the app is in <see cref="Capabilities"/>.
/// </summary>
/// <remarks>
/// Load order: shared Core into the default context; every plugin folder read
/// through its plugin.json (nothing is loaded to list it); SDK and Core
/// requirements checked; data directory migrated from the 1.x name once;
/// then the plugins, a few at a time off the UI thread, each created in its
/// own load context and initialized under a deadline, their capabilities
/// committed in id order. Every step is guarded, so one broken plugin only
/// shows up as Failed.
/// </remarks>
public sealed class PluginService
{
    private sealed record PluginEntry(PluginInstance Instance, PluginContext Context);

    private readonly IAppLogger _logger;
    private readonly string _pluginStorageDirectory;
    private readonly string _pluginLogPath;
    private readonly object _gate = new();
    private readonly List<LoadedPluginInfo> _plugins = [];
    private readonly List<PluginInstance> _instances = [];
    private readonly Dictionary<string, PluginEntry> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HostUserInteraction _user = new();
    private readonly BrowserProfileService _profiles;
    private Task? _shutdown;
    private Task? _loadTask;
    /// <summary>Stops a running load when the app closes (ShutdownAsync).</summary>
    private readonly CancellationTokenSource _loadStop = new();
    /// <summary>Set once shutdown has taken its list of instances; a later one is disposed where it is made.</summary>
    private bool _instancesClosed;

    public event Action? PluginsChanged;

    /// <param name="pluginStorageDirectory">Parent of every plugin's data directory (one folder per plugin id).</param>
    /// <param name="pluginsDirectory">Folder scanned for plugins; defaults to Plugins next to the exe.</param>
    /// <param name="profilesDirectory">Root of the host-owned browser profiles; defaults to Profiles next to the plugin data.</param>
    public PluginService(
        IAppLogger logger,
        string pluginStorageDirectory,
        string? pluginsDirectory = null,
        string? profilesDirectory = null)
    {
        _logger = logger;
        PluginsDirectory = pluginsDirectory ?? ResolvePluginsDirectory();
        _pluginStorageDirectory = pluginStorageDirectory;
        var appData = Path.GetDirectoryName(pluginStorageDirectory) ?? pluginStorageDirectory;
        _pluginLogPath = Path.Combine(appData, AppFiles.PluginsLog);
        profilesDirectory ??= Path.Combine(appData, "Profiles");
        _profiles = new BrowserProfileService(
            profilesDirectory,
            Path.Combine(profilesDirectory, BrowserProfileService.ChoicesFileName),
            Log);
    }

    /// <summary>Folder scanned for plugins: Plugins\&lt;name&gt;\plugin.json next to the exe.</summary>
    public string PluginsDirectory { get; }

    /// <summary>Everything loaded plugins and built-ins offer the app.</summary>
    public CapabilityRegistry Capabilities { get; } = new();

    /// <summary>The SDK version this app provides (major.minor).</summary>
    public static Version HostSdkVersion { get; } = ReadHostSdkVersion();

    /// <summary>Installed plugins, loaded or not. Built-ins are not listed: they cannot be updated or removed.</summary>
    public IReadOnlyList<LoadedPluginInfo> Plugins
    {
        get { lock (_gate) return [.. _plugins]; }
    }

    /// <summary>The input dialog plugins get through <see cref="IUserInteraction.RequestTextAsync"/>; set once the main window exists.</summary>
    public void SetTextDialog(Func<string, string, string?, CancellationToken, Task<string?>> requestText)
        => _user.SetTextDialog(requestText);

    /// <summary>A plugin's settings for the settings dialog, or null when it is not loaded or defines none.</summary>
    internal PluginSettingsStore? SettingsFor(string pluginId)
    {
        lock (_gate)
        {
            return _loaded.TryGetValue(pluginId, out var entry) && entry.Context.SettingsStore.Definitions.Count > 0
                ? entry.Context.SettingsStore
                : null;
        }
    }

    /// <summary>The buttons a plugin added to its settings dialog.</summary>
    public IReadOnlyList<PluginAction> ActionsFor(string pluginId)
    {
        lock (_gate)
            return _loaded.TryGetValue(pluginId, out var entry) ? entry.Context.Actions : [];
    }

    /// <summary>
    /// A loaded plugin's browser-profile slots for the settings dialog, with
    /// <see cref="BrowserProfileSlotState.SharedWith"/> as the display names of
    /// the other loaded plugins on the same profile. Empty when the plugin is
    /// not loaded or declares no slots.
    /// </summary>
    internal IReadOnlyList<BrowserProfileSlotState> BrowserProfilesFor(string pluginId)
    {
        Dictionary<string, string> loadedNames;
        lock (_gate)
        {
            if (!_loaded.ContainsKey(pluginId)) return [];
            loadedNames = _plugins
                .Where(p => p.Status == PluginStatus.Loaded && _loaded.ContainsKey(p.Id))
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        }

        return _profiles.SlotsFor(pluginId)
            .Select(state => state with
            {
                SharedWith = state.SharedWith
                    .Where(loadedNames.ContainsKey)
                    .Select(id => loadedNames[id])
                    .Order(StringComparer.CurrentCulture)
                    .ToList(),
            })
            .ToList();
    }

    /// <summary>
    /// Gives a loaded plugin's slot its own browser profile, or returns it to
    /// the shared one. Saved at once; the plugin may already hold a lease, so
    /// the app tells the user to restart for it to take effect.
    /// </summary>
    internal void SetBrowserProfileSeparate(string pluginId, string slot, bool separate)
        => _profiles.SetSeparate(pluginId, slot, separate);

    /// <summary>How long the settings dialog waits for a plugin to report a slot's sign-in.</summary>
    internal static TimeSpan AccountStatusTimeout => KoikatsuSceneGallery.Helpers.AppTiming.PluginAccountStatusTimeout;

    /// <summary>Longest account name the dialog shows; a plugin's text is display-only.</summary>
    private const int MaxAccountDisplayNameLength = 100;

    /// <summary>
    /// The browser-profile slots of a plugin that report their sign-in through
    /// <see cref="IAccountStatus"/> (SDK 2.1). Empty for a plugin without it.
    /// </summary>
    internal IReadOnlyList<string> AccountStatusSlotsFor(string pluginId)
    {
        var slots = new List<string>();
        foreach (var reporter in Capabilities.ForPlugin<IAccountStatus>(pluginId))
        {
            var slot = ReadSlot(pluginId, reporter);
            if (!string.IsNullOrEmpty(slot) && !slots.Contains(slot, StringComparer.OrdinalIgnoreCase))
                slots.Add(slot);
        }
        return slots;
    }

    /// <inheritdoc cref="GetAccountStatusAsync(string, string, TimeSpan, CancellationToken)"/>
    internal Task<AccountStatus?> GetAccountStatusAsync(string pluginId, string slot, CancellationToken ct)
        => GetAccountStatusAsync(pluginId, slot, AccountStatusTimeout, ct);

    /// <summary>
    /// Asks a plugin's <see cref="IAccountStatus"/> for <paramref name="slot"/>
    /// whether it is signed in. Null when the plugin reports nothing for that
    /// slot. A plugin that throws, returns nothing or does not answer within
    /// <paramref name="timeout"/> yields <see cref="AccountSignInState.Unknown"/>;
    /// the failure is logged by exception type only, since a sign-in check can
    /// carry account details in its message. Throws
    /// <see cref="OperationCanceledException"/> only when <paramref name="ct"/>
    /// is cancelled (the dialog closed).
    /// </summary>
    internal async Task<AccountStatus?> GetAccountStatusAsync(string pluginId, string slot, TimeSpan timeout, CancellationToken ct)
    {
        var reporter = Capabilities.ForPlugin<IAccountStatus>(pluginId)
            .FirstOrDefault(candidate => string.Equals(ReadSlot(pluginId, candidate), slot, StringComparison.OrdinalIgnoreCase));
        if (reporter is null) return null;

        ct.ThrowIfCancellationRequested();
        // The plugin's token is not linked to ct and has no timer: it is
        // cancelled only below, inside a guard, so a callback the plugin
        // registers on it can never throw into the caller's Cancel() or onto
        // a timer thread.
        var deadline = new CancellationTokenSource();
        // On the thread pool, so a plugin that blocks before its first await
        // cannot freeze the dialog; the deadline below then still applies.
        var call = Task.Run(() => reporter.GetStatusAsync(deadline.Token), CancellationToken.None);
        try
        {
            var status = await call.WaitAsync(timeout, ct).ConfigureAwait(false);
            if (status is null || !Enum.IsDefined(status.State))
                return new AccountStatus(AccountSignInState.Unknown);
            return status with { DisplayName = CleanDisplayName(status.DisplayName) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !call.IsCompleted)
        {
            throw;
        }
        catch (TimeoutException) when (!call.IsCompleted)
        {
            Log(pluginId, $"account status for slot '{slot}' did not answer within {timeout.TotalSeconds:0.#} seconds");
            return new AccountStatus(AccountSignInState.Unknown);
        }
        catch (Exception ex)
        {
            Log(pluginId, $"account status for slot '{slot}' failed: {ex.GetType().FullName}");
            return new AccountStatus(AccountSignInState.Unknown);
        }
        finally
        {
            if (call.IsCompleted)
            {
                deadline.Dispose();
            }
            else
            {
                // Abandoned: stop the plugin's work, observe a late fault so it
                // is not reported as unobserved, and release the deadline then.
                try { deadline.Cancel(); }
                catch (Exception ex) { Log(pluginId, $"account status cancellation callback failed: {(ex.InnerException ?? ex).GetType().FullName}"); }
                _ = call.ContinueWith(
                    t => { _ = t.Exception; deadline.Dispose(); },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    /// <summary>A reporter's <see cref="IAccountStatus.Slot"/>, or null when reading it throws.</summary>
    private string? ReadSlot(string pluginId, IAccountStatus reporter)
    {
        try
        {
            return reporter.Slot;
        }
        catch (Exception ex)
        {
            Log(pluginId, $"account status slot could not be read: {ex.GetType().FullName}");
            return null;
        }
    }

    private static string? CleanDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = new string(name.Trim().Where(c => !char.IsControl(c)).ToArray());
        if (trimmed.Length == 0) return null;
        return trimmed.Length <= MaxAccountDisplayNameLength ? trimmed : trimmed[..MaxAccountDisplayNameLength] + "…";
    }

    /// <summary>
    /// Registers a capability that ships with the app (e.g. the local-folder
    /// source), under every capability interface it implements. Built-ins sort
    /// after installed plugins and lose a ProviderId clash to them.
    /// </summary>
    public void RegisterBuiltIn(string ownerId, object capability)
    {
        ArgumentNullException.ThrowIfNull(capability);
        var registrations = CapabilityRegistry.CapabilityTypesFor(capability.GetType())
            .Select(type => new CapabilityRegistration(type, capability))
            .ToList();
        foreach (var problem in Capabilities.Commit(ownerId, builtIn: true, registrations))
            Log(ownerId, problem);
        Log(ownerId, "registered built-in");
    }

    /// <summary>
    /// Loads every installed plugin, off the UI thread. Once: later calls return the same
    /// task. Plugins load and initialize side by side (a few at a time), so one slow
    /// plugin no longer holds up the next; what they register is still committed in id
    /// order (Ordinal), as before, so provider clashes and the order of capabilities and
    /// of the plugin list do not change (startup performance phase 2).
    /// </summary>
    /// <param name="language">BCP-47 tag of the UI language, handed to plugins as <see cref="IPluginContext.Language"/>.</param>
    /// <param name="cancellationToken">The app closing: no further plugin is started.</param>
    public Task LoadAsync(string language, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loadTask is not null) return _loadTask;
            // Closing before the plugins were ever loaded: there is nothing to load for.
            if (_shutdown is not null) return _loadTask = Task.CompletedTask;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _loadStop.Token);
            return _loadTask = Task.Run(async () =>
            {
                try { await LoadCoreAsync(language, linked.Token).ConfigureAwait(false); }
                finally { linked.Dispose(); }
            }, CancellationToken.None);
        }
    }

    /// <summary>The plugin load, or a finished task before <see cref="LoadAsync"/> was called.</summary>
    public Task Loading
    {
        get { lock (_gate) return _loadTask ?? Task.CompletedTask; }
    }

    /// <summary>How many plugins load at once: enough to overlap their waits, few enough not to crowd start-up.</summary>
    internal static int LoadParallelism => Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    /// <summary>One plugin to load, or one already known to fail, in commit order.</summary>
    private sealed record LoadJob(PluginCandidate Candidate, PluginManifestFile? Manifest, LoadedPluginInfo? KnownFailure);

    /// <summary>A plugin made and initialized, its capabilities not yet committed.</summary>
    private sealed record PreparedPlugin(LoadedPluginInfo? Failure, PluginInstance? Instance, PluginContext? Context);

    private async Task LoadCoreAsync(string language, CancellationToken ct)
    {
        // As before: no Plugins folder, nothing loaded and nothing to announce.
        if (!Directory.Exists(PluginsDirectory)) return;
        try
        {

            var core = CoreLoader.Load(PluginsDirectory, ex => _logger.LogError("Plugins.Core", ex, PluginsDirectory));
            if (core.Version is not null)
                Log("host", $"SceneGallery.PluginCore {core.Version.ToString(2)} loaded");

            IReadOnlyList<PluginCandidate> candidates;
            try
            {
                candidates = PluginCatalog.Discover(PluginsDirectory);
            }
            catch (Exception ex)
            {
                _logger.LogError("Plugins.Discover", ex, PluginsDirectory);
                return;
            }

            foreach (var candidate in candidates.Where(c => c.Manifest is null))
                AddInfo(new LoadedPluginInfo(candidate.DisplayName, candidate.DisplayName, "?", PluginStatus.Failed, candidate.Problem, candidate.Location));

            // Duplicates and SDK/Core checks first, in id order, exactly as before; only
            // what passes is loaded, and every job is committed in this same order.
            var jobs = new List<LoadJob>();
            var seen = new Dictionary<string, PluginCandidate>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates.Where(c => c.Manifest is not null).OrderBy(c => c.Manifest!.Id, StringComparer.Ordinal))
            {
                var manifest = candidate.Manifest!;
                if (seen.TryGetValue(manifest.Id, out var first))
                {
                    jobs.Add(new LoadJob(candidate, manifest, Failed(candidate, $"Another plugin with id '{manifest.Id}' is installed in {first.Location}; remove one of them.")));
                    continue;
                }
                seen.Add(manifest.Id, candidate);

                var problem = CheckSdk(manifest.RequiredSdk, HostSdkVersion) ?? CoreLoader.Check(manifest.RequiredCore, core);
                jobs.Add(new LoadJob(candidate, manifest, problem is null ? null : Failed(candidate, problem)));
            }

            try
            {
                await OrderedParallel.RunAsync(
                    jobs,
                    LoadParallelism,
                    (job, token) => job.KnownFailure is { } failure
                        ? Task.FromResult(new PreparedPlugin(failure, null, null))
                        : PrepareOneAsync(job.Candidate, job.Manifest!, language, token),
                    CommitOne,
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log("host", "plugin loading stopped: the app is closing");
            }
        }
        finally
        {
            PluginsChanged?.Invoke();
        }
    }

    /// <summary>Creates and initializes one plugin; no capability is committed here.</summary>
    private async Task<PreparedPlugin> PrepareOneAsync(PluginCandidate candidate, PluginManifestFile manifest, string language, CancellationToken ct)
    {
        IPlugin plugin;
        try
        {
            var assemblyPath = candidate.AssemblyPath!;
            var loadContext = new PluginLoadContext(assemblyPath);
            var assembly = loadContext.LoadFromAssemblyPath(assemblyPath);
            var type = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (type is null)
                return new(Failed(candidate, $"Entry type {manifest.EntryType} named in plugin.json is not in {manifest.Assembly}."), null, null);
            if (!typeof(IPlugin).IsAssignableFrom(type) || type.IsAbstract)
            {
                // A type may *look* like IPlugin but fail the cast when a stray
                // copy of the contracts DLL got loaded into the plugin's context.
                var lookalike = type.GetInterfaces().Any(i => i.FullName == typeof(IPlugin).FullName);
                return new(Failed(candidate, lookalike
                    ? "Plugin implements IPlugin from a different SceneGallery.PluginSdk.dll — delete the duplicate SceneGallery.PluginSdk.dll from the plugin's folder."
                    : $"{manifest.EntryType} is not a concrete IPlugin implementation."), null, null);
            }
            plugin = (IPlugin)Activator.CreateInstance(type)!;
        }
        catch (Exception ex)
        {
            CrashLog(manifest.Id, ex);
            return new(Failed(candidate, ex is TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message), null, null);
        }

        var stopping = new CancellationTokenSource();
        var instance = new PluginInstance(manifest.Id, plugin, stopping);
        bool closing;
        lock (_gate)
        {
            // Disposed at shutdown whatever happens next, unless shutdown has already
            // taken its list: then this one is disposed here, and not initialized.
            closing = _instancesClosed;
            if (!closing) _instances.Add(instance);
        }
        if (closing || ct.IsCancellationRequested)
        {
            if (closing)
            {
                PluginLifecycle.ShutdownAsync([instance], PluginLifecycle.ShutdownTimeout, CrashLog)
                    .Observe(_logger, $"Plugin:{manifest.Id}.LateDispose");
            }
            return new(Failed(candidate, "Not loaded: the app was closing."), null, null);
        }

        PluginContext context;
        try
        {
            var storage = PrepareStorage(manifest);
            var settings = new PluginSettingsStore(storage, message => Log(manifest.Id, message));
            _profiles.RegisterSlots(manifest.Id, storage, manifest.BrowserProfiles);
            context = new PluginContext(
                manifest.ToSdkManifest(),
                storage,
                language,
                new PluginLog(message => Log(manifest.Id, message), ex => CrashLog(manifest.Id, ex)),
                settings,
                _user,
                _profiles.For(manifest.Id),
                stopping.Token);
        }
        catch (Exception ex)
        {
            CrashLog(manifest.Id, ex);
            return new(Failed(candidate, ex.Message), null, null);
        }

        var error = await PluginLifecycle.InitializeAsync(
            plugin, context, PluginLifecycle.InitializeTimeout, ex => CrashLog(manifest.Id, ex)).ConfigureAwait(false);
        if (error is not null)
        {
            Log(manifest.Id, error);
            return new(Failed(candidate, error), null, null);
        }
        return new(null, instance, context);
    }

    /// <summary>Registers one prepared plugin and adds its row to the list; called in id order, never concurrently.</summary>
    private void CommitOne(LoadJob job, PreparedPlugin prepared)
    {
        if (prepared.Failure is { } failure || prepared.Instance is not { } instance || prepared.Context is not { } context)
        {
            AddInfo(prepared.Failure ?? Failed(job.Candidate, "Not loaded."));
            return;
        }

        var manifest = job.Manifest!;
        var refused = Capabilities.Commit(manifest.Id, builtIn: false, context.Seal());
        foreach (var problem in refused)
            Log(manifest.Id, problem);

        lock (_gate) _loaded[manifest.Id] = new PluginEntry(instance, context);
        Log(manifest.Id, $"loaded v{manifest.Version}");
        AddInfo(new LoadedPluginInfo(
            manifest.Id, manifest.Name, manifest.Version, PluginStatus.Loaded,
            refused.Count > 0 ? string.Join(Environment.NewLine, refused) : null,
            job.Candidate.AssemblyPath!, manifest.Description, manifest.UpdateUrl));
    }

    /// <summary>
    /// The plugin's data directory, <c>&lt;storage&gt;\&lt;id&gt;</c>. The first
    /// time, a 1.x directory named in legacyStorageNames is moved there; if
    /// that move fails the old directory is used this session, so no setting
    /// or cache is lost.
    /// </summary>
    private string PrepareStorage(PluginManifestFile manifest)
    {
        var target = Path.Combine(_pluginStorageDirectory, manifest.Id);
        if (!Directory.Exists(target))
        {
            foreach (var legacyName in manifest.LegacyStorageNames)
            {
                var legacy = Path.Combine(_pluginStorageDirectory, Sanitize(legacyName));
                if (string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(legacy))
                    continue;
                try
                {
                    Directory.Move(legacy, target);
                    Log(manifest.Id, $"Moved data directory '{Path.GetFileName(legacy)}' to '{manifest.Id}'.");
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log(manifest.Id, $"Could not move data directory '{Path.GetFileName(legacy)}' to '{manifest.Id}' ({ex.Message}); using it where it is this session.");
                    return legacy;
                }
            }
        }
        else
        {
            foreach (var legacyName in manifest.LegacyStorageNames)
            {
                var legacy = Path.Combine(_pluginStorageDirectory, Sanitize(legacyName));
                if (!string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                    Log(manifest.Id, $"Data directory '{manifest.Id}' already exists; '{Path.GetFileName(legacy)}' was left as it is.");
            }
        }

        Directory.CreateDirectory(target);
        return target;
    }

    /// <summary>Null when a plugin built for <paramref name="required"/> runs on this app, otherwise why not.</summary>
    internal static string? CheckSdk(Version required, Version host)
    {
        if (required.Major < host.Major)
            return $"This plugin was built for SDK {required.ToString(2)}, which this version of the app no longer loads. Install the plugin's update for SDK {host.Major}.";
        if (required.Major > host.Major || required.Minor > host.Minor)
            return $"This plugin needs SDK {required.ToString(2)}; this version of the app provides SDK {host.ToString(2)}. Update the app.";
        return null;
    }

    private static Version ReadHostSdkVersion()
    {
        var assembly = typeof(IPlugin).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && Version.TryParse(informational.Split('+', '-')[0], out var version))
            return new Version(version.Major, version.Minor);
        var fallback = assembly.GetName().Version ?? new Version(0, 0);
        return new Version(fallback.Major, fallback.Minor);
    }

    internal void ApplyUpdateInfo(IReadOnlyDictionary<string, PluginUpdateInfo> updatesById)
    {
        var changed = false;
        lock (_gate)
        {
            for (var i = 0; i < _plugins.Count; i++)
            {
                if (updatesById.TryGetValue(_plugins[i].Id, out var info) && info.Version is not null)
                {
                    _plugins[i] = _plugins[i] with
                    {
                        AvailableVersion = info.Version,
                        AvailableDownloadUrl = info.DownloadUrl,
                        Changelog = info.Changelog,
                    };
                    changed = true;
                }
            }
        }

        if (changed)
            PluginsChanged?.Invoke();
    }

    /// <summary>
    /// Stops and disposes every plugin the host created, in parallel, within
    /// <see cref="PluginLifecycle.ShutdownTimeout"/>. A load still running is told to
    /// stop and waited for (bounded: initialization has its own deadline), so a plugin
    /// it was still bringing up is disposed too, never left behind. Safe to call more
    /// than once; later calls return the same task.
    /// </summary>
    public Task ShutdownAsync()
    {
        lock (_gate)
            // Started outside the lock: cancelling the load runs its callbacks inline.
            return _shutdown ??= Task.Run(ShutdownCoreAsync);
    }

    /// <summary>How long shutdown waits for a running load: one initialization deadline, and a little.</summary>
    private static readonly TimeSpan LoadStopWait = PluginLifecycle.InitializeTimeout + TimeSpan.FromSeconds(2);

    private async Task ShutdownCoreAsync()
    {
        Task? load;
        lock (_gate) load = _loadTask;
        try { _loadStop.Cancel(); }
        catch (AggregateException ex) { _logger.LogError("Plugins.StopLoad", ex); }

        if (load is not null)
        {
            try
            {
                await load.WaitAsync(LoadStopWait).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Log("host", $"plugin loading did not stop within {LoadStopWait.TotalSeconds:0} seconds; a plugin it still brings up is disposed when it does");
            }
            catch (Exception ex)
            {
                _logger.LogError("Plugins.Load", ex);
            }
        }

        IReadOnlyList<PluginInstance> instances;
        lock (_gate)
        {
            _instancesClosed = true;
            instances = [.. _instances];
        }
        if (instances.Count == 0) return;
        var unfinished = await PluginLifecycle.ShutdownAsync(
            instances, PluginLifecycle.ShutdownTimeout, CrashLog).ConfigureAwait(false);
        foreach (var id in unfinished)
            Log(id, $"did not finish disposing within {PluginLifecycle.ShutdownTimeout.TotalSeconds:0} seconds; its cleanup was left running");
    }

    private void AddInfo(LoadedPluginInfo info)
    {
        lock (_gate) _plugins.Add(info);
    }

    private static LoadedPluginInfo Failed(PluginCandidate candidate, string error)
        => new(
            candidate.Manifest?.Id ?? candidate.DisplayName,
            candidate.Manifest?.Name ?? candidate.DisplayName,
            candidate.Manifest?.Version ?? "?",
            PluginStatus.Failed,
            error,
            candidate.AssemblyPath ?? candidate.Location,
            candidate.Manifest?.Description,
            candidate.Manifest?.UpdateUrl);

    private string ResolvePluginsDirectory()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var primary = Path.Combine(baseDir, AppFiles.PluginsFolder);
        if (HasPluginContent(primary)) return primary;

        // Packaged dev launches (VS F5 / dotnet run) execute from the AppX
        // layout subfolder of the build output, where the MSIX tooling creates
        // an *empty* Plugins folder; the dev plugin copy lands in the build
        // output itself — so prefer whichever candidate actually has content.
        if (string.Equals(Path.GetFileName(baseDir), "AppX", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(baseDir) is { } parent)
        {
            var sibling = Path.Combine(parent, AppFiles.PluginsFolder);
            if (HasPluginContent(sibling)) return sibling;
        }
        return primary;
    }

    private bool HasPluginContent(string pluginsDir)
    {
        try
        {
            if (!Directory.Exists(pluginsDir)) return false;
            return Directory.EnumerateDirectories(pluginsDir)
                       .Any(dir => Directory.EnumerateFiles(dir, "*.dll").Any())
                   || Directory.EnumerateFiles(pluginsDir, "*.dll").Any();
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins.Discover", ex, pluginsDir);
            return false;
        }
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }

    private void CrashLog(string pluginId, Exception ex)
        => _logger.LogError($"Plugin:{pluginId}", ex);

    private static readonly object LogGate = new();

    private void Log(string source, string message)
    {
        // Same best-effort contract as CrashLog: logging must never throw.
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {message}{Environment.NewLine}";
            lock (LogGate)
                File.AppendAllText(_pluginLogPath, line);
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugin.Log", ex, source);
        }
    }
}
