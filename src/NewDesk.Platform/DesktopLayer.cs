using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Keeps NewDesk's desktop window where a desktop belongs: behind every program, directly above
/// Explorer's own desktop (whose icons it covers). Nothing of Explorer's is changed, moved or
/// re-parented; NewDesk's window only places itself. Close it and Explorer's desktop is there as before.
///
/// Explorer's desktop is not always at the very bottom: "Show desktop" (Win+D) raises it above the
/// programs. A standard out-of-process event hook (no code goes into Explorer) tells NewDesk when
/// something new comes to the front, so its desktop follows Explorer's up and down.
/// </summary>
public sealed partial class DesktopLayer : IDisposable
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_TOPMOST = 0x8;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    private const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x3, EVENT_SYSTEM_MINIMIZEEND = 0x17;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private static readonly nint HWND_TOP = 0, HWND_BOTTOM = 1;

    private readonly nint _hwnd;
    private readonly WinEventProc _onEvent; // kept alive while the hook exists
    private readonly nint _foregroundHook, _restoreHook;
    private bool _placing;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    private delegate void WinEventProc(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time);

    /// <summary>Takes the window out of Alt+Tab and the taskbar and starts keeping it in place.</summary>
    public DesktopLayer(nint hwnd)
    {
        _hwnd = hwnd;
        var style = (long)Native.GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)((style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));
        _onEvent = (_, _, _, _, _, _, _) => Sink();
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _onEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
        _restoreHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, 0, _onEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
        Sink();
    }

    /// <summary>
    /// Call from the window's message hook. Any attempt to bring the window forward (a click on it,
    /// Windows activating it) is turned into "stay just above Explorer's desktop".
    /// </summary>
    public void OnMessage(int msg, nint lParam)
    {
        if (msg != WM_WINDOWPOSCHANGING || lParam == 0 || _placing) return;
        var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
        if ((pos.flags & SWP_NOZORDER) != 0) return;
        var after = SlotBelow();
        if (after == pos.hwndInsertAfter) return;
        if (after == _hwnd)
            pos.flags |= SWP_NOZORDER; // already in the right place
        else
            pos.hwndInsertAfter = after;
        Marshal.StructureToPtr(pos, lParam, false);
    }

    /// <summary>Moves the window to its place in the stack now, if it is not there already.</summary>
    public void Sink()
    {
        var after = SlotBelow();
        if (after == _hwnd) return;
        _placing = true;
        try { SetWindowPos(_hwnd, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER); }
        finally { _placing = false; }
    }

    /// <summary>
    /// The window that NewDesk's desktop should sit directly under: the one right above Explorer's
    /// highest desktop window. Returns our own handle when we are already there.
    /// </summary>
    private nint SlotBelow()
    {
        var desktop = ExplorerDesktopTop();
        if (desktop == 0) return HWND_BOTTOM;
        var above = GetWindow(desktop, GW_HWNDPREV);
        // Skip our own window: if it is the one right above the desktop, we are in place.
        if (above == _hwnd) return _hwnd;
        if (above == 0) return HWND_TOP;
        // Never slide in under a always-on-top window: that would make ours always-on-top too.
        if (((long)Native.GetWindowLongPtr(above, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) return HWND_TOP;
        return above;
    }

    /// <summary>
    /// Explorer's desktop window that is highest in the stack: Progman, or a WorkerW window of the
    /// same Explorer thread (Windows puts the desktop icons in one when "Show desktop" is used or a
    /// wallpaper program is running). 0 when Explorer is not running.
    /// </summary>
    public static nint ExplorerDesktopTop()
    {
        var progman = Native.FindWindowEx(0, 0, "Progman", null);
        if (progman == 0) return 0;
        var thread = Native.GetWindowThreadProcessId(progman, out _);
        for (var w = GetTopWindow(0); w != 0; w = GetWindow(w, GW_HWNDNEXT))
        {
            if (w == progman) return w;
            if (Native.IsWindowVisible(w) && Native.GetWindowThreadProcessId(w, out _) == thread && ClassIs(w, "WorkerW")) return w;
        }
        return progman;
    }

    private static unsafe bool ClassIs(nint hwnd, string name)
    {
        var buffer = stackalloc char[32];
        var length = GetClassName(hwnd, buffer, 32);
        return length > 0 && new ReadOnlySpan<char>(buffer, length).SequenceEqual(name);
    }

    public void Dispose()
    {
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_restoreHook != 0) UnhookWinEvent(_restoreHook);
        GC.KeepAlive(_onEvent);
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetTopWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint hwnd, char* buffer, int max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

#pragma warning disable SYSLIB1054 // the delegate parameter needs classic marshalling
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint hook);
}
