using System.Diagnostics;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Watchdog;

/// <summary>
/// Watches the shell process. Whatever happens to the shell (clean exit, crash, being killed,
/// hanging), Explorer's taskbar comes back. After a crash it restarts the shell, but gives up
/// after 3 crashes in 2 minutes and leaves Windows on its normal taskbar.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private static int Main(string[] args)
    {
        Log.Source = "watchdog";
        StackReport.Listen();

        if (args.Contains(LogonShell.WatchdogFlag))
        {
            RunAsLogonShell();
            return 0;
        }

        if (WatchdogArgs.TryParse(args) is not { } parsed)
        {
            Log.Write("Started without valid arguments; nothing to watch.");
            return 1;
        }

        using var mutex = new Mutex(initiallyOwned: true, Names.WatchdogMutex, out var createdNew);
        if (!createdNew)
        {
            Log.Write("Another watchdog is already running; exiting.");
            return 0;
        }

        string? failure = null;
        try
        {
            failure = Watch(parsed);
        }
        catch (Exception ex)
        {
            Log.Write($"Watchdog failed: {ex}");
        }
        finally
        {
            // Whatever went wrong above, never leave the user without a taskbar.
            ExplorerTaskbar.Restore();
            ExplorerTaskbar.AnnounceTaskbarCreated();
        }
        if (failure is not null) Tell(failure);
        return 0;
    }

    /// <summary>NewDesk could not run: a crash report, and a message in Hebrew that says so and where it is.</summary>
    private static void Tell(string failure) =>
        CrashReport.WriteAndTell(failure, failure == StartupFailedText
            ? "NewDesk לא הצליח לעלות במחשב הזה, ולכן נסגר. Windows חזר לעבוד כרגיל."
            : "NewDesk קרס כמה פעמים ברציפות, ולכן נסגר. Windows חזר לעבוד כרגיל.");

    private const string StartupFailedText = "NewDesk could not start";

    /// <summary>
    /// The watchdog is the user's sign-in shell. It starts NewDesk as the only shell and watches it.
    /// Whatever happens, the user is never left without a shell: Shift held at sign-in, NewDesk closing,
    /// crashing too often or missing, or this watchdog failing, all end with Explorer starting. After
    /// three sign-ins in a row where NewDesk did not last, Explorer becomes the sign-in shell again for good.
    /// </summary>
    private static void RunAsLogonShell()
    {
        Log.Write($"Started as the sign-in shell ({TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds:0} s after Windows started).");
        var reason = "NewDesk stopped";
        var forGood = false;
        string? tell = null;
        using var mutex = new Mutex(initiallyOwned: true, Names.WatchdogMutex, out var createdNew);
        try
        {
            if (!createdNew)
            {
                reason = "another watchdog was already running";
                return;
            }
            if (SafeMode.IsShiftHeld())
            {
                reason = "Shift held at sign-in";
                return;
            }
            if (ExplorerShell.IsRunning())
            {
                Log.Write("Explorer is already the shell; nothing to do.");
                return;
            }

            var failures = StartFailures.From(ReadFailures());
            if (!failures.MayStart())
            {
                reason = $"NewDesk did not last {failures.InARow} sign-ins in a row";
                forGood = true;
                return;
            }
            var shellPath = Path.Combine(AppContext.BaseDirectory, "NewDesk.Shell.exe");
            if (!File.Exists(shellPath))
            {
                reason = $"{shellPath} not found";
                forGood = true;
                return;
            }

            // Counted as failed until it has run for two minutes.
            failures.Failed();
            WriteFailures(failures.InARow);
            using var healthy = new Timer(_ =>
            {
                WriteFailures(0);
                Log.Write("NewDesk has run for two minutes: sign-in counted as good.");
            }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
            // If NewDesk is slow to come up, Windows is still told the shell is ready.
            using var ready = new Timer(_ => ExplorerShell.SignalReady(), null, TimeSpan.FromSeconds(20), Timeout.InfiniteTimeSpan);

            using var shell = Process.Start(new ProcessStartInfo(shellPath) { UseShellExecute = false, ArgumentList = { LogonShell.ShellFlag, LogonShell.StartupFlag } });
            if (shell is null)
            {
                reason = "NewDesk could not be started";
                return;
            }
            // Ahead of the programs Windows starts at sign-in, so the taskbar and desktop come up first
            // (NewDesk goes back to normal priority by itself two minutes later).
            try { shell.PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            Log.Write($"NewDesk started as the only shell (pid {shell.Id}).");
            if (Watch(new WatchdogArgs(shell.Id, shellPath), logon: true) is { } failed)
            {
                reason = failed;
                tell = failed;
                forGood = true;
                healthy.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Watchdog failed as the sign-in shell: {ex}");
            reason = "the watchdog failed";
        }
        finally
        {
            // Never leave the user without a shell.
            if (!ExplorerShell.IsRunning()) ExplorerShell.Start(reason, forGood);
            else if (forGood) ShellRegistry.Uninstall(reason);
        }
        if (tell is not null) Tell(tell);
    }

    private static string FailuresFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "logon-failures.txt");

    private static int ReadFailures()
    {
        try { return File.Exists(FailuresFile) && int.TryParse(File.ReadAllText(FailuresFile).Trim(), out var n) ? n : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static void WriteFailures(int count)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FailuresFile)!);
            File.WriteAllText(FailuresFile, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not write the sign-in count: {ex.Message}");
        }
    }

    /// <summary>
    /// Watches (and restarts) the shell. Returns null when the shell stopped on purpose, or what went wrong
    /// when it gave up (NewDesk could not start, or crashed too often).
    /// </summary>
    private static string? Watch(WatchdogArgs args, bool logon = false)
    {
        var policy = new RestartPolicy();
        using var cleanExit = new EventWaitHandle(false, EventResetMode.ManualReset, Names.CleanExitEvent);
        cleanExit.Reset();
        var pid = args.ShellPid;
        Log.Write($"Watching shell pid {pid}.");

        while (true)
        {
            Process shell;
            try
            {
                shell = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                Log.Write($"Shell pid {pid} is gone before it could be watched.");
                return null;
            }

            using (shell)
            {
                // Open the process handle now, while the shell is alive, so its exit code
                // can still be read after it exits.
                try { _ = shell.SafeHandle; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Log.Write($"Could not open shell pid {pid}: {ex.Message}");
                }

                var exitCode = WaitForExit(shell, logon);

                ExplorerTaskbar.Restore();
                ExplorerTaskbar.AnnounceTaskbarCreated();

                var signalled = cleanExit.WaitOne(0);
                if (!signalled && exitCode == ShellExitCodes.StartupFailed)
                {
                    Log.Write("Shell could not start; not restarting it (it would fail again).");
                    return StartupFailedText;
                }
                if (signalled || exitCode is { } code && ShellExitCodes.IsDeliberate(code))
                {
                    Log.Write($"Shell exited on purpose (code {exitCode?.ToString() ?? "unknown"}, signalled: {signalled}).");
                    return null;
                }

                Log.Write($"Shell crashed (exit code {exitCode?.ToString() ?? "unknown"}). Taskbar restored.");
                if (!policy.RecordCrashAndCheck(DateTimeOffset.Now))
                {
                    Log.Write($"Shell crashed {policy.MaxCrashes} times within {policy.Window.TotalMinutes:0} minutes. Giving up; Windows stays on its normal taskbar.");
                    return "NewDesk crashed too often";
                }

                if (!File.Exists(args.ShellPath))
                {
                    Log.Write($"Cannot restart: {args.ShellPath} not found.");
                    return "NewDesk could not be restarted (file missing)";
                }

                var restart = new ProcessStartInfo(args.ShellPath) { UseShellExecute = false };
                if (logon) restart.ArgumentList.Add(LogonShell.ShellFlag);
                restart.ArgumentList.Add("--restarted");
                using var restarted = Process.Start(restart);
                if (restarted is null)
                {
                    Log.Write("Restart failed to start a process.");
                    return "NewDesk could not be restarted";
                }
                pid = restarted.Id;
                Log.Write($"Restarted shell as pid {pid}.");
            }
        }
    }

    /// <summary>Blocks until the shell exits. While waiting, gives the taskbar back if the shell hangs.</summary>
    private static int? WaitForExit(Process shell, bool logon)
    {
        var hang = new HangDetector();
        // As the only shell there is no Explorer taskbar to give back: a shell hung for a minute is
        // ended, and counts as a crash (restarted, or Explorer after too many).
        var stuck = new HangDetector(TimeSpan.FromSeconds(60));
        var restoredForHang = false;

        while (!shell.WaitForExit(PollInterval))
        {
            bool responding;
            try
            {
                shell.Refresh();
                responding = shell.Responding;
            }
            catch (InvalidOperationException)
            {
                break; // exited between calls
            }

            if (logon && stuck.Sample(responding, DateTimeOffset.Now))
            {
                Log.Write("Shell has not responded for a minute; ending it.");
                try { shell.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                continue;
            }

            if (hang.Sample(responding, DateTimeOffset.Now))
            {
                if (!restoredForHang)
                {
                    Log.Write($"Shell has not responded for {hang.Threshold.TotalSeconds:0}s. Restoring the taskbar; the shell is left running.");
                    ExplorerTaskbar.Restore();
                    ExplorerTaskbar.AnnounceTaskbarCreated();
                    restoredForHang = true;
                }
            }
            else if (responding)
            {
                restoredForHang = false;
            }
        }

        try
        {
            return shell.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
