using System.Text.RegularExpressions;

namespace KoikatsuSceneGallery.Services;

/// <summary>How much an install has been played, kept in <c>launcher.json</c>.</summary>
public sealed record PlayStats
{
    public long TotalSeconds { get; init; }
    public int Sessions { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }

    /// <summary>Sessions shorter than this (a crash at the title, a mis-click) do not count.</summary>
    public static readonly TimeSpan MinimumSession = TimeSpan.FromSeconds(30);

    public PlayStats Add(DateTimeOffset started, DateTimeOffset ended)
    {
        var length = ended - started;
        if (length < MinimumSession) return this with { LastPlayed = ended };
        return this with
        {
            TotalSeconds = TotalSeconds + (long)length.TotalSeconds,
            Sessions = Sessions + 1,
            LastPlayed = ended,
        };
    }
}

/// <summary>What one run of the game made: files saved in UserData while it ran.</summary>
public sealed record SessionOutput(int Scenes, int Characters, int Screenshots, int Outfits, IReadOnlyList<string> Newest)
{
    public int Total => Scenes + Characters + Screenshots + Outfits;

    private static readonly string[] Images = ["*.png", "*.jpg"];

    /// <summary>
    /// Counts the cards and pictures written under the install's UserData since
    /// <paramref name="sinceUtc"/>; <see cref="Newest"/> holds the latest few, newest first.
    /// </summary>
    public static SessionOutput Collect(string gameFolder, DateTime sinceUtc, int newest = 6)
    {
        var userData = Path.Combine(gameFolder, "UserData");
        var found = new List<(string Path, DateTime When)>();
        int Count(params string[] folders)
        {
            var count = 0;
            foreach (var folder in folders)
            {
                var path = Path.Combine(userData, folder);
                if (!Directory.Exists(path)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var pattern in Images)
                {
                    foreach (var file in new DirectoryInfo(path).EnumerateFiles(pattern, options))
                    {
                        // A little slack for file systems that round times.
                        if (file.LastWriteTimeUtc < sinceUtc.AddSeconds(-2)) continue;
                        count++;
                        found.Add((file.FullName, file.LastWriteTimeUtc));
                    }
                }
            }
            return count;
        }

        var scenes = Count(Path.Combine("Studio", "scene"));
        var characters = Count(Path.Combine("chara", "female"), Path.Combine("chara", "male"));
        var screenshots = Count("cap");
        var outfits = Count("coordinate");
        return new SessionOutput(
            scenes,
            characters,
            screenshots,
            outfits,
            [.. found.OrderByDescending(file => file.When).Take(newest).Select(file => file.Path)]);
    }
}

public enum GameLogLevel
{
    Fatal,
    Error,
    Warning,
}

/// <summary>One error or warning from the BepInEx log, with the line after it when that is a stack frame.</summary>
public sealed record LogIssue(GameLogLevel Level, string Source, string Message, string? Detail);

/// <summary>
/// The errors in <c>BepInEx/LogOutput.log</c> after a run (user request: tell me why
/// it crashed without digging through the log): how many, which plugins they come
/// from, the first few, and the log's last lines.
/// </summary>
public sealed partial record LogSummary(
    int Fatals,
    int Errors,
    int Warnings,
    IReadOnlyList<(string Source, int Count)> TopSources,
    IReadOnlyList<LogIssue> Issues,
    IReadOnlyList<string> Tail)
{
    public static string LogPath(string gameFolder) => Path.Combine(gameFolder, "BepInEx", "LogOutput.log");

    public bool HasProblems => Fatals + Errors > 0;

    /// <summary>Null when there is no log (BepInEx missing or never ran).</summary>
    public static LogSummary? Read(string gameFolder, int maxIssues = 8, int tailLines = 20)
    {
        var path = LogPath(gameFolder);
        if (!File.Exists(path)) return null;
        // The game may still hold it open.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return Parse(lines, maxIssues, tailLines);
    }

    public static LogSummary Parse(IReadOnlyList<string> lines, int maxIssues = 8, int tailLines = 20)
    {
        int fatals = 0, errors = 0, warnings = 0;
        var bySource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<LogIssue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < lines.Count; i++)
        {
            var match = LogLine().Match(lines[i]);
            if (!match.Success) continue;
            var level = match.Groups["level"].Value switch
            {
                "Fatal" => GameLogLevel.Fatal,
                "Error" => GameLogLevel.Error,
                "Warning" => GameLogLevel.Warning,
                _ => (GameLogLevel?)null,
            };
            if (level is null) continue;
            var source = match.Groups["source"].Value.Trim();
            var message = match.Groups["message"].Value.Trim();
            switch (level)
            {
                case GameLogLevel.Fatal: fatals++; break;
                case GameLogLevel.Error: errors++; break;
                default: warnings++; continue;
            }
            bySource[source] = bySource.GetValueOrDefault(source) + 1;
            // The same error repeating (once a frame, often) is listed once.
            if (issues.Count < maxIssues && seen.Add(source + "\u0001" + message))
            {
                var next = i + 1 < lines.Count && !LogLine().IsMatch(lines[i + 1]) ? lines[i + 1].Trim() : null;
                issues.Add(new LogIssue(level.Value, source, message, string.IsNullOrEmpty(next) ? null : next));
            }
        }

        return new LogSummary(
            fatals,
            errors,
            warnings,
            [.. bySource.OrderByDescending(pair => pair.Value).Take(5).Select(pair => (pair.Key, pair.Value))],
            issues,
            [.. lines.Skip(Math.Max(0, lines.Count - tailLines))]);
    }

    [GeneratedRegex(@"^\[(?<level>Fatal|Error|Warning|Message|Info|Debug)\s*:\s*(?<source>[^\]]*)\]\s?(?<message>.*)$")]
    private static partial Regex LogLine();
}

/// <summary>One finished run of a game the launcher started.</summary>
public sealed record SessionReport(
    string InstallId,
    string InstallName,
    LaunchTarget Target,
    DateTimeOffset Started,
    DateTimeOffset Ended,
    int? ExitCode,
    SessionOutput Output,
    LogSummary? Log)
{
    public TimeSpan Length => Ended - Started;

    /// <summary>
    /// Ended badly: a non-zero exit code or a fatal line in the log. Unity games often
    /// exit with 0 even when they fall over, so the log is the better witness.
    /// </summary>
    public bool Crashed => ExitCode is { } code && code != 0 || Log is { Fatals: > 0 };
}
