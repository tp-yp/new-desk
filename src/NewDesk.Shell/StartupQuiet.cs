using ManagedShell.WindowsTasks;
using ManagedShell.WindowsTray;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Store apps that start with the computer are told so by Windows (a "startup task" start) and then stay in
/// the notification area or minimized. NewDesk can only start them the ordinary way, so they open a window;
/// this puts that first window away, as the app itself would have: hidden when the app has a notification
/// area icon (so it lives there), otherwise minimized. Only the first window of each app, and only for a
/// few minutes after the start.
/// </summary>
internal static class StartupQuiet
{
    private sealed record Expected(string Family, string Name, string Publisher, DateTime Until);

    private static readonly object Gate = new();
    private static readonly List<Expected> Pending = [];

    /// <summary>The notification area, to tell whether the app has an icon there.</summary>
    public static NotificationArea? Tray { get; set; }

    /// <summary>Called when a Store app is started as a startup app.</summary>
    public static void Expect(string appUserModelId)
    {
        var family = appUserModelId.Split('!')[0];
        var cut = family.LastIndexOf('_');
        if (cut <= 0) return;
        lock (Gate) Pending.Add(new Expected(family, family[..cut], family[(cut + 1)..], DateTime.Now.AddMinutes(3)));
    }

    /// <summary>A program window appeared or became a taskbar window (UI thread).</summary>
    public static void Consider(ApplicationWindow window)
    {
        Expected? match;
        lock (Gate)
        {
            if (Pending.Count == 0) return;
            Pending.RemoveAll(e => e.Until < DateTime.Now);
            if (!window.ShowInTaskbar) return;
            match = Pending.FirstOrDefault(e => Matches(e, window));
            if (match is null) return;
            Pending.Remove(match);
        }
        // A moment later: the app's notification area icon usually comes with or just after its window.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { PutAway(window, match); }
            catch (Exception ex) { Log.Write($"Startup apps: could not put {match.Name}'s window away: {ex.Message}"); }
        };
        timer.Start();
    }

    private static bool Matches(Expected e, ApplicationWindow w)
    {
        if (!string.IsNullOrEmpty(w.AppUserModelID) && w.AppUserModelID.StartsWith(e.Family + "!", StringComparison.OrdinalIgnoreCase)) return true;
        var file = w.WinFileName ?? "";
        return file.Contains(@"\WindowsApps\" + e.Name + "_", StringComparison.OrdinalIgnoreCase)
            && file.Contains("__" + e.Publisher, StringComparison.OrdinalIgnoreCase);
    }

    private static void PutAway(ApplicationWindow window, Expected e)
    {
        var file = window.WinFileName ?? "";
        var inTray = Tray?.TrayIcons.Any(i => !string.IsNullOrEmpty(i.Path) && string.Equals(i.Path, file, StringComparison.OrdinalIgnoreCase)) == true;
        if (inTray)
        {
            DesktopWindows.HideToTray(window.Handle);
            Log.Write($"Startup apps: {e.Name} opened a window at startup; hidden (it lives in the notification area).");
        }
        else if (window.CanMinimize)
        {
            window.Minimize();
            Log.Write($"Startup apps: {e.Name} opened a window at startup; minimized.");
        }
    }
}
