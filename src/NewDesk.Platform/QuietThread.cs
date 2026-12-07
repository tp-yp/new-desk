using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>Puts the calling thread in Windows' background mode: lowest processor and disk priority, so it never slows the user.</summary>
public static partial class QuietThread
{
    private const int THREAD_MODE_BACKGROUND_BEGIN = 0x00010000;

    public static void Begin()
    {
        try { SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN); }
        catch (EntryPointNotFoundException) { }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadPriority(nint thread, int priority);
}
