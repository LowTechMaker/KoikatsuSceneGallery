using System.Runtime.InteropServices;
using KoikatsuSceneGallery.Helpers;
using Windows.ApplicationModel.DataTransfer;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Watches the clipboard for the import page: a copied address is read once per change,
/// and a read that finds nothing or fails does not keep offering the same text.
/// </summary>
internal sealed class ImportClipboardWatcher : IDisposable
{
    private readonly Func<Task<string?>> _readText;
    private readonly Func<string, bool> _tryOfferAuthorCheck;
    private readonly Action<string> _offerToReview;
    private readonly Action<Action> _dispatch;
    private readonly IAppLogger _logger;

    // Set by a clipboard change (and on first load); cleared once a read succeeded.
    private bool _unread = true;
    private bool _started;

    public ImportClipboardWatcher(
        Func<Task<string?>> readText,
        Func<string, bool> tryOfferAuthorCheck,
        Action<string> offerToReview,
        Action<Action> dispatch,
        IAppLogger logger)
    {
        _readText = readText;
        _tryOfferAuthorCheck = tryOfferAuthorCheck;
        _offerToReview = offerToReview;
        _dispatch = dispatch;
        _logger = logger;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        Clipboard.ContentChanged += OnContentChanged;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        Clipboard.ContentChanged -= OnContentChanged;
    }

    public void Dispose() => Stop();

    /// <summary>Regaining focus covers a copy made in another window, read only when the clipboard changed.</summary>
    public void FillOnFocus()
    {
        if (_unread) RequestFill(allowAuthorCheck: true);
    }

    public void RequestFill(bool allowAuthorCheck)
        => UiEventGuard.Run(_logger, "Import.ClipboardFill", async () =>
        {
            try
            {
                var text = await _readText();
                _unread = false;
                if (text is null) return;
                if (allowAuthorCheck && _tryOfferAuthorCheck(text)) return;
                _offerToReview(text);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
            {
                // The clipboard is locked or this window is not allowed to read it yet.
            }
        });

    private void OnContentChanged(object? sender, object e)
    {
        _unread = true;
        _dispatch(() => RequestFill(allowAuthorCheck: true));
    }
}
