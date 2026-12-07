using System.Runtime.InteropServices;
using System.Text;

namespace NewDesk.Platform;

/// <summary>
/// Things Explorer does for the keyboard shortcuts it owns, for when NewDesk is the only shell:
/// Windows' Run box (Win+R) and showing the desktop (Win+D, Win+M).
/// </summary>
public static partial class ShellActions
{
    /// <summary>Windows' own Run box (the one Explorer shows for Win+R).</summary>
    public static void ShowRunDialog()
    {
        try
        {
            RunFileDlg(0, 0, null, null, null, 0);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Write($"Run box not available: {ex.Message}");
        }
    }

    private static List<nint>? _minimized;

    /// <summary>
    /// Win+D: minimizes every program window; pressed again (before anything else is opened), brings
    /// them back. Returns true when windows were minimized, false when they were brought back.
    /// </summary>
    public static bool ToggleDesktop()
    {
        if (_minimized is { Count: > 0 } earlier && earlier.Any(IsIconic))
        {
            foreach (var hwnd in Enumerable.Reverse(earlier))
                if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9 /* SW_RESTORE */);
            _minimized = null;
            return false;
        }
        MinimizeAll();
        return true;
    }

    /// <summary>Win+M: minimizes every program window that can be minimized.</summary>
    public static void MinimizeAll()
    {
        var list = new List<nint>();
        var self = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (IsProgramWindow(hwnd, self))
            {
                list.Add(hwnd);
            }
            return true;
        }, 0);
        foreach (var hwnd in list) ShowWindowAsync(hwnd, 6 /* SW_MINIMIZE */);
        _minimized = list;
    }

    /// <summary>Every top-level window, front to back.</summary>
    public static List<nint> FrontToBack()
    {
        var list = new List<nint>();
        EnumWindows((hwnd, _) => { list.Add(hwnd); return true; }, 0);
        return list;
    }

    private static bool IsProgramWindow(nint hwnd, uint self)
    {
        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const long WS_MINIMIZEBOX = 0x20000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        if (!Native.IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == self) return false;
        if (GetWindow(hwnd, 4 /* GW_OWNER */) != 0) return false;
        var style = (long)Native.GetWindowLongPtr(hwnd, GWL_STYLE);
        var ex = (long)Native.GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        if ((style & WS_MINIMIZEBOX) == 0 || (ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return false;
        if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        var name = new StringBuilder(64);
        return GetClassName(hwnd, name, name.Capacity) > 0 && name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd");
    }

    /// <summary>A window's class name, for the log.</summary>
    public static string ClassOf(nint hwnd)
    {
        if (hwnd == 0) return "(none)";
        var name = new StringBuilder(64);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "?";
    }

    private delegate bool EnumProc(nint hwnd, nint data);

#pragma warning disable SYSLIB1054 // classic marshalling for the callback and the string builder
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int max);

    [DllImport("shell32.dll", EntryPoint = "#61", CharSet = CharSet.Unicode)]
    private static extern int RunFileDlg(nint owner, nint icon, string? directory, string? title, string? description, uint flags);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
