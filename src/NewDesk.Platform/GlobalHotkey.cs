using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// A key combination of the user's choosing that works everywhere (RegisterHotKey on the calling thread's
/// queue, like the emergency key). Keys are Windows' virtual-key codes; modifiers are MOD_ALT 1, MOD_CONTROL 2,
/// MOD_SHIFT 4, MOD_WIN 8.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    public const uint Alt = 0x1, Control = 0x2, Shift = 0x4, Win = 0x8;
    private const uint NoRepeat = 0x4000;
    private readonly int _id;

    public bool Registered { get; }

    public GlobalHotkey(int id, uint modifiers, uint key)
    {
        _id = id;
        if (key == 0) return;
        Registered = Native.RegisterHotKey(0, id, modifiers | NoRepeat, key);
        Log.Write(Registered
            ? $"Hotkey {id:X} registered ({modifiers:X}+{key:X})."
            : $"Hotkey {id:X} ({modifiers:X}+{key:X}) is taken by another program (error {Marshal.GetLastPInvokeError()}).");
    }

    public bool Is(int msg, nint wParam) => Registered && msg == EmergencyHotkey.WM_HOTKEY && wParam == _id;

    public void Dispose()
    {
        if (Registered) Native.UnregisterHotKey(0, _id);
    }
}
