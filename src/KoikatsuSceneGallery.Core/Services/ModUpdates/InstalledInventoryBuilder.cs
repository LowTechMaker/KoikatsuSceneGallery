namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Gathers everything installed in the configured game folders into one <see cref="InstalledInventory"/>:
/// BepInEx plugins and patchers (enabled and disabled) from each folder, and every zipmod that has a
/// manifest from the scanned snapshots.
/// </summary>
public static class InstalledInventoryBuilder
{
    public static InstalledInventory Build(
        IReadOnlyList<(ModGame Game, string GameFolder)> games,
        IReadOnlyList<InstalledModSnapshot> zipmods,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(zipmods);

        var artifacts = new List<InstalledArtifact>();

        foreach (var (game, folder) in games)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(folder)) continue;
            foreach (var plugin in BepInExPluginCatalog.List(folder, ct))
            {
                ct.ThrowIfCancellationRequested();
                var path = plugin.Enabled
                    ? plugin.EnabledPath
                    : Path.ChangeExtension(plugin.EnabledPath, PluginToggle.DisabledExtension);
                artifacts.Add(new InstalledArtifact(
                    ArtifactKind.Plugin,
                    game,
                    path,
                    plugin.FileName,
                    plugin.Guid,
                    plugin.Version,
                    plugin.Name,
                    plugin.Enabled));
            }
        }

        foreach (var snapshot in zipmods)
        {
            foreach (var file in snapshot.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (file.Manifest is not { } manifest) continue;
                artifacts.Add(new InstalledArtifact(
                    ArtifactKind.Zipmod,
                    snapshot.Game,
                    file.Path,
                    Path.GetFileName(file.Path),
                    manifest.Guid,
                    manifest.Version,
                    manifest.Name,
                    Enabled: true));
            }
        }

        return new InstalledInventory(artifacts);
    }
}
