# KoikatsuSceneGallery

A fast Windows desktop card library, importer, and launcher for **Koikatsu (KK)** and **Koikatsu Sunshine (KKS)**.

[Download Latest Release](https://github.com/LowTechMaker/KoikatsuSceneGallery/releases) · [Feature Showcase & Screenshots](https://lowtechmaker.github.io/KoikatsuSceneGallery/) · [Report an Issue](https://github.com/LowTechMaker/KoikatsuSceneGallery/issues)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="site/src/assets/screenshots/hero-dark.webp" />
  <source media="(prefers-color-scheme: light)" srcset="site/src/assets/screenshots/hero-light.webp" />
  <img alt="KoikatsuSceneGallery main scene library" src="site/src/assets/screenshots/hero-dark.webp" />
</picture>

---

## Why I Built This

I had over 30,000 Koikatsu cards sitting on my drive — and somehow I only ever played the same thing.

Sound familiar?

- **Checking a card took too much effort.** Want to know what a scene actually looks like or if you have its mods? Launch the game, open Studio, drag the card in, wait for it to load... by that point, the mood is gone.
- **Organizing felt like a second job.** Cards scattered across Downloads, chat logs, and six layers of nested folders. Renaming files one by one and playing whack-a-mole with `card (1).png` duplicates killed all motivation.
- **Finding anything was a memory test.** Filenames tell you nothing, so when you can't find what you're looking for, you just go back to the same 5 cards you always use.

So I built **KoikatsuSceneGallery** so my entire collection can actually be seen, browsed, and enjoyed without turning card hoarding into an unpaid data-entry gig.

---

## What It Does

- **Smooth even at 30,000+ cards**
  Built for large libraries from the ground up, scrolling a huge library feels just as snappy as scrolling thirty cards. Startup scans skip unchanged files instead of re-reading every PNG on your drive.
- **Inspect cards without opening the game**
  Reads **Scene**, **Character**, and **Coordinate** PNG cards directly — preview thumbnails, creators, tags, and required plugins right on your desktop.
- **Know about missing mods *before* you launch**
  Compares each card's required mod list against what you actually have installed, so you won't need to find out a scene is missing 3 mods *after* waiting for Studio to load.
- **Drop-in import that doesn't fight you**
  Drag PNG cards, `.zipmod` files, or archives straight into the window:
  - **Content-based duplicate detection** — recognizes duplicates by the actual card data, not the filename (so `(1)` copies and re-compressed previews won't slip through).
  - **Auto-recognition & batch review** — fills in creator, post, and rating automatically when a source plugin recognizes the card; unknown cards can be reviewed and tagged in batches instead of one popup at a time.
  - **All-or-nothing import** — if something fails mid-batch, the whole import rolls back cleanly instead of leaving half-moved files behind, with errors on top of the page.
- **Organize by metadata, not folder trees**
  Filter by creator, tags, posts, rating, Favorites, **Want to Try**, or **Played** without ever moving files around. Stuck deciding? Use the **Launcher** ("What to play today?") or **Random Discovery** to surface forgotten gems from your own library.
- **One-click launcher**
  Jump straight into the right Koikatsu or Koikatsu Sunshine installation when you find what you want.

---

## Getting Started

### Requirements

- **OS:** Windows 10 (version 1809 or newer) or Windows 11 (64-bit / x64)
- **Games:** Koikatsu (KK) and/or Koikatsu Sunshine (KKS)
- **Runtime:** None required — the release zip is self-contained (includes .NET and Windows App SDK).

### Installation

1. Download the latest zip from the [Releases](https://github.com/LowTechMaker/KoikatsuSceneGallery/releases) page.
2. *(Optional)* Verify the archive's SHA256 checksum against `SHA256SUMS.txt` attached to the release.
3. Extract the archive to any folder you like (no installer needed).
4. Run `KoikatsuSceneGallery.exe`.
   - **Windows SmartScreen:** Release executables are currently unsigned, so Windows Defender SmartScreen may display *"Windows protected your PC"* on first launch. After verifying the checksum, click **More info → Run anyway** to start the app.
5. Add your Koikatsu / Koikatsu Sunshine game folder(s) in Settings and let the initial scan finish.

### Data Locations & Uninstalling

No registry keys or background Windows services are installed. All local data stays in predictable folders:

- **App data (settings, caches, logs, backups, plugins, WebView2 profiles):** `%LOCALAPPDATA%\KoikatsuSceneGallery\` (or the standard MSIX per-package `LocalState` folder if packaged).
- **Library metadata (created only when you favorite, rate, annotate, or import cards):** `.scenegallery\` inside your library root.
- **Optional game-folder files:** `<Game>\UserData\SceneGallery\index.json` (only if Studio Companion sync is enabled) and `<Game>\mods\SceneGallery\` (only for mods you import through the app).

To uninstall completely, delete the extracted application folder and `%LOCALAPPDATA%\KoikatsuSceneGallery\`. Remove `.scenegallery\` from your library folder only if you do not want to keep your Favorites, ratings, and annotations.

### Building from Source

Requires Windows 10/11 (x64) and the **.NET 10 SDK**:

```powershell
# Build the application and core libraries (without local sibling plugin repos)
dotnet build KoikatsuSceneGallery.sln -p:Platform=x64 -p:BuildLocalPlugins=false

# Run headless Core unit tests
dotnet test tests/KoikatsuSceneGallery.Tests/KoikatsuSceneGallery.Tests.csproj

# Run Windows integration tests
dotnet test tests/KoikatsuSceneGallery.IntegrationTests/KoikatsuSceneGallery.IntegrationTests.csproj
```

---

## Optional Plugins & In-Game Companion

By default, **KoikatsuSceneGallery makes zero network requests** — browsing, scanning, importing, missing-mod checks, and launching are completely offline.

The built-in **Plugin & Mod Updates** page only connects over HTTPS (to `api.github.com` for `IllusionMods` and any HTTPS update sources you add) when you click **Check now** or explicitly enable daily background checks in Settings.

### Desktop Plugins

You can drop standalone plugins into the app's plugins folder (accessible from **Settings → Plugins**) to add online source lookup:

> [!WARNING]
> **Plugin Trust Model:** Plugins are loaded via `AssemblyLoadContext` for dependency isolation, **not** a security sandbox. Every installed plugin DLL executes in-process with your full Windows user permissions. Only install plugins from sources you trust.

| Plugin | What it adds |
| --- | --- |
| [**Pixiv Authors**](https://github.com/LowTechMaker/pixiv-data-plugin) | Creator & artwork metadata lookup, tag translations, and SauceNAO lookup |
| [**Fanbox**](https://github.com/LowTechMaker/FanboxWebView2Plugin) | Recognize and fetch creator/post metadata from Fanbox |
| [**BepisDB**](https://github.com/LowTechMaker/BepisDbPlugin) | Look up card metadata from BepisDB |

### In-Game Studio Browser

- **SceneGallery Studio Companion** (`SceneGallery-InGamePicker`) — An optional BepInEx plugin for KK / KKS CharaStudio. It reads the index generated by this desktop app so you can browse your shelves (Want to Try, Favorites, Recent, Random Discovery), filter by tags or creators, see missing-mod hints, and load cards right inside Studio.

---

## FAQ

**Is this app safe?**\
I used for like months and nothing happened to my computer, so ¯\_(ツ)_/¯.

**Will this move, rename, or modify my existing cards?**\
No. Scanning your existing game folders is read-only. Files are only written when you explicitly use the Import flow — and even then, imports run as a rollback-safe transaction.

**Does it support Honey Select 2 (HS2) or AI-Shoujo?**\
No, KoikatsuSceneGallery is built specifically for **Koikatsu (KK)** and **Koikatsu Sunshine (KKS)**.

**Why does the missing-mod indicator say "Checking..." at first?**\
The app waits until your installed mod list is fully verified before reporting missing mods — better to wait a couple of seconds and be right than flash false "missing mod" warnings.

**Do I need to log into Pixiv or Fanbox to use this?**\
Not at all. Those integrations only exist if you choose to install their optional plugins. Any API keys or browser sessions you configure stay strictly on your local PC (protected via Windows DPAPI and isolated WebView2 profiles).

**Where can I see screenshots before downloading?**\
Check out the [Feature Showcase](https://lowtechmaker.github.io/KoikatsuSceneGallery/) page for dark/light screenshots of the main workflow.

**Found a bug or have a suggestion? Feel free to open an [Issue](https://github.com/LowTechMaker/KoikatsuSceneGallery/issues).**

---

## License & Attribution

- **KoikatsuSceneGallery (Desktop Application & Core):** Licensed under the [GNU General Public License v3.0](LICENSE).
- **Plugin Packages (`SceneGallery.PluginSdk` & `SceneGallery.PluginCore`):** Licensed under the [MIT License](src/SceneGallery.PluginSdk/LICENSE) ([PluginCore license](src/SceneGallery.PluginCore/LICENSE)) so third-party plugin authors can choose their own licensing without GPL restrictions.
- **Third-Party Assets:** Launcher game logos (`src/KoikatsuSceneGallery/Assets/Launcher/KoikatsuLogo.png` and `src/KoikatsuSceneGallery/Assets/Launcher/KoikatsuSunshineLogo.png`) are adapted from [IllusionMods/IllusionLaunchers](https://github.com/IllusionMods/IllusionLaunchers) (GPL-3.0). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for details.

---

*Disclaimer: KoikatsuSceneGallery is an unofficial, fan-made utility and is not affiliated with or endorsed by Illusion, pixiv, BepisDB, Patreon and Github.*
