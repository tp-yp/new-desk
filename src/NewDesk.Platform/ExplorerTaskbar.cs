using System.Diagnostics;

namespace NewDesk.Platform;

/// <summary>
/// Hides and shows Explorer's own taskbars (main and secondary monitors).
/// Explorer keeps running untouched, and its taskbar stays registered, so the screen work area
/// (the strip maximized windows leave free) is unchanged and no Windows setting is touched.
/// Only windows that belong to explorer.exe are considered: the NewDesk tray creates its own
/// Shell_TrayWnd window to receive tray icons, and that one must never be confused with Explorer's.
/// </summary>
public static class ExplorerTaskbar
{
    private const string MainClass = "Shell_TrayWnd";
    private const string SecondaryClass = "Shell_SecondaryTrayWnd";

    /// <summary>A screen rectangle in physical pixels.</summary>
    public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public int CenterX => Left + Width / 2;
        public int CenterY => Top + Height / 2;
    }

    public static IReadOnlyList<nint> FindAll()
    {
        var result = new List<nint>();
        foreach (var cls in new[] { MainClass, SecondaryClass })
        {
            nint next = 0;
            while ((next = Native.FindWindowEx(0, next, cls, null)) != 0)
            {
                if (IsExplorerWindow(next)) result.Add(next);
            }
        }
        return result;
    }

    /// <summary>Where Explorer's taskbars are visible right now, before NewDesk hides them.</summary>
    public static IReadOnlyList<PixelRect> VisibleRects()
    {
        var rects = new List<PixelRect>();
        foreach (var hwnd in FindAll())
        {
            if (Native.IsWindowVisible(hwnd) && Native.GetWindowRect(hwnd, out var r) && r.Right > r.Left && r.Bottom > r.Top)
                rects.Add(new PixelRect(r.Left, r.Top, r.Right, r.Bottom));
        }
        return rects;
    }

    /// <summary>
    /// How deep a strip Explorer's taskbar (shown or hidden, it keeps its strip) takes at the bottom of
    /// the monitor with these bounds, in pixels; 0 when it is not at the bottom of that monitor.
    /// </summary>
    public static int BottomStripOn(int left, int top, int right, int bottom)
    {
        foreach (var hwnd in FindAll())
        {
            if (!Native.GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) continue;
            var cx = (r.Left + r.Right) / 2;
            if (cx < left || cx >= right || r.Bottom < bottom - 2 || r.Bottom > bottom + 2 || r.Top <= top) continue;
            if (r.Right - r.Left < (right - left) / 2) continue; // a taskbar on the side, not at the bottom
            return Math.Max(0, bottom - r.Top);
        }
        return 0;
    }

    /// <summary>Hides every visible Explorer taskbar. Returns how many were hidden.</summary>
    public static int Hide()
    {
        var count = 0;
        foreach (var hwnd in FindAll())
        {
            if (Native.IsWindowVisible(hwnd))
            {
                Native.ShowWindow(hwnd, Native.SW_HIDE);
                count++;
            }
        }
        if (count > 0) Log.Write($"Hid {count} Explorer taskbar window(s).");
        return count;
    }

    /// <summary>
    /// Shows every Explorer taskbar. Safe to call any number of times, from any process,
    /// even if NewDesk never hid anything.
    /// </summary>
    public static int Restore()
    {
        // Windows' own notification pop-ups too (NewDesk turns them off while it shows its own).
        try { WindowsBanners.Restore(); }
        catch (Exception) { }
        var count = 0;
        foreach (var hwnd in FindAll())
        {
            if (!Native.IsWindowVisible(hwnd))
            {
                // SW_SHOWNA: show without stealing focus from whatever the user is doing.
                Native.ShowWindow(hwnd, Native.SW_SHOWNA);
                count++;
            }
        }
        Log.Write($"Restored {count} Explorer taskbar window(s).");
        // Windows hidden on NewDesk's other virtual desktops: all back in view.
        try { DesktopWindows.ShowAllHidden(); }
        catch (Exception ex) { Log.Write($"Showing hidden windows failed: {ex.Message}"); }
        // Windows' taskbar was set to hide itself by NewDesk (for a bar at another edge): back as it was.
        UseAutoHide(false);
        // A taskbar height the user picked in NewDesk may have moved the work area: put it back.
        WorkArea.RestoreSaved();
        return count;
    }

    /// <summary>The note that NewDesk (not the user) turned on Windows' "automatically hide the taskbar".</summary>
    private static string AutoHideNote => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "explorer-autohide-by-newdesk");

    /// <summary>
    /// Explorer keeps a strip for its (hidden) taskbar at the bottom of the screen, so windows end above it
    /// even when NewDesk's bar is at another edge or hides itself. Windows' own setting "automatically hide
    /// the taskbar" frees that strip; NewDesk turns it on for the user (no administrator rights needed),
    /// notes that it did, and turns it off again when it is no longer needed or NewDesk exits. A setting
    /// the user turned on themselves is left alone.
    /// </summary>
    public static void UseAutoHide(bool on)
    {
        try
        {
            nint taskbar = 0;
            while ((taskbar = Native.FindWindowEx(0, taskbar, MainClass, null)) != 0 && !IsExplorerWindow(taskbar)) { }
            if (taskbar == 0) return;
            var state = AppBars.TaskbarState(taskbar);
            var hidden = (state & AppBars.AutoHideState) != 0;
            if (on && !hidden)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AutoHideNote)!);
                File.WriteAllText(AutoHideNote, DateTime.Now.ToString("O"));
                AppBars.SetTaskbarState(taskbar, state | AppBars.AutoHideState);
                Log.Write("Windows' taskbar set to hide itself (its strip is free for NewDesk's bar).");
            }
            else if (!on && File.Exists(AutoHideNote))
            {
                if (hidden) AppBars.SetTaskbarState(taskbar, state & ~AppBars.AutoHideState);
                File.Delete(AutoHideNote);
                Log.Write("Windows' taskbar no longer hides itself (as before NewDesk).");
            }
        }
        catch (Exception ex) { Log.Write($"Windows' taskbar auto-hide: {ex.Message}"); }
    }

    /// <summary>
    /// Broadcasts "TaskbarCreated", the message Windows sends when Explorer's taskbar starts.
    /// Every app that shows a tray icon answers by adding it again, so icons that were shown in
    /// the NewDesk tray reappear in Explorer's tray after NewDesk exits or crashes.
    /// </summary>
    public static void AnnounceTaskbarCreated()
    {
        var msg = Native.RegisterWindowMessage("TaskbarCreated");
        if (msg != 0 && Native.SendNotifyMessage(Native.HWND_BROADCAST, msg, 0, 0))
            Log.Write("Broadcast TaskbarCreated so tray icons return to Explorer.");
    }

    private static bool IsExplorerWindow(nint hwnd)
    {
        try
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            using var process = Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
