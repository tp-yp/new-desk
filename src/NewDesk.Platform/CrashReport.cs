using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NewDesk.Platform;

/// <summary>
/// When NewDesk cannot start or keeps crashing: one text file the user can send (what Windows this is,
/// which NewDesk, and the end of both logs), and a message in Hebrew that says Windows is back to normal
/// and where the file is. Never throws.
/// </summary>
public static partial class CrashReport
{
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NewDesk", "NewDesk-crash-report.txt");

    /// <summary>Windows 11 is build 22000 or later. NewDesk is made for Windows 11 only.</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Writes the report and returns its path, or null if it could not be written.</summary>
    public static string? Write(string what)
    {
        try
        {
            var text = new StringBuilder();
            text.AppendLine("NewDesk crash report");
            text.AppendLine($"Time: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            text.AppendLine($"What happened: {what}");
            text.AppendLine($"NewDesk: {Version()} at {AppContext.BaseDirectory}");
            text.AppendLine($"Windows: {Environment.OSVersion.VersionString} ({WindowsName()}), {(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit, {RuntimeInformation.OSArchitecture}");
            text.AppendLine($"Language: {System.Globalization.CultureInfo.CurrentUICulture.Name} / {System.Globalization.CultureInfo.CurrentCulture.Name}");
            text.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
            foreach (var log in new[] { "shell", "watchdog" })
            {
                text.AppendLine();
                text.AppendLine($"---- {log}.log (last lines) ----");
                text.AppendLine(Tail(Path.Combine(Log.Directory, $"{log}.log"), 300));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, text.ToString(), Encoding.UTF8);
            Log.Write($"Crash report written to {FilePath}.");
            return FilePath;
        }
        catch (Exception ex)
        {
            Log.Write($"Could not write the crash report: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Writes the report, tells the user (in Hebrew) and shows the file in a folder window when they ask.
    /// <paramref name="message"/> is the first line of the message box.
    /// </summary>
    public static void WriteAndTell(string what, string message)
    {
        var path = Write(what);
        try
        {
            var body = path is null
                ? message
                : $"{message}\n\nנשמר דוח תקלה שאפשר לשלוח למפתח:\n{path}\n\nלפתוח את התיקייה שבה הוא נמצא?";
            const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_TOPMOST = 0x40000, MB_SETFOREGROUND = 0x10000,
                       MB_RIGHT = 0x80000, MB_RTLREADING = 0x100000;
            const int IDYES = 6;
            var answer = MessageBoxW(0, body, "NewDesk",
                (path is null ? MB_OK : MB_YESNO) | MB_ICONWARNING | MB_TOPMOST | MB_SETFOREGROUND | MB_RIGHT | MB_RTLREADING);
            if (path is not null && answer == IDYES)
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show the crash message: {ex.Message}");
        }
    }

    private static string Version()
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "NewDesk.Shell.exe");
            return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "?" : "?";
        }
        catch { return "?"; }
    }

    private static string WindowsName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var name = key?.GetValue("ProductName") as string ?? "Windows";
            var display = key?.GetValue("DisplayVersion") as string;
            // ProductName still says "Windows 10" on Windows 11; the build number tells them apart.
            if (IsWindows11) name = name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
            return display is null ? name : $"{name} {display}";
        }
        catch { return "Windows"; }
    }

    private static string Tail(string file, int lines)
    {
        try
        {
            if (!File.Exists(file)) return "(none)";
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var all = reader.ReadToEnd().Split('\n');
            return string.Join('\n', all.Skip(Math.Max(0, all.Length - lines))).TrimEnd();
        }
        catch (Exception ex) { return $"(could not read: {ex.Message})"; }
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hWnd, string text, string caption, uint type);
}
