using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.ModUpdates;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>How the updates list is grouped (stored by name in the settings).</summary>
public enum ModUpdateGrouping
{
    None,
    Owner,
    Repository,
    Kind,
    Date,
}

/// <summary>
/// One row of the updates list: a plugin or zipmod file with a newer version, or one of SceneGallery's
/// own plugins with a newer version (those are opened in the browser, not installed here).
/// </summary>
public sealed partial class ModUpdateRow : ObservableObject
{
    internal ModUpdateRow(ModUpdateCandidate candidate, string sourceName)
    {
        Candidate = candidate;
        var installed = candidate.Installed;
        var remote = candidate.Remote;
        Name = installed.Name ?? remote.Name ?? Path.GetFileNameWithoutExtension(installed.FileName);
        KindText = UiText.Get(installed.Kind == ArtifactKind.Plugin ? "ModUpdates_KindPlugin" : "ModUpdates_KindZipmod");
        Versions = UiText.Format("ModUpdates_RowVersions", installed.Version ?? "?", remote.Version);
        FileName = installed.FileName;
        IgnoreKey = ModUpdateIgnoreKey.Of(candidate);

        var origin = remote.Origin;
        OwnerKey = origin?.Owner ?? sourceName;
        RepositoryKey = origin is null ? sourceName
            : origin.Release is null
                ? (origin.Repository.Length == 0 ? origin.Owner : origin.Owner + " › " + origin.Repository)
                : origin.Owner + "/" + origin.Repository;
        PublishedAt = origin?.PublishedAt;
        PageUrl = TryHttpUri(origin?.PageUrl);

        Origin = Join(" · ",
            RepositoryKey,
            origin?.Release,
            PublishedAt is { } published ? UiText.Format("ModUpdates_Published", published.LocalDateTime.ToString("d")) : null);
        Detail = Join(" · ",
            UiText.Format("ModUpdates_Supports", SupportText(remote)),
            UiText.Format("ModUpdates_InstalledIn", GameName(installed.Game)),
            origin?.Container);
    }

    internal ModUpdateRow(AppPluginUpdate update)
    {
        AppPlugin = update;
        Name = update.Name;
        KindText = UiText.Get("ModUpdates_KindAppPlugin");
        Versions = UiText.Format("ModUpdates_RowVersions", update.CurrentVersion, update.NewVersion);
        FileName = update.Id;
        IgnoreKey = ModUpdateIgnoreKey.OfAppPlugin(update.Id);
        OwnerKey = "SceneGallery";
        RepositoryKey = "SceneGallery";
        PageUrl = TryHttpUri(update.DownloadUrl);
        Origin = KindText;
        Detail = update.Changelog is { Length: > 0 } changelog ? FirstLine(changelog) : string.Empty;
    }

    internal ModUpdateCandidate? Candidate { get; }
    internal AppPluginUpdate? AppPlugin { get; }
    public string Name { get; }
    public string KindText { get; }
    public string Versions { get; }
    public string FileName { get; }
    public string IgnoreKey { get; }

    public ModUpdateIgnoreEntry ToIgnoreEntry()
        => new(IgnoreKey, Name, KindText, HasDistinctFileName ? FileName : (HasDetail ? Detail : null));
    /// <summary>Shown alongside the name when the DLL/zipmod filename differs from the display name (helps distinguish duplicate-name plugins).</summary>
    public bool HasDistinctFileName => !string.IsNullOrWhiteSpace(FileName) && !FileName.Equals(Name, StringComparison.OrdinalIgnoreCase);
    /// <summary>Where the new version comes from: repository (or web folder), release, publish date.</summary>
    public string Origin { get; }
    /// <summary>Which games and game programs it is for, which game it is installed in, and the file it ships in.</summary>
    public string Detail { get; }
    public bool HasDetail => Detail.Length > 0;
    public Uri? PageUrl { get; }
    public bool HasPageUrl => PageUrl is not null;
    internal string OwnerKey { get; }
    internal string RepositoryKey { get; }
    internal DateTimeOffset? PublishedAt { get; }

    /// <summary>A plugin or zipmod file this page can install; an app plugin is opened in the browser instead.</summary>
    public bool IsInstallable => Candidate is not null;
    public bool IsAppPlugin => AppPlugin is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    public partial bool IsInstalling { get; set; }

    public bool CanInstall => IsInstallable && !IsInstalling;

    private static string SupportText(RemoteArtifact remote)
    {
        if (remote.Processes is { Count: > 0 } processes)
            return string.Join(UiText.Get("ModUpdates_ListSeparator"), processes.Select(process => ProcessName(process, remote.Game)).Distinct());
        if (remote.Game is { } game) return GameName(game);
        if (remote.SupportedGames is { Count: > 0 } games)
            return string.Join(UiText.Get("ModUpdates_ListSeparator"), games.Distinct().Select(GameName));
        return UiText.Get("ModUpdates_SupportAny");
    }

    /// <summary>The program names plugins declare with <c>[BepInProcess]</c>, as the games' names.</summary>
    private static string ProcessName(string process, ModGame? game)
    {
        var kk = GameName(ModGame.Koikatsu);
        var kks = GameName(ModGame.KoikatsuSunshine);
        return process.Trim() switch
        {
            "Koikatu" => kk,
            "Koikatsu Party" => kk + " Party",
            "KoikatuVR" or "Koikatsu Party VR" => kk + " VR",
            "KoikatsuSunshine" => kks,
            "KoikatsuSunshine_VR" => kks + " VR",
            // Both games' studio is CharaStudio.exe; the release asset tells which game it is for.
            "CharaStudio" => (game == ModGame.KoikatsuSunshine ? kks : kk) + " Studio",
            var other => other,
        };
    }

    private static string GameName(ModGame game)
        => UiText.Get(game == ModGame.Koikatsu ? "ModUpdates_GameKoikatsu" : "ModUpdates_GameSunshine");

    private static string Join(string separator, params string?[] parts)
        => string.Join(separator, parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static string FirstLine(string text)
    {
        var line = text.Trim().Split('\n', 2)[0].Trim();
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    private static Uri? TryHttpUri(string? text)
        => text is { Length: > 0 }
            && Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;

    internal bool MatchesFilter(string query)
        => Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Origin.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Detail.Contains(query, StringComparison.OrdinalIgnoreCase)
            || OwnerKey.Contains(query, StringComparison.OrdinalIgnoreCase)
            || RepositoryKey.Contains(query, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One group of the updates list, with its heading.</summary>
public sealed class ModUpdateGroup(string header, IEnumerable<ModUpdateRow> rows) : List<ModUpdateRow>(rows)
{
    public string Header { get; } = header;
}

/// <summary>One update source with what the last check said about it.</summary>
public sealed class ModUpdateSourceRow
{
    internal ModUpdateSourceRow(ModUpdateSource source, SourceFailure? failure, bool canMoveUp = false, bool canMoveDown = false)
    {
        Id = source.Id;
        Location = source.Location;
        IsBuiltIn = source.IsBuiltIn;
        Enabled = source.Enabled;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
        KindText = UiText.Get(source.Kind switch
        {
            ModUpdateSourceKind.GitHubOwner => "ModUpdates_SourceKindOwner",
            ModUpdateSourceKind.GitHubRepo => "ModUpdates_SourceKindRepo",
            _ => "ModUpdates_SourceKindWeb",
        });
        Problem = failure is null ? string.Empty : UiText.Format($"ModUpdates_Failure_{failure.Kind}", failure.Message);
    }

    public string Id { get; }
    public string Location { get; }
    public string KindText { get; }
    public bool IsBuiltIn { get; }
    public bool CanRemove => !IsBuiltIn;
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }
    public bool Enabled { get; }
    public string Problem { get; }
    public bool HasProblem => Problem.Length > 0;
}

/// <summary>
/// The plugin and zipmod updates page: what has a newer version, the sources, and the
/// check and install buttons. The work itself is <see cref="ModUpdateService"/>'s.
/// </summary>
public sealed partial class ModUpdatesViewModel : ObservableObject, IDisposable
{
    private readonly ModUpdateService _service;
    private readonly SettingsViewModel _settings;
    private readonly DispatcherQueue _dispatcher;
    private bool _attached;
    private bool _disposed;

    internal ModUpdatesViewModel(ModUpdateService service, SettingsViewModel settings, DispatcherQueue dispatcher)
    {
        _service = service;
        _settings = settings;
        _dispatcher = dispatcher;
    }

    public ObservableCollection<ModUpdateRow> Updates { get; } = [];
    /// <summary>Filtered view of <see cref="Updates"/> shown in the ungrouped list.</summary>
    public ObservableCollection<ModUpdateRow> VisibleUpdates { get; } = [];
    /// <summary>The same visible rows grouped by <see cref="Grouping"/>; empty when the list is not grouped.</summary>
    public ObservableCollection<ModUpdateGroup> Groups { get; } = [];
    public ObservableCollection<ModUpdateSourceRow> Sources { get; } = [];

    private string _filterQuery = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasUpdates { get; set; }

    [ObservableProperty]
    public partial bool HasVisibleUpdates { get; set; }

    [ObservableProperty]
    public partial bool IsFilterEmpty { get; set; }

    /// <summary>Some row can be installed here ("Update all" acts on those; app plugins are opened in the browser).</summary>
    [ObservableProperty]
    public partial bool HasInstallable { get; set; }

    public string FilterQuery
    {
        get => _filterQuery;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_filterQuery, normalized, StringComparison.Ordinal)) return;
            _filterQuery = normalized;
            ApplyFilterAndGroups();
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial string UpdatesTabText { get; set; } = UiText.Format("ModUpdates_TabUpdates", 0);

    /// <summary>Some enabled source failed on the last check; the updates tab shows a warning above the list.</summary>
    [ObservableProperty]
    public partial bool HasSourceProblems { get; set; }

    [ObservableProperty]
    public partial string SourceProblemSummary { get; set; } = string.Empty;

    /// <summary>A GitHub source hit the hourly limit, so the warning's button leads to the token.</summary>
    [ObservableProperty]
    public partial bool IsRateLimited { get; set; }

    [ObservableProperty]
    public partial string ProblemActionText { get; set; } = string.Empty;

    public bool HasGameFolder => _settings.KoikatsuGameFolder.Length > 0 || _settings.KoikatsuSunshineGameFolder.Length > 0;

    public bool AutoCheck
    {
        get => _settings.ModUpdateAutoCheck;
        set
        {
            if (_settings.ModUpdateAutoCheck == value) return;
            _settings.ModUpdateAutoCheck = value;
            OnPropertyChanged();
        }
    }

    public ModUpdateGrouping Grouping
    {
        get => Enum.TryParse<ModUpdateGrouping>(_settings.ModUpdateGrouping, out var grouping) ? grouping : ModUpdateGrouping.None;
        set
        {
            if (Grouping == value) return;
            _settings.ModUpdateGrouping = value.ToString();
            ApplyFilterAndGroups();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGrouped));
        }
    }

    public bool IsGrouped => Grouping != ModUpdateGrouping.None;

    /// <summary>Starts following the service; the page calls this when it is shown.</summary>
    public void Attach()
    {
        if (_attached || _disposed) return;
        _attached = true;
        _service.Changed += OnServiceChanged;
        _settings.ModUpdateSettingsChanged += OnServiceChanged;
        Refresh();
    }

    /// <summary>Stops following the service; the page calls this when it is left.</summary>
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _service.Changed -= OnServiceChanged;
        _settings.ModUpdateSettingsChanged -= OnServiceChanged;
    }

    public Task CheckAsync() => _service.CheckNowAsync();

    internal Task<IReadOnlyList<string>> DetectRunningGamesAsync(CancellationToken ct = default)
        => _service.DetectRunningGamesAsync(ct);

    /// <summary>The rows "Update all" installs.</summary>
    internal IReadOnlyList<ModUpdateRow> InstallableRows => [.. Updates.Where(row => row.IsInstallable)];

    /// <summary>Installs the given rows (every installable row when null). Returns what happened, for the page to report.</summary>
    internal async Task<ModUpdateInstallResult> InstallAsync(IReadOnlyList<ModUpdateRow>? rows)
    {
        var targets = (rows ?? InstallableRows).Where(row => row.Candidate is not null).ToList();
        foreach (var row in targets) row.IsInstalling = true;
        try
        {
            return await _service.InstallAsync([.. targets.Select(row => row.Candidate!)]);
        }
        finally
        {
            foreach (var row in targets) row.IsInstalling = false;
        }
    }

    /// <summary>Recognises what the user typed: a GitHub URL, <c>owner/repo</c>, an owner name, or a web folder.</summary>
    public bool AddSource(string text)
    {
        if (ParseSource(text) is not { } parsed) return false;
        return _settings.AddModUpdateSource(parsed.Kind, parsed.Location);
    }

    public void RemoveSource(string id) => _settings.RemoveModUpdateSource(id);

    public void IgnoreRow(ModUpdateRow row) => _settings.IgnoreModUpdate(row.ToIgnoreEntry());

    public void SetSourceEnabled(string id, bool enabled) => _settings.SetModUpdateSourceEnabled(id, enabled);

    internal static (ModUpdateSourceKind Kind, string Location)? ParseSource(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
            {
                var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length switch
                {
                    0 => null,
                    1 => (ModUpdateSourceKind.GitHubOwner, parts[0]),
                    _ => (ModUpdateSourceKind.GitHubRepo, parts[0] + "/" + TrimGitSuffix(parts[1])),
                };
            }
            var url = uri.GetLeftPart(UriPartial.Path);
            return (ModUpdateSourceKind.HttpDirectory, url.EndsWith('/') ? url : url + "/");
        }
        var pieces = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length is < 1 or > 2 || pieces.Any(piece => !IsGitHubName(piece))) return null;
        return pieces.Length == 1
            ? (ModUpdateSourceKind.GitHubOwner, pieces[0])
            : (ModUpdateSourceKind.GitHubRepo, pieces[0] + "/" + TrimGitSuffix(pieces[1]));
    }

    /// <summary>Splits rows into headed groups, groups in name order (dates newest first).</summary>
    internal static IReadOnlyList<ModUpdateGroup> GroupRows(IEnumerable<ModUpdateRow> rows, ModUpdateGrouping grouping)
    {
        if (grouping == ModUpdateGrouping.None) return [];
        var list = rows.ToList();
        if (grouping == ModUpdateGrouping.Date)
        {
            // Newest first; rows with no date (an old saved result, a web folder without dates) last.
            return [.. list
                .GroupBy(row => row.PublishedAt?.LocalDateTime.Date)
                .OrderByDescending(group => group.Key.HasValue)
                .ThenByDescending(group => group.Key)
                .Select(group => Group(
                    group.Key is { } day ? day.ToString("d") : UiText.Get("ModUpdates_DateUnknown"),
                    group))];
        }
        Func<ModUpdateRow, string> key = grouping switch
        {
            ModUpdateGrouping.Owner => row => row.OwnerKey,
            ModUpdateGrouping.Repository => row => row.RepositoryKey,
            _ => row => row.KindText,
        };
        return [.. list
            .GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => Group(group.Key, group))];
    }

    private static ModUpdateGroup Group(string name, IEnumerable<ModUpdateRow> rows)
    {
        var members = rows.ToList();
        return new ModUpdateGroup(UiText.Format("ModUpdates_GroupHeader", name, members.Count), members);
    }

    private static string TrimGitSuffix(string name)
        => name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static bool IsGitHubName(string name)
        => name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private void OnServiceChanged() => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed || !_attached) return;
        Refresh();
    });

    private void ApplyFilterAndGroups()
    {
        VisibleUpdates.Clear();
        var hasQuery = _filterQuery.Length > 0;
        foreach (var row in Updates)
        {
            if (!hasQuery || row.MatchesFilter(_filterQuery))
                VisibleUpdates.Add(row);
        }
        HasVisibleUpdates = VisibleUpdates.Count > 0;
        IsFilterEmpty = HasUpdates && !HasVisibleUpdates;

        Groups.Clear();
        foreach (var group in GroupRows(VisibleUpdates, Grouping)) Groups.Add(group);
    }

    private void Refresh()
    {
        IsBusy = _service.IsBusy;
        var result = _service.LastResult;
        var sources = _settings.GetModUpdateSources();
        var names = sources.ToDictionary(source => source.Id, source => source.Location);

        Updates.Clear();
        foreach (var update in _service.GetVisibleAppPluginUpdates())
            Updates.Add(new ModUpdateRow(update));
        foreach (var candidate in _service.GetVisibleCandidates())
            Updates.Add(new ModUpdateRow(candidate, names.GetValueOrDefault(candidate.Remote.SourceId, candidate.Remote.SourceId)));
        HasUpdates = Updates.Count > 0;
        HasInstallable = Updates.Any(row => row.IsInstallable);
        UpdatesTabText = UiText.Format("ModUpdates_TabUpdates", Updates.Count);
        ApplyFilterAndGroups();

        var failures = (result?.Sources ?? []).ToDictionary(scan => scan.SourceId, scan => scan.Failure);
        Sources.Clear();
        foreach (var source in sources)
            Sources.Add(new ModUpdateSourceRow(source, failures.GetValueOrDefault(source.Id)));

        // Only sources still switched on: a failure from one the user has since turned off is moot.
        var failing = sources.Where(source => source.Enabled && failures.GetValueOrDefault(source.Id) is not null).ToList();
        IsRateLimited = failing.Any(source => failures[source.Id]!.Kind == SourceFailureKind.RateLimited);
        var lines = Sources.Where(row => row.Enabled && row.HasProblem).Select(row => $"{row.Location}: {row.Problem}");
        if (IsRateLimited) lines = lines.Append(UiText.Get("ModUpdates_ProblemsRateLimitedHint"));
        SourceProblemSummary = string.Join(Environment.NewLine, lines);
        ProblemActionText = UiText.Get(IsRateLimited ? "ModUpdates_ActionSetToken" : "ModUpdates_ActionViewSources");
        HasSourceProblems = failing.Count > 0;

        Status = IsBusy ? UiText.Get("ModUpdates_StatusChecking")
            : !HasGameFolder ? UiText.Get("ModUpdates_StatusNoGameFolder")
            : result is null ? UiText.Get("ModUpdates_StatusNeverChecked")
            : Updates.Count == 0 ? UiText.Format("ModUpdates_StatusUpToDate", result.CheckedAt.LocalDateTime.ToString("g"))
            : UiText.Format("ModUpdates_StatusFound", Updates.Count, result.CheckedAt.LocalDateTime.ToString("g"));
        OnPropertyChanged(nameof(HasGameFolder));
        OnPropertyChanged(nameof(AutoCheck));
        OnPropertyChanged(nameof(Grouping));
        OnPropertyChanged(nameof(IsGrouped));
    }

    public void Dispose()
    {
        if (_disposed) return;
        Detach();
        _disposed = true;
    }
}
