using System.Globalization;
using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>One keyboard language the user has installed.</summary>
/// <param name="Layout">Windows' handle for it (HKL).</param>
/// <param name="Short">Three letters for the bar, like Windows shows: "ENG", "עבר".</param>
/// <param name="Name">Its full name, in that language ("English (United States)", "עברית (ישראל)").</param>
public sealed record KeyboardLanguageInfo(nint Layout, string Short, string Name);

/// <summary>
/// The keyboard language of the window the user is typing in, and switching it, like the language
/// indicator on Windows' taskbar. Only reads Windows' state and asks the window to switch; nothing is saved.
/// </summary>
public static partial class KeyboardLanguage
{
    private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;

    /// <summary>The language of the window in front (of its focused control, which may belong to another thread).</summary>
    public static KeyboardLanguageInfo? Current()
    {
        var front = Native.GetForegroundWindow();
        if (front == 0) return null;
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var thread = Native.GetWindowThreadProcessId(front, out _);
        if (GetGUIThreadInfo(thread, ref info) && info.Focus != 0) thread = Native.GetWindowThreadProcessId(info.Focus, out _);
        var layout = GetKeyboardLayout(thread);
        return layout == 0 ? null : Describe(layout);
    }

    /// <summary>All installed keyboard languages, in Windows' order.</summary>
    public static IReadOnlyList<KeyboardLanguageInfo> Installed()
    {
        var count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return [];
        var layouts = new nint[count];
        count = GetKeyboardLayoutList(count, layouts);
        return layouts.Take(Math.Max(0, count)).Select(Describe).ToList();
    }

    /// <summary>Asks the window to type in this language (what Windows' own indicator does).</summary>
    public static void Switch(nint window, nint layout)
    {
        if (window == 0) return;
        if (!PostMessage(window, WM_INPUTLANGCHANGEREQUEST, 0, layout))
            Log.Write($"Keyboard: could not ask window {window} to switch language (error {Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>The next installed language after the window's current one (Alt+Shift does the same).</summary>
    public static void SwitchToNext(nint window)
    {
        var all = Installed();
        if (all.Count < 2) return;
        var current = Current();
        var index = current is null ? -1 : all.ToList().FindIndex(l => l.Layout == current.Layout);
        Switch(window, all[(index + 1) % all.Count].Layout);
    }

    private static KeyboardLanguageInfo Describe(nint layout)
    {
        var languageId = (int)(layout & 0xFFFF);
        try
        {
            var culture = CultureInfo.GetCultureInfo(languageId);
            // Windows writes Hebrew as "עבר" on its indicator; other languages keep the three Latin letters.
            var shortName = culture.TwoLetterISOLanguageName == "he" ? "עבר" : culture.ThreeLetterISOLanguageName.ToUpperInvariant();
            return new KeyboardLanguageInfo(layout, shortName.Length == 3 ? shortName : culture.TwoLetterISOLanguageName.ToUpperInvariant(), culture.NativeName);
        }
        catch (CultureNotFoundException)
        {
            return new KeyboardLanguageInfo(layout, languageId.ToString("X4", CultureInfo.InvariantCulture), languageId.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Native.RECT CaretRect;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [LibraryImport("user32.dll")]
    private static partial nint GetKeyboardLayout(uint threadId);

    [LibraryImport("user32.dll")]
    private static partial int GetKeyboardLayoutList(int count, [Out] nint[]? layouts);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hWnd, uint msg, nuint wParam, nint lParam);
}
