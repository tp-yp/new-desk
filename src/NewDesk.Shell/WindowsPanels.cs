using System.Diagnostics;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Opens Windows' own pop-ups until NewDesk has its own (phase 3). They are opened through their
/// ms-actioncenter links rather than by simulating Win+A / Win+N, because a simulated key press
/// makes Windows show the keyboard focus frame on the first button. Keys stay as a fallback.
/// </summary>
internal static class WindowsPanels
{
    public static void OpenQuickSettings()
    {
        if (!TryOpen("ms-actioncenter:controlcenter/&showFooter=true")) Input.OpenQuickSettings();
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
