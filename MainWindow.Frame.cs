using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace KoikatsuSceneGallery;

/// <summary>
/// Keeps the window's frame right after the display changes under it (user report
/// 2026-12-03: after changing the resolution or the display scale, a white line showed
/// along the top of the window, above the title bar). The content is extended into the
/// title bar (<c>ExtendsContentIntoTitleBar</c>); when the scale or the monitor's size
/// changes, the frame sizes Windows worked out for the old ones are kept, and a strip of
/// the frame shows through. A frame change makes Windows work them out again.
/// </summary>
/// <remarks>
/// Only on a real change of the scale or of the monitor's size, and once after it has
/// settled: a resize or a move of the window alone does nothing. Unhooked on Closed.
/// </remarks>
public sealed partial class MainWindow
{
    private static readonly TimeSpan FrameRefreshDelay = TimeSpan.FromMilliseconds(200);

    private double _frameScale;
    private (int Width, int Height) _frameDisplay;
    private DispatcherQueueTimer? _frameRefresh;
    private Microsoft.UI.Xaml.XamlRoot? _frameRoot;

    private void InitializeFrameRefresh()
    {
        _frameDisplay = CurrentDisplaySize();
        AppWindow.Changed += OnAppWindowChangedForFrame;
        RootLayout.Loaded += OnRootLayoutLoadedForFrame;
    }

    private void CleanupFrameRefresh()
    {
        AppWindow.Changed -= OnAppWindowChangedForFrame;
        RootLayout.Loaded -= OnRootLayoutLoadedForFrame;
        if (_frameRoot is not null) _frameRoot.Changed -= OnXamlRootChangedForFrame;
        _frameRoot = null;
        _frameRefresh?.Stop();
    }

    private void OnRootLayoutLoadedForFrame(object sender, RoutedEventArgs e)
    {
        if (RootLayout.XamlRoot is not { } root || ReferenceEquals(root, _frameRoot)) return;
        if (_frameRoot is not null) _frameRoot.Changed -= OnXamlRootChangedForFrame;
        _frameRoot = root;
        _frameScale = root.RasterizationScale;
        root.Changed += OnXamlRootChangedForFrame;
    }

    /// <summary>The display scale changed (Settings, or the window moved to another monitor).</summary>
    private void OnXamlRootChangedForFrame(Microsoft.UI.Xaml.XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale == _frameScale) return;
        _frameScale = sender.RasterizationScale;
        ScheduleFrameRefresh();
    }

    /// <summary>The monitor's resolution changed (a maximised window is resized and moved with it).</summary>
    private void OnAppWindowChangedForFrame(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange && !args.DidPositionChange) return;
        var display = CurrentDisplaySize();
        if (display == _frameDisplay) return;
        _frameDisplay = display;
        ScheduleFrameRefresh();
    }

    private (int Width, int Height) CurrentDisplaySize()
    {
        try
        {
            var bounds = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
            return (bounds.Width, bounds.Height);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return _frameDisplay;
        }
    }

    /// <summary>Once the change has settled: a scale change arrives with resizes of its own.</summary>
    private void ScheduleFrameRefresh()
    {
        if (_frameRefresh is null)
        {
            _frameRefresh = DispatcherQueue.CreateTimer();
            _frameRefresh.IsRepeating = false;
            _frameRefresh.Interval = FrameRefreshDelay;
            _frameRefresh.Tick += (_, _) => RefreshFrame();
        }
        _frameRefresh.Stop();
        _frameRefresh.Start();
    }

    /// <summary>Asks Windows to work out the frame again, without moving, sizing or activating the window.</summary>
    private void RefreshFrame()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        if (!SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | SwpFrameChanged))
        {
            App.Services.GetRequiredService<Services.IAppLogger>().LogError(
                "MainWindow.RefreshFrame", new COMException("SetWindowPos failed", Marshal.GetLastPInvokeError()));
        }
    }

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
