using System.Diagnostics;
using System.Windows.Threading;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// How long each part of starting took, in the log, to see where a slow start (a black screen after
/// signing in) goes. Also: as the sign-in shell, NewDesk runs above normal priority for its first two
/// minutes, so the programs Windows starts at the same time do not hold the taskbar back.
/// </summary>
internal static class StartupTiming
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static TimeSpan _last;
    private static readonly List<(TimeSpan Delay, Action Run)> Later = [];

    /// <summary>Starts the clock (first thing in OnStartup).</summary>
    public static void Begin()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            Log.Write($"Start timing: .NET and WPF loaded {(DateTime.Now - self.StartTime).TotalSeconds:0.0} s after the process started; " +
                      $"Windows started {TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds:0} s ago.");
        }
        catch (Exception) { }
        _last = Clock.Elapsed;
    }

    public static void Step(string name)
    {
        var now = Clock.Elapsed;
        Log.Write($"Start timing: {name} took {(now - _last).TotalMilliseconds:0} ms.");
        _last = now;
    }

    /// <summary>Runs <paramref name="run"/> once the first frame is on screen, after <paramref name="delay"/>.</summary>
    public static void AfterFirstFrame(TimeSpan delay, Action run) => Later.Add((delay, run));

    public static void Finish(Dispatcher dispatcher, bool asShell)
    {
        // Idle priority: after the first windows were laid out and drawn.
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var sinceProcess = TimeSpan.Zero;
            try { sinceProcess = DateTime.Now - Process.GetCurrentProcess().StartTime; } catch (Exception) { }
            Log.Write($"Start timing: first frame drawn {Clock.Elapsed.TotalSeconds:0.0} s after NewDesk's own start, " +
                      $"{sinceProcess.TotalSeconds:0.0} s after the process started (.NET loading included), " +
                      $"{TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds:0} s after Windows started.");
            foreach (var (delay, run) in Later)
            {
                if (delay <= TimeSpan.Zero) { Run(run); continue; }
                var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = delay };
                timer.Tick += (_, _) => { timer.Stop(); Run(run); };
                timer.Start();
            }
            Later.Clear();
        });

        if (!asShell) return;
        try
        {
            using var self = Process.GetCurrentProcess();
            if (self.PriorityClass == ProcessPriorityClass.Normal) self.PriorityClass = ProcessPriorityClass.AboveNormal;
            var back = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(2) };
            back.Tick += (_, _) =>
            {
                back.Stop();
                try { using var p = Process.GetCurrentProcess(); p.PriorityClass = ProcessPriorityClass.Normal; }
                catch (Exception ex) { Log.Write($"Start: could not go back to normal priority: {ex.Message}"); }
            };
            back.Start();
        }
        catch (Exception ex) { Log.Write($"Start: could not raise priority: {ex.Message}"); }
    }

    private static void Run(Action run)
    {
        try { run(); }
        catch (Exception ex) { Log.Write($"Start: a delayed part failed: {ex.Message}"); }
    }
}
