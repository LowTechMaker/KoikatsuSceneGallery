using CommunityToolkit.Mvvm.Input;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Services;

public sealed class AuthorSourceCoordinator
{
    private readonly LocalSourceRegistry _localSourceRegistry;
    private readonly AuthorInfoService _authorInfoService;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly GalleryViewModel _galleryViewModel;
    private readonly CharacterGalleryViewModel _characterGalleryViewModel;
    private readonly CoordinateGalleryViewModel _coordinateGalleryViewModel;
    private Task? _warmupTask;
    private bool _hasEnsuredLoaded;
    private bool _initialized;

    public AuthorSourceCoordinator(
        LocalSourceRegistry localSourceRegistry,
        AuthorInfoService authorInfoService,
        SettingsViewModel settingsViewModel,
        GalleryViewModel galleryViewModel,
        CharacterGalleryViewModel characterGalleryViewModel,
        CoordinateGalleryViewModel coordinateGalleryViewModel)
    {
        _localSourceRegistry = localSourceRegistry;
        _authorInfoService = authorInfoService;
        _settingsViewModel = settingsViewModel;
        _galleryViewModel = galleryViewModel;
        _characterGalleryViewModel = characterGalleryViewModel;
        _coordinateGalleryViewModel = coordinateGalleryViewModel;
    }

    public void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        ApplyLibraryRoots();
        _authorInfoService.Attach(_galleryViewModel.Cards, AuthorCardKind.Scene);
        _authorInfoService.Attach(_characterGalleryViewModel.Cards, AuthorCardKind.Character);
        _authorInfoService.Attach(_coordinateGalleryViewModel.Cards, AuthorCardKind.Coordinate);
        _galleryViewModel.DeferExternalNotifications = _authorInfoService.DeferNotifications;
        _characterGalleryViewModel.DeferExternalNotifications = _authorInfoService.DeferNotifications;
        _coordinateGalleryViewModel.DeferExternalNotifications = _authorInfoService.DeferNotifications;
        _settingsViewModel.SceneFolderPathsChanged += OnFolderPathsChanged;
        _settingsViewModel.CharacterFolderPathsChanged += OnFolderPathsChanged;
        _settingsViewModel.CoordinateFolderPathsChanged += OnFolderPathsChanged;
        _authorInfoService.ProvidersChanged += OnProvidersChanged;
    }

    public void Refresh(bool reloadLoadedSources = false)
    {
        ApplyLibraryRoots();
        _authorInfoService.RebuildAssignments(
            _galleryViewModel.Cards,
            _characterGalleryViewModel.Cards,
            _coordinateGalleryViewModel.Cards);
        if (!_authorInfoService.IsAvailable)
            return;

        _hasEnsuredLoaded = true;
        _warmupTask = LoadAsync(reloadLoadedSources);
    }

    public Task EnsureLoadedAsync()
    {
        if (!_authorInfoService.IsAvailable)
            return Task.CompletedTask;

        // AuthorsPage is cached, but OnNavigatedTo still runs whenever the
        // user returns from an author detail. Retrying an empty gallery on
        // every return can synchronously start a folder scan on the UI thread
        // and makes Back visibly stall. Folder changes explicitly call
        // Refresh, so one warmup per current configuration is sufficient.
        if (_hasEnsuredLoaded)
            return _warmupTask ?? Task.CompletedTask;

        _hasEnsuredLoaded = true;
        _warmupTask = LoadAsync();
        return _warmupTask;
    }

    /// <summary>
    /// The start-up warm-up, one library per step (startup performance phase 2): what
    /// the old first <see cref="EnsureLoadedAsync"/> did at second 0 for all three at
    /// once. Each loads its library only when it is empty and not loading (a page the
    /// user opened first may have), and none marks the warm-up as done, so the Authors
    /// page still asks for what is missing at once when opened before the steps ran.
    /// The scenes come first: they have a card cache and feed the launcher and home.
    /// </summary>
    public Task WarmUpScenesAsync()
        => WarmUp(_galleryViewModel.Cards.Count, _galleryViewModel.IsLoading, _galleryViewModel.LoadCardsCommand);

    /// <inheritdoc cref="WarmUpScenesAsync"/>
    public Task WarmUpCharactersAsync()
        => _authorInfoService.IsAvailable
            ? WarmUp(_characterGalleryViewModel.Cards.Count, _characterGalleryViewModel.IsLoading, _characterGalleryViewModel.LoadCardsCommand)
            : Task.CompletedTask;

    /// <inheritdoc cref="WarmUpScenesAsync"/>
    public Task WarmUpCoordinatesAsync()
        => _authorInfoService.IsAvailable
            ? WarmUp(_coordinateGalleryViewModel.Cards.Count, _coordinateGalleryViewModel.IsLoading, _coordinateGalleryViewModel.LoadCardsCommand)
            : Task.CompletedTask;

    private static Task WarmUp(int cardCount, bool isLoading, IAsyncRelayCommand command)
    {
        var tasks = new List<Task>(1);
        AwaitOrLoad(tasks, cardCount, isLoading, command, forceReload: false);
        return tasks.Count > 0 ? tasks[0] : Task.CompletedTask;
    }

    /// <summary>
    /// Rescans each gallery whose file count no longer matches its folders,
    /// and reports whether any did. Authors are counted from the galleries,
    /// so a gallery left short by a cancelled load hides an author's cards.
    /// </summary>
    public async Task<bool> ReloadChangedGalleriesAsync()
    {
        var reloaded = await Task.WhenAll(
            _galleryViewModel.ReloadIfFileCountChangedAsync(),
            _characterGalleryViewModel.ReloadIfFileCountChangedAsync(),
            _coordinateGalleryViewModel.ReloadIfFileCountChangedAsync());
        return reloaded.Any(static r => r);
    }

    private void OnFolderPathsChanged() => Refresh(reloadLoadedSources: true);

    private void OnProvidersChanged()
    {
        ApplyLibraryRoots();
        _authorInfoService.RebuildAssignments(
            _galleryViewModel.Cards,
            _characterGalleryViewModel.Cards,
            _coordinateGalleryViewModel.Cards);
    }

    private void ApplyLibraryRoots()
    {
        string[] roots =
            [.. _settingsViewModel.FolderPaths,
             .. _settingsViewModel.CharacterFolderPaths,
             .. _settingsViewModel.CoordinateFolderPaths];

        _authorInfoService.UpdateRoots(roots);

        // Local sources are resolved from the same roots. The rescan is
        // fire-and-forget: until it lands, a local card still shows the name
        // encoded in its folder, which the description only refines.
        _localSourceRegistry.UpdateConfiguration(
            roots,
            _settingsViewModel.ImportSubfolder,
            _settingsViewModel.LocalFolderName);
        _localSourceRegistry.BeginRescan();
    }

    private async Task LoadAsync(bool forceReload = false)
    {
        var loadTasks = new List<Task>(3);
        AwaitOrLoad(loadTasks, _galleryViewModel.Cards.Count, _galleryViewModel.IsLoading, _galleryViewModel.LoadCardsCommand, forceReload);
        AwaitOrLoad(loadTasks, _characterGalleryViewModel.Cards.Count, _characterGalleryViewModel.IsLoading, _characterGalleryViewModel.LoadCardsCommand, forceReload);
        AwaitOrLoad(loadTasks, _coordinateGalleryViewModel.Cards.Count, _coordinateGalleryViewModel.IsLoading, _coordinateGalleryViewModel.LoadCardsCommand, forceReload);

        if (loadTasks.Count > 0)
            await Task.WhenAll(loadTasks);
    }

    private static void AwaitOrLoad(
        List<Task> tasks,
        int cardCount,
        bool isLoading,
        IAsyncRelayCommand command,
        bool forceReload)
    {
        if (!forceReload && cardCount > 0) return;
        if (isLoading)
            tasks.Add(command.ExecutionTask ?? Task.CompletedTask);
        else
            tasks.Add(command.ExecuteAsync(null));
    }
}
