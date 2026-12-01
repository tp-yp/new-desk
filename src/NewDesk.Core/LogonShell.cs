namespace NewDesk.Core;

/// <summary>
/// NewDesk as the user's sign-in shell: the command written to the user's own Winlogon "Shell" value,
/// and how to recognise it again. Only the watchdog is ever named there, never the shell itself, so a
/// crashing shell always has its guardian (and the way back to Explorer) running.
/// </summary>
public static class LogonShell
{
    /// <summary>The watchdog runs as the sign-in shell: it starts NewDesk and keeps the way back to Explorer.</summary>
    public const string WatchdogFlag = "--logon-shell";

    /// <summary>Tells the shell that it is the only shell (Explorer is not running).</summary>
    public const string ShellFlag = "--as-shell";

    /// <summary>Tells the shell to start the user's startup programs (first start of a sign-in only).</summary>
    public const string StartupFlag = "--run-startup";

    public const string WatchdogExe = "NewDesk.Watchdog.exe";

    /// <summary>The Shell value for a watchdog at this path.</summary>
    public static string Command(string watchdogPath) => $"\"{watchdogPath}\" {WatchdogFlag}";

    /// <summary>True when a Shell value starts NewDesk (any copy of it).</summary>
    public static bool IsNewDesk(string? value) =>
        value is not null && value.Contains(WatchdogExe, StringComparison.OrdinalIgnoreCase);

    /// <summary>The program a Shell value names (quoted or not), without its arguments.</summary>
    public static string? ProgramOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return text[..(exe + 4)];
        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }

    /// <summary>True when a Shell value means Windows' own shell (or is missing, which means the same).</summary>
    public static bool IsExplorer(string? value)
    {
        var program = ProgramOf(value);
        if (program is null) return true;
        var name = program.Replace('/', '\\');
        var slash = name.LastIndexOf('\\');
        if (slash >= 0) name = name[(slash + 1)..];
        return string.Equals(name, "explorer.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Counts shell starts that did not last, across sign-ins. When NewDesk keeps failing right after
/// sign-in (for example its folder was moved or a Windows update broke something), the watchdog stops
/// trying and gives the user Explorer back for good, so the computer can never get stuck in a loop.
/// </summary>
public sealed class StartFailures
{
    public StartFailures(int maxInARow = 3) => MaxInARow = maxInARow;

    public int MaxInARow { get; }
    public int InARow { get; private set; }

    public static StartFailures From(int count, int maxInARow = 3) => new(maxInARow) { InARow = Math.Max(0, count) };

    /// <summary>A start began; returns false when too many earlier ones failed and Explorer must come back.</summary>
    public bool MayStart() => InARow < MaxInARow;

    public void Failed() => InARow++;

    public void Succeeded() => InARow = 0;
}
