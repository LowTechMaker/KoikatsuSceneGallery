using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using SceneGallery.PluginCore;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.IntegrationTests;

/// <summary>
/// The plugin platform's gates (ADR-005): what the host refuses, and what it
/// must keep working. Every case here is a failure the app has to survive with
/// a clear reason, not a crash and not silence.
/// </summary>
public sealed class PluginPlatformTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sg-plugin-platform-" + Guid.NewGuid().ToString("N"));

    public PluginPlatformTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ── Manifest ───────────────────────────────────────────────────────────────

    private const string ValidManifest = """
        {
          "schema": 1,
          "id": "example",
          "name": "Example",
          "version": "2.0.0",
          "assembly": "SceneGallery.Plugin.Example.dll",
          "entryType": "SceneGallery.Plugin.Example.ExamplePlugin",
          "requires": { "sdk": "2.0", "core": "1.0" },
          "description": "Sample",
          "update": { "url": "https://example.invalid/releases" },
          "browserProfiles": [
            { "slot": "account", "defaultProfile": "pixiv-account", "allowSeparate": true, "legacyFolder": "fanbox-webview2-profile" }
          ],
          "legacyStorageNames": [ "Example" ]
        }
        """;

    [Fact]
    public void ManifestIsReadWithoutLoadingThePlugin()
    {
        var manifest = PluginManifestFile.Parse(ValidManifest);

        Assert.Equal("example", manifest.Id);
        Assert.Equal("SceneGallery.Plugin.Example.dll", manifest.Assembly);
        Assert.Equal(new Version(2, 0), manifest.RequiredSdk);
        Assert.Equal(new Version(1, 0), manifest.RequiredCore);
        Assert.Equal("pixiv-account", Assert.Single(manifest.BrowserProfiles).DefaultProfile);
        Assert.Equal("Example", Assert.Single(manifest.LegacyStorageNames));

        var sdk = manifest.ToSdkManifest();
        Assert.Equal("example", sdk.Id);
        Assert.Equal(new Version(2, 0), sdk.RequiredSdk);
        Assert.True(Assert.Single(sdk.BrowserProfiles).AllowSeparate);
    }

    [Theory]
    [InlineData("""{ "schema": 2, "id": "a", "name": "A", "version": "1", "assembly": "a.dll", "entryType": "T", "requires": { "sdk": "2.0" } }""", "schema")]
    [InlineData("""{ "schema": 1, "id": "Bad_Id", "name": "A", "version": "1", "assembly": "a.dll", "entryType": "T", "requires": { "sdk": "2.0" } }""", "id")]
    [InlineData("""{ "schema": 1, "id": "a", "name": "A", "version": "1", "assembly": "a.dll", "entryType": "T" }""", "sdk")]
    [InlineData("""{ "schema": 1, "id": "a", "name": "A", "version": "1", "assembly": "sub/a.dll", "entryType": "T", "requires": { "sdk": "2.0" } }""", "assembly")]
    [InlineData("""{ "schema": 1, "id": "a", "name": "A", "version": "1", "assembly": "a.dll", "entryType": "T", "requires": { "sdk": "2.0" }, "browserProfiles": [ { "slot": "account", "defaultProfile": "p" }, { "slot": "account", "defaultProfile": "q" } ] }""", "slot")]
    [InlineData("""{ "schema": 1, "id": "a", "name": "A", "version": "1", "assembly": "a.dll", "entryType": "T", "requires": { "sdk": "2.0" }, "browserProfiles": [ { "slot": "account", "defaultProfile": "p", "legacyFolder": "..\\outside" } ] }""", "legacyFolder")]
    public void ManifestProblemsAreReportedAsReadableText(string json, string expectedInMessage)
    {
        var exception = Assert.Throws<PluginManifestException>(() => PluginManifestFile.Parse(json));
        Assert.Contains(expectedInMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ── Catalog ────────────────────────────────────────────────────────────────

    [Fact]
    public void AnSdkOnePluginIsReportedAsNeedingAnUpdateRatherThanIgnored()
    {
        Assert.Contains("no longer loads", PluginCatalog.ProblemForSdkReference(new Version(1, 7, 0)), StringComparison.Ordinal);
        Assert.Contains("SDK 1.x", PluginCatalog.ProblemForSdkReference(new Version(1, 0, 0, 0)), StringComparison.Ordinal);
        Assert.Contains("plugin.json is missing", PluginCatalog.ProblemForSdkReference(new Version(2, 0, 0, 0)), StringComparison.Ordinal);
        Assert.Contains("Not a SceneGallery plugin", PluginCatalog.ProblemForSdkReference(null), StringComparison.Ordinal);

        Assert.Contains("Old single-DLL format", PluginCatalog.ProblemForLooseDll(new Version(1, 7, 0)), StringComparison.Ordinal);
        Assert.Contains(".zip", PluginCatalog.ProblemForLooseDll(new Version(1, 7, 0)), StringComparison.Ordinal);
        Assert.Contains("Old single-DLL format", PluginCatalog.ProblemForLooseDll(new Version(2, 1, 0, 0)), StringComparison.Ordinal);
        Assert.Contains(".zip", PluginCatalog.ProblemForLooseDll(new Version(2, 1, 0, 0)), StringComparison.Ordinal);
        Assert.Contains("Not a SceneGallery plugin", PluginCatalog.ProblemForLooseDll(null), StringComparison.Ordinal);
    }

    [Fact]
    public void SdkReferenceIsReadFromMetadataOnly()
    {
        // This test assembly is compiled against SDK 2.0, so its own reference
        // is a real 2.x reference — no plugin needs to be built for the test.
        var sdk = PluginCatalog.ReadSdkReference(typeof(PluginPlatformTests).Assembly.Location);

        Assert.NotNull(sdk);
        Assert.Equal(2, sdk!.Major);
    }

    [Fact]
    public void CatalogListsManifestPluginsAndExplainsTheRest()
    {
        var plugins = Path.Combine(_root, "Plugins");
        var good = Path.Combine(plugins, "Example");
        Directory.CreateDirectory(good);
        File.WriteAllText(Path.Combine(good, PluginManifestFile.FileName), ValidManifest);
        File.WriteAllText(Path.Combine(good, "SceneGallery.Plugin.Example.dll"), "");

        var missingAssembly = Path.Combine(plugins, "WronglyNamed");
        Directory.CreateDirectory(missingAssembly);
        File.WriteAllText(Path.Combine(missingAssembly, PluginManifestFile.FileName), ValidManifest);

        // A folder without a manifest: some old plugin.
        var sdk1 = Path.Combine(plugins, "Old");
        Directory.CreateDirectory(sdk1);
        File.Copy(typeof(PluginPlatformTests).Assembly.Location, Path.Combine(sdk1, "Old.dll"));

        // A loose DLL directly inside Plugins\.
        File.Copy(typeof(PluginPlatformTests).Assembly.Location, Path.Combine(plugins, "LoosePlugin.dll"));

        var candidates = PluginCatalog.Discover(plugins);

        var loaded = Assert.Single(candidates, c => c.Manifest is not null);
        Assert.Equal("example", loaded.Manifest!.Id);

        Assert.Contains(candidates, c => c.Problem?.Contains("not in the plugin's folder", StringComparison.Ordinal) == true);
        // Compiled against 2.0 in a folder with no plugin.json.
        Assert.Contains(candidates, c => c.DisplayName == "Old" && c.Problem?.Contains("plugin.json is missing", StringComparison.Ordinal) == true);
        // Loose DLL directly in Plugins\.
        Assert.Contains(candidates, c => c.DisplayName == "LoosePlugin" && c.Problem?.Contains("Old single-DLL format", StringComparison.Ordinal) == true && c.Problem.Contains(".zip", StringComparison.Ordinal));
    }

    // ── SDK version ────────────────────────────────────────────────────────────

    [Fact]
    public void TheHostProvidesSdkTwoPointOne()
        => Assert.Equal(new Version(2, 1), PluginService.HostSdkVersion);

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    public void PluginsBuiltForAnSdkUpToTheHostsMinorLoad(int major, int minor)
        => Assert.Null(PluginService.CheckSdk(new Version(major, minor), PluginService.HostSdkVersion));

    [Fact]
    public void APluginNeedingANewerSdkMinorIsRefusedWithBothVersions()
    {
        var problem = PluginService.CheckSdk(new Version(2, 2), PluginService.HostSdkVersion);

        Assert.NotNull(problem);
        Assert.Contains("SDK 2.2", problem, StringComparison.Ordinal);
        Assert.Contains($"SDK {PluginService.HostSdkVersion.ToString(2)}", problem, StringComparison.Ordinal);
        Assert.Contains("Update the app", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APluginRequiringSdkTwoPointTwoIsListedAsFailedWithoutBeingLoaded()
    {
        var plugins = Path.Combine(_root, "Plugins");
        var folder = Path.Combine(plugins, "Example");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, PluginManifestFile.FileName),
            ValidManifest.Replace("\"sdk\": \"2.0\", \"core\": \"1.0\"", "\"sdk\": \"2.2\", \"core\": null", StringComparison.Ordinal));
        // Not a real assembly: the SDK check has to refuse it before anything is loaded.
        File.WriteAllText(Path.Combine(folder, "SceneGallery.Plugin.Example.dll"), "");
        var service = CreateService(plugins);

        await service.LoadAsync("en");

        var info = Assert.Single(service.Plugins);
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("SDK 2.2", info.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheManifestTargetsDeclareTheSdkMinorTheyShipWith()
    {
        // plugin.json's requires.sdk comes from the SDK package's build targets;
        // it must name the version the host reports, or a plugin built against
        // this SDK would be refused by this host.
        var targets = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "SceneGallery.PluginSdk", "build", "SceneGallery.PluginSdk.targets"));
        Assert.Contains(
            $"<SceneGalleryPluginSdkVersion>{PluginService.HostSdkVersion.ToString(2)}</SceneGalleryPluginSdkVersion>",
            targets,
            StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "SceneGallery.PluginSdk", "SceneGallery.PluginSdk.csproj")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root with src/SceneGallery.PluginSdk/ not found above the test output.");
    }

    // ── Core ───────────────────────────────────────────────────────────────────

    [Fact]
    public void CoreRequirementIsCheckedAgainstTheInstalledVersion()
    {
        Assert.Null(CoreLoader.Check(null, new CoreStatus(null, null)));
        Assert.Null(CoreLoader.Check(new Version(1, 0), new CoreStatus(new Version(1, 2), null)));

        var missing = CoreLoader.Check(new Version(1, 0), new CoreStatus(null, "not installed"));
        Assert.Contains("not installed", missing, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1.0", missing, StringComparison.Ordinal);

        Assert.Contains("1.0", CoreLoader.Check(new Version(1, 1), new CoreStatus(new Version(1, 0), null)), StringComparison.Ordinal);
        // A newer major is not interchangeable: the contract may have changed.
        Assert.NotNull(CoreLoader.Check(new Version(1, 0), new CoreStatus(new Version(2, 0), null)));
    }

    // ── Capability registry ────────────────────────────────────────────────────

    private sealed class Capability(string providerId) : IProviderCapability
    {
        public string ProviderId { get; } = providerId;
    }

    private sealed class PlainAccountStatus(string slot) : IAccountStatus
    {
        public string Slot { get; } = slot;
        public Task<AccountStatus> GetStatusAsync(CancellationToken ct) => Task.FromResult(new AccountStatus(AccountSignInState.Unknown));
    }

    private sealed class ProviderBackedAccountStatus(string providerId, string slot) : IProviderCapability, IAccountStatus
    {
        public string ProviderId { get; } = providerId;
        public string Slot { get; } = slot;
        public Task<AccountStatus> GetStatusAsync(CancellationToken ct) => Task.FromResult(new AccountStatus(AccountSignInState.Unknown));
    }

    [Fact]
    public void NonProviderCapabilityOnProviderInstance_DoesNotClashOrCastAgainstOtherPlugins()
    {
        var registry = new CapabilityRegistry();
        var plain = new PlainAccountStatus("account");
        var providerBacked = new ProviderBackedAccountStatus("pixiv", "account");

        Assert.Empty(registry.Commit("fanbox", builtIn: false, [new CapabilityRegistration(typeof(IAccountStatus), plain)]));
        Assert.Empty(registry.Commit("pixiv", builtIn: false, [new CapabilityRegistration(typeof(IAccountStatus), providerBacked)]));

        Assert.Equal(2, registry.All<IAccountStatus>().Count);
    }

    [Fact]
    public void TwoPluginsCannotClaimTheSameProviderIdForTheSameCapability()
    {
        var registry = new CapabilityRegistry();
        var first = new Capability("pixiv");
        var second = new Capability("PIXIV");

        Assert.Empty(registry.Commit("first", builtIn: false, [new CapabilityRegistration(typeof(IProviderCapability), first)]));
        var refusals = registry.Commit("second", builtIn: false, [new CapabilityRegistration(typeof(IProviderCapability), second)]);

        Assert.Contains("already provides it", Assert.Single(refusals), StringComparison.Ordinal);
        Assert.Same(first, Assert.Single(registry.All<IProviderCapability>()));
        Assert.Same(first, registry.ForProvider<IProviderCapability>("pixiv"));
    }

    [Fact]
    public void BuiltInsSortAfterInstalledPluginsWhateverTheOrderTheyRegisterIn()
    {
        var registry = new CapabilityRegistry();
        registry.Commit("builtin.local-sources", builtIn: true, [new CapabilityRegistration(typeof(IProviderCapability), new Capability("local"))]);
        registry.Commit("pixiv", builtIn: false, [new CapabilityRegistration(typeof(IProviderCapability), new Capability("pixiv"))]);

        Assert.Equal(["pixiv", "local"], registry.All<IProviderCapability>().Select(c => c.ProviderId));
        Assert.Equal(["pixiv"], registry.ForPlugin<IProviderCapability>("pixiv").Select(c => c.ProviderId));
    }

    // ── Settings ───────────────────────────────────────────────────────────────

    private static readonly SettingDefinition[] Definitions =
    [
        new("destinationFolderName", "Destination", null, SettingKind.Text, DefaultValue: "Pixiv"),
        new("intervalMinutes", "Interval", null, SettingKind.Integer, DefaultValue: "30"),
        new("enabled", "Enabled", null, SettingKind.Boolean, DefaultValue: "true"),
        new("apiKey", "API key", null, SettingKind.Secret),
    ];

    private static PluginSettingsStore CreateStore(string directory, List<string>? log = null)
        => new(directory, message => log?.Add(message));

    [Fact]
    public void UnsetSettingsAnswerWithTheirDefault()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var store = CreateStore(directory);
        store.Define(Definitions);

        Assert.Equal("Pixiv", store.Get("destinationFolderName"));
        Assert.Null(store.Get("apiKey"));
    }

    [Fact]
    public void ValuesThatDoNotFitTheirKindAreRefusedWithTextForTheUser()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var store = CreateStore(directory);
        store.Define(Definitions);

        Assert.Throws<ArgumentException>(() => store.Set("intervalMinutes", "soon"));
        Assert.Throws<ArgumentException>(() => store.Set("enabled", "maybe"));
        Assert.Throws<ArgumentException>(() => store.Set("notDeclared", "x"));

        store.Set("intervalMinutes", "45");
        Assert.Equal("45", store.Get("intervalMinutes"));
        // The settings dialog's empty box means "back to the default".
        store.SetFromUser("intervalMinutes", "");
        Assert.Equal("30", store.Get("intervalMinutes"));
    }

    [Fact]
    public void SecretsAreEncryptedOnDiskAndComeBackReadable()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var store = CreateStore(directory);
        store.Define(Definitions);
        store.Set("apiKey", "sauceNaoApiKey");

        var file = File.ReadAllText(Path.Combine(directory, PluginSettingsStore.FileName));
        Assert.DoesNotContain("sauceNaoApiKey", file, StringComparison.Ordinal);
        Assert.Contains(DpapiSecretProtector.Prefix, file, StringComparison.Ordinal);

        var reloaded = CreateStore(directory);
        reloaded.Define(Definitions);
        Assert.Equal("sauceNaoApiKey", reloaded.Get("apiKey"));
    }

    [Fact]
    public void EarliestSettingsAreImportedOnlyWhenTheHostHasNoneYet()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var store = CreateStore(directory);
        store.Define(Definitions);
        store.ImportLegacy(() => new Dictionary<string, string?>
        {
            ["destinationFolderName"] = "Pixiv Old",
            ["intervalMinutes"] = "12",
            ["unknownKey"] = "ignored",
        });

        Assert.Equal("Pixiv Old", store.Get("destinationFolderName"));
        Assert.Equal("12", store.Get("intervalMinutes"));

        // Second run: the host file exists, so the old reader must not be called.
        var calls = 0;
        var reloaded = CreateStore(directory);
        reloaded.Define(Definitions);
        reloaded.ImportLegacy(() => { calls++; return new Dictionary<string, string?> { ["destinationFolderName"] = "Other" }; });

        Assert.Equal(0, calls);
        Assert.Equal("Pixiv Old", reloaded.Get("destinationFolderName"));
    }

    [Fact]
    public void AFailedLegacyImportKeepsTheOldFileAndUsesDefaults()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var log = new List<string>();
        var store = CreateStore(directory, log);
        store.Define(Definitions);
        store.ImportLegacy(() => throw new InvalidDataException("bad file"));

        Assert.Equal("Pixiv", store.Get("destinationFolderName"));
        Assert.Contains(log, line => line.Contains("left unchanged", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnreadableSettingsFileIsMovedAsideRatherThanDeleted()
    {
        var directory = Path.Combine(_root, "settings");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, PluginSettingsStore.FileName);
        File.WriteAllText(path, "{ not json");

        var store = CreateStore(directory);
        store.Define(Definitions);

        Assert.Equal("Pixiv", store.Get("destinationFolderName"));
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(directory, PluginSettingsStore.FileName + ".unreadable-*"));
    }

    // ── Browser profiles ───────────────────────────────────────────────────────

    private static readonly ManifestBrowserProfile AccountSlot = new("account", "pixiv-account", AllowSeparate: true, LegacyFolder: null);

    private BrowserProfileService CreateProfiles(out string profilesRoot)
    {
        profilesRoot = Path.Combine(_root, "Profiles");
        return new BrowserProfileService(profilesRoot, Path.Combine(profilesRoot, BrowserProfileService.ChoicesFileName), (_, _) => { });
    }

    [Fact]
    public async Task SlotsNamingTheSameProfileShareItAndCountTheirLeases()
    {
        var profiles = CreateProfiles(out _);
        profiles.RegisterSlots("pixiv", Path.Combine(_root, "pixiv"), [AccountSlot]);
        profiles.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);

        var pixiv = await profiles.AcquireAsync("pixiv", "account", CancellationToken.None);
        var fanbox = await profiles.AcquireAsync("fanbox", "account", CancellationToken.None);

        Assert.Equal("pixiv-account", pixiv.ProfileId);
        Assert.Equal(pixiv.UserDataFolder, fanbox.UserDataFolder);
        Assert.True(pixiv.IsShared);
        Assert.Equal(2, profiles.LeaseCount("pixiv-account"));

        await pixiv.DisposeAsync();
        Assert.Equal(1, profiles.LeaseCount("pixiv-account"));
        await fanbox.DisposeAsync();
        Assert.Equal(0, profiles.LeaseCount("pixiv-account"));
    }

    [Fact]
    public async Task ASlotCanBeGivenItsOwnProfileWhenTheManifestAllows()
    {
        var profiles = CreateProfiles(out _);
        profiles.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);
        profiles.RegisterSlots("strict", Path.Combine(_root, "strict"), [AccountSlot with { AllowSeparate = false }]);

        profiles.SetSeparate("fanbox", "account", true);
        Assert.True(profiles.IsSeparate("fanbox", "account"));
        Assert.Equal("fanbox-account", profiles.ProfileFor("fanbox", "account"));
        Assert.Equal("pixiv-account", profiles.ProfileFor("strict", "account"));
        Assert.Throws<InvalidOperationException>(() => profiles.SetSeparate("strict", "account", true));

        await using var lease = await profiles.AcquireAsync("fanbox", "account", CancellationToken.None);
        Assert.False(lease.IsShared);
    }

    [Fact]
    public void SlotsForListsThePluginsSharingAProfile()
    {
        var profiles = CreateProfiles(out _);
        profiles.RegisterSlots("pixiv", Path.Combine(_root, "pixiv"), [AccountSlot]);
        profiles.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);
        profiles.RegisterSlots("patreon", Path.Combine(_root, "patreon"), [new ManifestBrowserProfile("account", "patreon", AllowSeparate: false, LegacyFolder: null)]);

        var fanbox = Assert.Single(profiles.SlotsFor("fanbox"));
        Assert.Equal("account", fanbox.Slot);
        Assert.Equal("pixiv-account", fanbox.ProfileId);
        Assert.True(fanbox.AllowSeparate);
        Assert.False(fanbox.IsSeparate);
        Assert.Equal(["pixiv"], fanbox.SharedWith);

        Assert.Equal(["fanbox"], Assert.Single(profiles.SlotsFor("pixiv")).SharedWith);

        var patreon = Assert.Single(profiles.SlotsFor("patreon"));
        Assert.Equal("patreon", patreon.ProfileId);
        Assert.False(patreon.AllowSeparate);
        Assert.Empty(patreon.SharedWith);

        Assert.Empty(profiles.SlotsFor("not-registered"));
    }

    [Fact]
    public void ASeparateSlotNoLongerSharesItsProfile()
    {
        var profiles = CreateProfiles(out _);
        profiles.RegisterSlots("pixiv", Path.Combine(_root, "pixiv"), [AccountSlot]);
        profiles.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);

        profiles.SetSeparate("fanbox", "account", true);

        var fanbox = Assert.Single(profiles.SlotsFor("fanbox"));
        Assert.True(fanbox.IsSeparate);
        Assert.Equal(profiles.ProfileFor("fanbox", "account"), fanbox.ProfileId);
        Assert.Empty(fanbox.SharedWith);
        Assert.Empty(Assert.Single(profiles.SlotsFor("pixiv")).SharedWith);
    }

    [Fact]
    public async Task SeparatingASlotWhoseNameSpellsItsDefaultProfileStillGivesItItsOwn()
    {
        // Plugin "pixiv" + slot "account" = "pixiv-account", its own default.
        var profiles = CreateProfiles(out _);
        profiles.RegisterSlots("pixiv", Path.Combine(_root, "pixiv"), [AccountSlot]);
        profiles.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);

        profiles.SetSeparate("pixiv", "account", true);

        var pixiv = Assert.Single(profiles.SlotsFor("pixiv"));
        Assert.NotEqual("pixiv-account", pixiv.ProfileId);
        Assert.True(pixiv.IsSeparate);
        Assert.Empty(pixiv.SharedWith);
        Assert.Equal("pixiv-account", profiles.ProfileFor("fanbox", "account"));

        await using var lease = await profiles.AcquireAsync("pixiv", "account", CancellationToken.None);
        Assert.False(lease.IsShared);
        Assert.Equal(pixiv.ProfileId, lease.ProfileId);
    }

    [Fact]
    public void SeparateChoicesPersistAcrossInstances()
    {
        var first = CreateProfiles(out _);
        first.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);
        first.SetSeparate("fanbox", "account", true);

        var second = CreateProfiles(out _);
        second.RegisterSlots("pixiv", Path.Combine(_root, "pixiv"), [AccountSlot]);
        second.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);

        Assert.True(second.IsSeparate("fanbox", "account"));
        var fanbox = Assert.Single(second.SlotsFor("fanbox"));
        Assert.True(fanbox.IsSeparate);
        Assert.Equal("fanbox-account", fanbox.ProfileId);
        Assert.Empty(fanbox.SharedWith);

        second.SetSeparate("fanbox", "account", false);
        var third = CreateProfiles(out _);
        third.RegisterSlots("fanbox", Path.Combine(_root, "fanbox"), [AccountSlot]);
        Assert.False(third.IsSeparate("fanbox", "account"));
    }

    [Fact]
    public async Task ALegacyLoginFolderIsMovedIntoTheNewProfile()
    {
        var profiles = CreateProfiles(out var root);
        var storage = Path.Combine(_root, "fanbox");
        var legacy = Path.Combine(storage, "fanbox-webview2-profile");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "Cookies"), "signed-in");

        profiles.RegisterSlots("fanbox", storage, [AccountSlot with { LegacyFolder = "fanbox-webview2-profile" }]);

        await using var lease = await profiles.AcquireAsync("fanbox", "account", CancellationToken.None);

        Assert.Equal(Path.Combine(root, "pixiv-account"), lease.UserDataFolder);
        Assert.True(File.Exists(Path.Combine(lease.UserDataFolder, "Cookies")));
        Assert.False(Directory.Exists(legacy));
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    private sealed class FakePlugin(
        Func<IPluginContext, CancellationToken, Task>? initialize = null,
        Func<ValueTask>? dispose = null) : IPlugin
    {
        public Task InitializeAsync(IPluginContext context, CancellationToken ct)
            => initialize?.Invoke(context, ct) ?? Task.CompletedTask;

        public ValueTask DisposeAsync() => dispose?.Invoke() ?? ValueTask.CompletedTask;
    }

    private PluginContext CreateContext(BrowserProfileService? profiles = null)
    {
        var storage = Path.Combine(_root, "storage");
        Directory.CreateDirectory(storage);
        profiles ??= CreateProfiles(out _);
        return new PluginContext(
            new PluginManifest("example", "Example", "2.0.0", null, null, new Version(2, 0), null, []),
            storage,
            "en",
            new PluginLog(_ => { }, _ => { }),
            CreateStore(storage),
            new HostUserInteraction(),
            profiles.For("example"),
            CancellationToken.None);
    }

    [Fact]
    public async Task InitializationThatOutlivesItsDeadlineIsReportedAsAFailure()
    {
        var never = new TaskCompletionSource();
        var plugin = new FakePlugin(async (_, ct) =>
        {
            try { await never.Task.WaitAsync(ct); } catch (OperationCanceledException) { }
        });
        var context = CreateContext();

        var error = await PluginLifecycle.InitializeAsync(
            plugin, context, TimeSpan.FromMilliseconds(50), _ => { });

        Assert.Contains("Did not finish initializing", error, StringComparison.Ordinal);
        // Sealed either way, so a late Register from the timed-out plugin throws
        // inside the plugin instead of reaching the registry.
        Assert.Throws<InvalidOperationException>(() => context.Register(new Capability("late")));
        never.SetResult();
    }

    [Fact]
    public async Task InitializationThatThrowsIsReportedWithItsMessage()
    {
        var plugin = new FakePlugin((_, _) => throw new InvalidOperationException("boom"));
        var context = CreateContext();

        var error = await PluginLifecycle.InitializeAsync(plugin, context, TimeSpan.FromSeconds(5), _ => { });

        Assert.Equal("Initialization failed: boom", error);
    }

    [Fact]
    public async Task ShutdownReturnsThePluginsThatMissTheDeadline()
    {
        var patience = new TaskCompletionSource();
        var quick = new FakePlugin();
        var slow = new FakePlugin(dispose: () => new ValueTask(patience.Task));
        var instances = new[]
        {
            new PluginInstance("quick", quick, new CancellationTokenSource()),
            new PluginInstance("slow", slow, new CancellationTokenSource()),
        };
        var crashLogs = new List<string>();

        var unfinished = await PluginLifecycle.ShutdownAsync(
            instances, TimeSpan.FromMilliseconds(50), (id, _) => crashLogs.Add(id));

        Assert.Equal(["slow"], unfinished);
        Assert.All(instances, instance => Assert.True(instance.Stopping.IsCancellationRequested));
        patience.SetResult();
    }

    [Fact]
    public async Task ShutdownReportsNothingWhenEveryPluginFinishesInTime()
    {
        var disposed = 0;
        var instances = new[]
        {
            new PluginInstance("a", new FakePlugin(dispose: () => { disposed++; return ValueTask.CompletedTask; }), new CancellationTokenSource()),
        };

        var unfinished = await PluginLifecycle.ShutdownAsync(instances, TimeSpan.FromSeconds(5), (_, _) => { });

        Assert.Empty(unfinished);
        Assert.Equal(1, disposed);
    }

    // ── Account status (SDK 2.1) ───────────────────────────────────────────────

    private sealed class SilentLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }

    private sealed class FakeAccountStatus(string slot, Func<CancellationToken, Task<AccountStatus>> getStatus) : IAccountStatus
    {
        public string Slot { get; } = slot;

        public Task<AccountStatus> GetStatusAsync(CancellationToken ct) => getStatus(ct);
    }

    private PluginService CreateService(string? pluginsDirectory = null)
    {
        var appData = Path.Combine(_root, "AppData");
        var storage = Path.Combine(appData, "Plugins");
        Directory.CreateDirectory(storage);
        return new PluginService(
            new SilentLogger(),
            storage,
            pluginsDirectory ?? Path.Combine(_root, "NoPlugins"),
            Path.Combine(appData, "Profiles"));
    }

    private string PluginLogText()
    {
        var path = Path.Combine(_root, "AppData", AppFiles.PluginsLog);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static void RegisterAccountStatus(PluginService service, string pluginId, params IAccountStatus[] reporters)
        => Assert.Empty(service.Capabilities.Commit(
            pluginId,
            builtIn: false,
            [.. reporters.Select(r => new CapabilityRegistration(typeof(IAccountStatus), r))]));

    [Fact]
    public async Task AccountStatusIsTheOneReportedForTheRequestedSlot()
    {
        var service = CreateService();
        RegisterAccountStatus(service, "example",
            new FakeAccountStatus("account", _ => Task.FromResult(new AccountStatus(AccountSignInState.SignedOut, null))),
            new FakeAccountStatus("other", _ => Task.FromResult(new AccountStatus(AccountSignInState.SignedIn, "  Someone  "))));

        Assert.Equal(["account", "other"], service.AccountStatusSlotsFor("example"));

        var other = await service.GetAccountStatusAsync("example", "OTHER", CancellationToken.None);
        Assert.Equal(new AccountStatus(AccountSignInState.SignedIn, "Someone"), other);

        var account = await service.GetAccountStatusAsync("example", "account", CancellationToken.None);
        Assert.Equal(AccountSignInState.SignedOut, account!.State);
    }

    [Fact]
    public async Task APluginWithoutAccountStatusReportsNothing()
    {
        var service = CreateService();
        RegisterAccountStatus(service, "someone-else",
            new FakeAccountStatus("account", _ => Task.FromResult(new AccountStatus(AccountSignInState.SignedIn, "x"))));

        Assert.Empty(service.AccountStatusSlotsFor("example"));
        Assert.Null(await service.GetAccountStatusAsync("example", "account", CancellationToken.None));
        // A slot the plugin does not report on is "nothing" too, not Unknown.
        Assert.Null(await service.GetAccountStatusAsync("someone-else", "missing", CancellationToken.None));
    }

    [Fact]
    public async Task AThrowingAccountStatusIsUnknownAndOnlyItsTypeIsLogged()
    {
        var service = CreateService();
        RegisterAccountStatus(service, "example",
            new FakeAccountStatus("account", _ => throw new InvalidOperationException("account-detail-in-message")),
            new FakeAccountStatus("async", async ct =>
            {
                await Task.Yield();
                throw new IOException("account-detail-in-message");
            }),
            new FakeAccountStatus("null", _ => Task.FromResult<AccountStatus>(null!)));

        Assert.Equal(AccountSignInState.Unknown, (await service.GetAccountStatusAsync("example", "account", CancellationToken.None))!.State);
        Assert.Equal(AccountSignInState.Unknown, (await service.GetAccountStatusAsync("example", "async", CancellationToken.None))!.State);
        Assert.Equal(AccountSignInState.Unknown, (await service.GetAccountStatusAsync("example", "null", CancellationToken.None))!.State);

        var log = PluginLogText();
        Assert.Contains(typeof(InvalidOperationException).FullName!, log, StringComparison.Ordinal);
        Assert.Contains(typeof(IOException).FullName!, log, StringComparison.Ordinal);
        Assert.DoesNotContain("account-detail-in-message", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHangingAccountStatusIsUnknownWithinTheTimeoutAndIsCancelled()
    {
        var service = CreateService();
        var pluginToken = new TaskCompletionSource<CancellationToken>();
        var never = new TaskCompletionSource<AccountStatus>();
        RegisterAccountStatus(service, "example",
            new FakeAccountStatus("account", ct => { pluginToken.TrySetResult(ct); return never.Task; }));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var status = await service.GetAccountStatusAsync("example", "account", TimeSpan.FromMilliseconds(100), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AccountSignInState.Unknown, status!.State);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        // The abandoned call is told to stop.
        Assert.True((await pluginToken.Task).IsCancellationRequested);
        never.SetResult(new AccountStatus(AccountSignInState.SignedIn, null));
    }

    [Fact]
    public async Task ABlockingAccountStatusDoesNotHoldTheCallerPastTheTimeout()
    {
        var service = CreateService();
        using var release = new ManualResetEventSlim();
        RegisterAccountStatus(service, "example",
            new FakeAccountStatus("account", _ =>
            {
                release.Wait(TimeSpan.FromSeconds(10)); // blocks before returning a task
                return Task.FromResult(new AccountStatus(AccountSignInState.SignedIn, null));
            }));

        var status = await service.GetAccountStatusAsync("example", "account", TimeSpan.FromMilliseconds(100), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(AccountSignInState.Unknown, status!.State);
        release.Set();
    }

    [Fact]
    public async Task ClosingTheDialogCancelsTheCheck()
    {
        var service = CreateService();
        var never = new TaskCompletionSource<AccountStatus>();
        RegisterAccountStatus(service, "example", new FakeAccountStatus("account", _ => never.Task));
        using var closed = new CancellationTokenSource();

        var check = service.GetAccountStatusAsync("example", "account", TimeSpan.FromSeconds(30), closed.Token);
        closed.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(5)));
        never.SetResult(new AccountStatus(AccountSignInState.SignedOut, null));
    }

    // ── Load context ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Microsoft.Web.WebView2.Core")]
    [InlineData("Microsoft.Web.WebView2.Core.Projection")]
    [InlineData("Microsoft.Windows.SDK.NET")]
    [InlineData("WinRT.Runtime")]
    public void WebView2AndWinRtAssembliesStayInTheDefaultContext(string name)
        => Assert.True(PluginLoadContext.IsProcessWideAssembly(name));

    [Theory]
    [InlineData("SceneGallery.Plugin.BepisDb")]
    [InlineData("Newtonsoft.Json")]
    [InlineData("")]
    [InlineData(null)]
    public void EverythingElseLoadsIntoThePluginContext(string? name)
        => Assert.False(PluginLoadContext.IsProcessWideAssembly(name));
}
