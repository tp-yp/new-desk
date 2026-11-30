namespace NewDesk.Platform;

public static class Input
{
    /// <summary>Presses and releases the Windows key, which opens the Windows Start menu.</summary>
    public static void TapWindowsKey()
    {
        Native.keybd_event(Native.VK_LWIN, 0, 0, 0);
        Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, 0);
    }

    public static int DoubleClickTime => (int)Native.GetDoubleClickTime();

    /// <summary>Win+N: opens Windows' notification centre with the calendar.</summary>
    public static void OpenNotificationCenter() => WinPlus(0x4E);

    /// <summary>Win+W: Windows' own widgets board (while Explorer runs).</summary>
    public static void OpenWindowsWidgets() => WinPlus(0x57);

    /// <summary>Presses Win together with one key.</summary>
    private static void WinPlus(byte key)
    {
        Native.keybd_event(Native.VK_LWIN, 0, 0, 0);
        Native.keybd_event(key, 0, 0, 0);
        Native.keybd_event(key, 0, Native.KEYEVENTF_KEYUP, 0);
        Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, 0);
    }

    /// <summary>Win+A: opens Windows' quick settings (Wi-Fi, volume, Bluetooth...).</summary>
    public static void OpenQuickSettings()
    {
        const byte VK_A = 0x41;
        Native.keybd_event(Native.VK_LWIN, 0, 0, 0);
        Native.keybd_event(VK_A, 0, 0, 0);
        Native.keybd_event(VK_A, 0, Native.KEYEVENTF_KEYUP, 0);
        Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, 0);
    }

    /// <summary>A mouse move of zero distance: the cursor stays put, but the last input becomes the mouse.</summary>
    public static void NudgeMouse() => Native.mouse_event(Native.MOUSEEVENTF_MOVE, 0, 0, 0, 0);

    /// <summary>The cursor position packed the way tray icon messages expect (x low word, y high word).</summary>
    public static uint CursorPositionParam()
    {
        Native.GetCursorPos(out var p);
        return (uint)((p.Y & 0xFFFF) << 16 | (p.X & 0xFFFF));
    }
}
