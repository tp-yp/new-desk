namespace NewDesk.Platform;

/// <summary>Per-session object names, so two users on one PC never collide.</summary>
public static class Names
{
    public const string ShellMutex = @"Local\NewDesk.Shell";
    public const string WatchdogMutex = @"Local\NewDesk.Watchdog";
    public const string WatchdogExe = "NewDesk.Watchdog.exe";

    /// <summary>
    /// Set by the shell just before it closes on purpose. The watchdog trusts this signal rather than
    /// the exit code alone, because the exit code of a process it did not start is not always readable.
    /// </summary>
    public const string CleanExitEvent = @"Local\NewDesk.CleanExit";

    /// <summary>Set by another copy started with --exit or --uninstall (the installer): the running shell closes as if asked from its menu.</summary>
    public const string ExitRequestEvent = @"Local\NewDesk.ExitRequest";
}
