using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.ViewModels;

/// <summary>
/// Zipmods dropped with the cards: staging, planning what installing would do, the
/// "install" checkboxes, and installing the checked ones. It owns the mod rows; the review
/// list, counters and import report stay in <see cref="ImportViewModel"/> through the events.
/// </summary>
internal sealed class ImportModsViewModel
{
    private readonly ModInstallService _modInstallService;
    private readonly IAppLogger _logger;
    private readonly Func<string, string?> _archiveNameOf;
    private readonly IBackgroundActivityCenter _activities;
    private readonly Func<InstalledModService?>? _getInstalledModService;
    private readonly List<ModReviewItem> _mods = [];
    private CancellationTokenSource? _planCts;

    public ImportModsViewModel(
        SettingsService settingsService,
        IAppLogger logger,
        Func<string, string?> archiveNameOf,
        IBackgroundActivityCenter? activities = null,
        Func<InstalledModService?>? getInstalledModService = null)
    {
        _logger = logger;
        _archiveNameOf = archiveNameOf;
        _activities = activities ?? NullBackgroundActivityCenter.Instance;
        _getInstalledModService = getInstalledModService;
        _modInstallService = new ModInstallService(settingsService.LoadConfigAsync, logger,
            () => _getInstalledModService?.Invoke());
    }

    public IReadOnlyList<ModReviewItem> Items => _mods;

    public int InstallableCount => _mods.Count(mod => mod.Install && mod.CanInstall);

    /// <summary>The mod rows changed: the owner republishes them to the review workspace.</summary>
    public event Action? ModsChanged;

    /// <summary>A mod's checkbox changed: the owner refreshes the review selection only.</summary>
    public event Action? SelectionChanged;

    /// <summary>A plan was recomputed: the owner only needs to re-read the derived texts.</summary>
    public event Action? StatusChanged;

    public async Task StageAsync(IReadOnlyList<string> filePaths)
    {
        var paths = filePaths
            .Where(ZipmodManifestReader.HasModExtension)
            .Where(path => _mods.All(mod => !string.Equals(mod.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0) return;

        var cts = ReplacePlanCts();
        var ct = cts.Token;
        IReadOnlyList<ModInstallCandidate> candidates;
        using (var activity = _activities.Begin("import-mods-plan", Text("Activity_ModPlan"), CancelPlan))
        {
            try { candidates = await _modInstallService.ReadCandidatesAsync(paths, ct); }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Import.Mods.Read", ex);
                return;
            }
        }

        // A .zip without a manifest that got here is not a mod (packs were unpacked before).
        var added = candidates.Where(candidate => candidate.Manifest is not null)
            .Select(candidate => new ModReviewItem(candidate, _archiveNameOf(candidate.SourcePath)))
            .ToList();
        if (added.Count == 0) return;
        foreach (var mod in added)
        {
            mod.PropertyChanged += OnModPropertyChanged;
            _mods.Add(mod);
        }
        ModsChanged?.Invoke();
        await PlanAsync();
    }

    /// <summary>Works out, for every mod in the list, what installing it would do. Reading the mods folders can take a moment.</summary>
    private async Task PlanAsync()
    {
        if (_mods.Count == 0) return;
        var mods = _mods.ToList();
        var cts = ReplacePlanCts();
        var ct = cts.Token;
        using var activity = _activities.Begin("import-mods-plan", Text("Activity_ModPlan"), CancelPlan);
        try
        {
            var targets = await _modInstallService.GetTargetsAsync();
            ct.ThrowIfCancellationRequested();
            if (targets.Count == 0)
            {
                foreach (var mod in mods)
                    mod.ApplyPlan([], Text("Import_Mods_Status_NoGame"), Text("Import_Mods_NoGameBody"));
                StatusChanged?.Invoke();
                return;
            }

            var steps = await _modInstallService.PlanAsync(mods.Select(mod => mod.Candidate).ToList(), targets, ct);
            foreach (var mod in mods)
            {
                var own = steps.Where(step => ReferenceEquals(step.Candidate, mod.Candidate)).ToList();
                mod.ApplyPlan(own, DescribeSteps(own), DescribeCopies(own));
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.Mods.Plan", ex);
            foreach (var mod in mods.Where(mod => mod.IsChecking))
                mod.ApplyPlan([], Text("Import_Mods_Status_CheckFailed"), ex.Message);
        }
        StatusChanged?.Invoke();
    }

    public void Remove(ModReviewItem mod)
    {
        if (!_mods.Remove(mod)) return;
        mod.PropertyChanged -= OnModPropertyChanged;
        ModsChanged?.Invoke();
    }

    /// <summary>The Mods header's box: install every installable mod, or none.</summary>
    public void ToggleAll()
    {
        var installable = _mods.Where(mod => mod.CanInstall).ToList();
        var install = !installable.All(mod => mod.Install);
        foreach (var mod in installable) mod.Install = install;
    }

    public void Clear()
    {
        CancelPlan();
        foreach (var mod in _mods) mod.PropertyChanged -= OnModPropertyChanged;
        _mods.Clear();
        ModsChanged?.Invoke();
    }

    public async Task<(int Installed, List<string> Failures)> InstallCheckedAsync()
    {
        var chosen = _mods.Where(mod => mod.Install && mod.CanInstall).ToList();
        var steps = chosen.SelectMany(mod => mod.StepsToRun).ToList();
        if (steps.Count == 0) return (0, []);

        using var cts = new CancellationTokenSource();
        var completed = new List<ModInstallOutcome>();
        void CancelInstall()
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        using var activity = _activities.Begin(
            "import-mods-install",
            Text("Activity_ModInstall"),
            CancelInstall,
            $"0 / {steps.Count}",
            0.0);

        IReadOnlyList<ModInstallOutcome> outcomes;
        try
        {
            outcomes = await _modInstallService.InstallAsync(
                steps,
                cts.Token,
                (done, total, outcome) =>
                {
                    lock (completed) completed.Add(outcome);
                    activity.Report(
                        $"{done} / {total} · {outcome.Step.Candidate.FileName}",
                        total > 0 ? (double)done / total : null);
                });
        }
        catch (OperationCanceledException)
        {
            lock (completed) outcomes = [.. completed];
        }
        catch (Exception ex)
        {
            _logger.LogError("Import.Mods.Install", ex);
            return (0, [ex.Message]);
        }

        // What the details pane calls missing is read from the mods folders: look again now they changed.
        if (outcomes.Any(outcome => outcome.Succeeded))
            _getInstalledModService?.Invoke()?.RescanAsync().Observe(_logger, "Mods.Rescan");

        var failures = outcomes.Where(outcome => !outcome.Succeeded)
            .Select(outcome => $"{outcome.Step.Candidate.FileName}: {outcome.Error}").ToList();
        var attemptedSteps = outcomes.Select(outcome => outcome.Step).ToHashSet(ReferenceEqualityComparer.Instance);
        var failedSteps = outcomes.Where(outcome => !outcome.Succeeded)
            .Select(outcome => outcome.Step).ToHashSet(ReferenceEqualityComparer.Instance);
        // Installed mods leave the list; a mod with any failed or unattempted copy stays, so it can be tried again.
        foreach (var mod in chosen.Where(mod => mod.StepsToRun.Any()
            && mod.StepsToRun.All(step => attemptedSteps.Contains(step) && !failedSteps.Contains(step))))
        {
            mod.PropertyChanged -= OnModPropertyChanged;
            _mods.Remove(mod);
        }
        ModsChanged?.Invoke();
        return (outcomes.Count(outcome => outcome.Succeeded), failures);
    }

    private CancellationTokenSource ReplacePlanCts()
    {
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _planCts, next);
        if (previous is not null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            previous.Dispose();
        }
        return next;
    }

    private void CancelPlan()
    {
        var previous = Interlocked.Exchange(ref _planCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    public Task<Func<string, bool>> GetInstalledNameLookupAsync(CancellationToken ct)
        => _modInstallService.GetInstalledNameLookupAsync(ct);

    private void OnModPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModReviewItem.Install) or nameof(ModReviewItem.CanInstall))
            SelectionChanged?.Invoke();
    }

    private static string Text(string key) => UiText.Get(key);

    private static string GameName(ModGame? game) => game is { } g ? Text($"Import_Mods_Game_{g}") : string.Empty;

    private static string ActionText(ModInstallStep step) => step.Action switch
    {
        ModInstallAction.Install => Text("Import_Mods_Action_Install"),
        ModInstallAction.Update => string.Format(Text("Import_Mods_Action_Update"), step.ExistingCopy?.Manifest.Version ?? "?"),
        ModInstallAction.AlreadyInstalled => Text("Import_Mods_Action_AlreadyInstalled"),
        ModInstallAction.NewerInstalled => string.Format(Text("Import_Mods_Action_NewerInstalled"), step.ExistingCopy?.Manifest.Version ?? "?"),
        ModInstallAction.NotForThisGame => Text("Import_Mods_Action_NotForThisGame"),
        ModInstallAction.SupersededInBatch => Text("Import_Mods_Action_Superseded"),
        _ => Text("Import_Mods_Action_NotAMod"),
    };

    // "Koikatsu: new · Sunshine: already installed"
    private static string DescribeSteps(IReadOnlyList<ModInstallStep> steps)
        => string.Join("  ·  ", steps.Select(step => step.Game is null
            ? ActionText(step)
            : UiText.Format("Format_LabelValue", GameName(step.Game), ActionText(step))));

    private static string DescribeCopies(IReadOnlyList<ModInstallStep> steps)
        => string.Join("\\n", steps.SelectMany(step => step.OlderCopies.Select(copy => string.Format(
            Text(step.ToBackUp.Contains(copy) ? "Import_Mods_Detail_BackUp" : "Import_Mods_Detail_KeptOld"),
            copy.Manifest.Version ?? "?", copy.Path))).Distinct());
}
