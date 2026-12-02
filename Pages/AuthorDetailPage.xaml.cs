using KoikatsuSceneGallery.Controls;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace KoikatsuSceneGallery.Pages;

public sealed partial class AuthorDetailPage : Page
{
    public AuthorDetailViewModel ViewModel { get; } = new(
        () => App.Services.GetService<AuthorPostService>(),
        App.Services.GetRequiredService<GalleryViewModel>(),
        App.Services.GetRequiredService<CharacterGalleryViewModel>(),
        App.Services.GetRequiredService<CoordinateGalleryViewModel>(),
        App.Services.GetRequiredService<IAppLogger>());

    private const double SceneImageRatio = 135.0 / 240.0;
    private const double CharaImageRatio = 352.0 / 252.0;
    private const double PostImageRatio = 3.0 / 4.0;
    private const double CardMargin = 4;
    private const double CardInset = 4 + 1;
    private const double CellOverheadW = CardMargin * 2;
    private const double ContentInsetW = (CardMargin + CardInset) * 2;
    private const double FilenameReserve = 30;
    private const double DesiredWidth = 240;
    private const double PostDesiredWidth = 160;
    private const double PostItemSpacing = 8;
    private const int OverviewTabIndex = 0;
    private const int ScenesTabIndex = 1;
    private const int CharactersTabIndex = 2;
    private const int CoordinatesTabIndex = 3;
    private const int PostsTabIndex = 4;

    private CancellationTokenSource? _postsCts;
    private AuthorDetailNavigationParameter? _navigationParameter;
    private readonly HashSet<SceneCard> _requestedSceneThumbnails = [];
    private readonly HashSet<CharacterCard> _requestedCharacterThumbnails = [];
    private readonly HashSet<CoordinateCard> _requestedCoordinateThumbnails = [];

    private GridView ScenesGrid => ScenesBrowser.ItemsGrid;
    private GridView CharactersGrid => CharactersBrowser.ItemsGrid;
    private GridView CoordinatesGrid => CoordinatesBrowser.ItemsGrid;
    private bool _browsersInitialized;
    private bool _isNavigatedTo;
    private bool _syncingTabSelection;
    private int _selectedTabIndex = OverviewTabIndex;
    private LibraryBrowser? _activeBrowser;

    public bool IsLocalDropTarget => ViewModel.IsLocalSource;

    private void InitializeBrowsers()
    {
        if (_browsersInitialized) return;
        _browsersInitialized = true;
        // The tabs above already say 場景 / 角色 / 服裝.
        ScenesBrowser.ShowKindHeading = false;
        CharactersBrowser.ShowKindHeading = false;
        CoordinatesBrowser.ShowKindHeading = false;
        ScenesBrowser.Initialize(LibraryKind.Scenes, ViewModel.Scenes, ViewModel.Author?.Name);
        CharactersBrowser.Initialize(LibraryKind.Characters, ViewModel.Characters, ViewModel.Author?.Name);
        CoordinatesBrowser.Initialize(LibraryKind.Coordinates, ViewModel.Coordinates, ViewModel.Author?.Name);
        foreach (var (browser, index) in new[] { (ScenesBrowser, ScenesTabIndex), (CharactersBrowser, CharactersTabIndex), (CoordinatesBrowser, CoordinatesTabIndex) })
        {
            if (_navigationParameter?.BrowserStates.TryGetValue(index, out var saved) == true) browser.RestoreState(saved);
            browser.OpeningDetail += () => SetRestoreSelectedTabOnBack(index);
            browser.Loaded += (_, _) =>
            {
                if (_isNavigatedTo && _selectedTabIndex == index)
                {
                    _activeBrowser = browser;
                    browser.Activate(Frame);
                }
            };
            browser.Unloaded += (_, _) => browser.Deactivate();
        }
    }

    public AuthorDetailPage()
    {
        InitializeComponent();
        BackNavigation.EscapeGoesBack(this);
        // This page is parameterized by author. Reusing one required cache entry
        // for every author lets controls retain visual state from the previous
        // author, so keep the visual tree scoped to one navigation entry.
        NavigationCacheMode = NavigationCacheMode.Disabled;
        TabSelectorBar.Loaded += (_, _) => SyncTabSelectorSelection();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        UpdateTabLabels();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigatedTo = true;
        if (TryGetNavigationParameter(e.Parameter, out var navigationParameter))
        {
            var restoringSameAuthor = e.NavigationMode == NavigationMode.Back
                && ViewModel.Author?.Key == navigationParameter.Summary.Display.Key;
            _navigationParameter = navigationParameter;
            if (!restoringSameAuthor)
            {
                ViewModel.Load(navigationParameter.Summary);
                UpdateTabPresence();
                SelectTab(ViewModel.ShowOverviewTab ? OverviewTabIndex : FirstPresentTabIndex());
                RequestOverviewThumbnails();
            }
            else
            {
                UpdateTabPresence();
            }
            InitializeBrowsers();
            RestoreSelectedTab(e.NavigationMode);
            if (ViewModel.CanLoadPosts
                && (!restoringSameAuthor
                    || (ViewModel.Posts.Count == 0 && ViewModel.UnassignedImages.Count == 0))
                && App.Services.GetService<AuthorPostService>() is { } postService)
            {
                _postsCts = new CancellationTokenSource();
                ViewModel.LoadPostsAsync(postService, _postsCts.Token)
                    .Observe(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.LoadPosts");
            }
            ReloadChangedGalleries();
        }



        DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.SetOverviewPreviewWidth(OverviewContent.ActualWidth);
            RequestOverviewThumbnails();

        });
    }

    /// <summary>
    /// The cards above come from the galleries, which can be short of their
    /// folders when a load was cancelled. Posts are read from disk directly, so
    /// the gap shows up as a post whose card has no tab.
    /// </summary>
    private void ReloadChangedGalleries()
    {
        var author = ViewModel.Author?.Key;
        UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.FileCountCheck", async () =>
        {
            var reloaded = await App.Services.GetRequiredService<AuthorSourceCoordinator>()
                .ReloadChangedGalleriesAsync();
            if (!reloaded || !_isNavigatedTo || ViewModel.Author?.Key != author)
                return;

            ViewModel.RefreshCards();
            UpdateTabPresence();
            RequestOverviewThumbnails();
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _isNavigatedTo = false;
        _activeBrowser?.Deactivate();
        _activeBrowser = null;
        if (_navigationParameter is not null && _browsersInitialized)
            foreach (var (browser, index) in new[] { (ScenesBrowser, ScenesTabIndex), (CharactersBrowser, CharactersTabIndex), (CoordinatesBrowser, CoordinatesTabIndex) })
                _navigationParameter.BrowserStates[index] = browser.SaveState();
        ReleaseRequestedThumbnails();
        PageCancellation.Stop(ref _postsCts);
        ScenesGrid.SizeChanged -= Grid_SizeChanged;
        CharactersGrid.SizeChanged -= Grid_SizeChanged;
        CoordinatesGrid.SizeChanged -= Grid_SizeChanged;
    }

    private void Grid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is GridView grid)
            ApplyLayout(grid, grid == ScenesGrid ? SceneImageRatio : CharaImageRatio);
    }

    private void OverviewContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewModel.SetOverviewPreviewWidth(e.NewSize.Width);
        RequestOverviewThumbnails();
    }

    private void RequestOverviewThumbnails()
    {
        var scenes = App.Services.GetRequiredService<GalleryViewModel>();
        var characters = App.Services.GetRequiredService<CharacterGalleryViewModel>();
        var coordinates = App.Services.GetRequiredService<CoordinateGalleryViewModel>();
        scenes.ActivateThumbnailRequests();
        characters.ActivateThumbnailRequests();
        coordinates.ActivateThumbnailRequests();

        foreach (var card in ViewModel.ScenePreviews)
            RequestThumbnail(card);
        foreach (var card in ViewModel.CharacterPreviews)
            RequestThumbnail(card);
        foreach (var card in ViewModel.CoordinatePreviews)
            RequestThumbnail(card);
    }

    private void ScenesGrid_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is SceneCard card)
                ReleaseThumbnail(card);
            return;
        }

        args.RegisterUpdateCallback(ScenesGrid_Phase1);
    }

    private void ScenesGrid_Phase1(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.Item is SceneCard card)
            RequestThumbnail(card);
    }

    private void CharactersGrid_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is CharacterCard card)
                ReleaseThumbnail(card);
            return;
        }

        args.RegisterUpdateCallback(CharactersGrid_Phase1);
    }

    private void CharactersGrid_Phase1(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.Item is CharacterCard card)
            RequestThumbnail(card);
    }

    private void CoordinatesGrid_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is CoordinateCard card)
                ReleaseThumbnail(card);
            return;
        }

        args.RegisterUpdateCallback(CoordinatesGrid_Phase1);
    }

    private void CoordinatesGrid_Phase1(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.Item is CoordinateCard card)
            RequestThumbnail(card);
    }

    private void RequestThumbnail(SceneCard card)
    {
        _requestedSceneThumbnails.Add(card);
        App.Services.GetRequiredService<GalleryViewModel>()
            .RequestThumbnail(card, ThumbnailWorkPriority.Visible);
    }

    private void RequestThumbnail(CharacterCard card)
    {
        _requestedCharacterThumbnails.Add(card);
        App.Services.GetRequiredService<CharacterGalleryViewModel>()
            .RequestThumbnail(card, ThumbnailWorkPriority.Visible);
    }

    private void RequestThumbnail(CoordinateCard card)
    {
        _requestedCoordinateThumbnails.Add(card);
        App.Services.GetRequiredService<CoordinateGalleryViewModel>()
            .RequestThumbnail(card, ThumbnailWorkPriority.Visible);
    }

    private void ReleaseThumbnail(SceneCard card)
    {
        _requestedSceneThumbnails.Remove(card);
        App.Services.GetRequiredService<GalleryViewModel>().ReleaseThumbnail(card);
    }

    private void ReleaseThumbnail(CharacterCard card)
    {
        _requestedCharacterThumbnails.Remove(card);
        App.Services.GetRequiredService<CharacterGalleryViewModel>().ReleaseThumbnail(card);
    }

    private void ReleaseThumbnail(CoordinateCard card)
    {
        _requestedCoordinateThumbnails.Remove(card);
        App.Services.GetRequiredService<CoordinateGalleryViewModel>().ReleaseThumbnail(card);
    }

    private void ReleaseRequestedThumbnails()
    {
        var sceneViewModel = App.Services.GetRequiredService<GalleryViewModel>();
        foreach (var card in _requestedSceneThumbnails)
            sceneViewModel.ReleaseThumbnail(card);
        _requestedSceneThumbnails.Clear();

        var characterViewModel = App.Services.GetRequiredService<CharacterGalleryViewModel>();
        foreach (var card in _requestedCharacterThumbnails)
            characterViewModel.ReleaseThumbnail(card);
        _requestedCharacterThumbnails.Clear();

        var coordinateViewModel = App.Services.GetRequiredService<CoordinateGalleryViewModel>();
        foreach (var card in _requestedCoordinateThumbnails)
            coordinateViewModel.ReleaseThumbnail(card);
        _requestedCoordinateThumbnails.Clear();
    }

    private static void ApplyLayout(GridView grid, double imageRatio)
    {
        if (grid.ItemsPanelRoot is not ItemsWrapGrid panel || panel.ActualWidth <= 0)
            return;

        double available = panel.ActualWidth;
        int columns = Math.Max(1, (int)Math.Floor(available / (DesiredWidth + CellOverheadW)));
        double cellW = (available / columns) - 0.5;
        double imageH = Math.Max(0, cellW - ContentInsetW) * imageRatio;
        double cellH = imageH + FilenameReserve + (CardMargin + CardInset) * 2;

        panel.ItemWidth = cellW;
        panel.ItemHeight = cellH;
    }

    private static void ApplyPostImageLayout(GridView grid)
    {
        if (grid.ItemsPanelRoot is not ItemsWrapGrid panel || panel.ActualWidth <= 0)
            return;

        double available = panel.ActualWidth;
        int columns = Math.Max(1, (int)Math.Floor(available / (PostDesiredWidth + PostItemSpacing)));
        double cellW = (available / columns) - PostItemSpacing;
        double cellH = cellW * PostImageRatio;

        panel.ItemWidth = cellW;
        panel.ItemHeight = cellH;
    }

    private void PostImagesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is GridView grid)
            ApplyPostImageLayout(grid);
    }

    public static string FormatCount(int count) => $"({count})";

    public static string FormatSummaryCounts(int sceneCount, int characterCount, int coordinateCount)
    {
        var parts = new List<string>(3);
        if (sceneCount > 0) parts.Add($"{UiText.Get("AuthorDetail_ScenesTab.Text")} {sceneCount}");
        if (characterCount > 0) parts.Add($"{UiText.Get("AuthorDetail_CharactersTab.Text")} {characterCount}");
        if (coordinateCount > 0) parts.Add($"{UiText.Get("AuthorDetail_CoordinatesTab.Text")} {coordinateCount}");
        return string.Join(" · ", parts);
    }

    public static BitmapImage? CreateThumbnail(Uri? uri) =>
        uri is null ? null : new BitmapImage { DecodePixelWidth = 300, UriSource = uri };

    public static BitmapImage? CreatePostThumbnail(Uri? uri) =>
        uri is null ? null : new BitmapImage { DecodePixelWidth = 160, UriSource = uri };

    public static double GetPreviewWidth(int width, int height, double previewHeight) =>
        width > 0 && height > 0
            ? Math.Clamp(previewHeight * width / height, 72, 320)
            : previewHeight * 4.0 / 3.0;

    public static double GetPreviewWidth(double aspectRatio, double previewHeight) =>
        Math.Clamp(previewHeight * aspectRatio, 72, 320);

    public static string FormatFileCount(int count) => count == 1 ? "1 file" : $"{count} files";


    private void OpenProfile_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.OpenProfile", async () =>
        {
            if (ViewModel.Author is { HasProfileUrl: true } author)
                await Windows.System.Launcher.LaunchUriAsync(new Uri(author.ProfileUrl));
        });

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTabIndex == ScenesTabIndex && ViewModel.Scenes.Count > 0)
        {
            SetRestoreSelectedTabOnBack(ScenesTabIndex);
            Frame.Navigate(typeof(CardViewerPage),
                CreateScopedParameter(ViewModel.Scenes[Random.Shared.Next(ViewModel.Scenes.Count)]));
        }
        else if (_selectedTabIndex == CharactersTabIndex && ViewModel.Characters.Count > 0)
        {
            SetRestoreSelectedTabOnBack(CharactersTabIndex);
            Frame.Navigate(typeof(CardViewerPage),
                CreateScopedParameter(ViewModel.Characters[Random.Shared.Next(ViewModel.Characters.Count)]));
        }
        else if (_selectedTabIndex == CoordinatesTabIndex && ViewModel.Coordinates.Count > 0)
        {
            SetRestoreSelectedTabOnBack(CoordinatesTabIndex);
            Frame.Navigate(typeof(CardViewerPage),
                CreateScopedParameter(ViewModel.Coordinates[Random.Shared.Next(ViewModel.Coordinates.Count)]));
        }
        else if (_selectedTabIndex == PostsTabIndex && ViewModel.Posts.Count > 0)
        {
            SetRestoreSelectedTabOnBack(PostsTabIndex);
            Frame.Navigate(typeof(PostDetailPage),
                CreatePostParameter(ViewModel.Posts[Random.Shared.Next(ViewModel.Posts.Count)]));
        }
    }

    private void EditLocal_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Author is not { IsLocalSource: true } author)
            return;

        UiEventGuard.Run(
            App.Services.GetRequiredService<IAppLogger>(),
            "AuthorDetail.EditLocal",
            // The header binds to the AuthorDisplay instance, which the
            // author refresh inside mutates in place, so nothing needs
            // rebinding here.
            () => LocalSourceEditing.RunAsync(XamlRoot, author.Key.Id));
    }

    private void ImportLocalFiles_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.PickImport", async () =>
        {
            if (ViewModel.Author is not { IsLocalSource: true } || XamlRoot is null) return;
            var paths = await LocalSourceImportUi.PickPngPathsAsync(XamlRoot);
            if (paths.Length > 0)
                await ImportToThisAuthorAsync(paths);
        });

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (!ViewModel.IsLocalSource
            || !e.DataView.Contains(StandardDataFormats.StorageItems)
            || InternalDrag.IsInternal(e.DataView))
            return;

        var localImport = App.Services.GetRequiredService<LocalImportViewModel>();
        e.AcceptedOperation = localImport.IsImporting ? DataPackageOperation.None : DataPackageOperation.Copy;
        if (e.AcceptedOperation == DataPackageOperation.Copy)
        {
            e.DragUIOverride.Caption = UiText.Format("LocalSources_DropCaption", ViewModel.Author?.Name ?? "");
            e.DragUIOverride.IsCaptionVisible = true;
            e.Handled = true;
        }
    }

    private void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (!ViewModel.IsLocalSource
            || e.Handled
            || !e.DataView.Contains(StandardDataFormats.StorageItems)
            || InternalDrag.IsInternal(e.DataView))
            return;

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
        UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.DropImport", async () =>
        {
            var paths = await LocalSourceImportUi.CollectDroppedPngPathsAsync(await e.DataView.GetStorageItemsAsync());
            if (paths.Count > 0)
                await ImportToThisAuthorAsync(paths);
        });
    }

    private async Task ImportToThisAuthorAsync(IReadOnlyList<string> paths)
    {
        if (ViewModel.Author is not { IsLocalSource: true } author) return;
        var entry = LocalSourceImportUi.ResolveEntry(author.Key.Id);
        if (entry is null) return;

        var localImport = App.Services.GetRequiredService<LocalImportViewModel>();
        IReadOnlyList<string>? duplicates = null;
        void CaptureDuplicates(IReadOnlyList<string> kept) => duplicates = kept;
        localImport.DuplicatesKept += CaptureDuplicates;
        try
        {
            await LocalSourceImportUi.ImportFilesDirectlyToAsync(localImport, paths, entry);
        }
        finally
        {
            localImport.DuplicatesKept -= CaptureDuplicates;
        }

        if (!string.IsNullOrWhiteSpace(localImport.StatusText))
            AppToast.Show(localImport.StatusText, key: "LocalImport");

        if (duplicates is { Count: > 0 } keptPaths && _isNavigatedTo && XamlRoot is not null)
            await LocalSourceImportUi.ShowDuplicatesDialogAsync(XamlRoot, keptPaths);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.Refresh", async () =>
        {
            if (ViewModel.Author is { } author)
                await App.Services.GetRequiredService<AuthorInfoService>().RefreshAuthorAsync(author.Key);
        });

    private void ScenesGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SceneCard card)
        {
            SetRestoreSelectedTabOnBack(ScenesTabIndex);
            Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(card));
        }
    }

    private void CharactersGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CharacterCard card)
        {
            SetRestoreSelectedTabOnBack(CharactersTabIndex);
            Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(card));
        }
    }

    private void CoordinatesGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CoordinateCard card)
        {
            SetRestoreSelectedTabOnBack(CoordinatesTabIndex);
            Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(card));
        }
    }

    private void PostTitle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AuthorPost post })
        {
            SetRestoreSelectedTabOnBack(PostsTabIndex);
            Frame.Navigate(typeof(PostDetailPage), CreatePostParameter(post));
        }
    }

    private void OverviewSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value }
            && int.TryParse(value, out var tabIndex))
        {
            SelectTab(tabIndex);
        }
    }

    private void OverviewPost_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PostImageGroupViewModel group)
        {
            SetRestoreSelectedTabOnBack(OverviewTabIndex);
            Frame.Navigate(typeof(PostDetailPage), CreatePostParameter(group.Post));
        }
    }

    private void PostsGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PostImageGroupViewModel group)
        {
            SetRestoreSelectedTabOnBack(PostsTabIndex);
            Frame.Navigate(typeof(PostDetailPage), CreatePostParameter(group.Post));
        }
    }

    private void AssignUnclassified_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "AuthorDetail.AssignUnclassified", async () =>
        {
            if (App.Services.GetService<AuthorPostService>() is { } postService)
                await ShowAssignUnclassifiedDialogAsync(postService);
        });

    private async Task ShowAssignUnclassifiedDialogAsync(AuthorPostService postService)
    {
        if (ViewModel.UnassignedImages.Count == 0)
            return;

        var artworkIdBox = new TextBox
        {
            PlaceholderText = UiText.Get("AuthorDetail_ArtworkIdPlaceholder"),
        };
        var selectedCount = new TextBlock
        { };
        var error = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var progress = new ProgressRing
        {
            Width = 18,
            Height = 18,
            IsActive = false,
            Visibility = Visibility.Collapsed,
        };
        var files = new ListView
        {
            ItemsSource = ViewModel.UnassignedImages,
            SelectionMode = ListViewSelectionMode.Multiple,
            ItemTemplate = (DataTemplate)Resources["UnassignedAuthorImageTemplate"],
            MaxHeight = 360,
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("AuthorDetail_AssignUnclassifiedDescription"),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(artworkIdBox);
        content.Children.Add(selectedCount);
        content.Children.Add(error);
        content.Children.Add(progress);
        content.Children.Add(files);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("AuthorDetail_AssignUnclassifiedTitle"),
            Content = content,
            PrimaryButtonText = UiText.Get("AuthorDetail_Assign"),
            CloseButtonText = UiText.Get("AuthorDetail_Done"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        var isAssigning = false;
        void UpdateState()
        {
            selectedCount.Text = UiText.Format(
                "AuthorDetail_SelectedFiles",
                files.SelectedItems.Count);
            dialog.IsPrimaryButtonEnabled = !isAssigning
                && files.SelectedItems.Count > 0
                && !string.IsNullOrWhiteSpace(artworkIdBox.Text);
        }

        artworkIdBox.TextChanged += (_, _) => UpdateState();
        files.SelectionChanged += (_, _) => UpdateState();
        UpdateState();

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            // Keep this batch workspace open after each successful assignment.
            args.Cancel = true;
            var deferral = args.GetDeferral();
            isAssigning = true;
            error.Visibility = Visibility.Collapsed;
            progress.IsActive = true;
            progress.Visibility = Visibility.Visible;
            UpdateState();
            try
            {
                var selected = files.SelectedItems.OfType<UnassignedAuthorImage>().ToList();
                using var operationCts = new CancellationTokenSource();
                await ViewModel.AssignUnassignedImagesAsync(
                    postService,
                    selected,
                    artworkIdBox.Text,
                    operationCts.Token);

                files.SelectedItems.Clear();
                artworkIdBox.Text = string.Empty;
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<IAppLogger>()
                    .LogError("AuthorDetail.AssignUnclassified", ex, artworkIdBox.Text);
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
            }
            finally
            {
                isAssigning = false;
                progress.IsActive = false;
                progress.Visibility = Visibility.Collapsed;
                UpdateState();
                deferral.Complete();
            }
        };

        await App.Services.GetRequiredService<IDialogService>().ShowAsync(dialog, "AuthorDetail.AssignUnclassified");
    }

    private void PostImage_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LocalImagePreview preview) return;

        var path = preview.FilePath;
        var scene = App.Services.GetRequiredService<GalleryViewModel>().Cards.FirstOrDefault(c => c.FilePath == path);
        if (scene is not null) { SetRestoreSelectedTabOnBack(PostsTabIndex); Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(scene)); return; }

        var character = App.Services.GetRequiredService<CharacterGalleryViewModel>().Cards.FirstOrDefault(c => c.FilePath == path);
        if (character is not null) { SetRestoreSelectedTabOnBack(PostsTabIndex); Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(character)); return; }

        var coordinate = App.Services.GetRequiredService<CoordinateGalleryViewModel>().Cards.FirstOrDefault(c => c.FilePath == path);
        if (coordinate is not null) { SetRestoreSelectedTabOnBack(PostsTabIndex); Frame.Navigate(typeof(CardViewerPage), CreateScopedParameter(coordinate)); return; }
    }

    private void OverviewScenes_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "AuthorDetail.Drag", e.Items.OfType<SceneCard>().Select(c => c.FilePath));

    private void OverviewCharacters_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "AuthorDetail.Drag", e.Items.OfType<CharacterCard>().Select(c => c.FilePath));

    private void OverviewCoordinates_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "AuthorDetail.Drag", e.Items.OfType<CoordinateCard>().Select(c => c.FilePath));

    private void OverviewPosts_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        => DragFilePayload.Attach(e, "AuthorDetail.Drag",
            e.Items.OfType<PostImageGroupViewModel>().SelectMany(g => g.Images).Select(image => image.FilePath));

    private static bool TryGetNavigationParameter(object? parameter, out AuthorDetailNavigationParameter navigationParameter)
    {
        switch (parameter)
        {
            case AuthorDetailNavigationParameter value:
                navigationParameter = value;
                return true;
            case AuthorSummary summary:
                navigationParameter = new AuthorDetailNavigationParameter(summary);
                return true;
            default:
                navigationParameter = null!;
                return false;
        }
    }

    private void SetRestoreSelectedTabOnBack(int tabIndex)
    {
        if (_navigationParameter is not null)
            _navigationParameter.RestoreSelectedTabOnBack = tabIndex;
    }

    private object CreateScopedParameter(SceneCard card) => ViewModel.Author is { } author
        ? new AuthorScopedSceneNavigationParameter(card, author.Key)
        : card;

    private object CreateScopedParameter(CharacterCard card) => ViewModel.Author is { } author
        ? new AuthorScopedCharacterNavigationParameter(card, author.Key)
        : card;

    private object CreateScopedParameter(CoordinateCard card) => ViewModel.Author is { } author
        ? new AuthorScopedCoordinateNavigationParameter(card, author.Key)
        : card;

    private object CreatePostParameter(AuthorPost post) => ViewModel.Author is { } author
        ? new AuthorPostNavigationParameter(post, author.Key)
        : post;

    private void RestoreSelectedTab(NavigationMode navigationMode)
    {
        if (navigationMode == NavigationMode.Back && _navigationParameter?.RestoreSelectedTabOnBack is { } tabIndex)
            SelectTab(tabIndex);

        if (_navigationParameter is not null)
            _navigationParameter.RestoreSelectedTabOnBack = null;
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AuthorDetailViewModel.SceneCount)
            or nameof(AuthorDetailViewModel.CharacterCount)
            or nameof(AuthorDetailViewModel.CoordinateCount)
            or nameof(AuthorDetailViewModel.PostCount)
            or nameof(AuthorDetailViewModel.Author))
        {
            UpdateTabLabels();
        }
    }

    private void UpdateTabLabels()
    {
        OverviewTabItem.Text = UiText.Get("AuthorDetail_OverviewTab.Text");
        ScenesTabItem.Text = $"{UiText.Get("AuthorDetail_ScenesTab.Text")} {FormatCount(ViewModel.SceneCount)}";
        CharactersTabItem.Text = $"{UiText.Get("AuthorDetail_CharactersTab.Text")} {FormatCount(ViewModel.CharacterCount)}";
        CoordinatesTabItem.Text = $"{UiText.Get("AuthorDetail_CoordinatesTab.Text")} {FormatCount(ViewModel.CoordinateCount)}";
        PostsTabItem.Text = $"{UiText.Get("AuthorDetail_PostsTab.Text")} {FormatCount(ViewModel.PostCount)}";
    }

    private void UpdateTabPresence()
    {
        // Removed first: SetTabPresence inserts by counting the tabs already
        // present, so the overview's own presence must settle before the rest.
        _syncingTabSelection = true;
        SetTabPresence(OverviewTabItem, ViewModel.ShowOverviewTab);
        SetTabPresence(ScenesTabItem, ViewModel.HasScenes);
        SetTabPresence(CharactersTabItem, ViewModel.HasCharacters);
        SetTabPresence(CoordinatesTabItem, ViewModel.HasCoordinates);
        SetTabPresence(PostsTabItem, ViewModel.CanLoadPosts);
        _syncingTabSelection = false;

        UpdateTabLabels();

        var currentItem = TabItemForIndex(_selectedTabIndex);
        if (!TabSelectorBar.Items.Contains(currentItem))
            _selectedTabIndex = FirstPresentTabIndex();

        SyncTabSelectorSelection();
        SyncActiveContent();
    }

    private void SetTabPresence(SelectorBarItem tab, bool shouldShow)
    {
        var isPresent = TabSelectorBar.Items.Contains(tab);
        if (!shouldShow && isPresent)
        {
            if (ReferenceEquals(TabSelectorBar.SelectedItem, tab))
                TabSelectorBar.SelectedItem = null;
            TabSelectorBar.Items.Remove(tab);
        }
        else if (shouldShow && !isPresent)
        {
            var orderedTabs = new[]
            {
                OverviewTabItem,
                ScenesTabItem,
                CharactersTabItem,
                CoordinatesTabItem,
                PostsTabItem,
            };
            var insertAt = 0;
            foreach (var candidate in orderedTabs)
            {
                if (ReferenceEquals(candidate, tab))
                    break;
                if (TabSelectorBar.Items.Contains(candidate))
                    insertAt++;
            }
            TabSelectorBar.Items.Insert(insertAt, tab);
        }
    }

    /// <summary>
    /// The logical index of the first tab still present, for the single-kind
    /// author where the overview has been removed.
    /// </summary>
    private int FirstPresentTabIndex()
    {
        if (TabSelectorBar.Items.Contains(ScenesTabItem)) return ScenesTabIndex;
        if (TabSelectorBar.Items.Contains(CharactersTabItem)) return CharactersTabIndex;
        if (TabSelectorBar.Items.Contains(CoordinatesTabItem)) return CoordinatesTabIndex;
        if (TabSelectorBar.Items.Contains(PostsTabItem)) return PostsTabIndex;
        return OverviewTabIndex;
    }

    private SelectorBarItem TabItemForIndex(int logicalTabIndex) => logicalTabIndex switch
    {
        OverviewTabIndex => OverviewTabItem,
        ScenesTabIndex => ScenesTabItem,
        CharactersTabIndex => CharactersTabItem,
        CoordinatesTabIndex => CoordinatesTabItem,
        PostsTabIndex => PostsTabItem,
        _ => OverviewTabItem,
    };

    private void SelectTab(int logicalTabIndex)
    {
        var tab = TabItemForIndex(logicalTabIndex);

        // The overview is no longer guaranteed to be present, so fall back to
        // whichever tab survived rather than to a removed item.
        if (TabSelectorBar.Items.Contains(tab))
        {
            _selectedTabIndex = logicalTabIndex;
        }
        else if (TabSelectorBar.Items.FirstOrDefault() is { Tag: string raw } && int.TryParse(raw, out var fallback))
        {
            _selectedTabIndex = fallback;
        }

        SyncTabSelectorSelection();
        SyncActiveContent();
    }

    private void SyncTabSelectorSelection()
    {
        if (!TabSelectorBar.IsLoaded)
            return;

        var target = TabItemForIndex(_selectedTabIndex);
        if (!TabSelectorBar.Items.Contains(target))
            target = TabSelectorBar.Items.FirstOrDefault();

        _syncingTabSelection = true;
        TabSelectorBar.SelectedItem = target;
        _syncingTabSelection = false;
    }

    private void TabSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncingTabSelection)
            return;

        if (sender.SelectedItem is { Tag: string raw } && int.TryParse(raw, out var tabIndex))
        {
            _selectedTabIndex = tabIndex;
            SyncActiveContent();
        }
    }

    private void SyncActiveContent()
    {
        OverviewPanel.Visibility = _selectedTabIndex == OverviewTabIndex ? Visibility.Visible : Visibility.Collapsed;
        ScenesBrowser.Visibility = _selectedTabIndex == ScenesTabIndex ? Visibility.Visible : Visibility.Collapsed;
        CharactersBrowser.Visibility = _selectedTabIndex == CharactersTabIndex ? Visibility.Visible : Visibility.Collapsed;
        CoordinatesBrowser.Visibility = _selectedTabIndex == CoordinatesTabIndex ? Visibility.Visible : Visibility.Collapsed;
        PostsPanel.Visibility = _selectedTabIndex == PostsTabIndex ? Visibility.Visible : Visibility.Collapsed;

        var nextBrowser = _selectedTabIndex switch
        {
            ScenesTabIndex => ScenesBrowser,
            CharactersTabIndex => CharactersBrowser,
            CoordinatesTabIndex => CoordinatesBrowser,
            _ => null,
        };

        if (!ReferenceEquals(_activeBrowser, nextBrowser))
        {
            _activeBrowser?.Deactivate();
            _activeBrowser = nextBrowser;
            if (_isNavigatedTo && _activeBrowser is { IsLoaded: true })
                _activeBrowser.Activate(Frame);
        }
    }

}
