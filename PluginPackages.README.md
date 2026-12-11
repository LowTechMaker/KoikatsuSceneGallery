# SceneGallery plugin packages

`SceneGallery.PluginSdk` is the binary contract shared by SceneGallery and its plugins. Plugin projects should consume its compile asset while excluding its runtime asset because the host supplies the contract assembly.

`SceneGallery.PluginCore` is the shared runtime library that ships with plugins needing more than the contract: the WebView2 page, the operation drain, the disposal deadline, the rate limiter, the atomic file writer and the DPAPI helper. It is a compile-only package reference the app does not embed; the assembly is installed with the app in `Plugins/SceneGallery.PluginCore/` and loaded once into the default load context, so every plugin gets the same instance. Its version is independent of the SDK's (ADR-005).

SDK 2.1 adds `IAccountStatus`, which reports whether a browser-profile slot is signed in (and, for display only, as whom) so the app can show it in the plugin's settings dialog. It is additive: the assembly version stays 2.0.0.0 and SDK 2.0 plugins keep loading. A plugin built against 2.1 declares `requires.sdk` 2.1 and needs an app that provides SDK 2.1.

SDK 2.0 also generates `plugin.json` from project properties at build time; the app reads it instead of loading the assembly, which is what lets it list a plugin whose SDK or Core requirement is unmet.

## License & Trust Model

Both `SceneGallery.PluginSdk` and `SceneGallery.PluginCore` are licensed under the **MIT License**.

**Trust model:** The host loads plugins into isolated `AssemblyLoadContext` instances for dependency and version separation, **not** as a security sandbox. Plugin code runs in-process with full user permissions; users should only install plugins from trusted sources.

Source and release workflows are maintained in the [KoikatsuSceneGallery repository](https://github.com/LowTechMaker/KoikatsuSceneGallery).
