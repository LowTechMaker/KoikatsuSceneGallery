namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Well-known operation strings written to the usage log (<see cref="Models.UsageRecord.Operation"/>)
/// and classifiers for grouping usage by origin surface.
/// </summary>
public static class UsageOperations
{
    public const string StudioUsed = "Studio.Used";
    public const string CardStateRecent = "CardState.Recent";

    /// <summary>Whether the operation was recorded by the CharaStudio companion plugin.</summary>
    public static bool IsStudio(string? operation)
        => !string.IsNullOrEmpty(operation)
           && operation.StartsWith("Studio.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the record was synthesized from legacy <c>CardState.LastUsedAt</c> data.</summary>
    public static bool IsLegacyCardState(string? operation)
        => string.Equals(operation, CardStateRecent, StringComparison.OrdinalIgnoreCase);
}
