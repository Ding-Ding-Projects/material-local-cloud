using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace LocalCloud.Desktop.Services;

/// <summary>
/// One shared frame clock for drawn motion (the engine graphic, the region map, the takeovers). It ticks only while a
/// subscriber exists, and it stops ticking while every window is minimised or hidden, so nothing draws for nobody.
/// </summary>
public static class FrameClock
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<Action<double>> Subscribers = new();
    private static bool _running;
    private static long _frames;

    /// <summary>Frames delivered so far, for a check that drawing stops while minimised.</summary>
    public static long Frames => _frames;
    public static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>True when a person can see the application: a window that is visible and not minimised.</summary>
    public static bool Visible
    {
        get
        {
            if (Application.Current is null) return false;
            foreach (Window w in Application.Current.Windows) if (w.IsVisible && w.WindowState != WindowState.Minimized) return true;
            return false;
        }
    }

    public static IDisposable Subscribe(Action<double> onFrame)
    {
        Subscribers.Add(onFrame);
        if (!_running) { CompositionTarget.Rendering += OnRendering; _running = true; }
        return new Handle(onFrame);
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        if (!Visible) return;
        _frames++;
        var t = Now;
        foreach (var s in Subscribers.ToArray()) s(t);
    }

    private sealed class Handle(Action<double> action) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            Subscribers.Remove(action);
            if (Subscribers.Count == 0 && _running) { CompositionTarget.Rendering -= OnRendering; _running = false; }
        }
    }
}
