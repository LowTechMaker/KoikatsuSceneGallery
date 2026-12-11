using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Pages;
using KoikatsuSceneGallery.Services;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

public sealed record LocalImagePreview(
    Uri ImageUri,
    string FileName,
    string FilePath,
    double AspectRatio = 4.0 / 3.0);

public partial class PostDetailViewModel : ObservableObject
{
    private readonly IAppLogger _logger;

    public PostDetailViewModel(IAppLogger logger) => _logger = logger;

    public AuthorPost? Post { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTags))]
    public partial ObservableCollection<TagDisplay> Tags { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalImages))]
    public partial ObservableCollection<LocalImagePreview> LocalImages { get; set; } = [];

    [ObservableProperty]
    public partial LocalImagePreview? SelectedImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial string DisplayTitle { get; set; } = "";

    [ObservableProperty]
    public partial string ArtworkIdText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(SavedStatusText))]
    public partial bool IsDetailLoaded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(SavedStatusText))]
    public partial bool IsSaved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRating))]
    public partial string RatingText { get; set; } = "";

    [ObservableProperty]
    public partial string LocalFileInfo { get; set; } = "";

    public bool HasTags => Tags.Count > 0;
    public bool HasLocalImages => LocalImages.Count > 0;
    public bool HasDescription => !string.IsNullOrEmpty(Description);
    public bool ShowRating => !string.IsNullOrEmpty(RatingText);
    public bool CanSave => IsDetailLoaded && !IsSaved && !IsLoading;

    public string SavedStatusText => IsSaved
        ? Helpers.UiText.Get("PostDetail_Saved")
        : IsDetailLoaded ? Helpers.UiText.Get("PostDetail_Unsaved") : "";

    public void Load(AuthorPost post)
    {
        Post = post;
        IsLoading = false;
        DisplayTitle = post.DisplayTitle;
        ArtworkIdText = $"{post.ArtworkId.ProviderId} #{post.ArtworkId.Id}";
        LocalFileInfo = Helpers.UiText.Format("PostDetail_LocalFiles", post.LocalFileCount);
        Tags.Clear(); Description = null; RatingText = "";
        LocalImages.Clear();
        foreach (var path in post.LocalFilePaths)
            LocalImages.Add(new LocalImagePreview(new Uri(path), Path.GetFileName(path), path));
        SelectedImage = LocalImages.FirstOrDefault();
        OnPropertyChanged(nameof(HasLocalImages));
        IsDetailLoaded = post.IsDetailLoaded;
        IsSaved = post.IsSaved;
        PruneMissingLocalImagesAsync(post).Observe(_logger, "PostDetail.CheckLocalImages");

        if (post.IsDetailLoaded)
            ApplyDetail(post);
    }

    private async Task PruneMissingLocalImagesAsync(AuthorPost post)
    {
        if (post.LocalFilePaths.Count == 0)
            return;

        var missing = await PathExistence.MissingFilesAsync(post.LocalFilePaths);
        if (missing.Count == 0 || Post != post)
            return;

        for (var i = LocalImages.Count - 1; i >= 0; i--)
        {
            if (missing.Contains(LocalImages[i].FilePath))
                LocalImages.RemoveAt(i);
        }
        if (SelectedImage is not null && !LocalImages.Contains(SelectedImage))
            SelectedImage = LocalImages.FirstOrDefault();
        OnPropertyChanged(nameof(HasLocalImages));
    }

    public async Task LoadDetailAsync(AuthorPostService postService, CancellationToken ct)
    {
        if (Post is null) return;

        var requestedPost = Post;
        IsLoading = true;
        try
        {
            var info = await postService.FetchArtworkDetailAsync(
                requestedPost,
                ct,
                saveToLocalCache: false);
            if (info is not null && ReferenceEquals(Post, requestedPost) && !ct.IsCancellationRequested)
            {
                ApplyInfo(info);
            }
        }
        catch (OperationCanceledException ex) { _logger.LogError("PostDetail.LoadCanceled", ex, Post?.ArtworkId.Id); }
        catch (Exception ex)
        {
            _logger.LogError("PostDetail.Load", ex, Post?.ArtworkId.Id);
        }
        finally
        {
            if (ReferenceEquals(Post, requestedPost)) IsLoading = false;
        }
    }

    public async Task SaveToCacheAsync(AuthorPostService postService, CancellationToken ct)
    {
        if (Post is null || !IsDetailLoaded || IsSaved) return;

        IsLoading = true;
        try
        {
            var info = await postService.FetchArtworkDetailAsync(
                Post,
                ct,
                saveToLocalCache: true);
            if (info is not null)
                ApplyInfo(info);
        }
        catch (OperationCanceledException ex) { _logger.LogError("PostDetail.SaveCanceled", ex, Post?.ArtworkId.Id); }
        catch (Exception ex)
        {
            _logger.LogError("PostDetail.Save", ex, Post?.ArtworkId.Id);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyInfo(ArtworkInfo info)
    {
        if (Post is null) return;

        Post.Title = info.Title;
        Post.Description = info.Description;
        Post.Rating = info.Rating;
        Post.Tags = info.Tags;
        Post.IsDetailLoaded = true;
        Post.IsSaved = info.IsSavedLocally;

        ApplyDetail(Post);
        DisplayTitle = Post.DisplayTitle;
        IsDetailLoaded = true;
        IsSaved = info.IsSavedLocally;
    }

    private void ApplyDetail(AuthorPost post)
    {
        Description = post.Description;

        RatingText = post.Rating switch
        {
            ContentRating.R18 => RatingLabels.R18,
            ContentRating.R18G => RatingLabels.R18G,
            ContentRating.AllAges => RatingLabels.General,
            _ => "",
        };

        Tags.Clear();
        foreach (var tag in post.Tags ?? Array.Empty<ArtworkTag>())
        {
            // Only a translation in the reader's language is worth the
            // brackets; an English stand-in for a Chinese reader is not.
            var translation = TagTranslationPolicy.Pick(UiText.Get("Meta_LanguageTag"), tag.Name, tag.TranslatedName);
            var display = translation is null ? tag.Name : $"{tag.Name} ({translation})";
            Tags.Add(new TagDisplay(display));
        }
        OnPropertyChanged(nameof(HasTags));
    }
}
