using System.Runtime.InteropServices;
using System.Text;

namespace NewDesk.Platform;

/// <summary>
/// Hides and shows other programs' windows for NewDesk's virtual desktops (while NewDesk is the only shell,
/// Windows' own virtual desktops are not there: they live in Explorer).
///
/// Safe by construction: every window NewDesk hides is written to a small note first, and every way out
/// (NewDesk closing, crashing, hanging: the watchdog's restore) shows every window on that note again.
/// </summary>
public static partial class DesktopWindows
{
    private static readonly object Gate = new();

    private static string Note => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "hidden-windows.txt");

    /// <summary>
    /// The windows that go with each of <paramref name="programWindows"/> (the taskbar's windows), front to
    /// back: the window itself and the visible windows it owns (dialogs, tool palettes).
    /// </summary>
    public static List<nint> WithOwned(IReadOnlyCollection<nint> programWindows)
    {
        var roots = new HashSet<nint>(programWindows);
        var self = (uint)Environment.ProcessId;
        var list = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            if (roots.Contains(hwnd) || roots.Contains(GetAncestor(hwnd, 3 /* GA_ROOTOWNER */))) list.Add(hwnd);
            return true;
        }, 0);
        return list;
    }

    /// <summary>Hides windows (noted first, so they always come back).</summary>
    public static void Hide(IEnumerable<nint> windows)
    {
        var list = windows.ToList();
        if (list.Count == 0) return;
        lock (Gate)
        {
            var noted = ReadNote();
            noted.UnionWith(list);
            WriteNote(noted);
        }
        foreach (var hwnd in list) ShowWindowAsync(hwnd, Native.SW_HIDE);
    }

    /// <summary>Hides a window the way a program hides itself to its notification area icon (not noted: it stays hidden).</summary>
    public static void HideToTray(nint hwnd) => ShowWindowAsync(hwnd, Native.SW_HIDE);

    /// <summary>Shows windows again, back to front so the one that was in front ends in front.</summary>
    public static void Show(IReadOnlyList<nint> frontToBack)
    {
        for (var i = frontToBack.Count - 1; i >= 0; i--)
            if (IsWindow(frontToBack[i])) ShowWindowAsync(frontToBack[i], Native.SW_SHOWNA);
        lock (Gate)
        {
            var noted = ReadNote();
            noted.ExceptWith(frontToBack);
            WriteNote(noted);
        }
    }

    /// <summary>
    /// Shows every window NewDesk hid (from any run). Safe to call any number of times, from any process,
    /// also when nothing was hidden. Called whenever Windows is given back.
    /// </summary>
    public static int ShowAllHidden()
    {
        HashSet<nint> noted;
        lock (Gate) noted = ReadNote();
        var count = 0;
        foreach (var hwnd in noted)
        {
            if (!IsWindow(hwnd) || Native.IsWindowVisible(hwnd)) continue;
            ShowWindowAsync(hwnd, Native.SW_SHOWNA);
            count++;
        }
        try { File.Delete(Note); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (count > 0) Log.Write($"Showed {count} window(s) hidden on other virtual desktops.");
        return count;
    }

    public static bool Exists(nint hwnd) => IsWindow(hwnd);

    public static bool IsVisible(nint hwnd) => Native.IsWindowVisible(hwnd);

    /// <summary>The window in front, if it is another program's.</summary>
    public static nint ForegroundProgramWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return 0;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId) return 0;
        var root = GetAncestor(hwnd, 3 /* GA_ROOTOWNER */);
        return root != 0 ? root : hwnd;
    }

    public static string TitleOf(nint hwnd)
    {
        var text = new StringBuilder(256);
        return GetWindowText(hwnd, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    private static HashSet<nint> ReadNote()
    {
        var set = new HashSet<nint>();
        try
        {
            if (File.Exists(Note))
                foreach (var line in File.ReadAllLines(Note))
                    if (long.TryParse(line.Trim(), out var value)) set.Add((nint)value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return set;
    }

    private static void WriteNote(HashSet<nint> windows)
    {
        try
        {
            if (windows.Count == 0)
            {
                File.Delete(Note);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Note)!);
            File.WriteAllLines(Note, windows.Select(h => ((long)h).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Virtual desktops: could not write the note of hidden windows: {ex.Message}");
        }
    }

    private delegate bool EnumProc(nint hwnd, nint data);

#pragma warning disable SYSLIB1054 // classic marshalling for the callback and the string builder
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint hwnd, int cmd);
}
