# Plugin engineering conventions

## External API failure classification

Rule: Classify failures as `NotFound`, `SchemaError`, or `TransientError`; only confirmed `NotFound` may enter a short-TTL negative cache.

Why: A Pixiv schema drift was previously treated as a missing author and hid valid data for seven days.

## Shared fetch cancellation

Rule: A de-duplicated shared fetch must not use any caller's `CancellationToken`; each caller waits with `WaitAsync(token)` or an equivalent caller-local mechanism.

Why: The first Pixiv caller could cancel the shared task and force unrelated waiters to receive null.

## Injectable HTTP transport

Rule: HTTP clients must accept an injectable `HttpMessageHandler` through an internal constructor exposed to tests with `InternalsVisibleTo`; network tests must run entirely offline.

Why: The Pixiv client originally constructed its transport internally, preventing deterministic tests for malformed, failed, and delayed responses.

## Test and CI gate

Rule: Before fixing a bug or adding a feature, the repository must have a test project and CI must execute it with `dotnet test`.

Why: The Pixiv cache and cancellation fixes needed a repeatable safety net before production behavior could be changed.

## Debounced disk-cache persistence

Rule: A cache mutation increments a generation counter, marks the cache dirty, and schedules a debounced flush. A flush holds the save lock, snapshots the generation, writes atomically through an injectable writer, and clears dirty only when the generation is unchanged. Failed writes keep dirty set and retry from five seconds with exponential backoff capped at five minutes; any successful write resets the backoff.

Why: Clearing dirty before a write lost changes on I/O failure, while clearing it after an unguarded live-dictionary serialization could hide a mutation made during the write.

## Secret settings at rest

Rule: Plugin-owned secret settings must be encrypted at rest with Windows DPAPI `CurrentUser` scope and a versioned value prefix. Keep plaintext only in memory and across SDK capability calls. Legacy plaintext may remain readable but must be encrypted at the next existing save point. If decryption fails, treat the value as unset and log only the field name and failure category, never plaintext, ciphertext, or fragments of either.

Why: The SDK `Secret` value type only selects a masked editor; it does not protect plugin settings on disk. Versioned DPAPI values allow smooth migration without changing the settings JSON schema, while safe failure handling covers another computer, another Windows user, and damaged data without leaking the secret into logs.

## Plugin SDK package consumption

Rule: `SceneGallery.PluginSdk` remains a contracts-only binary package with an exact SemVer reference. Plugin projects consume its compile asset with `ExcludeAssets="runtime"` and `PrivateAssets="all"`; the host application remains the only runtime source of `SceneGallery.PluginSdk.dll`. Keep `AssemblyVersion` fixed for the lifetime of one major package version while file and informational versions follow the package version.

Validation baseline recorded at ADR-004 (2026-09-26): package version `1.3.0`, `AssemblyVersion` `1.0.0.0`; the shipped contract then reached `1.7.0`. Under [ADR-005](plugin-architecture.md) the package is now `2.0.0` with `AssemblyVersion` `2.0.0.0`, so the fixed-version rule restarts for the 2.x line and a 1.x plugin cannot bind to the 2.x contract. Package `2.1.0` (adds `IAccountStatus`) keeps `AssemblyVersion` `2.0.0.0`; its build targets write `requires.sdk` `2.1`, so a plugin built against it loads only on a 2.1+ host, while 2.0 plugins keep loading on 2.1. The host reads the assembly's informational version to derive its supported SDK major.minor and refuses a plugin whose `requires.sdk` minor is newer; there is no 1.x compatibility path.

Why: A copied SDK DLL creates a second contract type identity inside the plugin load context, while a changing assembly version can prevent an otherwise compatible 1.x plugin from binding to the host contract.

## Shared plugin infrastructure: source-only or Core

Rule: Shared persistence mechanics (debounce, generation, atomic write, retry, disposal deadlines, rate limiting, secret-at-rest protection, legacy settings reading) live in `SceneGallery.PluginCore`, a separately installed runtime assembly loaded into the default load context. Entry schemas, TTLs, key strategies, dictionary comparers, and logical mutations remain plugin-owned. A source-only `contentFiles/cs/any` package with `buildAction="Compile"` and `internal` types remains the option for something that must be compiled into one plugin only; it is no longer how the shared infrastructure ships.

Why: The original rule (ADR-001) kept every shared type compiled into each plugin so a plugin stayed one DLL. The single WebView2 host under [ADR-005](plugin-architecture.md) broke that premise: profile ownership and one browser instance per profile cannot be duplicated into each plugin, and eleven host-side `is` branches existed only because capabilities had no shared registry. Core keeps the policy/mechanics split while giving those two mechanisms a single instance.

## Plugin manifest and Core installation

Rule: A plugin declares `SceneGalleryPluginId`, `SceneGalleryPluginName`, `SceneGalleryPluginEntryType` and, when it needs the shared browser or persistence primitives, `SceneGalleryPluginRequiresCore` in its project file; `PluginSdk/build/SceneGallery.PluginSdk.targets` writes `plugin.json` next to the plugin assembly. The manifest is the only source of a plugin's id, entry type, required SDK/Core versions, update URL, browser profile slots and legacy storage names; never reintroduce `AssemblyMetadata` attributes for these. A plugin must not ship `SceneGallery.PluginSdk.dll` or `SceneGallery.PluginCore.dll`; the host supplies the SDK and the user installs `Plugins\SceneGallery.PluginCore\`.

Why: Manifest fields were once `AssemblyMetadata` strings that the host parsed with no validation, and browser profiles were hardcoded in each plugin's own code, so two plugins could not be told to share a login. A generated manifest makes the contract checkable offline by `eng/Verify-Plugin.ps1` and `eng/PluginLoadProbe` without loading the plugin, and it keeps the host from having to know any plugin's internals.

## Plugin package source provenance

Rule: Every plugin repository owns a `NuGet.config` that maps `SceneGallery.*` only to the `SceneGalleryGitHub` source. CI supplies that source's credentials through `NuGetPackageSourceCredentials_SceneGalleryGitHub` and `GITHUB_TOKEN`; credentials never enter a tracked file. Before a package exists remotely, local equivalence tests must explicitly use the application repository's `eng/PackageValidation/NuGet.config` and an isolated package cache against `artifacts/local-feed`. Do not add the local feed to the committed plugin configuration.

Why: A local fallback in the committed source list can hide a missing or inaccessible GitHub package, while relying on a populated global package cache can make a package-only build appear standalone when it is not. The explicit local config keeps pre-publication validation possible without weakening the production source mapping.

## Staged source-only extraction

Rule: Compare every plugin-local implementation before adopting a shared package, then extract one primitive per gate. Keep provider policy in the plugin wrapper, reference the exact package version, and remove the local source only after a fresh isolated restore proves the asset was compiled (source-only: the content file; Core: the compile reference, with `ExcludeAssets="runtime"` and `PrivateAssets="all"` so the plugin never ships its own copy). Existing behavior tests keep their assertions; only namespace, construction, or injection plumbing may change.

Why: Similar-looking copies can hide provider-specific semantics. One-primitive gates make an unexpected difference attributable and reversible, while isolated package restores prevent a sibling checkout, stale build output, or global package cache from falsely proving the extraction.

## Narrow callback seams for dependency cycles

Rule: Break a lower-layer-to-higher-layer dependency with the narrowest semantic callback rather than storing the higher-layer service. The callback contract must document what success means, who owns cancellation, and whether cancellation must propagate.

Why: Fanbox challenge navigation needed to probe API usability, but giving Navigator an ApiClient reference would create a cycle. A documented `Func<CancellationToken, Task<bool>>` kept Navigator dependent only on Host while preserving the linked caller/challenge token semantics.

## Evidence for runtime-only behavior moves

Rule: When extracting behavior that cannot be deterministically exercised offline, preserve the critical block statement-for-statement and record a before/after source index in addition to the available regression tests. Explicitly identify which behavior remains manually verified; source comparison is evidence for a move, not a substitute for a feasible test seam.

Why: WebView2 does not expose cancellation for an executing script. Comparing the moved `AsTask`/`WaitAsync`/abandoned-observer block proved the lifecycle fix stayed intact without pretending an offline parser suite exercised a real browser operation.

## Shared disposal deadlines and deferred persistence

Rule: The outer resource owner marks itself disposing before waiting, rejects new producers, and measures one monotonic disposal deadline. Nested owners receive only the remaining time and must not restart the timeout. Dispose execution resources before persistence; if producers outlive the deadline, force execution teardown and defer cache flush/disposal until the last producer finishes. Run dependency disposal outside the operation-count lock.

Why: Independent plugin and WebView drains could otherwise wait ten seconds each, while disposing Fanbox cache before an end-to-end producer completed allowed a later cache mutation or user-input retry to touch disposed persistence.

## Execution cleanup completion

Rule: Use `PluginCore`'s `PluginOperationDrain` with one `DisposalDeadline`. The execution-cleanup callback returns a Task representing actual cleanup termination, not merely a synchronous Dispose call that stopped waiting. Persistence may be disposed exactly once only after that Task is terminal and all admitted producers have ended. Include preview promotion in admission. Observe cleanup faults; callbacks run outside the drain lock. Native cleanup remains on its owning dispatcher.

Why: A timed-out WebView shutdown can still own live resources. Treating timeout as completion flushed persistence too early. The deadline bounds program-controlled waits; it cannot preempt synchronous callbacks, COM calls, logging, or disk I/O.

## Architecture and release gates

Rule: Each plugin checkout owns AGENTS.md, ARCHITECTURE.md, HANDOFF.md, offline regression tests, and `eng/Verify-Plugin.ps1`. Build and Release call the same gate with deployment disabled. Public API/capability baselines, compiled dependency rules, exact package metadata, shipping output, and local documentation links are checked. Dependency selectors must be nonempty and guardrail fixtures must demonstrate ordinary, static-call, and async violations. Keep test-only packages out of shipping output.

Why: Standalone agents must find the rules without a sibling checkout, and release must not bypass the tests that protect those rules. Tests constrain architecture but do not prove that an agent read or accepted a document. Intentional boundary changes require a recorded decision and compatibility evidence, not only an edited allowlist.

See [architecture decisions](plugin-architecture.md) and [current refactor handoff](plugin-refactor-handoff.md) for the maintained map. Historical task handoffs describe their original state and must not be treated as current test results.
