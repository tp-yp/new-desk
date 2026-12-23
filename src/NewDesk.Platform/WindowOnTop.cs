using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>"Always on top" for any program's window, and whether the window in front fills its whole screen.</summary>
public static partial class WindowOnTop
{
    public static bool IsOn(nint hwnd) => ((long)Native.GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0;

    /// <summary>
    /// Keeps the window above the others, or back to normal. The request is only posted, so a window that is
    /// stuck cannot hold the bar; Windows refuses it for programs that run as administrator.
    /// </summary>
    public static void Set(nint hwnd, bool on)
    {
        const uint NOSIZE = 0x1, NOMOVE = 0x2, NOACTIVATE = 0x10, ASYNC = 0x4000;
        SetWindowPos(hwnd, on ? -1 : -2, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE | ASYNC);
    }

    /// <summary>A film, a game or a presentation: the window in front covers its whole screen and has no title bar.</summary>
    public static bool IsFullScreenInFront()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == 0) return false;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return false;
        if (((long)Native.GetWindowLongPtr(hwnd, -16 /* GWL_STYLE */) & 0xC00000) == 0xC00000 /* WS_CAPTION */) return false;
        if (ShellActions.ClassOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        Popups.PixelRect window = Popups.WindowRect(hwnd), screen = Popups.ScreenOf(hwnd);
        return screen.Width > 0 && window.Left <= screen.Left && window.Top <= screen.Top && window.Right >= screen.Right && window.Bottom >= screen.Bottom;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
