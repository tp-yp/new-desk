using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Lock, sleep, sign out, restart and shut down, through the same Windows functions and tools
/// Windows' own Start menu uses. None of them needs admin rights.
/// </summary>
public static partial class Power
{
    public static void Lock()
    {
        if (!LockWorkStation()) Log.Write($"Lock failed (error {Marshal.GetLastWin32Error()}).");
    }

    public static void Sleep()
    {
        if (!SetSuspendState(false, false, false)) Log.Write($"Sleep failed (error {Marshal.GetLastWin32Error()}).");
    }

    public static void SignOut()
    {
        const uint EWX_LOGOFF = 0;
        if (!ExitWindowsEx(EWX_LOGOFF, 0)) Log.Write($"Sign out failed (error {Marshal.GetLastWin32Error()}).");
    }

    /// <summary>Shut down the way Windows' Start does (with fast startup when it is on).</summary>
    public static void ShutDown()
    {
        if (!RunShutdown("/s /hybrid /t 0")) RunShutdown("/s /t 0");
    }

    public static void Restart() => RunShutdown("/r /t 0");

    private static bool RunShutdown(string args)
    {
        try
        {
            Log.Write($"Power: shutdown.exe {args}");
            var exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return false;
            if (!p.WaitForExit(5000)) return true; // still running: Windows is shutting down
            if (p.ExitCode != 0) Log.Write($"Power: shutdown.exe {args} returned {p.ExitCode}.");
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log.Write($"Power: shutdown.exe {args} failed: {ex.Message}");
            return false;
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool wakeupEventsDisabled);
}
