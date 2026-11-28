using ManagedShell.Common.Logging;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Copies ManagedShell's own log lines about which windows it shows or hides (and its warnings) into
/// shell.log, so a window missing from the bar can be explained from the log.
/// </summary>
internal sealed class ShellLogBridge : ILog
{
    public static void Attach()
    {
        ShellLogger.Severity = LogSeverity.Debug;
        ShellLogger.Attach(new ShellLogBridge(), false);
    }

    public void Log(object sender, LogEventArgs e)
    {
        var message = e.Message ?? "";
        var wanted = e.Severity >= LogSeverity.Warning
            || message.StartsWith("ApplicationWindow:", StringComparison.Ordinal)
            || message.StartsWith("TasksService: Added", StringComparison.Ordinal)
            || message.StartsWith("TasksService: Removed", StringComparison.Ordinal)
            || message.StartsWith("TasksService: Unable", StringComparison.Ordinal)
            || message.Contains("loak", StringComparison.Ordinal);
        if (wanted)
            NewDesk.Platform.Log.Write($"ManagedShell {e.Severity}: {message}{(e.Exception is null ? "" : " " + e.Exception.Message)}");
    }
}
