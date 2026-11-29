using System.Runtime.InteropServices;
using System.Text.Json;

namespace NewDesk.Platform;

/// <summary>
/// The screen's work area (the part maximized windows fill). Explorer's hidden taskbar keeps its strip
/// reserved; when the user picks a different taskbar height, NewDesk moves the work area's bottom edge
/// to match its own bar. The change is never saved by Windows (it lasts until Explorer recalculates or
/// the session ends), and the original is written to a small file first, so NewDesk on exit, or the
/// watchdog after a crash, puts it back exactly.
/// </summary>
public static partial class WorkArea
{
    public readonly record struct Rect(int Left, int Top, int Right, int Bottom);

    private static string SavedFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "workarea.json");

    private static readonly object Gate = new();

    /// <summary>The work area of the monitor that contains this point (pixels).</summary>
    public static Rect? Of(int x, int y)
    {
        var monitor = MonitorFromPoint(new Point { X = x, Y = y }, 2 /* nearest */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return null;
        return new Rect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
    }

    /// <summary>
    /// Sets one monitor's work area. The first time a monitor's area is changed, its original is kept
    /// in NewDesk's file for <see cref="RestoreSaved"/>.
    /// </summary>
    public static bool Set(Rect original, Rect wanted)
    {
        if (original == wanted) return true;
        lock (Gate)
        {
            var saved = Load();
            if (!saved.Any(r => Overlaps(r, original)))
            {
                saved.Add(original);
                Save(saved);
            }
        }
        return Apply(wanted);
    }

    /// <summary>Puts back every work area NewDesk changed, then forgets them. Safe to call any time.</summary>
    public static int RestoreSaved()
    {
        lock (Gate)
        {
            var saved = Load();
            foreach (var rect in saved) Apply(rect);
            try { File.Delete(SavedFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (saved.Count > 0) Log.Write($"Work area: restored {saved.Count} monitor(s).");
            return saved.Count;
        }
    }

    /// <summary>The original work area NewDesk kept for the monitor at this rectangle, if it changed it.</summary>
    public static Rect? SavedFor(Rect current)
    {
        lock (Gate) return Load().Cast<Rect?>().FirstOrDefault(r => Overlaps(r!.Value, current));
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static bool Apply(Rect rect)
    {
        const uint SPI_SETWORKAREA = 0x2F, SPIF_SENDCHANGE = 0x2;
        var r = new Native.RECT { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom };
        // No SPIF_UPDATEINIFILE: nothing is written to the user's profile.
        var ok = SystemParametersInfo(SPI_SETWORKAREA, 0, ref r, SPIF_SENDCHANGE);
        Log.Write($"Work area: {(ok ? "set" : "could not set")} {rect.Left},{rect.Top}-{rect.Right},{rect.Bottom}.");
        return ok;
    }

    private static List<Rect> Load()
    {
        try
        {
            return File.Exists(SavedFile) ? JsonSerializer.Deserialize<List<Rect>>(File.ReadAllText(SavedFile)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"Work area: could not read the saved areas: {ex.Message}");
            return [];
        }
    }

    private static void Save(List<Rect> rects)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SavedFile)!);
            File.WriteAllText(SavedFile, JsonSerializer.Serialize(rects));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Work area: could not save the original area: {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Native.RECT Monitor, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, ref Native.RECT rect, uint winIni);
}
