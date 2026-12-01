using SceneGallery.PluginCore;
using SceneGallery.PluginCore.WebView;
using SceneGallery.PluginSdk;

namespace SceneGallery.PluginPackages.Validation;

/// <summary>
/// Compiles against the packed SDK and Core packages, so a package that loses a
/// public type or member fails the package test instead of the plugin repos.
/// Nothing here runs against a real host, network or browser.
/// </summary>
internal static class PackageProbe
{
    /// <summary>SDK 2.0: the context a plugin gets, and the data records it exchanges.</summary>
    internal static (string Language, TagArticle? CachedTag) CompileSdk20Context(
        IPluginContext context,
        ITagDictionary dictionary)
    {
        var language = context.Language;
        _ = context.Manifest.RequiredSdk;
        _ = context.Manifest.RequiredCore;
        _ = context.StorageDirectory;
        _ = context.Stopping;
        context.Log.Info("package-validation");
        _ = context.Settings.Get("example");
        _ = context.User;
        _ = context.Browser;
        return (language, dictionary.TryGetCached("example", language));
    }

    /// <summary>SDK 2.0: every capability interface a plugin can register.</summary>
    internal static async Task<AuthorKey> CompileSdk20CapabilitiesAsync(
        IArtworkSource artwork,
        IAuthorSource authors,
        IAuthorPostSource posts,
        IUpdateSource updates,
        IReverseImageSearch search,
        ILinkInspector inspector,
        string url,
        CancellationToken ct)
    {
        _ = artwork.ProviderId;
        _ = artwork.Destination.FolderName;
        _ = artwork.Destination.UsesRatingFolders;
        _ = artwork.CanRefresh;
        _ = artwork.TryParseFilename("1_p0.png");
        _ = artwork.TryParseUrl("https://example.invalid/artworks/1");
        _ = artwork.GetArtworkUrl(new ArtworkId("example", "1"));
        var status = (await artwork.FetchAsync(
            new ArtworkId("example", "1"),
            new ArtworkFetchOptions(PersistLocally: true, BypassCache: true),
            ct).ConfigureAwait(false)).Status;
        if (status == ArtworkFetchStatus.Gone) return new AuthorKey("example", "gone");

        _ = authors.TryParseFolderName("Author (1)");
        _ = authors.GetProfileUrl(new AuthorKey("example", "1"));
        _ = await authors.GetAuthorAsync(new AuthorKey("example", "1"), forceRefresh: false, ct).ConfigureAwait(false);

        _ = posts.TryParseAuthorUrl("https://example.invalid/users/1");
        _ = await posts.ListPostsAsync(new AuthorKey("example", "1"), ct).ConfigureAwait(false);

        _ = updates.CanCheck(new PluginUpdateRequest("Example", "1.0.0", "https://example.invalid/releases"));
        _ = await updates.CheckAsync(new PluginUpdateRequest("Example", "1.0.0", "https://example.invalid/releases"), ct).ConfigureAwait(false);

        _ = search.ServiceName;
        _ = search.IsConfigured;
        _ = await search.SearchAsync("card.png", ct).ConfigureAwait(false);

        if (inspector.CanInspect(url))
        {
            var info = await inspector.InspectAsync(url, ct).ConfigureAwait(false);
            _ = info?.Files;
        }

        return new AuthorKey("package-validation", "1");
    }

    /// <summary>SDK 2.1: a slot's sign-in, reported to the settings dialog.</summary>
    internal static async Task<string?> CompileSdk21AccountStatusAsync(IAccountStatus account, CancellationToken ct)
    {
        _ = account.Slot;
        var status = await account.GetStatusAsync(ct).ConfigureAwait(false);
        return status.State switch
        {
            AccountSignInState.SignedIn => status.DisplayName,
            AccountSignInState.SignedOut => null,
            AccountSignInState.Unknown => null,
            _ => null,
        };
    }

    /// <summary>Core 1.0: what the shared assembly offers beyond the SDK.</summary>
    internal static async Task CompileCoreAssetsAsync(string path, CancellationToken ct)
    {
        var limiter = new RateLimiter(TimeSpan.Zero);
        using var lease = await limiter.AcquireAsync(ct).ConfigureAwait(false);

        using var persistence = new DebouncedDiskPersistence(
            path,
            _ => { },
            _ => { });
        persistence.MarkDirty();

        using var drain = new PluginOperationDrain(
            "package-validation", TimeSpan.Zero, () => { },
            deadline => { _ = deadline.Remaining; return Task.CompletedTask; },
            () => { }, _ => { });
        _ = await drain.RunProducerAsync(() => Task.FromResult(1));
        drain.Dispose();
        await drain.Completion;

        var protectedValue = DpapiSecretProtector.Protect("package-validation");
        _ = DpapiSecretProtector.Unprotect(
            protectedValue,
            "PackageValidation",
            _ => { },
            out _);

        // The reader plugins use to bring a 1.x settings file over.
        _ = LegacyPluginSettingsReader.Read(path, ["example"], _ => { });
    }

    /// <summary>
    /// Core 1.0 WebView2: the page a plugin drives. Referenced by type only, so
    /// this compiles without WebView2 runtime or a window.
    /// </summary>
    internal static void CompileWebViewAssets()
    {
        Type page = typeof(WebViewPage);
        Type contract = typeof(IWebViewPage);
        _ = page.GetConstructors().Length > 0 && contract.GetMembers().Length > 0;
    }
}
