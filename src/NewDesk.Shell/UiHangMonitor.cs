using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// Notices when the UI thread (taskbar, desktop, Start) stops answering. A worker thread asks the UI
/// thread for a reply twice a second; when none comes for 3 seconds the log says what the UI thread was
/// doing, and the watchdog is asked to write the shell's call stacks to hangs.log. When it answers again,
/// the log says for how long it was stuck.
/// </summary>
internal static class UiHangMonitor
{
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(3);
    private static DispatcherOperation? _current;
    private static long _lastAnswer;

    public static void Start(Dispatcher dispatcher)
    {
        // Which job the UI thread is on (read only when it is stuck).
        dispatcher.Hooks.OperationStarted += (_, e) => _current = e.Operation;
        dispatcher.Hooks.OperationCompleted += (_, _) => _current = null;
        Volatile.Write(ref _lastAnswer, Stopwatch.GetTimestamp());

        var thread = new Thread(() => Watch(dispatcher)) { IsBackground = true, Name = "UI hang monitor", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private static void Watch(Dispatcher dispatcher)
    {
        var stuckSince = 0L;
        var reported = false;
        var lastLook = Stopwatch.GetTimestamp();
        while (!dispatcher.HasShutdownStarted)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Send, () => Volatile.Write(ref _lastAnswer, Stopwatch.GetTimestamp()));
            Thread.Sleep(500);
            // This thread itself did not run for a while: the computer was asleep, not the UI thread stuck
            // (these showed up as "stuck for 4721 s"). Count from now.
            var gap = Stopwatch.GetElapsedTime(lastLook);
            lastLook = Stopwatch.GetTimestamp();
            if (gap > TimeSpan.FromSeconds(2.5))
            {
                Volatile.Write(ref _lastAnswer, lastLook);
                if (reported) Log.Write($"UI thread: the computer slept ({gap.TotalSeconds:0} s); not counted as stuck.");
                reported = false;
                continue;
            }
            var last = Volatile.Read(ref _lastAnswer);
            var silent = Stopwatch.GetElapsedTime(last);
            if (silent < StuckAfter)
            {
                if (reported) Log.Write($"UI thread answers again (stuck for {Stopwatch.GetElapsedTime(stuckSince).TotalSeconds:0.0} s).");
                reported = false;
                continue;
            }
            if (reported) continue;
            reported = true;
            stuckSince = last;
            Log.Write($"UI thread stuck for {silent.TotalSeconds:0.0} s; it is busy with: {Describe(_current)}. Asking the watchdog for the stacks.");
            AskWatchdog();
        }
    }

    private static void AskWatchdog()
    {
        try
        {
            System.IO.File.WriteAllText(Names.UiStuckPidFile, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (EventWaitHandle.TryOpenExisting(Names.UiStuckEvent, out var stuck))
                using (stuck) stuck.Set();
            else
                Log.Write("(The watchdog does not listen for hangs; no stacks.)");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not ask the watchdog for the stacks: {ex.Message}");
        }
    }

    private static readonly PropertyInfo? NameProperty =
        typeof(DispatcherOperation).GetProperty("Name", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The job's method name (WPF keeps it for its own tracing), or "a Windows message" between jobs.</summary>
    private static string Describe(DispatcherOperation? operation)
    {
        if (operation is null) return "a Windows message or input (no queued job)";
        try { return $"{NameProperty?.GetValue(operation) ?? "a queued job"} (priority {operation.Priority})"; }
        catch (Exception) { return $"a queued job (priority {operation.Priority})"; }
    }
}
