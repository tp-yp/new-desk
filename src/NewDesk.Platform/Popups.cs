using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>Placing and showing NewDesk's own pop-up windows (the Start menu).</summary>
public static partial class Popups
{
    public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// <summary>The screen edge a bar sits on.</summary>
    public enum BarSide { Bottom, Top, Left, Right }

    /// <summary>Which edge of its work area a bar is on, from where it is (a tall, narrow bar is at a side).</summary>
    public static BarSide SideOf(PixelRect bar, PixelRect work)
    {
        if (bar.Width <= 0 || work.Width <= 0) return BarSide.Bottom;
        if (bar.Height > bar.Width)
            return (bar.Left + bar.Right) / 2 < (work.Left + work.Right) / 2 ? BarSide.Left : BarSide.Right;
        return (bar.Top + bar.Bottom) / 2 < (work.Top + work.Bottom) / 2 ? BarSide.Top : BarSide.Bottom;
    }

    /// <summary>
    /// Where a pop-up goes next to a bar at the left or right edge: beside the bar, at the height of
    /// <paramref name="anchorY"/> (its middle there when <paramref name="centred"/>, else its top), inside the work area.
    /// </summary>
    public static (int X, int Y) BesideSideBar(PixelRect bar, PixelRect work, BarSide side, int width, int height, int anchorY, bool centred, int gap)
    {
        var x = side == BarSide.Left ? Math.Max(bar.Right, work.Left) + gap : Math.Min(bar.Left, work.Right) - gap - width;
        var y = centred ? anchorY - height / 2 : anchorY;
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - gap - height));
        return (x, y);
    }

    public static PixelRect WindowRect(nint hwnd) =>
        Native.GetWindowRect(hwnd, out var r) ? new PixelRect(r.Left, r.Top, r.Right, r.Bottom) : default;

    /// <summary>The usable area (without the taskbar strip) of the monitor the window is on, in pixels.</summary>
    public static PixelRect WorkAreaOf(nint hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, 2 /* nearest */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info)
            ? new PixelRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom)
            : default;
    }

    /// <summary>The whole monitor (with its taskbar strip) the window is on, in pixels.</summary>
    public static PixelRect ScreenOf(nint hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, 2 /* nearest */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info)
            ? new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom)
            : default;
    }

    /// <summary>Every monitor's whole area, in pixels.</summary>
    public static List<PixelRect> AllScreens()
    {
        var list = new List<PixelRect>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) list.Add(new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom));
            return true;
        }, 0);
        return list;
    }

    /// <summary>Puts a window above other always-on-top windows, without activating it.</summary>
    public static void KeepOnTop(nint hwnd) =>
        SetWindowPos(hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 /* NOSIZE */ | 0x2 /* NOMOVE */ | 0x10 /* NOACTIVATE */);

    private delegate bool MonitorEnumProc(nint monitor, nint dc, nint rect, nint data);

#pragma warning disable SYSLIB1054 // the callback needs classic marshalling
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc proc, nint data);
#pragma warning restore SYSLIB1054

    /// <summary>Whether two windows are (mostly) on the same monitor.</summary>
    public static bool SameMonitor(nint a, nint b) => a != 0 && b != 0 && MonitorFromWindow(a, 2) == MonitorFromWindow(b, 2);

    /// <summary>Moves and sizes a window in physical pixels without activating it.</summary>
    public static void Place(nint hwnd, int x, int y, int width, int height)
    {
        const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        SetWindowPos(hwnd, 0, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>Windows 11 rounded corners for a borderless window.</summary>
    public static void RoundCorners(nint hwnd)
    {
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    /// <summary>No rounding by Windows (the window draws its own, larger rounded corners).</summary>
    public static void SquareCorners(nint hwnd)
    {
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        var none = 1; // DWMWCP_DONOTROUND
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref none, sizeof(int));
        // Nor its thin border (with "accent colour on borders" it showed as a dark frame around the rounded sheet).
        const int DWMWA_BORDER_COLOR = 34;
        var noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
    }

    /// <summary>A dark (or light) title bar for an ordinary window, to match NewDesk's colours.</summary>
    public static void DarkTitleBar(nint hwnd, bool dark)
    {
        var value = dark ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref value, sizeof(int)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>
    /// Windows 11's see-through "acrylic" background behind a borderless pop-up (Windows 11 22H2 and
    /// later). The window must paint a partly transparent background on top. Returns false when Windows
    /// did not accept it; the caller then keeps a solid background.
    /// </summary>
    public static bool UseAcrylic(nint hwnd, bool dark)
    {
        try
        {
            const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_SYSTEMBACKDROP_TYPE = 38;
            var darkValue = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
            var acrylic = 3; // DWMSBT_TRANSIENTWINDOW
            if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref acrylic, sizeof(int)) == 0) return true;
            // Older Windows 11 builds: the blur that third-party taskbars use.
            return BlurBehind(hwnd, true);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// A blurred, see-through background behind a borderless window (the "acrylic blur" that Windows 10
    /// and 11 offer and that other taskbars use). The window paints its own tint on top, partly
    /// transparent. Nothing is saved; the effect ends with the window. Returns false if Windows refused.
    /// </summary>
    public static bool BlurBehind(nint hwnd, bool enable)
    {
        try
        {
            const int ACCENT_DISABLED = 0, ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
            const int WCA_ACCENT_POLICY = 19;
            var accent = new AccentPolicy
            {
                AccentState = enable ? ACCENT_ENABLE_ACRYLICBLURBEHIND : ACCENT_DISABLED,
                // An almost clear tint: the window's own background gives the colour. (A fully clear one
                // makes some Windows builds drop the blur.)
                GradientColor = 0x01000000,
            };
            var size = Marshal.SizeOf<AccentPolicy>();
            var pointer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, pointer, false);
                var data = new CompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = pointer, SizeOfData = size };
                var ok = SetWindowCompositionAttribute(hwnd, ref data);
                if (!ok) Log.Write($"Blur: Windows refused the blur for window {hwnd}.");
                return ok;
            }
            finally { Marshal.FreeHGlobal(pointer); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Write($"Blur: not available ({ex.Message}).");
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttributeData
    {
        public int Attribute;
        public nint Data;
        public int SizeOfData;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowCompositionAttribute(nint hwnd, ref CompositionAttributeData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);

    /// <summary>Brings the window to the front with keyboard focus.</summary>
    public static bool BringToFront(nint hwnd)
    {
        if (SetForegroundWindow(hwnd) && Native.GetForegroundWindow() == hwnd) return true;
        // Windows only lets the program that got the last input take the front. Pressing (harmless,
        // unused) key 0xE8 makes that us.
        Native.keybd_event(0xE8, 0, 0, 0);
        Native.keybd_event(0xE8, 0, Native.KEYEVENTF_KEYUP, 0);
        if (SetForegroundWindow(hwnd) && Native.GetForegroundWindow() == hwnd) return true;
        // Last resort: share input state with the window in front for a moment.
        var front = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var ours = GetCurrentThreadId();
        if (front == 0 || front == ours) return false;
        AttachThreadInput(ours, front, true);
        try { SetForegroundWindow(hwnd); }
        finally { AttachThreadInput(ours, front, false); }
        return Native.GetForegroundWindow() == hwnd;
    }

    /// <summary>Lets whatever NewDesk starts next come to the front (NewDesk is in front when it calls this).</summary>
    public static void AllowAnyForeground() => AllowSetForegroundWindow(-1 /* ASFW_ANY */);

    /// <summary>The user's full name if Windows knows one (Microsoft or domain account), else the account name.</summary>
    public static string UserDisplayName()
    {
        try
        {
            uint size = 256;
            var buffer = Marshal.AllocHGlobal((int)size * 2);
            try
            {
                if (GetUserNameEx(3 /* NameDisplay */, buffer, ref size) && size > 0)
                    return Marshal.PtrToStringUni(buffer, (int)size);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
        return Environment.UserName;
    }

    /// <summary>Opens a file's folder in the file manager with the file selected.</summary>
    public static void ShowInFolder(string path)
    {
        try
        {
            FilesApp.ShowInFolder(path);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show {path} in its folder: {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Native.RECT Monitor, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [LibraryImport("secur32.dll", EntryPoint = "GetUserNameExW")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool GetUserNameEx(int format, nint buffer, ref uint size);
}
