using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Keeps NewDesk's desktop window where a desktop belongs: behind every program, directly above
/// Explorer's own desktop (whose icons it covers). Nothing of Explorer's is changed, moved or
/// re-parented; NewDesk's window only places itself. Close it and Explorer's desktop is there as before.
///
/// Explorer's desktop is not always at the very bottom: "Show desktop" (Win+D, the touchpad gesture)
/// raises it above the programs. So NewDesk's window names Explorer's desktop window (Progman) as its
/// owner, the way desktop widget programs do: Windows then keeps it right above the desktop wherever
/// the desktop goes, and never minimizes it with the programs. Only NewDesk's own window is changed.
/// If Explorer stops responding, the window lets go of its owner (so NewDesk is not held up), and
/// takes the new one when Explorer restarts. A standard out-of-process event hook (no code goes into
/// Explorer) also tells NewDesk when something new comes to the front, to keep its place.
/// </summary>
public sealed partial class DesktopLayer : IDisposable
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_TOPMOST = 0x8;
    private const int WM_WINDOWPOSCHANGING = 0x0046, WM_SIZE = 0x0005, WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020, SIZE_MINIMIZED = 1, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_HIDEWINDOW = 0x80;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    private const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x3, EVENT_SYSTEM_MINIMIZESTART = 0x16, EVENT_SYSTEM_MINIMIZEEND = 0x17;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private static readonly nint HWND_TOP = 0, HWND_BOTTOM = 1;

    private readonly nint _hwnd;
    private readonly WinEventProc _onEvent; // kept alive while the hook exists
    private readonly nint _foregroundHook, _restoreHook;
    private bool _placing;
    private readonly nint _originalOwner;
    private nint _owner;
    private int _logged;
    private const int GWLP_HWNDPARENT = -8;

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
        _originalOwner = Native.GetWindowLongPtr(hwnd, GWLP_HWNDPARENT);
        Watch();
        _onEvent = (_, ev, _, _, _, _, _) => Check(ev);
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _onEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
        _restoreHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, 0, _onEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
        Sink();
    }

    /// <summary>
    /// Call from the window's message hook. Any attempt to bring the window forward (a click on it,
    /// Windows activating it) is turned into "stay just above Explorer's desktop", and any attempt to
    /// minimize or hide it (Win+D, the touchpad's "show desktop" gesture, "minimize all") is undone,
    /// because the desktop is what those are meant to show. Returns true when the message was handled.
    /// </summary>
    public bool OnMessage(int msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_SYSCOMMAND when ((int)wParam & 0xFFF0) == SC_MINIMIZE:
                return true; // swallowed: the desktop never minimizes
            case WM_SIZE when (int)wParam == SIZE_MINIMIZED:
                if (!_loggedMinimize)
                {
                    _loggedMinimize = true;
                    Log.Write("Desktop: Windows minimized it (show desktop); showing it again.");
                }
                ShowWindowAsync(_hwnd, SW_SHOWNOACTIVATE);
                return false;
            case WM_WINDOWPOSCHANGING when lParam != 0 && !_placing:
                var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                var changed = false;
                if ((pos.flags & SWP_HIDEWINDOW) != 0 && !AllowHide)
                {
                    pos.flags &= ~SWP_HIDEWINDOW;
                    changed = true;
                }
                if ((pos.flags & SWP_NOZORDER) == 0)
                {
                    var after = SlotBelow();
                    if (after == _hwnd) pos.flags |= SWP_NOZORDER; // already in the right place
                    else pos.hwndInsertAfter = after;
                    changed = true;
                }
                if (changed) Marshal.StructureToPtr(pos, lParam, false);
                return false;
            default:
                return false;
        }
    }

    /// <summary>Set before closing the window, so its own hiding is not undone.</summary>
    public bool AllowHide { get; set; }

    private bool _loggedMinimize, _loggedCloak;

    /// <summary>
    /// Call every few seconds: keeps Explorer's desktop as the owner while it responds, lets go of it
    /// while it hangs, and follows a restarted Explorer to its new desktop window.
    /// </summary>
    public void Watch()
    {
        var progman = Native.FindWindowEx(0, 0, "Progman", null);
        var wanted = progman != 0 && !IsHungAppWindow(progman) ? progman : 0;
        if (wanted == _owner) return;
        Native.SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, wanted != 0 ? wanted : _originalOwner);
        Log.Write(wanted != 0
            ? $"Desktop: kept above Explorer's desktop window 0x{wanted:X}."
            : progman != 0 ? "Desktop: Explorer's desktop is not responding; let go of it for now." : "Desktop: Explorer's desktop window is gone.");
        _owner = wanted;
        Sink();
    }

    private void Check(uint ev)
    {
        // The first few events are logged with where things stand, to see on a test PC what Windows does.
        if (ev == EVENT_SYSTEM_FOREGROUND && _logged < 6)
        {
            _logged++;
            Log.Write($"Desktop: front window {ClassOf(Native.GetForegroundWindow())}; Explorer's desktop top {ClassOf(ExplorerDesktopTop())}; ours {(IsIconic(_hwnd) ? "minimized" : Native.IsWindowVisible(_hwnd) ? "visible" : "hidden")}, {StackPlace()}.");
        }
        if (IsIconic(_hwnd)) ShowWindowAsync(_hwnd, SW_SHOWNOACTIVATE);
        // Windows can also hide a window by "cloaking" it, which no program may undo for another. Logged
        // once, so a test run tells whether that is what happened.
        if (!_loggedCloak && DwmGetWindowAttribute(_hwnd, 14 /* DWMWA_CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            _loggedCloak = true;
            Log.Write($"Desktop: Windows cloaked the desktop window (reason {cloaked}).");
        }
        Sink();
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

    /// <summary>"above/below Explorer's desktop", by walking the window stack.</summary>
    private string StackPlace()
    {
        var desktop = ExplorerDesktopTop();
        for (var w = GetTopWindow(0); w != 0; w = GetWindow(w, GW_HWNDNEXT))
        {
            if (w == _hwnd) return "above Explorer's desktop";
            if (w == desktop) return "BELOW Explorer's desktop";
        }
        return "not in the stack";
    }

    private static unsafe string ClassOf(nint hwnd)
    {
        if (hwnd == 0) return "(none)";
        var buffer = stackalloc char[64];
        var length = GetClassName(hwnd, buffer, 64);
        return length > 0 ? new string(buffer, 0, length) : "?";
    }

    private static unsafe bool ClassIs(nint hwnd, string name)
    {
        var buffer = stackalloc char[32];
        var length = GetClassName(hwnd, buffer, 32);
        return length > 0 && new ReadOnlySpan<char>(buffer, length).SequenceEqual(name);
    }

    public void Dispose()
    {
        // Let go of Explorer's window first, so closing NewDesk's desktop never touches Explorer's.
        if (_owner != 0) Native.SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, _originalOwner);
        _owner = 0;
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_restoreHook != 0) UnhookWinEvent(_restoreHook);
        GC.KeepAlive(_onEvent);
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetTopWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint hwnd, int cmd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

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
