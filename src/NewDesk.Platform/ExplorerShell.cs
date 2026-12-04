using System.Diagnostics;
using System.Runtime.InteropServices;
using NewDesk.Core;

namespace NewDesk.Platform;

/// <summary>
/// Explorer as the shell, for when NewDesk is the sign-in shell: is it running, and how to bring it
/// back for this sign-in. Explorer only becomes the shell (taskbar, desktop) when the sign-in Shell
/// value names it; otherwise starting explorer.exe just opens a folder window. So for a moment the
/// user's value is taken away, Explorer starts as the shell, and the value is put back (NewDesk again
/// at the next sign-in) unless the caller wants Explorer for good.
/// </summary>
public static partial class ExplorerShell
{
    /// <summary>True when Explorer's taskbar exists (Explorer is the shell right now).</summary>
    public static bool IsRunning() => ExplorerTaskbar.FindAll().Count > 0;

    private static readonly object Gate = new();

    /// <summary>
    /// Starts Explorer as the shell for this sign-in. With <paramref name="forGood"/> the sign-in shell
    /// goes back to Explorer as well. Returns true when Explorer's taskbar is up.
    /// </summary>
    public static bool Start(string reason, bool forGood)
    {
        lock (Gate)
        {
            if (forGood) ShellRegistry.Uninstall(reason);
            if (IsRunning())
            {
                Log.Write($"Explorer is already the shell ({reason}).");
                return true;
            }

            // Windows' app host (started by NewDesk for apps from the Store) holds the shell window, and
            // Explorer would then open as a plain folder window instead of the shell.
            UwpHost.Stop();
            var value = ShellRegistry.UserValue();
            var cleared = LogonShell.IsNewDesk(value);
            try
            {
                if (cleared) ShellRegistry.Write(null);
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows) })?.Dispose();
                Log.Write($"Starting Explorer as the shell ({reason}).");
                for (var i = 0; i < 100 && !IsRunning(); i++) Thread.Sleep(200);
                var up = IsRunning();
                Log.Write(up ? "Explorer's taskbar is up." : "Explorer's taskbar did not appear within 20 seconds.");
                return up;
            }
            catch (Exception ex)
            {
                Log.Write($"Starting Explorer failed ({reason}): {ex.Message}");
                return false;
            }
            finally
            {
                // Explorer has decided by now; NewDesk stays the sign-in shell for next time.
                if (cleared && !forGood)
                {
                    try { ShellRegistry.Write(value); }
                    catch (Exception ex) { Log.Write($"Putting the sign-in shell back failed (Explorer stays next time): {ex.Message}"); }
                }
            }
        }
    }

    /// <summary>
    /// Tells Windows the shell is ready (what Explorer does once its desktop is up), so the sign-in
    /// screen gives way and Windows goes on with the rest of the sign-in.
    /// </summary>
    public static void SignalReady()
    {
        var handle = OpenEvent(0x0002 /* EVENT_MODIFY_STATE */, false, "ShellDesktopSwitchEvent");
        if (handle == 0) return;
        SetEvent(handle);
        CloseHandle(handle);
        Log.Write("Told Windows the shell is ready.");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "OpenEventW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenEvent(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
