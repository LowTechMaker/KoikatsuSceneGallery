---
title: Album-style loading indicator for page first loads
author: Unknown
date: 2026-12-03
branch: feat/switch-album-loader
cost: { minutes: 16, tokens: 92111 }
touches:
  - Controls/LibraryBrowser.xaml
  - Controls/LibraryBrowser.xaml.cs
  - Pages/AuthorDetailPage.xaml
  - Pages/CardRatingPage.xaml
  - Pages/HomePage.xaml
  - Pages/HomePage.xaml.cs
  - Pages/ImportPage.xaml
  - Pages/RandomDiscoveryPage.xaml
  - Pages/TagCloudPage.xaml
  - Strings/en-US/Resources.resw
---

## Decided
- A page's first load uses Controls/SwitchAlbumLoadingIndicator, not a ProgressRing. It is a grid of rounded accent tiles (3x3 by default, 2x2 for a status line) that breathe along the diagonals: 0.65x to 1.0x scale and 0.35 to 1.0 opacity, period 0.85 s, the last diagonal half a period behind. The maths is Core Helpers/Visuals/AlbumLoadingMotion and is unit tested.
- It has the same IsActive as ProgressRing, so it can drop in where a ring was. It animates only while IsLoaded, IsActive, Visible and actually sized; the CompositionTarget.Rendering hook comes off the moment any of these stops. With animations off it shows the still pose.
- Replaced: TagCloud, CardRating, the AuthorDetail posts tab, RandomDiscovery (2x2) and the Import analysis loader. Added: LibraryBrowser FirstLoadIndicator (IsLoading with no visible cards) and HomePage FirstLoadIndicator (gallery IsLoading with no cards; it also updates on refresh, because warm-cache cards arrive while the scan still runs).
- Not replaced: the 14-20 px progress rings in toolbars, beside buttons and inside dialogs. They show an operation's progress, not a page's first load.

## Watch out
- The tile fill comes from a XAML Style with ThemeResource AccentFillColorDefaultBrush. A brush read from Application.Current.Resources in code would keep the theme it was read in.
- Tile spacing scales with the control's size (about 1/12 of its smaller side).
