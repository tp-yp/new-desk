using System.Windows.Interop;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Keeps a strip at one edge of one monitor out of the work area, through Windows' app bar
/// list, so Windows itself keeps maximized windows clear of NewDesk's bars (and fits windows that are
/// already maximized). An invisible window holds the place; NewDesk's own bar is drawn over the strip.
/// </summary>
internal sealed class AppBarReservation : IDisposable
{
    private const int CallbackMessage = 0x8000 + 0x4E44; // WM_APP + "ND"
    private static readonly int TaskbarCreated = (int)RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private readonly int _edge;
    private (int Left, int Top, int Right, int Bottom) _monitor;
    private int _thickness;
    private bool _registered;
    private bool _placing;
    private (int Left, int Top, int Right, int Bottom) _kept;

    /// <param name="edge">One of <see cref="AppBars"/>' edges.</param>
    public AppBarReservation(int edge)
    {
        _edge = edge;
        const int WS_POPUP = unchecked((int)0x80000000), WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        _window = new HwndSource(new HwndSourceParameters("NewDesk reserved strip")
        {
            WindowStyle = WS_POPUP,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            Width = 0,
            Height = 0,
        });
        _window.AddHook(OnMessage);
    }

    /// <summary>Keeps <paramref name="thickness"/> pixels on this reservation's edge of the monitor (0 lets the strip go).</summary>
    public void Set((int Left, int Top, int Right, int Bottom) monitor, int thickness)
    {
        if (_registered && monitor == _monitor && thickness == _thickness) return;
        _monitor = monitor;
        _thickness = thickness;
        if (thickness <= 0)
        {
            Unregister();
            return;
        }
        if (!_registered)
        {
            _registered = AppBars.Register(_window.Handle, CallbackMessage);
            if (!_registered)
            {
                Log.Write("Work area: Windows did not take NewDesk's bar into its app bar list.");
                return;
            }
        }
        Place();
    }

    private void Place()
    {
        if (!_registered || _placing) return;
        _placing = true;
        try
        {
            var centre = ((_monitor.Left + _monitor.Right) / 2, (_monitor.Top + _monitor.Bottom) / 2);
            var before = WorkArea.Of(centre.Item1, centre.Item2);
            var strip = AppBars.Query(_window.Handle, _edge, _monitor.Left, _monitor.Top, _monitor.Right, _monitor.Bottom, _thickness);
            // Bars tell each other when they move: only a real change is passed on, so they never echo.
            if (strip == _kept) return;
            _kept = strip;
            AppBars.Keep(_window.Handle, _edge, strip);
            Log.Write($"Work area: {EdgeName} strip of {_thickness} px kept at {strip.Left},{strip.Top}-{strip.Right},{strip.Bottom}.");
            FitWindowsSoon(before);
        }
        finally { _placing = false; }
    }

    /// <summary>
    /// Windows fits maximized windows to the new work area itself; programs that keep their own idea of
    /// "maximized" (some browsers) are fitted here too, once Explorer has worked the new area out.
    /// </summary>
    private void FitWindowsSoon(WorkArea.Rect? before)
    {
        if (before is not { } old) return;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var centre = ((_monitor.Left + _monitor.Right) / 2, (_monitor.Top + _monitor.Bottom) / 2);
            if (WorkArea.Of(centre.Item1, centre.Item2) is { } now && now != old) WorkArea.FitMaximizedWindows(old, now);
        };
        timer.Start();
    }

    private string EdgeName => _edge switch { AppBars.EdgeTop => "top", AppBars.EdgeLeft => "left", AppBars.EdgeRight => "right", _ => "bottom" };

    private void Unregister()
    {
        if (!_registered) return;
        _registered = false;
        _kept = default;
        var centre = ((_monitor.Left + _monitor.Right) / 2, (_monitor.Top + _monitor.Bottom) / 2);
        var before = WorkArea.Of(centre.Item1, centre.Item2);
        AppBars.Unregister(_window.Handle);
        FitWindowsSoon(before);
        Log.Write($"Work area: {EdgeName} strip given back.");
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == CallbackMessage && wParam == AppBars.PositionChanged)
        {
            // Another bar came, went or moved: ask for the strip again.
            Place();
            handled = true;
        }
        else if (msg == TaskbarCreated && TaskbarCreated != 0 && _thickness > 0)
        {
            // Explorer restarted and forgot every app bar: register again.
            _registered = false;
            _kept = default;
            var thickness = _thickness;
            _thickness = -1;
            Set(_monitor, thickness);
        }
        return 0;
    }

    public void Dispose()
    {
        Unregister();
        _window.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);
}
