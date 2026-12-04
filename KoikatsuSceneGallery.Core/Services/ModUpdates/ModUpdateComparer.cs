namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Matches an installed file with the remote copies of it and keeps the newest: same <see cref="ArtifactKind"/>
/// and GUID (case-insensitive), the remote's game must fit the installed game (a zipmod's manifest games
/// must include it too), and the remote version must be strictly newer than the installed one.
/// </summary>
public static class ModUpdateComparer
{
    /// <summary>A <see cref="RemoteArtifact"/> paired with the games its file is for, when it named none.</summary>
    public static IReadOnlyList<ModUpdateCandidate> Compare(
        InstalledInventory inventory, IEnumerable<SourceScanResult> sources)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(sources);

        // Keep source order for the tie-break (built-in source first, then the order they were given in).
        var ordered = sources.ToList();
        var sourceRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
            sourceRank.TryAdd(ordered[i].SourceId, i);
        var builtInRank = sourceRank.GetValueOrDefault(ModUpdateSource.BuiltInId, int.MaxValue);

        var candidates = new List<ModUpdateCandidate>();
        var remotes = ordered.SelectMany(result => result.Artifacts).ToList();

        // One candidate per (game, kind, guid): two installed copies of the same mod (e.g. v1.0 and v1.2)
        // must not each yield a candidate, or installing both would leave two updated copies behind.
        // The newest installed copy is the one the candidate targets; older duplicates are left for the
        // user to clean up (removing files under their control is not this engine's call).
        var groups = inventory.Artifacts
            .Where(a => a.Guid is { Length: > 0 })
            .GroupBy(a => (a.Game, a.Kind, Guid: a.Guid!.ToUpperInvariant()));

        foreach (var group in groups)
        {
            var installed = group
                .OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
                .Aggregate<InstalledArtifact, InstalledArtifact?>(null,
                    (bestCopy, a) => bestCopy is null || ModVersion.Compare(a.Version, bestCopy.Version) > 0 ? a : bestCopy)!;

            RemoteArtifact? best = null;
            var bestRank = int.MaxValue;
            var bestBuiltIn = false;

            foreach (var remote in remotes)
            {
                if (remote.Kind != installed.Kind) continue;
                if (!string.Equals(remote.Guid, installed.Guid, StringComparison.OrdinalIgnoreCase)) continue;
                if (!FitsGame(remote, installed.Game)) continue;
                if (ModVersion.Compare(remote.Version, installed.Version) <= 0) continue;

                var rank = sourceRank.GetValueOrDefault(remote.SourceId, int.MaxValue);
                var isBuiltIn = string.Equals(remote.SourceId, ModUpdateSource.BuiltInId, StringComparison.OrdinalIgnoreCase);

                if (best is null)
                {
                    best = remote;
                    bestRank = rank;
                    bestBuiltIn = isBuiltIn;
                    continue;
                }

                var comparison = ModVersion.Compare(remote.Version, best.Version);
                var better = comparison > 0
                             || (comparison == 0 && ((isBuiltIn && !bestBuiltIn) || (isBuiltIn == bestBuiltIn && rank < bestRank)));
                if (better)
                {
                    best = remote;
                    bestRank = rank;
                    bestBuiltIn = isBuiltIn;
                }
            }

            if (best is not null) candidates.Add(new ModUpdateCandidate(installed, best));
        }

        return Order(candidates);
    }

    private static bool FitsGame(RemoteArtifact remote, ModGame game)
    {
        if (remote.Game is { } named) return named == game;
        // A generic (game-less) zipmod still has its manifest's own games to honour.
        if (remote.Kind == ArtifactKind.Zipmod && remote.SupportedGames is { Count: > 0 } games)
            return games.Contains(game);
        return true;
    }

    private static List<ModUpdateCandidate> Order(IEnumerable<ModUpdateCandidate> candidates)
        => [.. candidates
            .OrderBy(c => c.Installed.Game)
            .ThenBy(c => c.Installed.Kind)
            .ThenBy(c => c.Installed.Name ?? c.Installed.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Installed.Path, StringComparer.OrdinalIgnoreCase)];
}
