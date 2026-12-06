using System.Runtime.InteropServices;

namespace NewDesk.Platform;

public enum SnapSide { Left, Right, Up, Down }

/// <summary>
/// Snapping windows, which Explorer does when it is the shell: drag a window by its title bar to the left
/// or right edge of the screen for half of it, to the top for the whole screen, to a corner for a quarter
/// (a light box shows where it will go); Win+arrows do the same from the keyboard. A snapped window dragged
/// away gets its size back. Only while NewDesk is the only shell. Uses a standard out-of-process event hook
/// (nothing goes into other programs); only the window being dragged is moved.
/// </summary>
public sealed partial class WindowSnap : IDisposable
{
    private const uint EVENT_SYSTEM_MOVESIZESTART = 0x0A, EVENT_SYSTEM_MOVESIZEEND = 0x0B, WINEVENT_OUTOFCONTEXT = 0;
    private readonly WinEventProc _proc;
    private readonly nint _hook;
    private readonly Action<bool> _watch;
    private readonly Action<(int Left, int Top, int Right, int Bottom)?> _preview;
    private nint _dragged;
    private Native.RECT _startRect;
    private Zone _zone;

    /// <summary>The size each snapped window had before, to give back when it is dragged away or Win+Down.</summary>
    private static readonly Dictionary<nint, Native.RECT> Before = [];

    private enum Zone { None, Left, Right, Top, TopLeft, TopRight, BottomLeft, BottomRight }

    /// <summary>
    /// Create on a thread with a message loop. <paramref name="watch"/> starts (true) or stops a timer that
    /// calls <see cref="Track"/> every few tens of milliseconds; <paramref name="preview"/> shows the box
    /// where the window will go (screen pixels), or hides it (null).
    /// </summary>
    public WindowSnap(Action<bool> watch, Action<(int Left, int Top, int Right, int Bottom)?> preview)
    {
        _watch = watch;
        _preview = preview;
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, 0, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        Log.Write(_hook != 0 ? "Window snapping: on." : "Window snapping: the event hook could not be set.");
    }

    private void OnEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == 0) return;
        if (ev == EVENT_SYSTEM_MOVESIZESTART)
        {
            if (!Native.GetWindowRect(hwnd, out _startRect)) return;
            _dragged = hwnd;
            _zone = Zone.None;
            GiveSizeBack(hwnd);
            _watch(true);
        }
        else if (ev == EVENT_SYSTEM_MOVESIZEEND && hwnd == _dragged)
        {
            _watch(false);
            _preview(null);
            var zone = IsMove(hwnd) ? _zone : Zone.None;
            _dragged = 0;
            if (zone != Zone.None) Snap(hwnd, zone);
        }
    }

    /// <summary>A snapped window picked up by its title bar: back to its size before, under the cursor.</summary>
    private void GiveSizeBack(nint hwnd)
    {
        if (!Before.Remove(hwnd, out var before) || !Native.GetCursorPos(out var cursor)) return;
        var width = before.Right - before.Left;
        var height = before.Bottom - before.Top;
        var now = _startRect;
        var share = now.Right > now.Left ? (double)(cursor.X - now.Left) / (now.Right - now.Left) : 0.5;
        var left = cursor.X - (int)(width * share);
        var top = now.Top;
        SetWindowPos(hwnd, 0, left, top, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
        Native.GetWindowRect(hwnd, out _startRect);
    }

    /// <summary>A move keeps the size; a resize changes it.</summary>
    private bool IsMove(nint hwnd) =>
        Native.GetWindowRect(hwnd, out var now)
        && now.Right - now.Left == _startRect.Right - _startRect.Left
        && now.Bottom - now.Top == _startRect.Bottom - _startRect.Top;

    /// <summary>Called by the timer while a window is being dragged.</summary>
    public void Track()
    {
        if (_dragged == 0 || !IsMove(_dragged) || !Native.GetCursorPos(out var cursor))
        {
            _zone = Zone.None;
            _preview(null);
            return;
        }
        var monitor = MonitorAt(cursor.X, cursor.Y);
        if (monitor is not { } m) return;
        const int edge = 4, corner = 40;
        var b = m.Bounds;
        var atLeft = cursor.X <= b.Left + edge;
        var atRight = cursor.X >= b.Right - 1 - edge;
        var atTop = cursor.Y <= b.Top + edge;
        var nearTop = cursor.Y <= b.Top + corner;
        var nearBottom = cursor.Y >= b.Bottom - 1 - corner;
        var zone = atLeft ? (nearTop ? Zone.TopLeft : nearBottom ? Zone.BottomLeft : Zone.Left)
                 : atRight ? (nearTop ? Zone.TopRight : nearBottom ? Zone.BottomRight : Zone.Right)
                 : atTop ? (cursor.X <= b.Left + corner ? Zone.TopLeft : cursor.X >= b.Right - 1 - corner ? Zone.TopRight : Zone.Top)
                 : Zone.None;
        if (zone == _zone) return;
        _zone = zone;
        if (zone == Zone.None) _preview(null);
        else
        {
            var area = Area(m.Work, zone);
            _preview((area.Left, area.Top, area.Right, area.Bottom));
        }
    }

    private static Native.RECT Area(Native.RECT w, Zone zone)
    {
        var midX = w.Left + (w.Right - w.Left) / 2;
        var midY = w.Top + (w.Bottom - w.Top) / 2;
        return zone switch
        {
            Zone.Left => w with { Right = midX },
            Zone.Right => w with { Left = midX },
            Zone.TopLeft => new Native.RECT { Left = w.Left, Top = w.Top, Right = midX, Bottom = midY },
            Zone.TopRight => new Native.RECT { Left = midX, Top = w.Top, Right = w.Right, Bottom = midY },
            Zone.BottomLeft => new Native.RECT { Left = w.Left, Top = midY, Right = midX, Bottom = w.Bottom },
            Zone.BottomRight => new Native.RECT { Left = midX, Top = midY, Right = w.Right, Bottom = w.Bottom },
            _ => w,
        };
    }

    private static void Snap(nint hwnd, Zone zone)
    {
        if (zone == Zone.Top)
        {
            ShowWindow(hwnd, SW_MAXIMIZE);
            return;
        }
        if (!Native.GetWindowRect(hwnd, out var rect)) return;
        var center = MonitorAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        if (Native.GetCursorPos(out var cursor) && MonitorAt(cursor.X, cursor.Y) is { } underCursor) center = underCursor;
        if (center is not { } m) return;
        Place(hwnd, Area(m.Work, zone));
    }

    /// <summary>Puts a window exactly in a box, allowing for the invisible borders Windows 11 windows have.</summary>
    private static void Place(nint hwnd, Native.RECT box)
    {
        if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!Native.GetWindowRect(hwnd, out var outer)) return;
        if (!Before.ContainsKey(hwnd)) Before[hwnd] = outer;
        var frame = DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var visible, Marshal.SizeOf<Native.RECT>()) == 0 ? visible : outer;
        var left = box.Left - (frame.Left - outer.Left);
        var top = box.Top - (frame.Top - outer.Top);
        var right = box.Right + (outer.Right - frame.Right);
        var bottom = box.Bottom + (outer.Bottom - frame.Bottom);
        SetWindowPos(hwnd, 0, left, top, right - left, bottom - top, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Puts a window on a part of its screen's work area, given as shares of it (0..1 across and down),
    /// remembering its size for later, as a snap does. For the snap layouts menu.
    /// </summary>
    public static void SnapTo(nint hwnd, double left, double top, double right, double bottom)
    {
        if (!Native.GetWindowRect(hwnd, out var rect)) return;
        if (MonitorAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2) is not { } m) return;
        var w = m.Work;
        int X(double share) => w.Left + (int)Math.Round((w.Right - w.Left) * share);
        int Y(double share) => w.Top + (int)Math.Round((w.Bottom - w.Top) * share);
        Place(hwnd, new Native.RECT { Left = X(left), Top = Y(top), Right = X(right), Bottom = Y(bottom) });
        Popups.BringToFront(hwnd);
    }

    /// <summary>
    /// The program window whose maximize button is under the mouse (asked from the window itself, as
    /// Windows does for its snap layouts), or 0. Never NewDesk's own windows.
    /// </summary>
    public static nint MaximizeButtonUnderMouse()
    {
        if (!Native.GetCursorPos(out var point)) return 0;
        var child = WindowFromPoint(point);
        if (child == 0) return 0;
        var hwnd = GetAncestor(child, 2 /* GA_ROOT */);
        if (hwnd == 0) return 0;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return 0;
        var lParam = (nint)(((point.Y & 0xFFFF) << 16) | (point.X & 0xFFFF));
        if (SendMessageTimeout(hwnd, 0x0084 /* WM_NCHITTEST */, 0, lParam, 0x0002 /* SMTO_ABORTIFHUNG */, 100, out var hit) == 0) return 0;
        return hit == 9 /* HTMAXBUTTON */ ? hwnd : 0;
    }

    /// <summary>Win+arrows on the window in front.</summary>
    public static void SnapForeground(SnapSide side)
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == 0 || !Native.IsWindowVisible(hwnd)) return;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return; // NewDesk's own bars, Start and desktop
        if (!Native.GetWindowRect(hwnd, out var rect)) return;
        if (MonitorAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2) is not { } m) return;
        var snapped = Before.ContainsKey(hwnd);
        switch (side)
        {
            case SnapSide.Up:
                ShowWindow(hwnd, SW_MAXIMIZE);
                break;
            case SnapSide.Down:
                if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                else if (snapped && Before.Remove(hwnd, out var before))
                    SetWindowPos(hwnd, 0, before.Left, before.Top, before.Right - before.Left, before.Bottom - before.Top, SWP_NOZORDER | SWP_NOACTIVATE);
                else ShowWindow(hwnd, SW_MINIMIZE);
                break;
            case SnapSide.Left or SnapSide.Right:
                var wantLeft = side == SnapSide.Left;
                var midX = m.Work.Left + (m.Work.Right - m.Work.Left) / 2;
                // Already on that half: on to the next screen in that direction, as Windows does.
                var onLeft = snapped && rect.Right <= midX + 20;
                var onRight = snapped && rect.Left >= midX - 20;
                if ((wantLeft && onLeft) || (!wantLeft && onRight))
                {
                    var next = MonitorAt(wantLeft ? m.Bounds.Left - 10 : m.Bounds.Right + 10, (m.Bounds.Top + m.Bounds.Bottom) / 2);
                    if (next is { } n && n.Bounds.Left != m.Bounds.Left)
                    {
                        Place(hwnd, Area(n.Work, wantLeft ? Zone.Right : Zone.Left));
                        return;
                    }
                }
                Place(hwnd, Area(m.Work, wantLeft ? Zone.Left : Zone.Right));
                break;
        }
    }

    public void Dispose()
    {
        _watch(false);
        if (_hook != 0) UnhookWinEvent(_hook);
        GC.KeepAlive(_proc);
    }

    private readonly record struct Monitor(Native.RECT Bounds, Native.RECT Work);

    private static Monitor? MonitorAt(int x, int y)
    {
        var handle = MonitorFromPoint(new Native.POINT { X = x, Y = y }, 0 /* MONITOR_DEFAULTTONULL */);
        if (handle == 0) return null;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(handle, ref info) ? new Monitor(info.Monitor, info.Work) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Native.RECT Monitor;
        public Native.RECT Work;
        public uint Flags;
    }

    private const int SW_MAXIMIZE = 3, SW_MINIMIZE = 6, SW_RESTORE = 9;
    private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    private delegate void WinEventProc(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time);

#pragma warning disable SYSLIB1054 // the callback needs classic marshalling
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Native.POINT point, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Native.POINT point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint hwnd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Native.RECT value, int size);
}
