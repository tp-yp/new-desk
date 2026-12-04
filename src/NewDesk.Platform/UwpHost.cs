using System.Diagnostics;
using System.IO;

namespace NewDesk.Platform;

/// <summary>
/// Apps from the Store (Settings, Calculator, the Store, Windows Security...) are drawn by Windows' "app
/// host", which normally lives inside Explorer: without it they stay on a white screen with their icon.
/// Windows 10 and 11 also ship it on its own, as ShellAppRuntime.exe; while NewDesk is the only shell,
/// NewDesk starts that instead of Explorer. It must be stopped before Explorer becomes the shell again,
/// since Explorer only becomes the shell when no other shell window exists.
/// </summary>
public static class UwpHost
{
    private const string Name = "ShellAppRuntime";

    private static string ExePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), Name + ".exe");

    public static bool Available => File.Exists(ExePath);

    /// <summary>Starts the app host (when Windows has it and it is not running yet). True when it runs.</summary>
    public static bool Start()
    {
        try
        {
            if (Running().Count > 0)
            {
                Log.Write("App host: Windows' app host already runs.");
                return true;
            }
            if (!Available)
            {
                Log.Write($"App host: {ExePath} is not on this Windows; apps from the Store will not show.");
                return false;
            }
            using var process = Process.Start(new ProcessStartInfo(ExePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(ExePath)!,
            });
            Log.Write($"App host: started Windows' app host (pid {process?.Id}) so apps from the Store can show.");
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Write($"App host: could not start it: {ex.Message}");
            return false;
        }
    }

    /// <summary>Stops the app host of this session, so Explorer can become the shell.</summary>
    public static void Stop()
    {
        foreach (var process in Running())
        {
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(3000);
                    Log.Write($"App host: stopped (pid {process.Id}) so Explorer can be the shell.");
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Log.Write($"App host: could not stop it: {ex.Message}");
                }
            }
        }
    }

    /// <summary>The app host processes of this sign-in (other users' are left alone).</summary>
    private static List<Process> Running()
    {
        var session = Process.GetCurrentProcess().SessionId;
        var list = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Name))
        {
            if (process.SessionId == session) list.Add(process);
            else process.Dispose();
        }
        return list;
    }
}
