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

    /// <summary>Exists while NewDesk's installer runs (SetupMutex in installer/NewDesk.iss).</summary>
    public const string SetupMutex = @"Local\NewDeskSetup";

    /// <summary>Set by the shell when its UI thread has been stuck for a few seconds: the watchdog writes the shell's stacks to hangs.log.</summary>
    public const string UiStuckEvent = @"Local\NewDesk.UiStuck";

    /// <summary>The stuck shell's process id, for the watchdog (the shell may have been restarted by hand).</summary>
    public static string UiStuckPidFile => Path.Combine(Log.Directory, "stuck-pid.txt");
}
