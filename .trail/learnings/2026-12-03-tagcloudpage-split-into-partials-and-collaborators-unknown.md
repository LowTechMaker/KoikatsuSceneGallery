---
title: TagCloudPage split into partials and collaborators
author: Unknown
date: 2026-12-03
branch: fix/titlebar-dpi-frame
cost: { minutes: 15, tokens: 170776 }
touches:
  - KoikatsuSceneGallery.Tests/KoikatsuSceneGallery.Tests.csproj
  - KoikatsuSceneGallery.Tests/Thumbnails/ThumbnailRevealTrackerTests.cs
  - MainWindow.xaml.cs
  - Pages/TagCloudPage.xaml.cs
  - Services/TagCloud/TagDictionaryService.cs
  - KoikatsuSceneGallery.Core/Helpers/TagCloud/TagCloudProviderScope.cs
  - KoikatsuSceneGallery.Core/Helpers/TagCloud/TagCloudViewPolicy.cs
  - KoikatsuSceneGallery.Tests/Gallery/ViewportThumbnailPolicyTests.cs
  - KoikatsuSceneGallery.Tests/TagCloud/TagArticleStoreTests.cs
  - KoikatsuSceneGallery.Tests/TagCloud/TagCloudProviderScopeTests.cs
---

## Decided
TagCloudPage.xaml.cs is split ImportService-style. All fields stay in the main file. The partials are .Cloud.cs (bar, cloud build, warming, layout, labels), .Results.cs (tag click, results, article, back animation) and .Search.cs (search list, CreateSearchChip).
Collaborators:
- TagArticleStore (Services/TagCloud, behind ITagDictionaryLookup, linked into the tests by Compile Include) owns the dictionary answers: labels, alias fold, warming "changed" rule, article URL.
- TagCloudProviderScope (Core) does the provider filter, case-insensitive find and kept bar index.
- TagCloudViewPolicy (Core) decides the stale bar, the new-cloud action and the re-entry action from a TagCloudViewState.
SettingsPage.xaml was not chosen: it is markup and would need UserControls, not partials.

## Tried and ruled out
Nothing.

## Watch out
Collection expressions passed to Assert.Equal fail generic inference; use new[] { ... }.
StartWarming still compares provider ids with == (case-sensitive), as before; Find is case-insensitive.
Keep the DispatcherQueuePriority.Low hops in Back_Click and Cloud_SizeChanged; they guard against native layout re-entrancy.
