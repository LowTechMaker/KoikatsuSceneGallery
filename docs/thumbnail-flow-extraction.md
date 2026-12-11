# Thumbnail flow extraction

## Source comparison (2026-09-07)

Before spans refer to the working tree immediately before this extraction,
including the existing uncommitted discovery changes. After spans refer to
this extraction. All paths below are relative to `ViewModels/`.

| Library | Before: request / generation | After: typed request wrapper |
| --- | --- | --- |
| Scene | `GalleryViewModel.cs:397-418` / `425-456` | `GalleryViewModel.cs:397-405` |
| Character | `CharacterGalleryViewModel.cs:297-318` / `325-355` | `CharacterGalleryViewModel.cs:297-304` |
| Coordinate | `CoordinateGalleryViewModel.cs:209-230` / `237-267` | `CoordinateGalleryViewModel.cs:209-216` |
| Screenshot | `MediaGalleryViewModel.cs:105-126` / `133-165` | `MediaGalleryViewModel.cs:105-112` |

Shared request: `GalleryViewModelBase.cs:244-271` (`RequestThumbnailCore`).
Shared generation: `GalleryViewModelBase.cs:273-307` (`GenerateThumbnailAsync`).

The cache-hit branches, cancellation checks, ConfigureAwait(false), UI result
dispatch, and finally completion dispatch retain their statement order. Service
calls become delegates; exception logging retains each library's original prefix.
Only scenes supply the generated-path callback: it writes the scene card cache
before UI dispatch, within the existing try/catch, and never runs on cache hits.
The other libraries still use file path and modification time for disk-cache
lookup and generation. Typed public entrypoints and Prefetch defaults remain.
Scheduling, request identity, priority promotion, session accounting, reset,
activation, cancellation, and release implementation are unchanged.

## Validation

The existing Release test suite passed: 182 passed, 0 failed, 0 skipped.
The Windows x64 Release build passed with 0 warnings and 0 errors.
These tests cover Core and the linked thumbnail scheduler, not WinUI dispatch.
Source comparison establishes extraction equivalence; it does not establish
that the existing cancellation/dispatch race behavior is correct.

Manual WinUI verification remains pending: cold and warm thumbnails in all four
libraries, rapid scrolling, leaving and returning to a page, reload while work
is pending, pending-count behavior, and generated scene-cache path persistence.
The extraction deliberately preserves the existing behavior when cancellation
occurs after enqueueing a UI callback or when Dispatcher rejects a callback.
