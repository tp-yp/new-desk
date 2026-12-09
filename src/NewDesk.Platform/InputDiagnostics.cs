using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NewDesk.Platform;

/// <summary>
/// For the log: which window sits at given points of the screen (and whose it is), and which one is in front.
/// Written after the computer wakes, to find a window that could be catching the clicks meant for the taskbar
/// or the desktop.
/// </summary>
public static partial class InputDiagnostics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Point point);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(nint hwnd, [Out] char[] name, int max);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    /// <summary>The windows at the middle of the main screen and near each of its edges (where a bar sits).</summary>
    public static void LogScreen(string when)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        if (w <= 0 || h <= 0) return;
        LogWindowsAt(when, ("middle", w / 2, h / 2), ("bottom", w / 2, h - 12), ("top", w / 2, 12), ("left", 12, h / 2), ("right", w - 12, h / 2));
    }

    public static void LogWindowsAt(string when, params (string Name, int X, int Y)[] points)
    {
        try
        {
            var text = new StringBuilder($"Input check ({when}): front = {Describe(GetForegroundWindow())}");
            foreach (var (name, x, y) in points)
            {
                var hwnd = WindowFromPoint(new Point { X = x, Y = y });
                var root = hwnd == 0 ? 0 : GetAncestor(hwnd, 2 /* GA_ROOT */);
                text.Append($"; {name} ({x},{y}) = {Describe(root)}");
            }
            Log.Write(text.ToString());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            Log.Write($"Input check failed: {ex.Message}");
        }
    }

    private static string Describe(nint hwnd)
    {
        if (hwnd == 0) return "none";
        var name = new char[128];
        var length = GetClassName(hwnd, name, name.Length);
        GetWindowThreadProcessId(hwnd, out var pid);
        string process;
        try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; }
        catch (ArgumentException) { process = "?"; }
        catch (InvalidOperationException) { process = "?"; }
        var flags = (IsWindowEnabled(hwnd) ? "" : " DISABLED") + (IsHungAppWindow(hwnd) ? " HUNG" : "");
        return $"{new string(name, 0, Math.Max(0, length))} [{process} {pid}]{flags}";
    }
}
