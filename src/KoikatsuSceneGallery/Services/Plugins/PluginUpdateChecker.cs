using System.Text.Json;
using SceneGallery.PluginSdk;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

internal sealed class PluginUpdateChecker
{
    private readonly IAppLogger _logger;

    public PluginUpdateChecker(IAppLogger logger) => _logger = logger;
    private static readonly HttpClient Http = new()
    {
        Timeout = AppTiming.PluginUpdateTimeout,
        DefaultRequestHeaders = { { "User-Agent", "SceneGallery-PluginUpdater/1.0" } },
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public async Task<Dictionary<string, PluginUpdateInfo>> CheckUpdatesAsync(
        IReadOnlyList<LoadedPluginInfo> plugins,
        IReadOnlyList<IUpdateSource> updateSources,
        CancellationToken ct)
    {
        var candidates = plugins
            .Where(p => p.Status == PluginStatus.Loaded && p.UpdateUrl is { Length: > 0 })
            .ToList();

        if (candidates.Count == 0)
            return [];

        var tasks = candidates.Select(p => CheckOneAsync(p, updateSources, ct));
        var pairs = await Task.WhenAll(tasks).ConfigureAwait(false);
        return pairs
            .Where(p => p.Info is not null)
            .ToDictionary(p => p.Id, p => p.Info!);
    }

    private async Task<(string Id, PluginUpdateInfo? Info)> CheckOneAsync(
        LoadedPluginInfo plugin,
        IReadOnlyList<IUpdateSource> updateSources,
        CancellationToken ct)
    {
        try
        {
            var request = new PluginUpdateRequest(plugin.Name, plugin.Version, plugin.UpdateUrl!);
            foreach (var source in updateSources)
            {
                if (!source.CanCheck(request))
                    continue;

                var result = await source.CheckAsync(request, ct).ConfigureAwait(false);
                if (result is not null && IsNewer(result.Version, plugin.Version))
                {
                    return (plugin.Id, new PluginUpdateInfo
                    {
                        Version = result.Version,
                        DownloadUrl = result.DownloadUrl,
                        Changelog = result.Changelog,
                    });
                }

                return (plugin.Id, null);
            }

            var json = await Http.GetStringAsync(plugin.UpdateUrl!, ct).ConfigureAwait(false);
            var info = JsonSerializer.Deserialize<PluginUpdateInfo>(json, JsonOptions);
            if (info?.Version is not null && IsNewer(info.Version, plugin.Version))
            {
                return (plugin.Id, info);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (plugin.Id, null);
        }
        catch (Exception ex) { _logger.LogError("PluginUpdate.Check", ex, plugin.UpdateUrl); }
        return (plugin.Id, null);
    }

    private static bool IsNewer(string remoteVersion, string localVersion)
        => Version.TryParse(NormalizeVersion(remoteVersion), out var remote)
           && Version.TryParse(NormalizeVersion(localVersion), out var local)
           && remote > local;

    private static string NormalizeVersion(string version)
    {
        version = version.Trim();
        if (version.StartsWith('v') || version.StartsWith('V'))
            version = version[1..];
        return version;
    }
}
