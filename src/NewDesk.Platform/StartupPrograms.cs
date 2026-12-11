using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NewDesk.Platform;

/// <summary>
/// Starts the user's startup programs the way Explorer does, while NewDesk is the only shell.
/// Registry entries (Run, RunOnce) are started with their command line exactly as written, so their
/// "start quietly" arguments (for example --hidden, /minimized, or a quoted --process-start-args "...")
/// reach the program and it goes straight to the notification area instead of opening a window.
/// Startup-folder items are opened like a double-click (a shortcut set to "minimized" stays minimized).
/// Items turned off in Task Manager's "Startup apps" are skipped.
/// </summary>
public static partial class StartupPrograms
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string PolicyRun = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    /// <summary>
    /// A program was started from a registry entry with arguments of its own (usually "start quietly", such as
    /// --startup, /onboot or --tray): its program file and process id.
    /// </summary>
    public static event Action<string, uint>? StartedQuietly;

    public static void RunAll()
    {
        var started = 0;
        var skipped = 0;
        foreach (var (root, key, approved) in new[]
        {
            (Registry.LocalMachine, Run, "Run"), (Registry.CurrentUser, Run, "Run"),
            (Registry.LocalMachine, Run32, "Run32"),
            (Registry.LocalMachine, PolicyRun, ""), (Registry.CurrentUser, PolicyRun, ""),
        })
        {
            foreach (var (name, command) in Values(root, key))
            {
                if (approved.Length > 0 && IsTurnedOff(name, approved, root)) { skipped++; continue; }
                if (IsNewDesk(name, command)) continue;
                if (StartCommand(name, command)) started++;
            }
        }

        // RunOnce: only the user's (Windows deletes the machine's itself, with admin rights), removed before running.
        foreach (var (name, command) in Values(Registry.CurrentUser, RunOnce))
        {
            if (name.StartsWith('*') is false)
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(RunOnce, writable: true);
                    key?.DeleteValue(name, throwOnMissingValue: false);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
            }
            if (StartCommand(name, command)) started++;
        }

        foreach (var (folder, root) in new[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine),
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser),
        })
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsNewDesk(name, null)) continue;
                try { if ((File.GetAttributes(file) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (IsTurnedOff(name, "StartupFolder", root)) { skipped++; continue; }
                if (OpenFile(file)) started++;
            }
        }
        Log.Write($"Startup programs: {started} started, {skipped} turned off in Task Manager.");
    }

    private static List<(string Name, string Command)> Values(RegistryKey root, string path)
    {
        var list = new List<(string, string)>();
        try
        {
            using var key = root.OpenSubKey(path);
            if (key is null) return list;
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is string { Length: > 0 } command) list.Add((name, command));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        return list;
    }

    /// <summary>Task Manager's switch: the first byte of the value is odd when the item is turned off.</summary>
    private static bool IsTurnedOff(string name, string approvedKey, RegistryKey root)
    {
        foreach (var where in new[] { root, Registry.CurrentUser }.Distinct())
        {
            try
            {
                using var key = where.OpenSubKey(Approved + approvedKey);
                if (key?.GetValue(name) is byte[] { Length: > 0 } data && data[0] % 2 != 0) return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
        return false;
    }

    /// <summary>Runs a registry command line as written (environment variables expanded), like Explorer.</summary>
    private static bool StartCommand(string name, string command)
    {
        var line = Environment.ExpandEnvironmentVariables(command.Trim());
        var exe = ProgramOf(line);
        var folder = exe is not null && Path.GetDirectoryName(exe) is { Length: > 0 } d && Directory.Exists(d) ? d : null;
        var info = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
        var buffer = (line + '\0').ToCharArray();
        if (CreateProcess(null, buffer, 0, 0, false, 0 /* no flags */, 0, folder, ref info, out var process))
        {
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
            Log.Write($"Startup programs: started {name} ({line}).");
            if (exe is not null && ArgsAfter(line, exe).Length > 0) StartedQuietly?.Invoke(exe, (uint)process.dwProcessId);
            return true;
        }
        var error = Marshal.GetLastWin32Error();
        // Not a program on its own (a document, or a path with spaces and no quotes): open it the shell's way.
        try
        {
            var file = exe ?? line;
            var args = exe is not null && line.Length > 0 ? ArgsAfter(line, exe) : "";
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = folder ?? "" })?.Dispose();
            Log.Write($"Startup programs: opened {name} ({line}) after direct start failed (error {error}).");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Startup programs: could not start {name} ({line}): error {error}, {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// NewDesk's own startup entry (for when Explorer is the shell): already running as the shell, so a second
    /// copy would only load .NET at sign-in, slow everything down, and close again.
    /// </summary>
    private static bool IsNewDesk(string name, string? command)
    {
        var isOurs = Path.GetFileNameWithoutExtension(name).Equals("NewDesk", StringComparison.OrdinalIgnoreCase)
                     || command?.Contains("NewDesk.Shell.exe", StringComparison.OrdinalIgnoreCase) == true;
        if (isOurs) Log.Write($"Startup programs: skipped {name} (NewDesk already runs as the shell).");
        return isOurs;
    }

    /// <summary>Opens a startup-folder item like a double-click, without the "open file" security question.</summary>
    private static bool OpenFile(string file)
    {
        try
        {
            var info = new ShellExecuteInfo
            {
                cbSize = Marshal.SizeOf<ShellExecuteInfo>(),
                fMask = 0x00800000 /* SEE_MASK_NOZONECHECKS */ | 0x00000400 /* SEE_MASK_FLAG_NO_UI */,
                lpFile = file,
                lpDirectory = Path.GetDirectoryName(file),
                nShow = 1, // SW_SHOWNORMAL: a shortcut's own "Run: minimized" still wins
            };
            if (ShellExecuteEx(ref info))
            {
                Log.Write($"Startup programs: opened {Path.GetFileName(file)}.");
                return true;
            }
            Log.Write($"Startup programs: could not open {Path.GetFileName(file)} (error {Marshal.GetLastWin32Error()}).");
        }
        catch (Exception ex)
        {
            Log.Write($"Startup programs: could not open {Path.GetFileName(file)}: {ex.Message}");
        }
        return false;
    }

    /// <summary>The program a command line starts: the quoted part, or the longest leading part that is a file.</summary>
    internal static string? ProgramOf(string line)
    {
        if (line.StartsWith('"'))
        {
            var end = line.IndexOf('"', 1);
            return end > 1 ? line[1..end] : null;
        }
        // Unquoted: try each space as the end of the path ("C:\Program Files\X\x.exe -a").
        for (var i = 0; i <= line.Length; i++)
        {
            if (i < line.Length && line[i] != ' ') continue;
            var candidate = line[..i];
            if (File.Exists(candidate)) return candidate;
            if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate + ".exe")) return candidate + ".exe";
        }
        var space = line.IndexOf(' ');
        return space > 0 ? line[..space] : line;
    }

    private static string ArgsAfter(string line, string exe)
    {
        var start = line.StartsWith('"') ? exe.Length + 2 : exe.Length;
        if (!line.StartsWith('"') && !line.StartsWith(exe, StringComparison.OrdinalIgnoreCase)) start = Math.Min(line.Length, line.IndexOf(' ') + 1);
        return start < line.Length ? line[start..].TrimStart() : "";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        public string? lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow;
        public nint hInstApp, lpIDList;
        public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIconOrMonitor, hProcess;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcess(string? application, char[] commandLine, nint processAttributes, nint threadAttributes,
        bool inheritHandles, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInformation process);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ShellExecuteExW")]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
