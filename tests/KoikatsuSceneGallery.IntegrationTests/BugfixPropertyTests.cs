using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginCore;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.IntegrationTests;

[Collection("UiText")]
public sealed partial class BugfixPropertyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sg-prop-tests-" + Guid.NewGuid().ToString("N"));

    public BugfixPropertyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        foreach (var seed in new[] { 17, 29, 43, 71, 97 })
            data.Add(seed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void CrashLog_Property_RemainsSizeBoundedAndPreservesValidUtf8Boundaries(int seed)
    {
        var rng = new Random(seed);
        var logPath = Path.Combine(_root, $"crash-{seed}.log");
        long maxBytes = rng.Next(500, 1200);
        long trimTarget = rng.Next(200, (int)maxBytes);

        string[] snippets =
        [
            "無法載入場景卡快取",
            "設定語系切換完成",
            "Plugin load error 🎨🚀⚠️",
            "ASCII fallback diagnostic line",
            "日本語プラグインエラー検証",
        ];

        for (var i = 0; i < 24; i++)
        {
            var source = $"Prop.{seed}.{i}";
            var message = $"{snippets[rng.Next(snippets.Length)]}-{i}-{new string('字', rng.Next(3, 18))}";
            var preLength = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

            CrashLog.Write(logPath, source, new InvalidOperationException(message), maxBytes, trimTarget);

            var rawBytes = File.ReadAllBytes(logPath);
            var decoded = Encoding.UTF8.GetString(rawBytes);
            var reencoded = Encoding.UTF8.GetBytes(decoded);

            Assert.Equal(rawBytes, reencoded);
            Assert.DoesNotContain('\uFFFD', decoded);
            Assert.Contains($"[{source}]", decoded, StringComparison.Ordinal);
            Assert.Contains(message, decoded, StringComparison.Ordinal);

            if (preLength > maxBytes)
            {
                // After trimming to <= trimTarget bytes (aligned cleanly to newline or UTF-8 rune start),
                // total length must stay bounded by trimTarget + the newly appended entry.
                Assert.True(
                    rawBytes.Length <= trimTarget + 600,
                    $"Seed {seed} iter {i}: trimmed log grew unexpectedly to {rawBytes.Length} B (trimTarget={trimTarget}).");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task MetadataCacheService_Prune_Property_ExactSetDifferenceAndIdempotency(int seed)
    {
        var rng = new Random(seed);
        using var harness = new CacheHarness();

        var universe = Enumerable.Range(0, 14)
            .Select(i => new CharacterCard
            {
                FilePath = Path.Combine(_root, i % 2 == 0 ? "DirA" : "dirB", $"card-{i:D2}.png"),
                DateModified = new DateTime(2026, 1, 1 + (i % 20), i % 12, 0, 0, DateTimeKind.Utc),
            })
            .ToArray();

        var expectedLiveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var round = 0; round < 8; round++)
        {
            // Seed a random subset into cache (some brand new, some old).
            foreach (var card in universe)
            {
                if (rng.Next(3) == 0)
                {
                    harness.Service.ParseAndCache(card);
                    expectedLiveKeys.Add(FileVersionCacheKey.Compute(card.FilePath, card.DateModified));
                }
            }

            // Choose an arbitrary surviving set of live cards (including random case perturbations).
            var liveSubset = universe
                .Where(_ => rng.Next(2) == 0)
                .Select(c => new CharacterCard
                {
                    FilePath = rng.Next(2) == 0 ? c.FilePath.ToUpperInvariant() : c.FilePath,
                    DateModified = c.DateModified,
                })
                .ToArray();

            var liveKeys = liveSubset
                .Select(c => FileVersionCacheKey.Compute(c.FilePath, c.DateModified))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var expectedRemoved = expectedLiveKeys.Count(k => !liveKeys.Contains(k));
            var removed = harness.Service.Prune(liveSubset);

            Assert.Equal(expectedRemoved, removed);
            expectedLiveKeys.IntersectWith(liveKeys);

            foreach (var card in universe)
            {
                var key = FileVersionCacheKey.Compute(card.FilePath, card.DateModified);
                Assert.Equal(expectedLiveKeys.Contains(key), harness.Service.TryGetCached(card, out _));
            }

            // Immediate second Prune on the same live set must be a strict no-op.
            Assert.Equal(0, harness.Service.Prune(liveSubset));
            harness.Persistence.Flush();
            Assert.False(harness.Persistence.IsDirty);
        }

        await harness.Service.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, harness.Service.Prune([]));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Localization_Property_LoadLanguageSyncAndRuntimeSwitching(int seed)
    {
        var rng = new Random(seed);

        // 1. SettingsService.LoadLanguageSync property over valid/invalid JSON inputs.
        for (var i = 0; i < 16; i++)
        {
            var cfgPath = Path.Combine(_root, $"settings-{seed}-{i}.json");
            var svc = new SettingsService(cfgPath);
            string expected = "";
            switch (i % 5)
            {
                case 0:
                    var tag = new[] { "en-US", "  zh-Hant ", "zh-Hans\t", "" }[rng.Next(4)];
                    File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Language = tag }));
                    expected = AppLanguage.Normalize(tag);
                    break;
                case 1:
                    File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Language = rng.Next(100), Other = true }));
                    break;
                case 2:
                    File.WriteAllText(cfgPath, "{ broken json ::::");
                    break;
                case 3:
                    File.WriteAllText(cfgPath, "[]");
                    break;
                case 4:
                    // Missing file.
                    break;
            }

            Assert.Equal(expected, svc.LoadLanguageSync());
        }

        // 2. UiText runtime language switch + cache invalidation + non-throwing fallback property.
        var priPath = Path.Combine(AppContext.BaseDirectory, "XamlHost", "KoikatsuSceneGallery.XamlTestHost.pri");
        Assert.True(File.Exists(priPath), $"Expected compiled PRI at {priPath}");

        string[] locales = ["en-US", "zh-Hans", "zh-Hant", "  zh-Hant  ", "", "zh-Hans", "en-US"];
        string[] probeKeys =
        [
            "Meta_LanguageTag",
            "Common_OK",
            "Settings_LanguageHeader.Text",
            "Detail_FileInfo.Text",
            "Plugins_ProfileAccountSignedIn",
        ];

        try
        {
            for (var step = 0; step < 10; step++)
            {
                var raw = locales[rng.Next(locales.Length)];
                var normalized = AppLanguage.Normalize(raw);
                UiText.ConfigureLanguage(raw, priPath);

                foreach (var key in probeKeys)
                {
                    var resolved = UiText.Get(key);
                    Assert.False(string.IsNullOrWhiteSpace(resolved));
                    Assert.NotEqual(key, resolved);
                }

                if (!string.IsNullOrEmpty(normalized))
                    Assert.Equal(normalized, UiText.Get("Meta_LanguageTag"));

                // Arbitrary missing keys or bad format args must never throw.
                var missingKey = $"NonExistent.Key_{seed}_{step}";
                Assert.Equal(missingKey, UiText.Get(missingKey));
                Assert.NotNull(UiText.Format("Settings_RemoveSizeLabel", "bad-0", "extra-1"));
            }
        }
        finally
        {
            UiText.ConfigureLanguage("");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void AuthorInfoService_Property_DynamicProvidersAndLocalPriority(int seed)
    {
        var rng = new Random(seed);
        var controller = DispatcherActivation.Run(DispatcherQueueController.CreateOnDedicatedThread);
        var libRoot = Path.Combine(_root, $"lib-{seed}");
        var localAuthorDir = Path.Combine(libRoot, "Local Creator (local-abc123)");
        var fanboxDir = Path.Combine(libRoot, "FANBOX", "Fanbox Creator (creator99)");
        var pixivDir = Path.Combine(libRoot, "Pixiv", "Pixiv Creator (123456)");
        Directory.CreateDirectory(localAuthorDir);
        Directory.CreateDirectory(fanboxDir);
        Directory.CreateDirectory(pixivDir);

        var local = new LocalFolderSource();
        var fanbox = new BracketIdSource("fanbox");
        var pixiv = new NumericOrBracketSource("pixiv");
        var patreon = new BracketIdSource("patreon");
        IAuthorSource[] allSources = [local, fanbox, pixiv, patreon];

        var service = new AuthorInfoService([], controller.DispatcherQueue, new SilentLogger());
        service.UpdateRoots([libRoot]);

        var cards = new ObservableCollection<SceneCard>();
        service.Attach(cards, AuthorCardKind.Scene);
        var localCard = new SceneCard { FilePath = Path.Combine(localAuthorDir, "local.png") };
        var fanboxCard = new SceneCard { FilePath = Path.Combine(fanboxDir, "fb.png") };
        var pixivCard = new SceneCard { FilePath = Path.Combine(pixivDir, "px.png") };
        cards.Add(localCard);
        cards.Add(fanboxCard);
        cards.Add(pixivCard);

        IReadOnlyList<IAuthorSource> currentProviders = [];
        IReadOnlyDictionary<string, string> currentDest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var providerEvents = 0;
        var authorEvents = 0;
        service.ProvidersChanged += () => providerEvents++;
        service.AuthorsChanged += () => authorEvents++;

        for (var step = 0; step < 20; step++)
        {
            var mode = rng.Next(5);
            if (mode == 0)
            {
                // Repeat exact snapshot -> must return false and raise no events.
                var beforeP = providerEvents;
                var beforeA = authorEvents;
                Assert.False(service.UpdateProviders(currentProviders, currentDest));
                Assert.Equal(beforeP, providerEvents);
                Assert.Equal(beforeA, authorEvents);
                continue;
            }

            IReadOnlyList<IAuthorSource> nextProviders = mode == 1
                ? []
                : [.. allSources.Where(_ => rng.Next(2) == 0).OrderBy(_ => rng.Next())];
            if (mode >= 2 && nextProviders.Count == 0)
                nextProviders = [allSources[rng.Next(allSources.Length)]];

            var nextDest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["fanbox"] = step % 2 == 0 ? "FANBOX" : "FanboxDownloads",
                ["pixiv"] = "Pixiv",
            };

            currentProviders = nextProviders;
            currentDest = nextDest;
            service.UpdateProviders(nextProviders, nextDest);

            var expectedIds = nextProviders.Select(p => p.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(expectedIds, service.ProviderInfos.Select(p => p.ProviderId), StringComparer.OrdinalIgnoreCase);

            var activeSet = expectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var summary in service.GetSummaries())
                Assert.Contains(summary.Display.Key.ProviderId, activeSet);

            service.RebuildAssignments(cards, [], []);

            if (expectedIds.Length == 0)
            {
                Assert.All(cards, c => Assert.Null(c.Author));
                Assert.Empty(service.GetSummaries());
            }
            else if (activeSet.Contains("local"))
            {
                // Local folder claim priority must hold regardless of provider shuffle order.
                Assert.NotNull(localCard.Author);
                Assert.Equal("local", localCard.Author.Key.ProviderId);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void CapabilityRegistry_Property_NonProviderCapabilitiesNeverCastOrCollide(int seed)
    {
        var rng = new Random(seed);
        var registry = new CapabilityRegistry();
        var providerIds = new[] { "pixiv", "PIXIV", "fanbox", "patreon", "bepisdb" };
        var expectedAccountCount = 0;

        for (var i = 0; i < 20; i++)
        {
            var owner = $"plugin-{i:D2}";
            var builtIn = rng.Next(4) == 0;
            var pid = providerIds[rng.Next(providerIds.Length)];
            var regs = new List<CapabilityRegistration>();

            if (rng.Next(2) == 0)
            {
                regs.Add(new CapabilityRegistration(typeof(IAccountStatus), new PlainAccountStatus($"slot-{i}")));
                expectedAccountCount++;
            }
            if (rng.Next(2) == 0)
            {
                var dual = new DualProviderAndAccount(pid, $"dual-{i}");
                regs.Add(new CapabilityRegistration(typeof(IAccountStatus), dual));
                regs.Add(new CapabilityRegistration(typeof(IAuthorSource), dual));
                expectedAccountCount++;
            }

            // Must never throw InvalidCastException across arbitrary interleaved mixes.
            registry.Commit(owner, builtIn, regs);
        }

        var accounts = registry.All<IAccountStatus>();
        Assert.Equal(expectedAccountCount, accounts.Count);

        var authors = registry.All<IAuthorSource>();
        Assert.Equal(
            authors.Count,
            authors.Select(a => a.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    public sealed record TestMetadata(string Name);

    private sealed class CacheHarness : ControlledCachePersistence
    {
        public readonly MetadataCacheService<CharacterCard, TestMetadata> Service;

        public CacheHarness()
            => Service = new TestCache(this, CachePath, Create);

        private sealed class TestCache(
            IAppLogger logger,
            string path,
            Func<string, Action<Stream>, Action<Exception>, DebouncedDiskPersistence> persistence)
            : MetadataCacheService<CharacterCard, TestMetadata>(logger, path, null, persistence)
        {
            protected override TestMetadata Parse(CharacterCard card) => new(card.FileName);
        }
    }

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

    private sealed partial class NumericOrBracketSource(string providerId) : IAuthorSource
    {
        [GeneratedRegex(@"^(?<name>.+?)\s*\((?<id>[A-Za-z0-9_-]{2,64})\)$", RegexOptions.CultureInvariant)]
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

    private sealed class PlainAccountStatus(string slot) : IAccountStatus
    {
        public string Slot { get; } = slot;
        public Task<AccountStatus> GetStatusAsync(CancellationToken ct)
            => Task.FromResult(new AccountStatus(AccountSignInState.Unknown));
    }

    private sealed class DualProviderAndAccount(string providerId, string slot) : IAuthorSource, IAccountStatus
    {
        public string ProviderId { get; } = providerId;
        public string Slot { get; } = slot;
        public ParsedAuthor? TryParseFolderName(string folderName) => null;
        public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct) => Task.FromResult<AuthorInfo?>(null);
        public string GetProfileUrl(AuthorKey key) => "";
        public Task<AccountStatus> GetStatusAsync(CancellationToken ct)
            => Task.FromResult(new AccountStatus(AccountSignInState.Unknown));
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }
}
