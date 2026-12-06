using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Snap groups: windows that were put side by side with Windows' snap menu (or by dragging to an edge).
/// Windows has no public list of its groups, so this finds them the way they look: windows Windows calls
/// "arranged", on the same screen, that sit next to each other without covering one another.
/// </summary>
public static partial class SnapGroups
{
    /// <summary>One window of a group and where it is on the screen (pixels).</summary>
    public readonly record struct Member(nint Handle, Popups.PixelRect Bounds);

    /// <summary>The group <paramref name="hwnd"/> belongs to (itself included, in screen order), or an empty list.</summary>
    public static IReadOnlyList<Member> Of(nint hwnd, out Popups.PixelRect screen)
    {
        screen = default;
        try
        {
            if (hwnd == 0 || !IsArranged(hwnd) || IsIconic(hwnd) || !Native.IsWindowVisible(hwnd)) return [];
            var monitor = MonitorFromWindow(hwnd, 2 /* nearest */);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return [];
            screen = Px(info.Work);

            // Arranged windows on this screen, front to back.
            var found = new List<Member>();
            var self = Px(Bounds(hwnd));
            found.Add(new Member(hwnd, self));
            var candidates = new List<nint>();
            EnumWindows((h, _) => { candidates.Add(h); return true; }, 0);
            foreach (var h in candidates)
            {
                if (h == hwnd || !Native.IsWindowVisible(h) || IsIconic(h) || IsCloaked(h) || !IsArranged(h)) continue;
                if (MonitorFromWindow(h, 2) != monitor) continue;
                var r = Px(Bounds(h));
                if (r.Right - r.Left < 50 || r.Bottom - r.Top < 50) continue;
                // A window that covers one already in the group belongs to another group (or is in front).
                if (found.Any(m => Overlap(m.Bounds, r))) continue;
                found.Add(new Member(h, r));
            }
            if (found.Count < 2) return [];
            // Together they should fill most of the screen, as a snap layout does.
            long area = (long)(screen.Right - screen.Left) * (screen.Bottom - screen.Top);
            long covered = found.Sum(m => (long)(m.Bounds.Right - m.Bounds.Left) * (m.Bounds.Bottom - m.Bounds.Top));
            if (area <= 0 || covered < area * 0.6) return [];
            return found.OrderBy(m => m.Bounds.Top / 40).ThenBy(m => m.Bounds.Left).ToList();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return []; // Windows 10 before IsWindowArranged
        }
    }

    private static Popups.PixelRect Px(Native.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static bool Overlap(Popups.PixelRect a, Popups.PixelRect b)
    {
        const int slack = 24; // borders and shadows touch
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w > slack && h > slack;
    }

    private static Native.RECT Bounds(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out Native.RECT frame, Marshal.SizeOf<Native.RECT>()) == 0
            ? frame
            : Native.GetWindowRect(hwnd, out var outer) ? outer : default;

    private static bool IsCloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static bool IsArranged(nint hwnd) => IsWindowArranged(hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Native.RECT Monitor, Work;
        public uint Flags;
    }

    private delegate bool EnumProc(nint hwnd, nint param);

#pragma warning disable SYSLIB1054 // the callback needs classic marshalling
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint param);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowArranged(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Native.RECT value, int size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
