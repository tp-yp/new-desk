namespace NewDesk.Platform;

public static class NoActivate
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    /// <summary>Clicks on this window no longer make it the active window.</summary>
    public static void Apply(nint hwnd)
    {
        var style = Native.GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)((long)style | WS_EX_NOACTIVATE));
    }

    public static bool IsForeground(nint hwnd) => hwnd != 0 && Native.GetForegroundWindow() == hwnd;
}
