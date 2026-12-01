using System.Diagnostics;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services.Plugins;

/// <summary>
/// What one plugin sees of the host. Registrations are collected here and
/// handed to the <see cref="CapabilityRegistry"/> only after
/// <see cref="IPlugin.InitializeAsync"/> succeeded, so a plugin that fails or
/// times out leaves nothing behind.
/// </summary>
internal sealed class PluginContext(
    PluginManifest manifest,
    string storageDirectory,
    string language,
    IPluginLog log,
    PluginSettingsStore settings,
    IUserInteraction user,
    IBrowserProfiles browser,
    CancellationToken stopping) : IPluginContext
{
    private readonly object _gate = new();
    private readonly List<CapabilityRegistration> _registrations = [];
    private readonly List<PluginAction> _actions = [];
    private bool _sealed;

    public PluginManifest Manifest { get; } = manifest;
    public string StorageDirectory { get; } = storageDirectory;
    public string Language { get; } = language;
    public IPluginLog Log { get; } = log;
    public IPluginSettings Settings => SettingsStore;
    public PluginSettingsStore SettingsStore { get; } = settings;
    public IUserInteraction User { get; } = user;
    public IBrowserProfiles Browser { get; } = browser;
    public CancellationToken Stopping { get; } = stopping;

    public IReadOnlyList<PluginAction> Actions
    {
        get { lock (_gate) return [.. _actions]; }
    }

    public void Register<T>(T capability) where T : class, IPluginCapability
    {
        ArgumentNullException.ThrowIfNull(capability);
        lock (_gate)
        {
            ThrowIfSealed();
            foreach (var type in CapabilityRegistry.CapabilityTypesFor(typeof(T)))
                _registrations.Add(new CapabilityRegistration(type, capability));
        }
    }

    public void AddAction(PluginAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            ThrowIfSealed();
            if (_actions.Any(a => a.Key == action.Key))
                throw new ArgumentException($"Action '{action.Key}' was added twice.", nameof(action));
            _actions.Add(action);
        }
    }

    /// <summary>Ends initialization; returns what was registered. Later calls to Register/AddAction/Define throw.</summary>
    public IReadOnlyList<CapabilityRegistration> Seal()
    {
        SettingsStore.Seal();
        lock (_gate)
        {
            _sealed = true;
            return [.. _registrations];
        }
    }

    private void ThrowIfSealed()
    {
        if (_sealed)
            throw new InvalidOperationException("Capabilities and actions can only be registered during InitializeAsync.");
    }
}

/// <summary>Plugin log lines, prefixed with the plugin id by the writer. Never throws.</summary>
internal sealed class PluginLog(Action<string> write, Action<Exception> crashLog) : IPluginLog
{
    public void Info(string message) => write(message);

    public void Warn(string message) => write("WARN " + message);

    public void Error(string message, Exception? exception = null)
    {
        write(exception is null ? "ERROR " + message : $"ERROR {message}: {exception.GetType().Name}: {exception.Message}");
        if (exception is not null)
        {
            try { crashLog(exception); }
            catch { /* logging never throws into the plugin */ }
        }
    }
}

/// <summary>
/// The app's side of <see cref="IUserInteraction"/>. The input dialog is
/// available once the main window exists; before that, requests answer null
/// as the contract allows.
/// </summary>
internal sealed class HostUserInteraction : IUserInteraction
{
    private volatile Func<string, string, string?, CancellationToken, Task<string?>>? _requestText;

    public void SetTextDialog(Func<string, string, string?, CancellationToken, Task<string?>> requestText)
        => _requestText = requestText;

    public Task<string?> RequestTextAsync(string title, string message, string? placeholder, CancellationToken ct)
        => _requestText?.Invoke(title, message, placeholder, ct) ?? Task.FromResult<string?>(null);

    /// <summary>Web addresses (http/https) and existing files or folders only.</summary>
    public Task OpenAsync(string pathOrUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUrl);
        var isWeb = Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        if (!isWeb && !File.Exists(pathOrUrl) && !Directory.Exists(pathOrUrl))
            throw new ArgumentException($"'{pathOrUrl}' is neither a web address nor an existing file or folder.", nameof(pathOrUrl));

        using var _ = Process.Start(new ProcessStartInfo(isWeb ? uri!.AbsoluteUri : pathOrUrl) { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
