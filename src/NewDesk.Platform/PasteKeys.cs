using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>What NewDesk's clipboard needs from Windows: listening for copies, pasting, and where the typing caret is.</summary>
public static partial class PasteKeys
{
    /// <summary>Presses Ctrl+V in the window in front (releasing Shift, Alt and the Windows keys first, in case one is still held).</summary>
    public static void CtrlV()
    {
        foreach (var held in new byte[] { 0x10, 0x12, 0x5B, 0x5C })
            if ((Native.GetAsyncKeyState(held) & 0x8000) != 0) Native.keybd_event(held, 0, Native.KEYEVENTF_KEYUP, 0);
        const byte VK_CONTROL = 0x11, VK_V = 0x56;
        Native.keybd_event(VK_CONTROL, 0, 0, 0);
        Native.keybd_event(VK_V, 0, 0, 0);
        Native.keybd_event(VK_V, 0, Native.KEYEVENTF_KEYUP, 0);
        Native.keybd_event(VK_CONTROL, 0, Native.KEYEVENTF_KEYUP, 0);
    }

    /// <summary>How long since the user last pressed a key or moved the mouse.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size, Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>The mouse pointer's position in screen pixels.</summary>
    public static (int X, int Y) CursorPosition()
    {
        Native.GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    /// <summary>Asks Windows to tell <paramref name="hwnd"/> (WM_CLIPBOARDUPDATE, 0x031D) each time the clipboard changes.</summary>
    public static bool Listen(nint hwnd) => AddClipboardFormatListener(hwnd);

    public static void StopListening(nint hwnd) => RemoveClipboardFormatListener(hwnd);

    /// <summary>The typing caret of a window's thread in screen pixels (null when there is none to find).</summary>
    public static (int Left, int Top, int Bottom)? CaretOf(nint hwnd)
    {
        var thread = Native.GetWindowThreadProcessId(hwnd, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Caret == 0) return null;
        var p = new Native.POINT { X = info.CaretLeft, Y = info.CaretTop };
        var q = new Native.POINT { X = info.CaretLeft, Y = info.CaretBottom };
        if (!ClientToScreen(info.Caret, ref p) || !ClientToScreen(info.Caret, ref q)) return null;
        return (p.X, p.Y, q.Y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hwnd, ref Native.POINT point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AddClipboardFormatListener(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveClipboardFormatListener(nint hwnd);
}
