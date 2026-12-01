using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace SceneGallery.PluginCore.WebView;

// Moved from FanboxWebView2Plugin/FanboxWebViewHost.cs (1b6fdc9). PatreonPlugin/PatreonWebViewHost.cs
// differed from it only by namespace, the IFanboxWebViewHost declaration and the window title.
// Changes from the source, nothing else:
// - the profile folder, display name and window title are constructor arguments instead of
//   "<storage>\fanbox-webview2-profile", "Fanbox" and "Fanbox - Complete login or challenge";
// - ObjectDisposedException names WebViewPage instead of FanboxWebView2Client;
// - members the plugins call are public; the unused private DestroyHostWindow is dropped.
// The lifecycle (init lock, operation count, 1-minute idle teardown, disposal drain, dispatcher
// teardown) is unchanged line for line.

/// <summary>
/// A hidden WebView2 page on a dedicated dispatcher thread. Several pages may use the same
/// profile folder at once: they share its cookies while navigating independently.
/// </summary>
/// <remarks>
/// The caller keeps the <c>IBrowserProfileLease</c> the folder came from for as long as the
/// page exists, and disposes the page first.
/// </remarks>
public sealed partial class WebViewPage : IWebViewPage, IDisposable
{
    private static readonly TimeSpan IdleShutdownDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan DisposeDrainTimeout = TimeSpan.FromSeconds(10);

    private readonly Action<string> _log;
    private readonly string _userDataFolder;
    private readonly string _displayName;
    private readonly string _windowTitle;
    private readonly Func<Task>? _shutdownOverride;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _lifetimeLock = new();

    private Windows.System.DispatcherQueueController? _dqController;
    private Windows.System.DispatcherQueue? _dq;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _webView;
    private Timer? _idleShutdownTimer;
    private IntPtr _hwnd;
    private int _activeOperations;
    private bool _initialized;
    private bool _disposed;
    private TaskCompletionSource? _disposeCompletion;

    /// <param name="userDataFolder">The WebView2 user data folder, normally <c>IBrowserProfileLease.UserDataFolder</c>.</param>
    /// <param name="displayName">Short name for log lines, e.g. "Fanbox".</param>
    /// <param name="windowTitle">Title of the window shown for sign-in or a check.</param>
    public WebViewPage(string userDataFolder, string displayName, string windowTitle, Action<string> log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataFolder);
        _log = log;
        _userDataFolder = userDataFolder;
        _displayName = displayName;
        _windowTitle = windowTitle;
    }

    internal WebViewPage(string userDataFolder, string displayName, string windowTitle, Action<string> log, Func<Task> shutdown)
        : this(userDataFolder, displayName, windowTitle, log) => _shutdownOverride = shutdown;

    /// <summary>Whether a WebView2 runtime is installed.</summary>
    public static bool IsAvailable()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch
        {
            return false;
        }
    }

    public async Task EnsureInitializedAsync()
    {
        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lifetimeLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, nameof(WebViewPage));
                if (_initialized) return;
            }

            _dqController = Windows.System.DispatcherQueueController.CreateOnDedicatedThread();
            _dq = _dqController.DispatcherQueue;
            await RunOnDispatcherThread(async () =>
            {
                _hwnd = CreateHostWindow();
                if (_hwnd == IntPtr.Zero)
                    throw new InvalidOperationException($"Failed to create {_displayName} WebView2 host window.");
                var options = new CoreWebView2EnvironmentOptions();
                _environment = await CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, _userDataFolder, options);
                _controller = await _environment.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)_hwnd));
                _webView = _controller.CoreWebView2;
                _controller.Bounds = new Windows.Foundation.Rect(0, 0, 1000, 720);
                _controller.IsVisible = false;
            }).ConfigureAwait(false);
            lock (_lifetimeLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, nameof(WebViewPage));
                _initialized = true;
            }
            _log($"{_displayName} WebView2 initialized.");
        }
        catch
        {
            try { await ShutdownSessionAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log($"{_displayName} WebView2 initialization rollback failed: {ex.Message}"); }
            throw;
        }
        finally { _initLock.Release(); }
    }

    /// <summary>Marks a use of the page; idle teardown waits until every use has ended.</summary>
    public void BeginOperation()
    {
        lock (_lifetimeLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WebViewPage));

            _activeOperations++;
            _idleShutdownTimer?.Dispose();
            _idleShutdownTimer = null;
        }
    }

    public void EndOperation()
    {
        lock (_lifetimeLock)
        {
            if (_activeOperations > 0)
                _activeOperations--;

            if (_activeOperations != 0)
                return;

            Monitor.PulseAll(_lifetimeLock);

            if (_initialized && !_disposed)
            {
                _idleShutdownTimer?.Dispose();
                _idleShutdownTimer = new Timer(
                    _ => ShutdownIdleWebView(),
                    null,
                    IdleShutdownDelay,
                    Timeout.InfiniteTimeSpan);
            }
        }
    }

    public Task RunOnWebViewThread(Func<CoreWebView2, Task> action)
    {
        var webView = GetWebView();
        return RunOnDispatcherThread(() => action(webView));
    }

    public Task<T> RunOnWebViewThread<T>(Func<CoreWebView2, Task<T>> action)
    {
        var webView = GetWebView();
        return RunOnDispatcherThread(() => action(webView));
    }

    private CoreWebView2 GetWebView()
    {
        lock (_lifetimeLock)
            return _webView ?? throw new ObjectDisposedException(nameof(WebViewPage));
    }

    public CoreWebView2WebResourceRequest CreateWebResourceGetRequest(string url, string headers)
        => _environment!.CreateWebResourceRequest(url, "GET", null, headers);

    public Task ShowChallengeWindowAsync(string pageUrl)
        => RunOnDispatcherThread(() =>
        {
            ShowWindow(_hwnd, SW_SHOW);
            SetWindowText(_hwnd, _windowTitle);
            SetWindowPos(_hwnd, IntPtr.Zero, 100, 100, 1020, 780, SWP_NOZORDER);
            _controller!.IsVisible = true;
            _controller.Bounds = new Windows.Foundation.Rect(0, 0, 1000, 720);
            _webView!.Navigate(pageUrl);
            return Task.CompletedTask;
        });

    public Task HideChallengeWindowAsync()
        => RunOnDispatcherThread(() =>
        {
            _controller!.IsVisible = false;
            ShowWindow(_hwnd, SW_HIDE);
            return Task.CompletedTask;
        });

    /// <summary>Turns the JSON string ExecuteScriptAsync returns into the text the script produced.</summary>
    public static string UnwrapScriptResult(string scriptResult)
    {
        var trimmed = scriptResult.Trim();
        if (trimmed.StartsWith('"'))
            return JsonSerializer.Deserialize<string>(trimmed) ?? "{}";

        return trimmed;
    }

    public void Dispose() => Dispose(DisposeDrainTimeout);

    public void Dispose(TimeSpan remainingTime)
    {
        var deadline = new DisposalDeadline(remainingTime);
        var completion = BeginDisposeCore(deadline, out var started);
        if (started) deadline.Wait(completion);
    }

    /// <summary>Returns actual teardown completion, even when the caller has exhausted its wait budget.</summary>
    public Task BeginDispose(DisposalDeadline deadline)
        => BeginDisposeCore(deadline, out _);

    private Task BeginDisposeCore(DisposalDeadline deadline, out bool started)
    {
        TaskCompletionSource completion;
        bool drained;
        lock (_lifetimeLock)
        {
            if (_disposeCompletion is not null)
            {
                started = false;
                return _disposeCompletion.Task;
            }
            started = true;
            completion = _disposeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposed = true;
            _idleShutdownTimer?.Dispose();
            _idleShutdownTimer = null;
            drained = WaitForActiveOperationsToDrain(deadline);
        }
        if (!drained)
            _log($"{_displayName} WebView2 disposal drain deadline exhausted; requesting dispatcher teardown.");
        _ = CompleteDisposeAsync(completion);
        return completion.Task;
    }

    private async Task CompleteDisposeAsync(TaskCompletionSource completion)
    {
        try
        {
            // Initialization and idle teardown own the same session gate. Do not close partially
            // constructed COM objects from another thread, or dispose this semaphore underneath init.
            await _initLock.WaitAsync().ConfigureAwait(false);
            try { await ShutdownSessionAsync().ConfigureAwait(false); }
            finally { _initLock.Release(); }
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            _log($"{_displayName} WebView2 teardown failed: {ex.Message}");
            completion.TrySetException(ex);
            _ = completion.Task.Exception;
        }
    }

    private void ShutdownIdleWebView() => _ = ShutdownIdleAsync();

    private async Task ShutdownIdleAsync()
    {
        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lifetimeLock)
            {
                if (_disposed || _activeOperations > 0 || !_initialized) return;
                _idleShutdownTimer?.Dispose();
                _idleShutdownTimer = null;
            }
            await ShutdownSessionAsync().ConfigureAwait(false);
            _log($"{_displayName} WebView2 closed after idle.");
        }
        catch (Exception ex) { _log($"{_displayName} WebView2 idle teardown failed: {ex.Message}"); }
        finally { _initLock.Release(); }
    }

    private Task RunOnDispatcherThread(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_dq?.TryEnqueue(async () =>
        {
            try
            {
                await action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }) != true)
        {
            tcs.SetException(new ObjectDisposedException(nameof(WebViewPage)));
        }

        return tcs.Task;
    }

    private Task<T> RunOnDispatcherThread<T>(Func<Task<T>> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_dq?.TryEnqueue(async () =>
        {
            try
            {
                tcs.SetResult(await action());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }) != true)
        {
            tcs.SetException(new ObjectDisposedException(nameof(WebViewPage)));
        }

        return tcs.Task;
    }

    private bool WaitForActiveOperationsToDrain(DisposalDeadline deadline)
    {
        Debug.Assert(Monitor.IsEntered(_lifetimeLock));
        while (_activeOperations > 0)
        {
            var remaining = deadline.Remaining;
            if (remaining == TimeSpan.Zero || !Monitor.Wait(_lifetimeLock, remaining)) return false;
        }
        return true;
    }

    // Called only with _initLock held. Capture one session so deferred cleanup cannot touch
    // replacement resources; new initialization waits for this task before reusing the profile.
    private Task ShutdownSessionAsync()
    {
        if (_shutdownOverride is not null) return _shutdownOverride();
        Windows.System.DispatcherQueue? queue;
        Windows.System.DispatcherQueueController? queueController;
        CoreWebView2Controller? controller;
        IntPtr window;
        lock (_lifetimeLock)
        {
            queue = _dq;
            queueController = _dqController;
            controller = _controller;
            window = _hwnd;
            _dq = null;
            _dqController = null;
            _controller = null;
            _webView = null;
            _environment = null;
            _hwnd = IntPtr.Zero;
            _initialized = false;
        }
        if (queue is null) return Task.CompletedTask;
        return WebViewShutdown.RunAsync(
            action => queue.TryEnqueue(() => action()),
            () =>
            {
                try { controller?.Close(); }
                finally { if (window != IntPtr.Zero) DestroyWindow(window); }
            },
            () => queueController?.ShutdownQueueAsync().AsTask() ?? Task.CompletedTask);
    }

    private const int SW_SHOW = 5;
    private const int SW_HIDE = 0;
    private const uint SWP_NOZORDER = 0x0004;

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowEx(
        uint dwExStyle, string lpClassName, string lpWindowName,
        uint dwStyle, int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [LibraryImport("user32.dll", EntryPoint = "DestroyWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowText(IntPtr hWnd, string text);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private IntPtr CreateHostWindow()
        => CreateWindowEx(0, "Static", $"{_displayName} WebView2", 0,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
}
