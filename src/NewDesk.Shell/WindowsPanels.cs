using System.Diagnostics;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Opens Windows' own pop-ups until NewDesk has its own (phase 3).
/// The calendar opens through its ms-actioncenter link, which avoids the keyboard focus frame a
/// simulated Win+N shows. Quick settings opened through its link never closed again (seen on the
/// test PC), so it uses Win+A, followed by a zero-distance mouse move so Windows treats the last
/// input as mouse and is less likely to draw the keyboard focus frame.
/// </summary>
internal static class WindowsPanels
{
    public static void OpenQuickSettings()
    {
        Input.OpenQuickSettings();
        Input.NudgeMouse();
    }

    public static void OpenCalendar()
    {
        if (!TryOpen("ms-actioncenter:")) Input.OpenNotificationCenter();
    }

    private static bool TryOpen(string uri)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Opening {uri} failed ({ex.Message}); using the keyboard shortcut instead.");
            return false;
        }
    }
}
