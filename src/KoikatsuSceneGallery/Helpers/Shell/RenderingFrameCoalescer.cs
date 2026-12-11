using Microsoft.UI.Xaml.Media;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Applies the newest posted value once per display frame, on
/// <see cref="CompositionTarget.Rendering"/>, so input faster than the display
/// (a 1000 Hz mouse) changes the UI at the display's own rate, 60 Hz or 144 Hz alike.
/// Listens for frames only while something is pending and drops the subscription
/// after one idle frame. UI thread only. The owner calls <see cref="Stop"/> when it
/// goes away (page left, control unloaded, loupe closed); Rendering is a static
/// event and would otherwise keep the owner alive.
/// </summary>
internal sealed class RenderingFrameCoalescer<T>(Action<T> apply) : IDisposable
{
    private readonly FrameCoalescer<T> _state = new();
    private bool _hooked;

    public void Post(T value)
    {
        if (_state.Post(value))
            Hook();
    }

    /// <summary>Applies a value still waiting for the next frame now (a pointer release).</summary>
    public void Flush()
    {
        if (_state.TryFlush(out var value))
            apply(value);
    }

    /// <summary>Drops a pending value and stops listening for frames.</summary>
    public void Stop()
    {
        _state.Reset();
        Unhook();
    }

    public void Dispose() => Stop();

    private void OnRendering(object? sender, object e)
    {
        if (_state.OnFrame(out var value) == FrameStep.Apply)
            apply(value);
        else
            Unhook();
    }

    private void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}
