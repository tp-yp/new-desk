using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// A system-wide emergency key that restores Windows and closes NewDesk, even when no NewDesk
/// window can be seen or clicked. Tries several combinations, because another app may already
/// own one; the first one that registers wins. Posted to the registering thread's queue (hWnd = 0).
/// </summary>
public sealed class EmergencyHotkey : IDisposable
{
    public const int WM_HOTKEY = 0x0312;
    public const int Id = 0x4E44; // "ND"
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const uint VK_F10 = 0x79, VK_F11 = 0x7A, VK_F12 = 0x7B;

    private static readonly (uint Modifiers, uint Key, string Text)[] Candidates =
    [
        (MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_F12, "Ctrl+Alt+Shift+F12"),
        (MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_F11, "Ctrl+Alt+Shift+F11"),
        (MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_F10, "Ctrl+Alt+Shift+F10"),
        (MOD_WIN | MOD_CONTROL | MOD_ALT, VK_F12, "Win+Ctrl+Alt+F12"),
    ];

    /// <summary>The combination that registered, or null if none did.</summary>
    public string? Description { get; }

    public bool Registered => Description is not null;

    public EmergencyHotkey()
    {
        foreach (var (modifiers, key, text) in Candidates)
        {
            if (Native.RegisterHotKey(0, Id, modifiers | MOD_NOREPEAT, key))
            {
                Description = text;
                Log.Write($"Emergency hotkey {text} registered.");
                return;
            }
            Log.Write($"Could not register {text} (Win32 error {Marshal.GetLastPInvokeError()}); trying the next one.");
        }
        Log.Write("No emergency hotkey could be registered. The on-screen button still works.");
    }

    public static bool IsHotkeyMessage(int msg, nint wParam) => msg == WM_HOTKEY && wParam == Id;

    public void Dispose()
    {
        if (Registered) Native.UnregisterHotKey(0, Id);
    }
}
