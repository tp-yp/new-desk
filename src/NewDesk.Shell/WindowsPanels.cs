using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Windows' own pop-ups that NewDesk still opens on request. NewDesk has its own quick settings and
/// calendar; Windows' notification centre stays reachable for app notifications NewDesk can't read.
/// Opened with Win+N followed by a zero-distance mouse move, so Windows treats the last input as the
/// mouse and does not draw its keyboard focus frame (the frame showed when it was opened by its link).
/// </summary>
internal static class WindowsPanels
{
    public static void OpenNotificationCenter()
    {
        Input.NudgeMouse();
        Input.OpenNotificationCenter();
        Input.NudgeMouse();
        // Once more after the pop-up is up, in case it looked at the last input only when it took focus.
        _ = Task.Delay(400).ContinueWith(_ => Input.NudgeMouse(), TaskScheduler.Default);
    }

    public static void OpenQuickSettings()
    {
        Input.OpenQuickSettings();
        Input.NudgeMouse();
    }
}
