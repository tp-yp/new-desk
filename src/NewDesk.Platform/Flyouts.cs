using System.Diagnostics;

namespace NewDesk.Platform;

/// <summary>
/// Windows' own pop-ups (Start, quick settings, calendar and notifications, search). They close when
/// they lose focus, but the NewDesk bar never takes focus, so the bar closes them itself.
/// </summary>
public static class Flyouts
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost", // Start
        "ShellExperienceHost",     // calendar, notifications, older quick settings
        "ShellHost",               // quick settings on recent Windows 11
        "SearchHost",              // search
    };

    public static nint Foreground() => Native.GetForegroundWindow();

    public static bool IsShellFlyout(nint hwnd)
    {
        if (hwnd == 0) return false;
        try
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            using var process = Process.GetProcessById((int)pid);
            return Hosts.Contains(process.ProcessName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Closes the open Windows pop-up by pressing Escape, which goes to the window in front.</summary>
    public static void CloseOpen()
    {
        const byte VK_ESCAPE = 0x1B;
        Native.keybd_event(VK_ESCAPE, 0, 0, 0);
        Native.keybd_event(VK_ESCAPE, 0, Native.KEYEVENTF_KEYUP, 0);
    }
}
