using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Windows' "app bar" list: a window registered there keeps a strip of the screen to itself, Windows
/// takes the strip out of the work area and keeps it out (Explorer recalculates the work area from this
/// list, so a work area set any other way does not last), and maximized windows are fitted to the rest.
/// Registering changes no setting: the strip ends with the window, also when the program dies.
/// </summary>
public static partial class AppBars
{
    public const int EdgeTop = 1, EdgeBottom = 3;

    /// <summary>The notification Windows sends to the registered window (wParam 1: positions changed).</summary>
    public const int PositionChanged = 1;

    /// <summary>Registers a window; Windows will send <paramref name="callbackMessage"/> to it.</summary>
    public static bool Register(nint hwnd, int callbackMessage)
    {
        var data = Data(hwnd);
        data.CallbackMessage = callbackMessage;
        return SHAppBarMessage(0 /* ABM_NEW */, ref data) != 0;
    }

    public static void Unregister(nint hwnd)
    {
        var data = Data(hwnd);
        SHAppBarMessage(1 /* ABM_REMOVE */, ref data);
    }

    /// <summary>
    /// Where a strip <paramref name="thickness"/> pixels deep on one edge of the monitor would go: Windows
    /// puts it next to other bars on that edge, such as Explorer's own taskbar.
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) Query(nint hwnd, int edge, int left, int top, int right, int bottom, int thickness)
    {
        var data = Data(hwnd);
        data.Edge = edge;
        data.Rect = new Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        if (edge == EdgeTop) data.Rect.Bottom = top + thickness;
        else data.Rect.Top = bottom - thickness;
        SHAppBarMessage(2 /* ABM_QUERYPOS */, ref data);
        // Windows moves the strip past other bars; keep its depth.
        if (edge == EdgeTop) data.Rect.Bottom = data.Rect.Top + thickness;
        else data.Rect.Top = data.Rect.Bottom - thickness;
        return (data.Rect.Left, data.Rect.Top, data.Rect.Right, data.Rect.Bottom);
    }

    /// <summary>Keeps the strip (from <see cref="Query"/>) for the window.</summary>
    public static void Keep(nint hwnd, int edge, (int Left, int Top, int Right, int Bottom) strip)
    {
        var data = Data(hwnd);
        data.Edge = edge;
        data.Rect = new Native.RECT { Left = strip.Left, Top = strip.Top, Right = strip.Right, Bottom = strip.Bottom };
        SHAppBarMessage(3 /* ABM_SETPOS */, ref data);
    }

    private static AppBarData Data(nint hwnd) => new() { Size = Marshal.SizeOf<AppBarData>(), Window = hwnd };

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public nint Window;
        public int CallbackMessage;
        public int Edge;
        public Native.RECT Rect;
        public nint LParam;
    }

    [LibraryImport("shell32.dll")]
    private static partial nuint SHAppBarMessage(uint message, ref AppBarData data);
}
