using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.IntegrationTests;

/// <summary>
/// Regression coverage for the author-provider claim order. A local source
/// folder names itself "Name (local-abc234)"; a remote provider's bracket rule
/// can match the same text (Fanbox accepts any alphanumeric id in parentheses),
/// so without a priority rule the local author landed on the platform tab and
/// the local tab stayed empty.
/// </summary>
public sealed partial class AuthorProviderClaimTests
{
    [Fact]
    public void LocalSourceFolderStaysLocalWhenARemoteProviderAlsoMatches()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var root = Path.Combine(Path.GetTempPath(), "sg-author-claim-" + Guid.NewGuid().ToString("N"));
        var authorDir = Path.Combine(root, "Some Author (local-abc234)");
        Directory.CreateDirectory(authorDir);
        try
        {
            // The remote provider is listed first on purpose: registration order
            // must not decide the claim, otherwise a plugin build order change
            // silently moves every local author to a platform tab.
            var remote = new BracketIdSource("fanbox");
            var local = new LocalFolderSource();
            var service = new AuthorInfoService([remote, local], controller.DispatcherQueue, new SilentLogger());
            service.UpdateRoots([root]);

            var cards = new ObservableCollection<FakeCard>();
            service.Attach(cards, AuthorCardKind.Scene);
            cards.Add(new FakeCard(Path.Combine(authorDir, "scene.png")));

            var summary = Assert.Single(service.GetSummaries());
            Assert.Equal("local", summary.Display.Key.ProviderId);
            Assert.Equal("local-abc234", summary.Display.Key.Id);
            Assert.Equal("Some Author", summary.Display.Name);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void RemoteFolderStillBelongsToTheRemoteProvider()
    {
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var root = Path.Combine(Path.GetTempPath(), "sg-author-claim-" + Guid.NewGuid().ToString("N"));
        var authorDir = Path.Combine(root, "Another Author (abc123)");
        Directory.CreateDirectory(authorDir);
        try
        {
            var remote = new BracketIdSource("fanbox");
            var local = new LocalFolderSource();
            var service = new AuthorInfoService([remote, local], controller.DispatcherQueue, new SilentLogger());
            service.UpdateRoots([root]);

            var cards = new ObservableCollection<FakeCard>();
            service.Attach(cards, AuthorCardKind.Scene);
            cards.Add(new FakeCard(Path.Combine(authorDir, "scene.png")));

            var summary = Assert.Single(service.GetSummaries());
            Assert.Equal("fanbox", summary.Display.Key.ProviderId);
            Assert.Equal("abc123", summary.Display.Key.Id);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class FakeCard(string filePath) : IAuthorOwner
    {
        public string FilePath { get; } = filePath;
        public DateTime DateModified { get; } = DateTime.UtcNow;
        public AuthorDisplay? Author { get; set; }
    }

    /// <summary>Mirrors a remote plugin's loose bracket rule: any alphanumeric id in parentheses.</summary>
    private sealed partial class BracketIdSource(string providerId) : IAuthorSource
    {
        [GeneratedRegex(@"^(?<name>.+?)\s*\((?<id>[A-Za-z][A-Za-z0-9_-]{1,63})\)$", RegexOptions.CultureInvariant)]
        private static partial Regex FolderPattern();

        public string ProviderId { get; } = providerId;

        public ParsedAuthor? TryParseFolderName(string folderName)
        {
            var match = FolderPattern().Match(folderName.Trim());
            return match.Success
                ? new ParsedAuthor(new AuthorKey(ProviderId, match.Groups["id"].Value), match.Groups["name"].Value.Trim())
                : null;
        }

        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
            => Task.FromResult<AuthorInfo?>(null);

        public string GetProfileUrl(AuthorKey key) => $"https://{ProviderId}.example/{key.Id}";
    }

    /// <summary>Mirrors the built-in local provider's folder rule.</summary>
    private sealed partial class LocalFolderSource : IAuthorSource
    {
        [GeneratedRegex(@"^(?<name>.*?)\s*\((?<id>local-[A-Za-z0-9_-]{3,32})\)$", RegexOptions.CultureInvariant)]
        private static partial Regex FolderPattern();

        public string ProviderId => "local";

        public ParsedAuthor? TryParseFolderName(string folderName)
        {
            var match = FolderPattern().Match(folderName.Trim());
            return match.Success
                ? new ParsedAuthor(new AuthorKey(ProviderId, match.Groups["id"].Value), match.Groups["name"].Value.Trim())
                : null;
        }

        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
            => Task.FromResult<AuthorInfo?>(null);

        public string GetProfileUrl(AuthorKey key) => "";
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
