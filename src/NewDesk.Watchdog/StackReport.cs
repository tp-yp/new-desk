using System.Text;
using Microsoft.Diagnostics.Runtime;
using NewDesk.Platform;

namespace NewDesk.Watchdog;

/// <summary>
/// When the shell's UI thread is stuck, the shell signals the watchdog, which takes a snapshot of the shell
/// (Windows copies the process; the shell itself is not stopped) and writes where each thread is into
/// hangs.log. The user can send that file; it shows what the taskbar was waiting for.
/// </summary>
internal static class StackReport
{
    private const int MaxReports = 20;
    private static int _written;

    /// <summary>Waits for the shell's "stuck" signal on a background thread, for as long as the watchdog runs.</summary>
    public static void Listen()
    {
        var thread = new Thread(() =>
        {
            try
            {
                using var stuck = new EventWaitHandle(false, EventResetMode.AutoReset, Names.UiStuckEvent);
                while (true)
                {
                    stuck.WaitOne();
                    if (_written >= MaxReports) continue;
                    var pid = ReadPid();
                    if (pid > 0) Write(pid);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Hang reports: stopped listening ({ex.Message}).");
            }
        })
        { IsBackground = true, Name = "hang reports" };
        thread.Start();
    }

    private static int ReadPid()
    {
        try { return int.TryParse(File.ReadAllText(Names.UiStuckPidFile).Trim(), out var pid) ? pid : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static void Write(int pid)
    {
        var text = new StringBuilder();
        text.AppendLine($"==== {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}  NewDesk.Shell pid {pid}: the UI thread is stuck ====");
        try
        {
            using var target = DataTarget.CreateSnapshotAndAttach(pid);
            if (target.ClrVersions.Length == 0)
            {
                text.AppendLine("(no .NET runtime found in the process)");
            }
            else
            {
                using var runtime = target.ClrVersions[0].CreateRuntime();
                // The UI thread first (managed thread 1), then the others that are running code of their own.
                foreach (var thread in runtime.Threads.Where(t => t.IsAlive).OrderBy(t => t.ManagedThreadId == 1 ? 0 : 1))
                {
                    var frames = thread.EnumerateStackTrace().Take(60).Select(Describe).Where(f => f.Length > 0).ToList();
                    if (frames.Count == 0) continue;
                    if (thread.ManagedThreadId != 1 && frames.All(f => f.StartsWith("System.Threading.", StringComparison.Ordinal))) continue;
                    text.AppendLine($"-- thread {thread.ManagedThreadId} (os {thread.OSThreadId}){(thread.ManagedThreadId == 1 ? " UI" : "")}");
                    foreach (var f in frames) text.AppendLine("   " + f);
                }
            }
        }
        catch (Exception ex)
        {
            text.AppendLine($"(could not read the stacks: {ex.GetType().Name}: {ex.Message})");
        }
        try
        {
            var file = Path.Combine(Log.Directory, "hangs.log");
            Directory.CreateDirectory(Log.Directory);
            if (File.Exists(file) && new FileInfo(file).Length > 2_000_000) File.Move(file, file + ".old", overwrite: true);
            File.AppendAllText(file, text.ToString() + Environment.NewLine);
            _written++;
            Log.Write($"The shell's UI thread was stuck; its stacks are in {file}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not write the hang report: {ex.Message}");
        }
    }

    private static string Describe(ClrStackFrame frame) =>
        frame.Kind == ClrStackFrameKind.Runtime
            ? $"[{frame.FrameName ?? "runtime"}]"
            : frame.Method?.Signature ?? "";
}
