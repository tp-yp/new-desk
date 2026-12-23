using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Lets the Windows key open NewDesk's Start menu instead of Windows' own.
///
/// A standard low-level keyboard hook (no admin, nothing installed, nothing written). Only a Windows
/// key pressed and released on its own is taken: every shortcut with it (Win+E, Win+R, Win+Shift+S...)
/// goes to Windows untouched. When a lone press is taken, the hook tells Windows a harmless unused key
/// (0xE8) was pressed in between, which is the standard way to stop Windows treating it as "open Start".
///
/// Safe by construction: the hook belongs to this process, so it disappears the moment NewDesk exits
/// or crashes, and Windows skips it on its own if NewDesk ever stops responding. Either way the
/// Windows key simply opens Windows' Start menu again.
/// </summary>
public sealed partial class WinKeyHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const uint LLKHF_INJECTED = 0x10;
    private const byte VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_MASK = 0xE8;
    private const uint KEYEVENTF_KEYUP = 0x2;
    /// <summary>Marks keys NewDesk sends itself, so the hook lets them through.</summary>
    private static readonly nuint Marker = 0x4E44_4B59; // "NDKY"

    private readonly HookProc _proc; // kept alive: Windows calls it for as long as the hook exists
    private nint _hook;
    private uint _winDown;   // which Windows key is down (0 when none)
    private bool _usedWithOtherKey;

    /// <summary>Raised on the thread that created the hook, after a lone Windows key press.</summary>
    public event Action? Pressed;

    /// <summary>
    /// Only while NewDesk is the only shell (Explorer, which normally answers Win+E, Win+R and the
    /// like, is not running): asked for every key pressed with the Windows key held, with whether Shift
    /// and Ctrl are held. Returning true takes the key (its press and release never reach the program in
    /// front). Must return quickly; real work goes to the UI thread.
    /// </summary>
    public Func<uint, bool, bool, bool>? Shortcut { get; set; }

    /// <summary>
    /// Only while NewDesk is the only shell: the keyboard's volume keys (mute, down, up: 0xAD, 0xAE, 0xAF),
    /// pressed without the Windows key. Returning true takes the key. Must return quickly.
    /// </summary>
    public Func<uint, bool>? VolumeKey { get; set; }

    /// <summary>
    /// Only while NewDesk is the only shell: the PrintScreen key on its own (Explorer answers it otherwise,
    /// by opening the Snipping Tool). Alt+PrintScreen is left to Windows. Returning true takes the key.
    /// </summary>
    public Func<bool>? PrintScreenKey { get; set; }

    private readonly HashSet<uint> _taken = [];

    /// <summary>What the keyboard does to NewDesk's window switcher.</summary>
    public enum SwitchKey { Next, Previous, Commit, Cancel }

    /// <summary>
    /// Only while NewDesk is the only shell: Alt+Tab (and Alt+Shift+Tab) goes to NewDesk's window switcher
    /// instead of Windows' classic one. Called on the hook's thread; must return quickly.
    /// </summary>
    public Action<SwitchKey>? Switcher { get; set; }

    private bool _switching;
    private const uint LLKHF_ALTDOWN = 0x20;
    private const uint VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_RETURN = 0x0D, VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

    /// <summary>Alt+Tab and the keys used while the switcher is open. Returns true when the key was taken.</summary>
    private bool OnSwitchKey(KeyInfo key, bool down, bool up)
    {
        if (Switcher is not { } switcher) return false;
        var alt = (key.Flags & LLKHF_ALTDOWN) != 0;
        var isAlt = key.VkCode is VK_MENU or VK_LMENU or VK_RMENU;
        void Raise(SwitchKey what)
        {
            try { switcher(what); }
            catch (Exception ex) { Log.Write($"Window switcher failed: {ex.Message}"); }
        }

        if (key.VkCode == VK_TAB && alt && down)
        {
            _switching = true;
            Raise((GetAsyncKeyState(0x10) & 0x8000) != 0 ? SwitchKey.Previous : SwitchKey.Next);
            return true;
        }
        if (!_switching) return false;
        if (key.VkCode == VK_TAB) return true; // its release
        if (down && key.VkCode is VK_RIGHT) { Raise(SwitchKey.Next); return true; }
        if (down && key.VkCode is VK_LEFT) { Raise(SwitchKey.Previous); return true; }
        if (key.VkCode is VK_LEFT or VK_RIGHT) return true;
        if (down && key.VkCode is VK_ESCAPE or VK_RETURN)
        {
            _switching = false;
            _taken.Add(key.VkCode);
            Raise(key.VkCode == VK_ESCAPE ? SwitchKey.Cancel : SwitchKey.Commit);
            MaskAlt();
            return true;
        }
        if (up && isAlt)
        {
            _switching = false;
            // The program in front would take "Alt pressed and released" as "open the menu bar".
            MaskAlt();
            Raise(SwitchKey.Commit);
            return false; // the release itself goes on, so Windows knows Alt is up
        }
        return false;
    }

    private static void MaskAlt()
    {
        keybd_event(VK_MASK, 0, 0, Marker);
        keybd_event(VK_MASK, 0, KEYEVENTF_KEYUP, Marker);
    }

    public bool IsActive => _hook != 0;

    /// <summary>
    /// Installs the hook on a thread of its own, with nothing else to do: Windows waits for a keyboard hook
    /// before every key press, and quietly removes one that is slow too often. On the UI thread, a busy moment
    /// (a big picture copied, a window being built) made shortcuts and Alt+Tab work only "sometimes".
    /// The hook's events and handlers are called on that thread and must hand real work to the UI thread.
    /// </summary>
    public static WinKeyHook OnOwnThread()
    {
        WinKeyHook? hook = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            hook = new WinKeyHook();
            hook._threadId = GetCurrentThreadId();
            ready.Set();
            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        })
        { IsBackground = true, Name = "NewDesk keyboard hook", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait();
        return hook!;
    }

    private uint _threadId;

    /// <summary>Installs the hook. Must be called on a thread with a message loop.</summary>
    public WinKeyHook()
    {
        _proc = OnKey;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == 0) Log.Write($"Windows key hook could not be installed (error {Marshal.GetLastWin32Error()}); the Windows key keeps opening Windows' Start.");
        else Log.Write("Windows key hook installed.");
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code < 0) return CallNextHookEx(0, code, message, data);
        var key = Marshal.PtrToStructure<KeyInfo>(data);
        var msg = (int)message;
        var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var up = msg is WM_KEYUP or WM_SYSKEYUP;
        var isWin = key.VkCode is VK_LWIN or VK_RWIN;

        if ((key.Flags & LLKHF_INJECTED) != 0)
        {
            // Sent by a program (ours or another): never touched. A Windows key release sent by another
            // program (a remote-control or macro tool) still ends "Windows key held" here.
            if (isWin && up && _winDown == key.VkCode && key.ExtraInfo != Marker) _winDown = 0;
            return CallNextHookEx(0, code, message, data);
        }

        // The hook can miss the Windows key's release: Win+L (the release happens on the lock screen),
        // a UAC prompt, Ctrl+Alt+Del, or Windows skipping the hook for a moment. Then every later letter
        // counted as "pressed with the Windows key" and ran a shortcut while the user was only typing.
        // Before trusting it, ask Windows whether the key is really down.
        if (_winDown != 0 && !isWin && (GetAsyncKeyState(VK_LWIN) & 0x8000) == 0 && (GetAsyncKeyState(VK_RWIN) & 0x8000) == 0)
        {
            Log.Write("Keyboard: the Windows key's release was missed; it is not held (letters are typed, not shortcuts).");
            _winDown = 0;
            _usedWithOtherKey = false;
        }

        if (!isWin && _winDown == 0 && OnSwitchKey(key, down, up)) return 1;
        if (up && _taken.Remove(key.VkCode)) return 1;
        if (down && _winDown == 0 && key.VkCode == 0x2C && (key.Flags & LLKHF_ALTDOWN) == 0 && PrintScreenKey is { } print
            && (GetAsyncKeyState(0x10) & 0x8000) == 0 && (GetAsyncKeyState(0x11) & 0x8000) == 0)
        {
            bool taken;
            try { taken = print(); }
            catch (Exception ex) { Log.Write($"PrintScreen handler failed: {ex.Message}"); taken = false; }
            if (taken)
            {
                _taken.Add(key.VkCode);
                return 1;
            }
        }
        if (down && _winDown == 0 && key.VkCode is >= 0xAD and <= 0xAF && VolumeKey is { } volume)
        {
            bool taken;
            try { taken = volume(key.VkCode); }
            catch (Exception ex) { Log.Write($"Volume key handler failed: {ex.Message}"); taken = false; }
            if (taken)
            {
                _taken.Add(key.VkCode);
                return 1;
            }
        }

        if (isWin && down)
        {
            if (_winDown == 0) { _winDown = key.VkCode; _usedWithOtherKey = false; }
        }
        else if (!isWin && down && _winDown != 0)
        {
            _usedWithOtherKey = true;
            if (_taken.Contains(key.VkCode)) return 1; // held down: the shortcut already ran
            if (Shortcut is { } shortcut && !IsModifier(key.VkCode))
            {
                var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
                var ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                bool taken;
                try { taken = shortcut(key.VkCode, shift, ctrl); }
                catch (Exception ex) { Log.Write($"Shortcut handler failed: {ex.Message}"); taken = false; }
                if (taken)
                {
                    _taken.Add(key.VkCode);
                    // Windows saw the Windows key go down and (since the key was taken) nothing else:
                    // its release would open Windows' Start. A harmless key in between stops that.
                    MaskAlt();
                    return 1;
                }
            }
        }
        else if (!isWin && up && _taken.Remove(key.VkCode))
        {
            return 1; // the release of a key NewDesk took
        }
        else if (isWin && up && _winDown == key.VkCode)
        {
            var lone = !_usedWithOtherKey;
            _winDown = 0;
            if (lone && Pressed is { } handler)
            {
                // Swallow this release; send the mask key and the release ourselves, so Windows sees
                // "Win, another key, Win up" and does not open its Start menu.
                keybd_event(VK_MASK, 0, 0, Marker);
                keybd_event(VK_MASK, 0, KEYEVENTF_KEYUP, Marker);
                keybd_event((byte)key.VkCode, 0, KEYEVENTF_KEYUP, Marker);
                try { handler(); }
                catch (Exception ex) { Log.Write($"Windows key handler failed: {ex.Message}"); }
                return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public void Dispose()
    {
        if (_hook != 0 && UnhookWindowsHookEx(_hook)) Log.Write("Windows key hook removed.");
        _hook = 0;
        if (_threadId != 0) PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, 0, 0);
        _threadId = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out Msg msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref Msg msg);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(ref Msg msg);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint thread, uint msg, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint VkCode, ScanCode, Flags, Time;
        public nuint ExtraInfo;
    }

    private delegate nint HookProc(int code, nint message, nint data);

#pragma warning disable SYSLIB1054 // the delegate parameter needs classic marshalling
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, HookProc proc, nint module, uint threadId);
#pragma warning restore SYSLIB1054

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int vk);

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte vk, byte scan, uint flags, nuint extraInfo);
}
