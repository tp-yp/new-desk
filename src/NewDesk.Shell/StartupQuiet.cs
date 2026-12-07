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

    private sealed record Program(string Exe, uint ProcessId, DateTime Until);

    private static readonly List<Program> Programs = [];

    /// <summary>
    /// A startup program that was told to start quietly (it lives in the notification area). Some of them
    /// still open their window a few minutes later; for ten minutes, a window of theirs that opens while the
    /// user is not doing anything (no key or click just before) is put away again.
    /// </summary>
    public static void ExpectProgram(string exe, uint processId)
    {
        lock (Gate) Programs.Add(new Program(exe, processId, DateTime.Now.AddMinutes(10)));
    }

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
        if (ConsiderProgram(window)) return;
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

    private static bool ConsiderProgram(ApplicationWindow window)
    {
        Program? program;
        lock (Gate)
        {
            if (Programs.Count == 0) return false;
            Programs.RemoveAll(p => p.Until < DateTime.Now);
            if (!window.ShowInTaskbar) return false;
            var file = window.WinFileName ?? "";
            program = Programs.FirstOrDefault(p => string.Equals(p.Exe, file, StringComparison.OrdinalIgnoreCase));
            if (program is null) return false;
        }
        var idle = ProcessFacts.SinceLastInput();
        var pid = ProcessFacts.ProcessOf(window.Handle);
        var (parentId, parentName) = ProcessFacts.ParentOf(pid);
        var name = System.IO.Path.GetFileNameWithoutExtension(program.Exe);
        Log.Write($"Startup apps: {name} opened \"{window.Title}\" (process {pid}{(pid == program.ProcessId ? ", the one NewDesk started" : $", started by {parentName} {parentId}")}; last input {idle.TotalSeconds:0.0} s ago).");
        // The user opened it (from its notification area icon, a key): leave it.
        if (idle < TimeSpan.FromSeconds(2)) return true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.8) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            // (No second look at the user's input here: a touch of the mouse in this moment left windows open.)
            try
            {
                var inTray = Tray?.TrayIcons.Any(i => string.Equals(i.Path, program.Exe, StringComparison.OrdinalIgnoreCase)) == true;
                if (inTray) DesktopWindows.HideToTray(window.Handle);
                else if (window.CanMinimize) window.Minimize();
                Log.Write($"Startup apps: {name}'s window put away ({(inTray ? "hidden; it has a notification area icon" : "minimized")}).");
            }
            catch (Exception ex) { Log.Write($"Startup apps: could not put {name}'s window away: {ex.Message}"); }
        };
        timer.Start();
        return true;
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
